using System.Diagnostics;
using System.Globalization;
using System.IO;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public sealed class AudioEditService
{
    public static string GetExtension(OutputAudioFormat format) => format switch
    {
        OutputAudioFormat.FLAC => ".flac",
        OutputAudioFormat.WAV => ".wav",
        OutputAudioFormat.AAC => ".m4a",
        OutputAudioFormat.OPUS => ".opus",
        _ => ".mp3"
    };

    /// <summary>
    /// Cắt một đoạn âm thanh từ file đơn lẻ với độ chính xác cao và hỗ trợ hiệu ứng Fade In / Fade Out.
    /// </summary>
    public async Task<string> TrimAsync(
        string inputFilePath,
        double startSeconds,
        double endSeconds,
        double fadeInSeconds,
        double fadeOutSeconds,
        OutputAudioFormat format,
        string bitrate,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null,
        NoiseReductionLevel noiseReduction = NoiseReductionLevel.Off,
        string? outputBaseName = null)
    {
        if (string.IsNullOrWhiteSpace(inputFilePath) || !File.Exists(inputFilePath))
            throw new FileNotFoundException("Tệp âm thanh nguồn không tồn tại.", inputFilePath);

        double duration = Math.Max(0, endSeconds - startSeconds);
        if (duration <= 0)
            throw new ArgumentException("Thời lượng cắt phải lớn hơn 0 giây.");

        Directory.CreateDirectory(outputDirectory);
        string baseName = Path.GetFileNameWithoutExtension(inputFilePath);
        string extension = GetExtension(format);
        string output = Path.Combine(outputDirectory, $"{outputBaseName ?? baseName + "_cut"}{extension}");
        output = Reserve(output);
        bool completed = false;
        try
        {
            var args = new List<string>
            {
                "-y", "-hide_banner", "-loglevel", "warning",
                "-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                "-to", endSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                "-i", inputFilePath,
                "-vn"
            };

            var filters = new List<string>();
            // Denoise before fades so the fade shapes the cleaned signal.
            if (GetNoiseReductionFilter(noiseReduction) is { } denoise)
                filters.Add(denoise);
            AddFadeFilters(filters, duration, fadeInSeconds, fadeOutSeconds);

            if (filters.Count > 0)
                args.AddRange(new[] { "-af", string.Join(",", filters) });

            var sourceProbe = format == OutputAudioFormat.WAV
                ? await FfprobeService.ProbeAsync(inputFilePath, cancellationToken)
                : null;
            AddEncodingArgs(args, format, bitrate, sourceProbe?.BitsPerSample ?? 0, sourceProbe?.AudioCodec);
            if (format == OutputAudioFormat.WAV)
                args.AddRange(PcmAudioEncoding.GetLargeWavArguments(TimeSpan.FromSeconds(duration), sourceProbe?.SampleRate ?? 0, sourceProbe?.Channels ?? 0));
            args.Add(output);

            progress?.Report(10);
            await RunAsync(args, cancellationToken);
            await ValidateOutputFileAsync(output, cancellationToken);
            completed = true;
            progress?.Report(100);
            return output;
        }
        finally
        {
            PathExtensions.ReleaseReservedFilePath(output);
            if (!completed) TryDelete(output);
        }
    }

    /// <summary>
    /// Ghép nhiều đoạn âm thanh theo thứ tự với tùy chọn chuyển tiếp (Direct, Silence Gap) và chuẩn hóa âm lượng.
    /// </summary>
    public async Task<string> RenderAsync(
        IReadOnlyList<AudioEditSegment> segments,
        OutputAudioFormat format,
        string bitrate,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null,
        AudioMergeTransitionMode transitionMode = AudioMergeTransitionMode.Direct,
        double silenceGapSeconds = 0,
        bool normalizeLoudness = false)
    {
        if (segments.Count == 0) throw new ArgumentException("Chưa có đoạn âm thanh nào trong danh sách.", nameof(segments));
        Directory.CreateDirectory(outputDirectory);
        string temp = Path.Combine(Path.GetTempPath(), "VTMediaConvert-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string? reservedOutput = null;
        bool completed = false;

        try
        {
            var rendered = new List<string>();
            var validSegments = segments.Where(s => s.DurationSeconds > 0).ToList();
            if (validSegments.Count == 0)
                throw new InvalidOperationException("Các đoạn cắt đều có thời lượng bằng 0.");

            int floatBits = 0;
            int integerBits = 16;
            foreach (var source in validSegments.GroupBy(s => s.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                // Độ sâu bit không phân biệt được WAV float 32 bit với PCM số nguyên 32 bit.
                var probe = await FfprobeService.ProbeAsync(source.Key, cancellationToken);
                if (probe is not null)
                {
                    foreach (var segment in source)
                    {
                        if (segment.SampleRate <= 0) segment.SampleRate = probe.SampleRate;
                        if (segment.Channels <= 0) segment.Channels = probe.Channels;
                        if (segment.BitsPerSample <= 0) segment.BitsPerSample = probe.BitsPerSample;
                    }
                }

                switch (probe?.AudioCodec)
                {
                    case "pcm_f64le" or "pcm_f64be":
                        floatBits = 64;
                        break;
                    case "pcm_f32le" or "pcm_f32be":
                        floatBits = Math.Max(floatBits, 32);
                        break;
                    default:
                        integerBits = Math.Max(integerBits, source.Max(s => s.BitsPerSample));
                        break;
                }
            }

            int sampleRate = Math.Max(44100, validSegments.Max(s => s.SampleRate));
            int channels = Math.Clamp(validSegments.Max(s => s.Channels), 1, 8);
            int bitsPerSample = Math.Min(integerBits, 32);
            // Float 64 giữ được cả mẫu vượt 0 dBFS và độ chính xác của PCM 32 bit khi ghép nguồn hỗn hợp.
            string? floatCodec = floatBits switch
            {
                64 => "pcm_f64le",
                32 when bitsPerSample > 24 => "pcm_f64le",
                32 => "pcm_f32le",
                _ => null
            };
            string intermediateCodec = floatCodec ?? (bitsPerSample > 16 ? "pcm_s32le" : "pcm_s16le");

            string? silenceWav = null;

            if (transitionMode == AudioMergeTransitionMode.SilenceGap && silenceGapSeconds > 0)
            {
                silenceWav = Path.Combine(temp, "silence.wav");
                await RunAsync(new[]
                {
                    "-y", "-hide_banner", "-loglevel", "warning",
                    "-f", "lavfi", "-t", silenceGapSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", "anullsrc=r=44100:cl=stereo",
                    "-c:a", intermediateCodec, "-ar", sampleRate.ToString(CultureInfo.InvariantCulture),
                    "-ac", channels.ToString(CultureInfo.InvariantCulture), silenceWav
                }, cancellationToken);
            }

            for (int i = 0; i < validSegments.Count; i++)
            {
                var segment = validSegments[i];
                string part = Path.Combine(temp, $"part-{i:000}.wav");

                var partArgs = new List<string>
                {
                    "-y", "-hide_banner", "-loglevel", "warning",
                    "-ss", segment.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                    "-to", segment.EndSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", segment.FilePath,
                    "-vn"
                };

                var partFilters = new List<string>();
                AddFadeFilters(partFilters, segment.DurationSeconds, segment.FadeInSeconds, segment.FadeOutSeconds);

                if (partFilters.Count > 0)
                {
                    partArgs.AddRange(new[] { "-af", string.Join(",", partFilters) });
                }

                partArgs.AddRange(new[]
                {
                    "-c:a", intermediateCodec,
                    "-ar", sampleRate.ToString(CultureInfo.InvariantCulture),
                    "-ac", channels.ToString(CultureInfo.InvariantCulture)
                });
                partArgs.AddRange(PcmAudioEncoding.GetLargeWavArguments(TimeSpan.FromSeconds(segment.DurationSeconds), sampleRate, channels));
                partArgs.Add(part);
                await RunAsync(partArgs, cancellationToken);
                rendered.Add(part);

                if (silenceWav != null && i < validSegments.Count - 1)
                {
                    rendered.Add(silenceWav);
                }

                progress?.Report((i + 1) * 70d / validSegments.Count);
            }

            if (rendered.Count == 0) throw new InvalidOperationException("Không tạo được đoạn audio trung gian.");

            string list = Path.Combine(temp, "concat.txt");
            File.WriteAllLines(list, rendered.Select(path => $"file '{path.Replace("'", "'\\''", StringComparison.Ordinal)}'"));

            string extension = GetExtension(format);
            string firstTitle = !string.IsNullOrWhiteSpace(validSegments[0].FileName) ? Path.GetFileNameWithoutExtension(validSegments[0].FileName) : "Audio";
            string output = Path.Combine(outputDirectory, $"{firstTitle}_Merged{extension}");
            output = Reserve(output);
            reservedOutput = output;

            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "warning", "-f", "concat", "-safe", "0", "-i", list };
            if (normalizeLoudness)
            {
                // loudnorm always outputs 192 kHz; resample back to the merged parts' rate.
                args.AddRange(new[] { "-af", $"loudnorm=I=-16:TP=-1.5:LRA=11,aresample={sampleRate.ToString(CultureInfo.InvariantCulture)}" });
            }

            AddEncodingArgs(args, format, bitrate, bitsPerSample, floatCodec);
            if (format == OutputAudioFormat.WAV)
                args.AddRange(PcmAudioEncoding.GetLargeWavArguments(
                    TimeSpan.FromSeconds(validSegments.Sum(s => s.DurationSeconds) + Math.Max(0, silenceGapSeconds) * validSegments.Count), sampleRate, channels));
            args.Add(output);

            await RunAsync(args, cancellationToken);
            await ValidateOutputFileAsync(output, cancellationToken);
            completed = true;
            progress?.Report(100);
            return output;
        }
        finally
        {
            if (reservedOutput is not null)
            {
                PathExtensions.ReleaseReservedFilePath(reservedOutput);
                if (!completed) TryDelete(reservedOutput);
            }
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static void AddFadeFilters(List<string> filters, double duration, double fadeInSeconds, double fadeOutSeconds)
    {
        if (fadeInSeconds > 0)
            filters.Add(FormattableString.Invariant($"afade=t=in:ss=0:d={Math.Min(fadeInSeconds, duration):0.######}"));
        if (fadeOutSeconds > 0)
        {
            double fade = Math.Min(fadeOutSeconds, duration);
            filters.Add(FormattableString.Invariant($"afade=t=out:st={duration - fade:0.######}:d={fade:0.######}"));
        }
    }

    private static void AddEncodingArgs(List<string> args, OutputAudioFormat format, string bitrate, int sourceBitsPerSample = 16, string? sourceCodec = null)
    {
        switch (format)
        {
            case OutputAudioFormat.FLAC:
                args.AddRange(new[] { "-c:a", "flac", "-compression_level", "8" });
                break;
            case OutputAudioFormat.WAV:
                args.AddRange(new[] { "-c:a", PcmAudioEncoding.GetWavCodec(sourceBitsPerSample, sourceCodec) });
                break;
            case OutputAudioFormat.AAC:
                args.AddRange(new[] { "-c:a", "aac", "-b:a", bitrate });
                break;
            case OutputAudioFormat.OPUS:
                args.AddRange(new[] { "-c:a", "libopus", "-b:a", bitrate });
                break;
            default:
                args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", bitrate });
                break;
        }
    }

    /// <summary>
    /// afftdn with noise tracking (tn=1) adapts to tape hiss / vinyl surface noise. Stronger levels
    /// remove more noise but start to dull cymbals and add "underwater" artefacts.
    /// </summary>
    internal static string? GetNoiseReductionFilter(NoiseReductionLevel level) => level switch
    {
        NoiseReductionLevel.Light => "afftdn=nr=8:nf=-50:tn=1",
        NoiseReductionLevel.Medium => "afftdn=nr=14:nf=-45:tn=1",
        NoiseReductionLevel.Strong => "afftdn=nr=22:nf=-40:tn=1",
        _ => null
    };

    public sealed record SilenceSplitOptions(double ThresholdDb = -40, double MinSilenceSeconds = 2, double MinTrackSeconds = 30);

    private static readonly System.Text.RegularExpressions.Regex SilenceStartRegex =
        new(@"silence_start:\s*(-?[\d.]+)", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex SilenceEndRegex =
        new(@"silence_end:\s*(-?[\d.]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Silent intervals (start, end) reported by FFmpeg silencedetect, in seconds.</summary>
    internal static List<(double Start, double End)> ParseSilences(string stderr, double totalSeconds)
    {
        var silences = new List<(double Start, double End)>();
        double? open = null;
        foreach (string line in stderr.Split('\n'))
        {
            if (SilenceStartRegex.Match(line) is { Success: true } start)
                open = Math.Max(0, double.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture));
            else if (SilenceEndRegex.Match(line) is { Success: true } end && open is { } s)
            {
                silences.Add((s, double.Parse(end.Groups[1].Value, CultureInfo.InvariantCulture)));
                open = null;
            }
        }
        if (open is { } trailing && totalSeconds > trailing)
            silences.Add((trailing, totalSeconds)); // Silence that runs to the end has no silence_end line.
        return silences;
    }

    /// <summary>
    /// Turns silences into tracks: leading/trailing silence is dropped, each inner silence is
    /// a boundary, and tracks shorter than the minimum are merged into the previous track
    /// (a quiet passage inside a song must not split it).
    /// </summary>
    internal static List<(double Start, double End)> BuildTracksFromSilences(
        IReadOnlyList<(double Start, double End)> silences, double totalSeconds, double minTrackSeconds)
    {
        var tracks = new List<(double Start, double End)>();
        double cursor = 0;
        foreach (var (start, end) in silences.OrderBy(s => s.Start))
        {
            if (start <= cursor + 0.05) { cursor = Math.Max(cursor, end); continue; } // leading / adjacent silence
            tracks.Add((cursor, start));
            cursor = end;
        }
        if (totalSeconds - cursor > 0.5)
            tracks.Add((cursor, totalSeconds));

        var merged = new List<(double Start, double End)>();
        foreach (var track in tracks)
        {
            if (merged.Count > 0 && (track.End - track.Start < minTrackSeconds || merged[^1].End - merged[^1].Start < minTrackSeconds))
                merged[^1] = (merged[^1].Start, track.End);
            else
                merged.Add(track);
        }
        return merged;
    }

    public async Task<List<(double Start, double End)>> DetectTracksBySilenceAsync(
        string inputFilePath, double totalSeconds, SilenceSplitOptions options, CancellationToken cancellationToken)
    {
        string ffmpeg = FfmpegLocator.ResolveFfmpegPath();
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in new[]
        {
            "-hide_banner", "-nostats", "-i", inputFilePath, "-map", "0:a:0", "-vn",
            "-af", $"silencedetect=noise={options.ThresholdDb.ToString(CultureInfo.InvariantCulture)}dB:d={options.MinSilenceSeconds.ToString(CultureInfo.InvariantCulture)}",
            "-f", "null", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
        })
            psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        using var registration = cancellationToken.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        string stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg không phân tích được khoảng lặng: {stderr.Trim().Split('\n').LastOrDefault()}");
        return BuildTracksFromSilences(ParseSilences(stderr, totalSeconds), totalSeconds, options.MinTrackSeconds);
    }

    /// <summary>Exports every silence-separated part as "{name} - 01.ext", "{name} - 02.ext", ...</summary>
    public async Task<List<string>> SplitBySilenceAsync(
        string inputFilePath, double totalSeconds, SilenceSplitOptions options, OutputAudioFormat format, string bitrate,
        string outputDirectory, NoiseReductionLevel noiseReduction, CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        progress?.Report(2);
        var tracks = await DetectTracksBySilenceAsync(inputFilePath, totalSeconds, options, cancellationToken);
        if (tracks.Count == 0)
            throw new InvalidOperationException("Không tìm thấy phần có âm thanh trong tệp (toàn bộ dưới ngưỡng im lặng?).");
        string baseName = Path.GetFileNameWithoutExtension(inputFilePath);
        var outputs = new List<string>();
        for (int i = 0; i < tracks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (start, end) = tracks[i];
            outputs.Add(await TrimAsync(inputFilePath, start, end, 0, 0, format, bitrate, outputDirectory, cancellationToken,
                null, noiseReduction, $"{baseName} - {i + 1:00}"));
            progress?.Report(10 + 90.0 * (i + 1) / tracks.Count);
        }
        return outputs;
    }

    private static async Task RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        string ffmpeg = FfmpegLocator.ResolveFfmpegPath();
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            string detail = await error;
            if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "FFmpeg xử lý âm thanh thất bại." : detail.Trim());
        }
        catch { try { if (!process.HasExited) process.Kill(true); } catch { } throw; }
    }

    private static string Reserve(string path)
    {
        string dir = Path.GetDirectoryName(path)!;
        string fileName = Path.GetFileName(path);
        return PathExtensions.GetUniqueFilePath(dir, fileName);
    }

    internal static long ValidateOutputFile(string outputPath)
    {
        if (!File.Exists(outputPath))
            throw new FileNotFoundException("FFmpeg kết thúc nhưng không tạo được tệp audio đầu ra.", outputPath);
        long length = new FileInfo(outputPath).Length;
        if (length <= 0)
            throw new InvalidDataException("FFmpeg kết thúc nhưng tệp audio đầu ra rỗng (0 byte). Tác vụ không được đánh dấu thành công.");
        return length;
    }

    internal static async Task<long> ValidateOutputFileAsync(string outputPath, CancellationToken cancellationToken)
    {
        long length = ValidateOutputFile(outputPath);
        MediaProbeResult? probe = await FfprobeService.ProbeAsync(outputPath, cancellationToken);
        if (probe is null || !probe.HasAudio || probe.Duration <= TimeSpan.Zero)
            throw new InvalidDataException("Tệp audio đầu ra có dữ liệu nhưng không xác minh được luồng âm thanh hoặc thời lượng hợp lệ.");
        return length;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException ex) { AppLogService.Write("AudioEdit", $"Không thể dọn tệp đầu ra chưa hoàn tất '{Path.GetFileName(path)}'.", ex); }
        catch (UnauthorizedAccessException ex) { AppLogService.Write("AudioEdit", $"Không đủ quyền dọn tệp đầu ra chưa hoàn tất '{Path.GetFileName(path)}'.", ex); }
    }
}
