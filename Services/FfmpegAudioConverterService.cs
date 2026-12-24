using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public class FfmpegAudioConverterService : IAudioConverterService
{
    private const int MaximumCapturedErrorCharacters = 64 * 1024;
    private const long ProgressReportIntervalMilliseconds = 125;
    private string? _ffmpegPath;
    private readonly GpuHardwareAccelerationService _gpuService = new();
    private readonly SemaphoreSlim _gpuDetectionGate = new(1, 1);
    private readonly FfmpegProcessPauseCoordinator _pauseCoordinator = new();
    public GpuHardwareCapabilities? GpuCapabilities { get; internal set; }

    public void PauseActiveProcesses() => _pauseCoordinator.Pause();

    public void ResumeActiveProcesses() => _pauseCoordinator.Resume();
    private static readonly Regex TimeRegex = new(@"time=(\d{2}):(\d{2}):(\d{2}\.?\d*)", RegexOptions.Compiled);
    private static readonly Regex SpeedRegex = new(@"speed=\s*([\d\.]+)x", RegexOptions.Compiled);
    private static readonly Regex BitrateRegex = new(@"bitrate=\s*([\d\.]+kbits/s)", RegexOptions.Compiled);

    public FfmpegAudioConverterService()
    {
        _ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
    }

    public bool CheckFfmpegAvailable(out string versionInfo)
    {
        versionInfo = string.Empty;
        if (string.IsNullOrEmpty(_ffmpegPath))
            return false;

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    Arguments = "-version",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (!proc.WaitForExit(3000))
            {
                proc.Kill(entireProcessTree: true);
                versionInfo = "FFmpeg không phản hồi trong vòng 3 giây.";
                return false;
            }

            string output = proc.StandardOutput.ReadToEnd();
            if (!string.IsNullOrWhiteSpace(output))
            {
                var firstLine = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                versionInfo = firstLine ?? "FFmpeg installed";
                return true;
            }
        }
        catch (Exception ex)
        {
            versionInfo = ex.Message;
        }
        return false;
    }

    public Task<bool> ConvertAsync(
        AudioFileItem item,
        ConversionPreset preset,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<ConversionProgressInfo>? progress = null)
        => ConvertAsync(item, preset, outputDirectory, cancellationToken, progress, deepOutputVerification: false);

    /// <summary>Raised once when hardware encoding failed but the CPU retry succeeded, so GPU use was switched off.</summary>
    public event Action<string>? HardwareEncodingDisabled;

    public async Task<bool> ConvertAsync(
        AudioFileItem item,
        ConversionPreset preset,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<ConversionProgressInfo>? progress,
        bool deepOutputVerification)
    {
        var attempt = new ConversionAttemptState();
        bool success = await ConvertAttemptAsync(item, preset, outputDirectory, cancellationToken, progress,
            deepOutputVerification, allowGpu: true, attempt);
        if (success || !attempt.UsedHardwareEncoder || cancellationToken.IsCancellationRequested ||
            item.Status != ConversionStatus.Failed || IsNonEncoderFailure(item.ErrorMessage))
        {
            return success;
        }

        // A driver reset, a busy/unsupported GPU or a session limit must not fail the whole file:
        // redo it with the software encoder.
        string hardwareError = item.ErrorMessage ?? string.Empty;
        AppLogService.Write("GPU", $"'{item.FileName}': mã hóa phần cứng ({attempt.Encoder}) thất bại: {hardwareError} Thử lại bằng CPU.");
        item.Status = ConversionStatus.Converting;
        item.Progress = 0;
        item.ErrorMessage = null;
        progress?.Report(new ConversionProgressInfo { Percentage = 0, TotalDuration = item.Duration });

        bool cpuSuccess = await ConvertAttemptAsync(item, preset, outputDirectory, cancellationToken, progress,
            deepOutputVerification, allowGpu: false, new ConversionAttemptState());
        if (cpuSuccess && !await IsUnusualForHardwareAsync(item, attempt.Encoder, cancellationToken))
            DisableHardwareEncoding(attempt.Encoder, hardwareError);
        return cpuSuccess;
    }

    /// <summary>
    /// True when the source's own pixel format (10-bit, 4:2:2, 4:4:4) may be why the hardware refused it: that says
    /// nothing about the next file. H.264 is always converted to 8-bit 4:2:0 first, so there it is no excuse.
    /// </summary>
    private static async Task<bool> IsUnusualForHardwareAsync(AudioFileItem item, string encoder, CancellationToken cancellationToken)
    {
        if (encoder.StartsWith("h264", StringComparison.OrdinalIgnoreCase)) return false;
        string? pixelFormat = (await FfprobeService.ProbeSourceAsync(item, cancellationToken))?.PixelFormat;
        return !string.IsNullOrEmpty(pixelFormat) && pixelFormat is not ("yuv420p" or "yuvj420p" or "nv12");
    }

    /// <summary>Errors that say nothing about the encoder: a CPU retry would fail the same way.</summary>
    internal static bool IsNonEncoderFailure(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage)) return false;
        string error = errorMessage.ToLowerInvariant();
        return new[] { "no such file", "cannot find the file", "could not find file", "không tìm thấy", "permission denied",
                "no space left", "disk full", "does not contain any stream", "invalid data found" }
            .Any(error.Contains);
    }

    internal static bool IsHardwareEncoder(string? encoder) =>
        encoder is not null && (encoder.Contains("nvenc", StringComparison.OrdinalIgnoreCase) ||
            encoder.Contains("amf", StringComparison.OrdinalIgnoreCase) ||
            encoder.Contains("qsv", StringComparison.OrdinalIgnoreCase));

    private void DisableHardwareEncoding(string encoder, string reason)
    {
        // Later conversions in this session go straight to the CPU encoders instead of failing first.
        GpuCapabilities = new GpuHardwareCapabilities { GpuDisplayName = "CPU thuần (GPU báo lỗi khi mã hóa)" };
        AppLogService.Write("GPU", $"Đã tắt mã hóa phần cứng cho phiên này sau lỗi của {encoder}: {reason}");
        HardwareEncodingDisabled?.Invoke($"{encoder} báo lỗi khi mã hóa, đã chuyển sang CPU cho các tệp còn lại.");
    }

    private sealed class ConversionAttemptState
    {
        public bool UsedHardwareEncoder { get; set; }
        public string Encoder { get; set; } = string.Empty;
    }

    private async Task<bool> ConvertAttemptAsync(
        AudioFileItem item,
        ConversionPreset preset,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<ConversionProgressInfo>? progress,
        bool deepOutputVerification,
        bool allowGpu,
        ConversionAttemptState attempt)
    {
        if (string.IsNullOrEmpty(_ffmpegPath))
            throw new FileNotFoundException("Không tìm thấy ffmpeg. Vui lòng đảm bảo FFmpeg đã được cài đặt.");

        if (!Directory.Exists(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        ValidateSubtitleCompatibility(item, preset);
        ValidateVideoCompatibility(preset);

        string originalBaseName = item.SuggestedOutputBaseName ?? Path.GetFileNameWithoutExtension(item.FilePath);
        string outputFileName = $"{originalBaseName}{preset.Extension}";
        string outputFilePath = PathExtensions.GetUniqueFilePath(outputDirectory, outputFileName);
        item.OutputFilePath = outputFilePath;
        item.OutputDiscardedContent = preset.ChangesSpeed || preset.HasLogo ||
            (item.IsVideo && preset.TargetMediaType == MediaType.Audio) || // the picture is gone
            (preset.TargetMediaType == MediaType.Video && (preset.BurnInSubtitle || preset.VolumeGainDb != 0));
        TimeSpan outputDuration = GetOutputDuration(item, preset);

        string? burnSubtitleName = null;
        string? chapterMetadataPath = null;
        string? coverArtPath = null;
        string? passLogPrefix = null;
        string? repairedWavPath = null;
        var processingTimer = Stopwatch.StartNew();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputFilePath)!);
            repairedWavPath = await WavInputRepair.CreateRepairedCopyAsync(item.FilePath, cancellationToken);
            if (repairedWavPath is not null)
                AppLogService.Write("WAV", $"'{item.FileName}': đã bỏ khối LIST rỗng trên bản sao tạm để chuyển đổi.");

            string? originalWavCodec = null;
            if (preset.TargetMediaType == MediaType.Audio && !preset.IsStreamCopy &&
                preset.Format == OutputAudioFormat.WAV && preset.BitDepth == BitDepthOption.Original)
            {
                var probe = repairedWavPath is null
                    ? await FfprobeService.ProbeSourceAsync(item, cancellationToken)
                    : await FfprobeService.ProbeAsync(repairedWavPath, cancellationToken);
                int ordinal = GetAudioStreamOrdinal(item, preset);
                var track = probe?.AudioTracks.ElementAtOrDefault(ordinal);
                int sourceBits = track is not null ? track.BitsPerSample : probe?.BitsPerSample ?? item.BitsPerSample;
                originalWavCodec = PcmAudioEncoding.GetWavCodec(sourceBits, track?.Codec ?? probe?.AudioCodec);
            }
            LoudnormMeasurement? measurement = null;
            if (preset.TargetMediaType == MediaType.Audio && !preset.IsStreamCopy && preset.NormalizeLoudness && preset.UseDualPassLoudness)
                measurement = await MeasureLoudnessAsync(item, preset, repairedWavPath, cancellationToken);

            if (allowGpu && preset.TargetMediaType == MediaType.Video && preset.UseGpuAcceleration && !preset.IsStreamCopy && preset.VideoCodec != OutputVideoCodec.Copy)
                await EnsureGpuCapabilitiesAsync(cancellationToken);
            // The CPU retry must not see the GPU encoders at all.
            var gpuCaps = allowGpu ? GpuCapabilities : null;
            string videoEncoder = preset.TargetMediaType == MediaType.Video ? ResolveVideoEncoder(preset, gpuCaps) : string.Empty;
            attempt.Encoder = videoEncoder;
            attempt.UsedHardwareEncoder = IsHardwareEncoder(videoEncoder);

            if (preset.TargetMediaType == MediaType.Video && item.ChapterMarkers.Count > 0)
                chapterMetadataPath = WriteChapterMetadataFile(item.ChapterMarkers);

            MediaProbeResult? subtitleSource = null;
            // MKV is probed too: MP4 mov_text cannot be stream-copied into Matroska.
            if (preset.TargetMediaType == MediaType.Video &&
                preset.SubtitleHandling == SubtitleHandling.AllCompatible && GetSelectedSubtitleOrdinal(item, preset) is null)
                subtitleSource = await FfprobeService.ProbeSourceAsync(item, cancellationToken);

            if (CanWriteCoverArt(preset) && item.CoverArtOverrideBytes is { Length: > 0 } coverArt)
            {
                coverArtPath = Path.Combine(Path.GetTempPath(), $"vt-cover-{Guid.NewGuid():N}.img");
                await File.WriteAllBytesAsync(coverArtPath, coverArt, cancellationToken);
            }

            string? cropFilter = null;
            if (preset.TargetMediaType == MediaType.Video && preset.AutoCropBlackBars && !preset.IsStreamCopy &&
                preset.VideoCodec != OutputVideoCodec.Copy)
                cropFilter = await DetectCropAsync(item, preset, cancellationToken);

            bool toneMapHdr = false;
            if (preset.TargetMediaType == MediaType.Video && preset.ToneMapHdrToSdr && !preset.IsStreamCopy &&
                preset.VideoCodec != OutputVideoCodec.Copy)
            {
                var colorProbe = subtitleSource ?? await FfprobeService.ProbeSourceAsync(item, cancellationToken);
                toneMapHdr = colorProbe?.IsHdr == true;
                if (toneMapHdr)
                    AppLogService.Write("HDR", $"'{item.FileName}': nguồn HDR ({colorProbe!.ColorTransfer}/{colorProbe.ColorPrimaries}) -> tone map sang SDR BT.709.");
            }

            // AMF converts colour itself when the output colour tags are unspecified, so it needs the source's tags.
            MediaProbeResult? colorSource = subtitleSource;
            if (!toneMapHdr && videoEncoder.Contains("amf", StringComparison.OrdinalIgnoreCase))
                colorSource ??= await FfprobeService.ProbeSourceAsync(item, cancellationToken);
            // A copied stream keeps its codec, which decides the MP4 tag.
            if (videoEncoder == "copy" && IsMp4Family(outputFilePath))
                colorSource ??= await FfprobeService.ProbeSourceAsync(item, cancellationToken);

            if (preset.TargetMediaType == MediaType.Video && preset.BurnInSubtitle)
                burnSubtitleName = await PrepareBurnInSubtitleAsync(item, preset, cancellationToken);

            TargetSizePlan? targetSize = null;
            double progressOffset = 0, progressScale = 1;
            if (preset.TargetMediaType == MediaType.Video && preset.UseTargetFileSize && !preset.IsStreamCopy &&
                preset.VideoCodec != OutputVideoCodec.Copy)
            {
                TimeSpan encodedDuration = outputDuration;
                string encoder = videoEncoder;
                int videoKbps = CalculateTargetVideoKbps(preset.TargetFileSizeMb, encodedDuration, preset.GetEffectiveVideoAudioBitrate(),
                    GetTargetSizeOverhead(encoder));
                Directory.CreateDirectory(TwoPassDirectory);
                targetSize = new TargetSizePlan(videoKbps, SupportsTwoPass(encoder) ? 1 : 0, $"vtmc2pass_{Guid.NewGuid():N}");
                passLogPrefix = targetSize.PassLogPrefix;
                AppLogService.Write("TargetSize", $"'{item.FileName}': {preset.TargetFileSizeMb:0.#} MB, {encodedDuration:hh\\:mm\\:ss} -> video {videoKbps} kbps ({encoder}, {(targetSize.Pass == 1 ? "2 lượt" : "1 lượt")}).");

                if (targetSize.Pass == 1)
                {
                    var firstPassArgs = BuildFfmpegArguments(item, preset, outputFilePath, measurement, gpuCaps, chapterMetadataPath,
                        originalWavCodec, subtitleSource, coverArtPath, cropFilter, toneMapHdr, targetSize, colorSource, repairedWavPath, burnSubtitleName);
                    string? passError = await RunFirstPassAsync(firstPassArgs, outputDuration, progress, cancellationToken);
                    if (passError is not null)
                        throw new InvalidOperationException($"Lượt mã hóa 1/2 thất bại: {passError}");
                    targetSize = targetSize with { Pass = 2 };
                    progressOffset = 50;
                    progressScale = 0.5;
                }
            }

            var args = BuildFfmpegArguments(item, preset, outputFilePath, measurement, gpuCaps, chapterMetadataPath,
                originalWavCodec, subtitleSource, coverArtPath, cropFilter, toneMapHdr, targetSize, colorSource, repairedWavPath, burnSubtitleName);

            var startInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            // Two-pass logs and the burn-in subtitle are referenced by bare file name.
            if (targetSize is not null || burnSubtitleName is not null)
                startInfo.WorkingDirectory = TwoPassDirectory;
            foreach (var argument in args)
                startInfo.ArgumentList.Add(argument);

            var errorLines = new Queue<string>();
            var errorOutputGate = new object();
            int errorCharacterCount = 0;
            long lastProgressReportTimestamp = 0;
            var progressInfo = new ConversionProgressInfo
            {
                TotalDuration = outputDuration
            };

            using var process = new Process { StartInfo = startInfo };
            bool registeredForPause = false;

            process.ErrorDataReceived += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                lock (errorOutputGate)
                {
                    errorLines.Enqueue(e.Data);
                    errorCharacterCount += e.Data.Length + Environment.NewLine.Length;
                    while (errorCharacterCount > MaximumCapturedErrorCharacters && errorLines.Count > 1)
                    {
                        errorCharacterCount -= errorLines.Dequeue().Length + Environment.NewLine.Length;
                    }
                }

                // Parse progress
                var timeMatch = TimeRegex.Match(e.Data);
                if (timeMatch.Success)
                {
                    int h = int.Parse(timeMatch.Groups[1].Value);
                    int m = int.Parse(timeMatch.Groups[2].Value);
                    double sec = double.Parse(timeMatch.Groups[3].Value, CultureInfo.InvariantCulture);
                    var current = TimeSpan.FromHours(h) + TimeSpan.FromMinutes(m) + TimeSpan.FromSeconds(sec);
                    progressInfo.ProcessedDuration = current;

                    if (outputDuration.TotalSeconds > 0)
                    {
                        double pct = (current.TotalSeconds / outputDuration.TotalSeconds) * 100.0;
                        progressInfo.Percentage = progressOffset + Math.Clamp(pct, 0.0, 100.0) * progressScale;
                    }
                }

                var speedMatch = SpeedRegex.Match(e.Data);
                if (speedMatch.Success)
                {
                    progressInfo.Speed = $"{speedMatch.Groups[1].Value}x";
                }

                var bitrateMatch = BitrateRegex.Match(e.Data);
                if (bitrateMatch.Success)
                {
                    progressInfo.Bitrate = bitrateMatch.Groups[1].Value;
                }

                ReportProgress(force: false);
            };

            void ReportProgress(bool force)
            {
                if (progress == null)
                    return;

                long now = Stopwatch.GetTimestamp();
                long previous = Volatile.Read(ref lastProgressReportTimestamp);
                if (!force && previous != 0 &&
                    (now - previous) * 1000 / Stopwatch.Frequency < ProgressReportIntervalMilliseconds)
                {
                    return;
                }

                Interlocked.Exchange(ref lastProgressReportTimestamp, now);
                progress.Report(new ConversionProgressInfo
                {
                    Percentage = progressInfo.Percentage,
                    ProcessedDuration = progressInfo.ProcessedDuration,
                    TotalDuration = progressInfo.TotalDuration,
                    Speed = progressInfo.Speed,
                    Bitrate = progressInfo.Bitrate,
                    OutputSizeBytes = progressInfo.OutputSizeBytes
                });
            }

            try
            {
                process.Start();
                _pauseCoordinator.Register(process);
                registeredForPause = true;
                process.BeginErrorReadLine();

                using (cancellationToken.Register(() =>
                {
                    try
                    {
                        if (!process.HasExited)
                            process.Kill(true);
                    }
                    catch { }
                }))
                {
                    await process.WaitForExitAsync(cancellationToken);
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    item.Status = ConversionStatus.Cancelled;
                    CleanupFile(outputFilePath);
                    return false;
                }

                if (process.ExitCode == 0 && File.Exists(outputFilePath) && new FileInfo(outputFilePath).Length > 0 && VerifyOutputFile(outputFilePath))
                {
                    TimeSpan validationTimeout = deepOutputVerification
                        ? GetDecodeValidationTimeout(outputDuration)
                        : TimeSpan.FromSeconds(45);
                    string? decodeError = await VerifyOutputDecodesAsync(
                        outputFilePath, preset.TargetMediaType, validationTimeout, cancellationToken,
                        deepOutputVerification, outputDuration);
                    if (decodeError is not null)
                        throw new InvalidDataException(decodeError);

                    if (!item.OutputDiscardedContent && preset.TargetMediaType == MediaType.Video)
                        item.OutputDiscardedContent = await LosesTracksAsync(item, outputFilePath, cancellationToken);

                    // Ensure 100% on completion
                    progressInfo.Percentage = 100.0;
                    ReportProgress(force: true);
                    item.Status = ConversionStatus.Completed;
                    processingTimer.Stop();
                    WriteHistory(item, outputFilePath, "Completed", null, preset, processingTimer.Elapsed, attempt.UsedHardwareEncoder);
                    return true;
                }
                else
                {
                    item.Status = ConversionStatus.Failed;
                    string errorOutput;
                    lock (errorOutputGate)
                        errorOutput = string.Join(Environment.NewLine, errorLines);
                    item.ErrorMessage = ExtractSignificantError(errorOutput);
                    WriteConversionLog(outputDirectory, item, item.ErrorMessage);
                    processingTimer.Stop();
                    WriteHistory(item, outputFilePath, "Failed", item.ErrorMessage, preset, processingTimer.Elapsed, attempt.UsedHardwareEncoder);
                    CleanupFile(outputFilePath);
                    return false;
                }
            }
            finally
            {
                if (registeredForPause)
                    _pauseCoordinator.Unregister(process);
                else
                {
                    try
                    {
                        if (!process.HasExited)
                            process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
        }
        catch (OperationCanceledException)
        {
            item.Status = ConversionStatus.Cancelled;
            CleanupFile(outputFilePath);
            return false;
        }
        catch (Exception ex)
        {
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = ex.Message;
            WriteConversionLog(outputDirectory, item, ex.Message);
            processingTimer.Stop();
            WriteHistory(item, outputFilePath, "Failed", ex.Message, preset, processingTimer.Elapsed, attempt.UsedHardwareEncoder);
            CleanupFile(outputFilePath);
            return false;
        }
        finally
        {
            if (repairedWavPath is not null)
                CleanupFile(repairedWavPath);
            if (chapterMetadataPath is not null)
                CleanupFile(chapterMetadataPath);
            if (coverArtPath is not null)
                CleanupFile(coverArtPath);
            if (passLogPrefix is not null)
                CleanupTwoPassLogs(passLogPrefix);
            if (burnSubtitleName is not null)
                CleanupFile(Path.Combine(TwoPassDirectory, burnSubtitleName));
            PathExtensions.ReleaseReservedFilePath(outputFilePath);
        }
    }

    /// <summary>
    /// True when the output has fewer sound or subtitle tracks than the source, or when that
    /// cannot be told: keeping a source is always the safe answer.
    /// </summary>
    private static async Task<bool> LosesTracksAsync(AudioFileItem item, string outputFilePath, CancellationToken cancellationToken)
    {
        var source = await FfprobeService.ProbeSourceAsync(item, cancellationToken);
        var output = await FfprobeService.ProbeAsync(outputFilePath, cancellationToken);
        if (source is null || output is null) return true;
        // An attached subtitle file adds a track that must not hide a dropped one.
        int added = string.IsNullOrWhiteSpace(item.ExternalSubtitlePath) ? 0 : 1;
        return output.AudioTracks.Count < source.AudioTracks.Count ||
               output.SubtitleTracks.Count - added < source.SubtitleTracks.Count;
    }

    internal static bool IsBitmapSubtitleFormat(string? format) =>
        format?.Contains("pgs", StringComparison.OrdinalIgnoreCase) == true ||
        format?.Contains("hdmv", StringComparison.OrdinalIgnoreCase) == true ||
        format?.Contains("vobsub", StringComparison.OrdinalIgnoreCase) == true ||
        format?.Contains("dvd_subtitle", StringComparison.OrdinalIgnoreCase) == true ||
        format?.Contains("dvb_subtitle", StringComparison.OrdinalIgnoreCase) == true ||
        format?.Contains("xsub", StringComparison.OrdinalIgnoreCase) == true ||
        format?.Contains("bitmap", StringComparison.OrdinalIgnoreCase) == true;

    internal static bool IsMp4TimedText(string? codec) =>
        codec?.Contains("mov_text", StringComparison.OrdinalIgnoreCase) == true ||
        codec?.Contains("tx3g", StringComparison.OrdinalIgnoreCase) == true;

    internal static int? GetSelectedSubtitleOrdinal(AudioFileItem item, ConversionPreset preset) =>
        item.SelectedSubtitleStreamIndex ??
        (preset.SubtitleHandling == SubtitleHandling.Selected ? Math.Max(0, preset.SubtitleStreamIndex) : null);

    internal static void ValidateSubtitleCompatibility(AudioFileItem item, ConversionPreset preset)
    {
        if (preset.TargetMediaType != MediaType.Video)
            return;
        // Burned-in text becomes part of the picture, so the container does not matter.
        if (preset.BurnInSubtitle)
            return;
        if (preset.ChangesSpeed && (GetSelectedSubtitleOrdinal(item, preset).HasValue || !string.IsNullOrWhiteSpace(item.ExternalSubtitlePath)))
            throw new InvalidOperationException("Đổi tốc độ làm phụ đề rời bị lệch. Hãy bật “Chèn cứng phụ đề” hoặc bỏ phụ đề.");
        if (preset.VideoContainer == VideoContainer.MKV)
            return;

        string extension = Path.GetExtension(item.ExternalSubtitlePath)?.ToLowerInvariant() ?? "";
        bool selectedBitmap = GetSelectedSubtitleOrdinal(item, preset).HasValue && IsBitmapSubtitleFormat(item.SelectedSubtitleFormat);
        if (selectedBitmap || extension is ".sup" or ".idx")
            throw new InvalidOperationException($"Định dạng {preset.VideoContainer} cần phụ đề văn bản. Hãy chọn MKV để giữ phụ đề dạng ảnh.");
    }

    internal static void ValidateVideoCompatibility(ConversionPreset preset)
    {
        if (preset.TargetMediaType == MediaType.Video)
        {
            bool changesPicture = preset.Rotation != VideoRotation.None || preset.FlipHorizontal || preset.BurnInSubtitle ||
                preset.HasLogo || preset.ChangesSpeed;
            if ((changesPicture && (preset.IsStreamCopy || preset.VideoCodec == OutputVideoCodec.Copy)) ||
                (preset.IsStreamCopy && preset.VolumeGainDb != 0))
                throw new InvalidOperationException("Xoay, lật, chèn phụ đề, logo, đổi tốc độ hoặc âm lượng cần mã hoá lại. Hãy tắt Stream Copy và chọn codec video khác “Copy”.");
            if (preset.PlaybackSpeed is < 0.25 or > 4)
                throw new InvalidOperationException("Tốc độ phải nằm trong khoảng 0,25× đến 4×.");
            if (preset.HasLogo && !File.Exists(preset.LogoPath))
                throw new InvalidOperationException($"Không tìm thấy ảnh logo: {preset.LogoPath}");
        }

        if (preset.TargetMediaType != MediaType.Video || preset.VideoContainer != VideoContainer.WebM || preset.IsStreamCopy)
            return;

        if (!ConversionPreset.IsWebMVideoCodec(preset.VideoCodec) || preset.VideoAudioCodec != VideoAudioCodec.Opus)
            throw new InvalidOperationException("WebM yêu cầu video VP9/AV1 và âm thanh Opus khi mã hóa. Khi sao chép video, codec nguồn phải tương thích với WebM.");
    }

    /// <summary>How long the converted file should be (trimmed part, then speed change).</summary>
    internal static TimeSpan GetOutputDuration(AudioFileItem item, ConversionPreset preset)
    {
        TimeSpan length = item.SegmentStart is { } start && item.SegmentEnd is { } end && end > start ? end - start : item.Duration;
        return preset.ChangesSpeed ? length / preset.PlaybackSpeed : length;
    }

    /// <summary>atempo only sounds right between 0.5 and 2, so larger changes are chained.</summary>
    internal static List<string> BuildTempoFilters(double speed)
    {
        var filters = new List<string>();
        while (speed > 2.0001) { filters.Add("atempo=2"); speed /= 2; }
        while (speed < 0.4999) { filters.Add("atempo=0.5"); speed /= 0.5; }
        if (Math.Abs(speed - 1) > 0.001)
            filters.Add("atempo=" + speed.ToString("0.###", CultureInfo.InvariantCulture));
        return filters;
    }

    /// <summary>
    /// Writes the subtitle to burn in as an ASS file with a plain name inside the work folder, so no
    /// Windows path ever has to be escaped inside a filter. Times are shifted to match a trim.
    /// </summary>
    /// <returns>The file name, or null for picture subtitles (PGS/VobSub), which are overlaid instead.</returns>
    private async Task<string?> PrepareBurnInSubtitleAsync(AudioFileItem item, ConversionPreset preset, CancellationToken cancellationToken)
    {
        string? external = string.IsNullOrWhiteSpace(item.ExternalSubtitlePath) ? null : item.ExternalSubtitlePath;
        int? selected = GetSelectedSubtitleOrdinal(item, preset);
        if (external is null && selected is null)
            throw new InvalidOperationException("Chưa chọn phụ đề để chèn cứng. Hãy gắn tệp phụ đề hoặc chọn một track phụ đề cho video.");
        if (IsBitmapBurnIn(item, preset))
            return null;

        Directory.CreateDirectory(TwoPassDirectory);
        string name = $"vtmcsub_{Guid.NewGuid():N}.ass";
        var args = new List<string> { "-y", "-hide_banner", "-v", "error", "-nostdin" };
        if (item.SegmentStart is { } start)
            args.AddRange(["-ss", start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)]);
        if (external is null)
        {
            AddInputFormatArguments(args, item);
            args.AddRange(["-i", item.FilePath, "-map", $"0:s:{selected}"]);
        }
        else
        {
            args.AddRange(["-i", external, "-map", "0:s:0"]);
        }
        args.Add(Path.Combine(TwoPassDirectory, name));

        var startInfo = new ProcessStartInfo(_ffmpegPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string argument in args)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Không chạy được FFmpeg.");
        using var kill = cancellationToken.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Không đọc được phụ đề để chèn cứng. {(await errors).Trim()}");
        return name;
    }

    private static bool IsBitmapBurnIn(AudioFileItem item, ConversionPreset preset) =>
        !string.IsNullOrWhiteSpace(item.ExternalSubtitlePath)
            ? Path.GetExtension(item.ExternalSubtitlePath).ToLowerInvariant() is ".sup" or ".idx"
            : GetSelectedSubtitleOrdinal(item, preset).HasValue && IsBitmapSubtitleFormat(item.SelectedSubtitleFormat);

    private static bool CanWriteCoverArt(ConversionPreset preset) =>
        preset.TargetMediaType == MediaType.Audio && !preset.IsStreamCopy && preset.PreserveCoverArt &&
        preset.Format is OutputAudioFormat.MP3 or OutputAudioFormat.FLAC or OutputAudioFormat.AAC or OutputAudioFormat.ALAC;

    private async Task EnsureGpuCapabilitiesAsync(CancellationToken cancellationToken)
    {
        if (GpuCapabilities != null || string.IsNullOrEmpty(_ffmpegPath))
            return;

        await _gpuDetectionGate.WaitAsync(cancellationToken);
        try
        {
            GpuCapabilities ??= await _gpuService.DetectCapabilitiesAsync(_ffmpegPath);
        }
        finally
        {
            _gpuDetectionGate.Release();
        }
    }

    private static void AddSourceInputArguments(List<string> args, AudioFileItem item, string? inputPath)
    {
        // Input
        if (item.SegmentStart.HasValue)
        {
            args.Add("-ss");
            args.Add(item.SegmentStart.Value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
        AddInputFormatArguments(args, item);
        args.Add("-i");
        args.Add(inputPath ?? item.FilePath);
    }

    private static void AddInputFormatArguments(List<string> args, AudioFileItem item)
    {
        // Disc title queue items can point to a temporary FFmpeg concat list rather
        // than a media file. Tell FFmpeg how to parse that list before opening it.
        if (DiscRipService.IsConcatListPath(item.FilePath))
        {
            args.AddRange(new[] { "-f", "concat", "-safe", "0" });
        }
        else if (item.IsDirectDvdVideoInput)
        {
            args.AddRange(new[] { "-f", "dvdvideo", "-title", item.DvdVideoTitleNumber.ToString(CultureInfo.InvariantCulture) });
            if (item.DvdVideoChapterStart is int chapterStart && item.DvdVideoChapterEnd is int chapterEnd)
                args.AddRange(new[] { "-chapter_start", chapterStart.ToString(CultureInfo.InvariantCulture), "-chapter_end", chapterEnd.ToString(CultureInfo.InvariantCulture) });
        }
    }

    private static void AddSegmentDuration(List<string> args, AudioFileItem item)
    {
        if (item.SegmentStart.HasValue && item.SegmentEnd.HasValue && item.SegmentEnd > item.SegmentStart)
            args.AddRange(["-t", (item.SegmentEnd.Value - item.SegmentStart.Value).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)]);
    }

    private static int GetAudioStreamOrdinal(AudioFileItem item, ConversionPreset preset) =>
        item.SelectedAudioStreamIndex ?? Math.Max(0, preset.AudioStreamIndex);

    internal static List<string> BuildFfmpegArguments(AudioFileItem item, ConversionPreset preset, string outputFilePath, LoudnormMeasurement? measurement,
        GpuHardwareCapabilities? gpuCaps = null, string? chapterMetadataPath = null, string? originalWavCodec = null,
        MediaProbeResult? subtitleSource = null, string? coverArtPath = null, string? cropFilter = null,
        bool toneMapHdr = false, TargetSizePlan? targetSize = null, MediaProbeResult? colorSource = null, string? inputPath = null,
        string? burnSubtitleName = null)
    {
        var args = new List<string> { "-y", "-hide_banner" };
        AddSourceInputArguments(args, item, inputPath);
        int subtitleInputIndex = -1;
        bool burnIn = preset.TargetMediaType == MediaType.Video && preset.BurnInSubtitle;
        bool bitmapBurnIn = burnIn && IsBitmapBurnIn(item, preset);
        // A text subtitle that is burned in comes from the prepared file, not from an input.
        if (preset.TargetMediaType == MediaType.Video && !string.IsNullOrWhiteSpace(item.ExternalSubtitlePath) &&
            (!burnIn || bitmapBurnIn))
        {
            if (bitmapBurnIn && item.SegmentStart is { } subtitleStart)
                args.AddRange(["-ss", subtitleStart.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)]);
            args.Add("-i");
            args.Add(item.ExternalSubtitlePath);
            subtitleInputIndex = 1;
        }
        if (coverArtPath is not null)
            args.AddRange(["-i", coverArtPath]);
        int chapterInputIndex = 0;
        if (chapterMetadataPath is not null)
        {
            args.AddRange(new[] { "-f", "ffmetadata", "-i", chapterMetadataPath });
            chapterInputIndex = subtitleInputIndex >= 0 ? 2 : 1;
        }
        int logoInputIndex = -1;
        if (preset.HasLogo)
        {
            logoInputIndex = args.Count(argument => argument == "-i");
            args.AddRange(["-i", preset.LogoPath!]);
        }
        AddSegmentDuration(args, item);
        if (!preset.PreserveMetadata)
        {
            args.AddRange(["-map_metadata", "-1", "-map_metadata:s", "-1"]);
        }

        // --- VIDEO MODE ---
        if (preset.TargetMediaType == MediaType.Video)
        {
            // Chapter times no longer match once the speed changes.
            args.AddRange(new[] { "-map_chapters", preset.ChangesSpeed ? "-1" : chapterInputIndex.ToString(CultureInfo.InvariantCulture) });
            // Preserve the selected disc tracks when a DVD/BD title has been queued.
            // Ordinary video files continue to use the first available audio track.
            // Pass 1 of a two-pass encode only analyses the video stream.
            bool firstPass = targetSize?.Pass == 1;
            bool useGraph = logoInputIndex >= 0 || bitmapBurnIn;
            args.Add("-map");
            args.Add(useGraph ? "[v]" : "0:v:0");
            if (!firstPass)
            {
                args.Add("-map");
                args.Add($"0:a:{GetAudioStreamOrdinal(item, preset)}" +
                    (item.SelectedAudioStreamIndex.HasValue || preset.AudioStreamIndex >= 0 ? "" : "?"));
            }
            bool keepSubtitleTracks = !firstPass && !burnIn && !preset.ChangesSpeed;
            int? selectedSubtitle = keepSubtitleTracks ? GetSelectedSubtitleOrdinal(item, preset) : null;
            bool isMkv = preset.VideoContainer == VideoContainer.MKV;
            // Codec of every mapped subtitle stream, in output order (null = unknown).
            var mappedSubtitleCodecs = new List<string?>();
            if (selectedSubtitle is int subtitleIndex)
            {
                args.AddRange(["-map", $"0:s:{subtitleIndex}"]);
                mappedSubtitleCodecs.Add(item.SelectedSubtitleFormat);
            }
            else if (keepSubtitleTracks && preset.SubtitleHandling == SubtitleHandling.AllCompatible)
            {
                if (subtitleSource is null)
                {
                    args.AddRange(["-map", "0:s?"]);
                    mappedSubtitleCodecs.Add(null);
                }
                else
                {
                    // Matroska stores bitmap subtitles natively; other containers need text.
                    foreach (var track in subtitleSource.SubtitleTracks.Where(track => isMkv || !IsBitmapSubtitleFormat(track.Codec)))
                    {
                        args.AddRange(["-map", $"0:s:{track.StreamIndex}"]);
                        mappedSubtitleCodecs.Add(track.Codec);
                    }
                }
            }
            if (subtitleInputIndex >= 0 && keepSubtitleTracks)
            {
                args.Add("-map");
                args.Add($"{subtitleInputIndex}:s:0");
                mappedSubtitleCodecs.Add(Path.GetExtension(item.ExternalSubtitlePath));
            }
            bool mapsSubtitles = mappedSubtitleCodecs.Count > 0;

            // Video Encoder Selection (Hardware accelerated or software fallback)
            string vCodec = ResolveVideoEncoder(preset, gpuCaps);

            args.AddRange(new[] { "-c:v", vCodec });
            AddPixelFormatArguments(args, vCodec);

            if (vCodec != "copy")
            {
                // Deinterlace -> crop black bars -> rotate -> scale -> burned-in text -> speed.
                var videoFilters = BuildVideoFilters(preset, cropFilter, toneMapHdr);
                if (burnSubtitleName is not null)
                    videoFilters.Add($"subtitles={burnSubtitleName}");
                if (preset.ChangesSpeed)
                    videoFilters.Add("setpts=PTS/" + preset.PlaybackSpeed.ToString("0.###", CultureInfo.InvariantCulture));
                if (useGraph)
                {
                    string? pictureSubtitle = !bitmapBurnIn ? null
                        : subtitleInputIndex >= 0 ? $"[{subtitleInputIndex}:s:0]" : $"[0:s:{GetSelectedSubtitleOrdinal(item, preset)}]";
                    args.AddRange(["-filter_complex", BuildVideoGraph(videoFilters, pictureSubtitle, logoInputIndex, preset.LogoPosition)]);
                }
                else if (videoFilters.Count > 0)
                    args.AddRange(new[] { "-vf", string.Join(",", videoFilters) });
                if (toneMapHdr)
                    args.AddRange(new[] { "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-color_range", "tv" });
                else if (vCodec.Contains("amf", StringComparison.OrdinalIgnoreCase))
                    // Without explicit tags AMF silently converts the picture (measured: ~23 dB PSNR instead of ~42 dB).
                    args.AddRange(BuildAmfColorArguments(colorSource ?? subtitleSource, item.VideoHeight));

                // Bitrate / CRF
                string effectiveBitrate = preset.GetEffectiveVideoBitrate();
                if (targetSize is not null)
                {
                    string bitrate = $"{targetSize.VideoKbps}k";
                    if (targetSize.Pass == 0)
                    {
                        // Single pass (hardware / AV1): cap peaks so the file cannot overshoot the target.
                        args.AddRange(new[] { "-b:v", bitrate, "-maxrate", bitrate, "-bufsize", $"{targetSize.VideoKbps * 2}k" });
                        if (vCodec.Contains("nvenc")) args.AddRange(new[] { "-rc", "vbr", "-multipass", "fullres" });
                    }
                    else
                    {
                        args.AddRange(new[] { "-b:v", bitrate });
                        // PassLogPrefix is a bare file name resolved against the process working
                        // directory: x265-params uses ':' as separator, so a "C:\" path would break it.
                        if (vCodec == "libx265")
                            args.AddRange(new[] { "-x265-params", $"pass={targetSize.Pass}:stats={targetSize.PassLogPrefix}.log", "-preset", "medium" });
                        else if (vCodec == "libvpx-vp9")
                            args.AddRange(new[] { "-pass", targetSize.Pass.ToString(CultureInfo.InvariantCulture), "-passlogfile", targetSize.PassLogPrefix,
                                "-deadline", "good", "-cpu-used", targetSize.Pass == 1 ? "4" : "2", "-row-mt", "1" });
                        else
                            args.AddRange(new[] { "-pass", targetSize.Pass.ToString(CultureInfo.InvariantCulture), "-passlogfile", targetSize.PassLogPrefix, "-preset", "medium" });
                    }
                }
                else if (!string.IsNullOrWhiteSpace(effectiveBitrate) && !effectiveBitrate.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                {
                    string bufSize = CalculateBufSize(effectiveBitrate);
                    args.AddRange(new[] { "-b:v", effectiveBitrate, "-maxrate", effectiveBitrate, "-bufsize", bufSize });
                }
                else
                {
                    if (vCodec.Contains("nvenc"))
                        // -b:v 0 lifts NVENC's default ~2 Mbps target so constant quality really applies.
                        args.AddRange(new[] { "-rc", "vbr", "-cq", preset.VideoCrf.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-preset", "p4" });
                    else if (vCodec.Contains("amf"))
                    {
                        string qp = MapCrfToAmfQp(vCodec, preset.VideoCrf).ToString(CultureInfo.InvariantCulture);
                        args.AddRange(new[] { "-rc", "cqp", "-qp_p", qp, "-qp_i", qp });
                    }
                    else if (vCodec.Contains("qsv"))
                        args.AddRange(new[] { "-global_quality", preset.VideoCrf.ToString(CultureInfo.InvariantCulture) });
                    else
                        AddSoftwareVideoQualityArguments(args, vCodec, preset.VideoCrf);
                }
            }

            if (firstPass)
            {
                args.AddRange(new[] { "-an", "-sn", "-f", "null", OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
                return args;
            }

            // Audio track in video container
            var (audioEncoder, audioUsesBitrate) = ConversionPreset.GetVideoAudioEncoder(preset.VideoAudioCodec);
            string aCodec = preset.IsStreamCopy ? "copy" : audioEncoder;
            args.AddRange(new[] { "-c:a", aCodec });
            if (!preset.IsStreamCopy && preset.VideoAudioCodec == VideoAudioCodec.FLAC && preset.VideoContainer == VideoContainer.MP4)
                args.AddRange(new[] { "-strict", "-2" });
            if (!preset.IsStreamCopy)
                args.AddRange(ConversionPreset.GetVideoAudioExtraArgs(preset.VideoAudioCodec));
            if (!preset.IsStreamCopy && audioUsesBitrate)
                args.AddRange(new[] { "-b:a", preset.VideoAudioBitrate });
            if (!preset.IsStreamCopy)
            {
                var soundFilters = preset.ChangesSpeed ? BuildTempoFilters(preset.PlaybackSpeed) : [];
                if (preset.VolumeGainDb != 0)
                    soundFilters.Add($"volume={Math.Clamp(preset.VolumeGainDb, -30, 30).ToString("0.##", CultureInfo.InvariantCulture)}dB");
                if (soundFilters.Count > 0)
                    args.AddRange(["-af", string.Join(",", soundFilters)]);
            }
            if (mapsSubtitles)
            {
                if (isMkv)
                {
                    // MP4 timed text (mov_text/tx3g) cannot be copied into Matroska: convert it to SRT.
                    args.AddRange(["-c:s", "copy"]);
                    for (int i = 0; i < mappedSubtitleCodecs.Count; i++)
                        if (IsMp4TimedText(mappedSubtitleCodecs[i]))
                            args.AddRange([$"-c:s:{i}", "srt"]);
                }
                else
                {
                    args.AddRange(["-c:s", preset.VideoContainer switch
                    {
                        VideoContainer.MP4 or VideoContainer.MOV => "mov_text",
                        _ => "webvtt"
                    }]);
                }
            }

            // Output destination
            AddMp4Arguments(args, outputFilePath, vCodec == "copy" ? (colorSource ?? subtitleSource)?.VideoCodec : vCodec);
            args.Add(outputFilePath);
            return args;
        }

        // --- AUDIO MODE / AUDIO EXTRACTION ---
        args.AddRange(["-map", $"0:a:{GetAudioStreamOrdinal(item, preset)}"]);
        if (preset.IsStreamCopy)
        {
            args.AddRange(new[] { "-vn", "-c:a", "copy" });
            args.Add(outputFilePath);
            return args;
        }

        // Cover art preservation (only for pure audio inputs)
        if (coverArtPath is not null)
        {
            args.AddRange(["-map", "1:v:0", "-c:v", "png", "-disposition:v:0", "attached_pic"]);
        }
        else if (CanWriteCoverArt(preset) && item.HasCoverArt && !item.IsVideo)
        {
            // Map cover art if present in input
            args.AddRange(new[] { "-map", "0:v?", "-c:v", "copy", "-disposition:v:0", "attached_pic" });
        }
        else
        {
            args.Add("-vn");
        }

        // Map metadata
        if (preset.PreserveMetadata)
        {
            args.AddRange(new[] { "-map_metadata", "0" });

            // Explicit track-level metadata overrides (essential for CUE sheets and batch edited tags)
            if (!string.IsNullOrWhiteSpace(item.Title))
                args.AddRange(new[] { "-metadata", $"title={item.Title}" });
            if (!string.IsNullOrWhiteSpace(item.Artist) && item.Artist != "Unknown Artist")
                args.AddRange(new[] { "-metadata", $"artist={item.Artist}" });
            if (!string.IsNullOrWhiteSpace(item.Album) && item.Album != "Unknown Album")
                args.AddRange(new[] { "-metadata", $"album={item.Album}" });
            if (item.Track > 0)
                args.AddRange(new[] { "-metadata", $"track={item.Track}" });
            if (item.Year > 0)
                args.AddRange(new[] { "-metadata", $"date={item.Year}" });
            if (!string.IsNullOrWhiteSpace(item.Genre))
                args.AddRange(new[] { "-metadata", $"genre={item.Genre}" });
        }

        var filters = BuildAudioFilters(item, preset, measurement);
        if (filters.Count > 0)
            args.AddRange(new[] { "-af", string.Join(",", filters) });

        // Format specific codec options
        switch (preset.Format)
        {
            case OutputAudioFormat.MP3:
                args.AddRange(new[] { "-c:a", "libmp3lame" });
                if (preset.UseVbr)
                {
                    args.AddRange(new[] { "-q:a", preset.VbrQuality.ToString(CultureInfo.InvariantCulture) });
                }
                else
                {
                    args.AddRange(new[] { "-b:a", ResolveLossyAudioBitrate(item, preset) });
                }
                args.AddRange(new[] { "-id3v2_version", "3", "-write_id3v1", "1" });
                break;

            case OutputAudioFormat.FLAC:
                args.AddRange(new[] { "-c:a", "flac", "-compression_level", preset.FlacCompressionLevel.ToString(CultureInfo.InvariantCulture) });
                if (preset.BitDepth == BitDepthOption.Bits_16 || ShouldKeepSixteenBit(item, preset))
                    args.AddRange(new[] { "-sample_fmt", "s16" });
                else if (preset.BitDepth == BitDepthOption.Bits_24)
                    args.AddRange(new[] { "-sample_fmt", "s32" }); // FLAC standard for 24-bit container
                break;

            case OutputAudioFormat.AAC:
                args.AddRange(new[] { "-c:a", "aac", "-b:a", ResolveLossyAudioBitrate(item, preset) });
                break;

            case OutputAudioFormat.OPUS:
                args.AddRange(new[] { "-c:a", "libopus", "-b:a", ResolveLossyAudioBitrate(item, preset), "-vbr", "on" });
                break;

            case OutputAudioFormat.OGG:
                args.AddRange(new[] { "-c:a", "libvorbis", "-b:a", ResolveLossyAudioBitrate(item, preset) });
                break;

            case OutputAudioFormat.WAV:
                if (preset.BitDepth == BitDepthOption.Bits_24)
                    args.AddRange(new[] { "-c:a", "pcm_s24le" });
                else if (preset.BitDepth == BitDepthOption.Bits_32Float)
                    args.AddRange(new[] { "-c:a", "pcm_f32le" });
                else if (preset.BitDepth == BitDepthOption.Bits_16)
                    args.AddRange(new[] { "-c:a", "pcm_s16le" });
                else
                    args.AddRange(new[] { "-c:a", originalWavCodec ?? PcmAudioEncoding.GetWavCodec(item.BitsPerSample) });
                int wavSampleRate = GetTargetSampleRate(preset.Resampling);
                args.AddRange(PcmAudioEncoding.GetLargeWavArguments(GetOutputDuration(item, preset),
                    wavSampleRate > 0 ? wavSampleRate : item.SampleRate, item.Channels));
                break;

            case OutputAudioFormat.ALAC:
                args.AddRange(new[] { "-c:a", "alac" });
                if (preset.BitDepth == BitDepthOption.Bits_16 || ShouldKeepSixteenBit(item, preset))
                    args.AddRange(new[] { "-sample_fmt", "s16p" });
                break;
        }

        // Output destination
        args.Add(outputFilePath);
        return args;
    }

    internal static string TwoPassDirectory => Path.Combine(Path.GetTempPath(), "VTMediaConvert", "twopass");

    private static void CleanupTwoPassLogs(string prefix)
    {
        try
        {
            if (!Directory.Exists(TwoPassDirectory)) return;
            foreach (string file in Directory.EnumerateFiles(TwoPassDirectory, prefix + "*"))
                CleanupFile(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Runs the analysis pass of a two-pass encode, reporting 0–50% progress.</summary>
    private async Task<string?> RunFirstPassAsync(List<string> args, TimeSpan duration, IProgress<ConversionProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(_ffmpegPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = TwoPassDirectory
        };
        foreach (string argument in args)
            startInfo.ArgumentList.Add(argument);

        var tail = new Queue<string>();
        long lastReport = 0;
        using var process = new Process { StartInfo = startInfo };
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (tail)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > 20) tail.Dequeue();
            }
            var time = TimeRegex.Match(e.Data);
            if (!time.Success || progress is null || duration.TotalSeconds <= 0) return;
            long now = Stopwatch.GetTimestamp();
            if ((now - lastReport) * 1000 / Stopwatch.Frequency < ProgressReportIntervalMilliseconds) return;
            lastReport = now;
            double seconds = int.Parse(time.Groups[1].Value) * 3600 + int.Parse(time.Groups[2].Value) * 60 +
                double.Parse(time.Groups[3].Value, CultureInfo.InvariantCulture);
            progress.Report(new ConversionProgressInfo
            {
                Percentage = Math.Clamp(seconds / duration.TotalSeconds * 50, 0, 50),
                ProcessedDuration = TimeSpan.FromSeconds(seconds),
                TotalDuration = duration,
                Speed = SpeedRegex.Match(e.Data) is { Success: true } speed ? $"{speed.Groups[1].Value}x (lượt 1/2)" : "lượt 1/2"
            });
        };

        process.Start();
        _pauseCoordinator.Register(process);
        try
        {
            process.BeginErrorReadLine();
            using var registration = cancellationToken.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            await process.WaitForExitAsync(cancellationToken);
        }
        finally
        {
            _pauseCoordinator.Unregister(process);
        }
        if (process.ExitCode == 0) return null;
        lock (tail)
            return ExtractSignificantError(string.Join(Environment.NewLine, tail));
    }

    /// <summary>Sample rate the user asked for; 0 = keep the source's.</summary>
    private static int GetTargetSampleRate(ResampleQuality resampling) => resampling switch
    {
        ResampleQuality.CD_44k => 44100,
        ResampleQuality.Studio_48k => 48000,
        ResampleQuality.HiRes_96k => 96000,
        ResampleQuality.HiRes_192k => 192000,
        _ => 0
    };

    /// <summary>
    /// H.264 is the "plays everywhere" choice, but TVs and phones only decode 8-bit 4:2:0; left alone, FFmpeg
    /// keeps a 10-bit or 4:4:4 source as it is. HEVC and AV1 decoders handle 10-bit, so those keep it.
    /// </summary>
    internal static void AddPixelFormatArguments(List<string> args, string videoEncoder)
    {
        if (videoEncoder == "libx264" || videoEncoder.StartsWith("h264_", StringComparison.OrdinalIgnoreCase))
            args.AddRange(["-pix_fmt", videoEncoder.Contains("qsv", StringComparison.OrdinalIgnoreCase) ? "nv12" : "yuv420p"]);
    }

    internal static bool IsMp4Family(string outputPath) =>
        Path.GetExtension(outputPath).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v";

    /// <param name="videoCodec">The encoder used, or the source codec when the stream is copied.</param>
    internal static void AddMp4Arguments(List<string> args, string outputPath, string? videoCodec)
    {
        if (!IsMp4Family(outputPath)) return;
        // Apple players only open HEVC tagged hvc1; FFmpeg writes hev1 by default.
        if (videoCodec is not null && (videoCodec.Contains("hevc", StringComparison.OrdinalIgnoreCase) || videoCodec == "libx265"))
            args.AddRange(["-tag:v", "hvc1"]);
        // The index goes first, so playback over a network starts before the whole file has arrived.
        args.AddRange(["-movflags", "+faststart"]);
    }

    internal static string ResolveVideoEncoder(ConversionPreset preset, GpuHardwareCapabilities? gpuCaps) =>
        preset.IsStreamCopy ? "copy" : preset.VideoCodec switch
        {
            OutputVideoCodec.H264 => preset.UseGpuAcceleration && gpuCaps?.HasHardwareEncoder == true ? gpuCaps.H264Encoder : "libx264",
            OutputVideoCodec.HEVC_H265 => preset.UseGpuAcceleration && gpuCaps?.HasHardwareEncoder == true ? gpuCaps.HevcEncoder : "libx265",
            OutputVideoCodec.AV1 => preset.UseGpuAcceleration && gpuCaps?.HasHardwareEncoder == true ? gpuCaps.Av1Encoder : "libsvtav1",
            OutputVideoCodec.VP9 => preset.UseGpuAcceleration && gpuCaps?.Vp9Encoder != null ? gpuCaps.Vp9Encoder : "libvpx-vp9",
            OutputVideoCodec.Copy => "copy",
            _ => "libx264"
        };

    /// <summary>
    /// AMF constant-QP is not on the x264/x265 CRF scale. Measured on a 1080p clip, x264 CRF 23 matches AMF H.264
    /// around QP 30 and x265 CRF 23-28 matches AMF HEVC around QP CRF+5; using the CRF number directly produced files
    /// 1.7-2x larger than the software encoders. AV1 is left unchanged (no AV1-capable AMD GPU to measure on).
    /// </summary>
    internal static int MapCrfToAmfQp(string encoder, int crf) => encoder.ToLowerInvariant() switch
    {
        "h264_amf" => Math.Clamp(crf + 7, 0, 51),
        "hevc_amf" => Math.Clamp(crf + 5, 0, 51),
        _ => Math.Clamp(crf, 0, 255)
    };

    private static readonly HashSet<string> KnownColorMatrices = new(StringComparer.OrdinalIgnoreCase)
        { "bt709", "bt470bg", "smpte170m", "smpte240m", "bt2020nc", "bt2020c", "fcc" };
    private static readonly HashSet<string> KnownColorPrimaries = new(StringComparer.OrdinalIgnoreCase)
        { "bt709", "bt470m", "bt470bg", "smpte170m", "smpte240m", "film", "bt2020", "smpte428", "smpte431", "smpte432" };
    private static readonly HashSet<string> KnownColorTransfers = new(StringComparer.OrdinalIgnoreCase)
        { "bt709", "gamma22", "gamma28", "smpte170m", "smpte240m", "linear", "iec61966-2-1", "bt2020-10", "bt2020-12", "smpte2084", "smpte428", "arib-std-b67" };

    /// <summary>
    /// Explicit output colour tags for AMF encoders. Tags the source already carries are mirrored; missing ones
    /// are filled in the way players interpret untagged video (HD = BT.709, SD = BT.601). With explicit tags AMF keeps
    /// the pixel data unchanged (measured on HD and SD sources).
    /// </summary>
    internal static string[] BuildAmfColorArguments(MediaProbeResult? probe, int fallbackHeight)
    {
        int height = probe is { Height: > 0 } ? probe.Height : fallbackHeight;
        string fallback = height >= 720 || height <= 0 ? "bt709" : "smpte170m";

        static string? Known(string? value, HashSet<string> allowed) =>
            !string.IsNullOrWhiteSpace(value) && allowed.Contains(value.Trim()) ? value.Trim().ToLowerInvariant() : null;

        string? primaries = Known(probe?.ColorPrimaries, KnownColorPrimaries);
        string? transfer = Known(probe?.ColorTransfer, KnownColorTransfers);
        string? matrix = Known(probe?.ColorSpace, KnownColorMatrices);
        matrix ??= primaries switch
        {
            "bt2020" => "bt2020nc",
            "bt709" or "bt470bg" or "smpte170m" or "smpte240m" => primaries,
            _ => null
        };

        string range = probe?.ColorRange?.Trim().ToLowerInvariant() is "pc" or "full" or "jpeg" ? "pc" : "tv";
        return
        [
            "-colorspace", matrix ?? fallback,
            "-color_primaries", primaries ?? fallback,
            "-color_trc", transfer ?? fallback,
            "-color_range", range
        ];
    }

    /// <summary>Encoders with a reliable FFmpeg two-pass mode.</summary>
    internal static bool SupportsTwoPass(string encoder) => encoder is "libx264" or "libx265" or "libvpx-vp9";

    /// <summary>Bitrate plan for "keep the file under N MB": Pass 0 = single pass, 1/2 = two-pass.</summary>
    internal sealed record TargetSizePlan(int VideoKbps, int Pass, string PassLogPrefix);

    /// <summary>Container/muxing overhead reserved from the size budget.</summary>
    internal const double TargetSizeOverhead = 0.04;
    internal const int MinimumTargetVideoKbps = 64;

    /// <summary>
    /// Video bitrate that fits <paramref name="targetMegabytes"/> (1 MB = 1,000,000 bytes, as messaging apps
    /// count) for <paramref name="duration"/>, after the audio bitrate and ~4% muxing overhead.
    /// </summary>
    /// <summary>libvpx-vp9 overshoots its average bitrate more than x264/x265 (~5% in tests): reserve more.</summary>
    internal static double GetTargetSizeOverhead(string encoder) => encoder == "libvpx-vp9" ? 0.08 : TargetSizeOverhead;

    /// <summary>Bitrate (kbps) that keeps an audio-only file near <paramref name="targetMegabytes"/> MB.</summary>
    internal static int CalculateTargetAudioKbps(double targetMegabytes, TimeSpan duration, int minKbps, int maxKbps)
    {
        if (duration.TotalSeconds <= 0)
            throw new InvalidOperationException("Không biết thời lượng âm thanh nên không tính được bitrate theo dung lượng.");
        if (targetMegabytes <= 0)
            throw new InvalidOperationException("Dung lượng đích phải lớn hơn 0 MB.");
        double kbps = targetMegabytes * 1_000_000 * 8 * (1 - 0.02) / duration.TotalSeconds / 1000;
        return (int)Math.Clamp(Math.Floor(kbps), minKbps, maxKbps);
    }

    /// <summary>Preset bitrate, or one computed from the target size when "limit file size" is on.</summary>
    internal static string ResolveLossyAudioBitrate(AudioFileItem item, ConversionPreset preset)
    {
        if (!preset.UseTargetFileSize || preset.TargetMediaType != MediaType.Audio) return preset.Bitrate;
        TimeSpan duration = GetOutputDuration(item, preset);
        if (duration <= TimeSpan.Zero) return preset.Bitrate;
        int max = preset.Format == OutputAudioFormat.OPUS ? 256 : 320;
        return CalculateTargetAudioKbps(preset.TargetFileSizeMb, duration, 32, max).ToString(CultureInfo.InvariantCulture) + "k";
    }

    internal static int CalculateTargetVideoKbps(double targetMegabytes, TimeSpan duration, string audioBitrate, double overhead = TargetSizeOverhead)
    {
        if (duration.TotalSeconds <= 0)
            throw new InvalidOperationException("Không biết thời lượng video nên không tính được bitrate theo dung lượng.");
        if (targetMegabytes <= 0)
            throw new InvalidOperationException("Dung lượng đích phải lớn hơn 0 MB.");
        double totalKbps = targetMegabytes * 1_000_000 * 8 * (1 - overhead) / duration.TotalSeconds / 1000;
        double audioKbps = ParseKbps(audioBitrate);
        int videoKbps = (int)Math.Floor(totalKbps - audioKbps);
        if (videoKbps < MinimumTargetVideoKbps)
        {
            double minimumMb = (MinimumTargetVideoKbps + audioKbps) * 1000 * duration.TotalSeconds / 8 / (1 - overhead) / 1_000_000;
            throw new InvalidOperationException(
                $"{targetMegabytes:0.#} MB quá nhỏ cho video dài {FormatClock(duration)}. Cần ít nhất khoảng {Math.Ceiling(minimumMb):0} MB, " +
                "hoặc giảm bitrate audio / cắt ngắn video.");
        }
        return videoKbps;
    }

    private static string FormatClock(TimeSpan value) =>
        $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";

    private static double ParseKbps(string bitrate)
    {
        string value = bitrate.Trim().ToLowerInvariant();
        double multiplier = value.EndsWith('m') ? 1000 : 1;
        value = value.TrimEnd('k', 'm');
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number * multiplier : 192;
    }

    internal static int GetTargetVideoHeight(VideoResolution resolution) => resolution switch
    {
        VideoResolution.Res_4K => 2160,
        VideoResolution.Res_2K => 1440,
        VideoResolution.Res_1080p => 1080,
        VideoResolution.Res_720p => 720,
        VideoResolution.Res_480p => 480,
        _ => 0
    };

    /// <summary>
    /// bwdif with deint=interlaced only touches frames flagged as interlaced, so "Auto"
    /// is safe for progressive sources; "Always" also fixes sources with missing flags.
    /// </summary>
    internal static string? GetDeinterlaceFilter(DeinterlaceMode mode) => mode switch
    {
        DeinterlaceMode.Auto => "bwdif=mode=send_frame:parity=auto:deint=interlaced",
        DeinterlaceMode.Always => "bwdif=mode=send_frame:parity=auto:deint=all",
        _ => null
    };

    /// <summary>
    /// HDR (PQ/HLG, BT.2020) -> SDR BT.709 using zscale + Hable tone mapping. The input
    /// transfer is read from the stream, so the same chain handles HDR10 and HLG.
    /// </summary>
    internal const string HdrToSdrFilter =
        "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0," +
        "zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

    /// <summary>
    /// "1080p" is the shorter side, so a portrait video becomes 1080x1920 and not 608x1080.
    /// FFmpeg evaluates the sizes itself (iw/ih), after the crop and rotation before this filter.
    /// </summary>
    private static string? GetScaleFilter(ConversionPreset preset, bool cropped)
    {
        int size = GetTargetVideoHeight(preset.VideoResolution);
        if (size <= 0) return null;

        if (!cropped)
        {
            string shortSide = preset.AllowUpscale ? $"{size}" : $"trunc(min({size},min(iw,ih))/2)*2";
            return $"scale=w='if(gte(iw,ih),-2,{shortSide})':h='if(gte(iw,ih),{shortSide},-2)'";
        }

        // A cropped (wider than 16:9) picture must fit the 16:9 resolution box,
        // otherwise scaling its short side to the full size would make it wider than e.g. 1920.
        int longSide = (size * 16 / 9 + 1) / 2 * 2;
        string width = $"if(gte(iw,ih),{longSide},{size})", height = $"if(gte(iw,ih),{size},{longSide})";
        if (!preset.AllowUpscale)
            (width, height) = ($"min(iw,{width})", $"min(ih,{height})");
        return $"scale=w='{width}':h='{height}':force_original_aspect_ratio=decrease:force_divisible_by=2";
    }

    internal static List<string> BuildVideoFilters(ConversionPreset preset, string? cropFilter, bool toneMapHdr = false)
    {
        var filters = new List<string>();
        if (GetDeinterlaceFilter(preset.Deinterlace) is { } deinterlace)
            filters.Add(deinterlace);
        if (!string.IsNullOrWhiteSpace(cropFilter))
            filters.Add(cropFilter);
        switch (preset.Rotation)
        {
            case VideoRotation.Clockwise90: filters.Add("transpose=clock"); break;
            case VideoRotation.CounterClockwise90: filters.Add("transpose=cclock"); break;
            case VideoRotation.Rotate180: filters.Add("hflip,vflip"); break;
        }
        if (preset.FlipHorizontal)
            filters.Add("hflip");

        if (GetScaleFilter(preset, cropped: !string.IsNullOrWhiteSpace(cropFilter)) is { } scale)
            filters.Add(scale);
        // Tone map after scaling: the float conversion is far cheaper on the smaller frame.
        if (toneMapHdr)
            filters.Add(HdrToSdrFilter);
        return filters;
    }

    /// <summary>
    /// Filter graph for the cases that need a second picture: picture subtitles are laid over the
    /// source frame, and a logo (at most a sixth of the width) over the finished frame.
    /// </summary>
    private static string BuildVideoGraph(List<string> filters, string? pictureSubtitle, int logoInput, OverlayPosition logoPosition)
    {
        string chain = filters.Count > 0 ? string.Join(",", filters) : "null";
        var graph = new StringBuilder(pictureSubtitle is null
            ? $"[0:v:0]{chain}"
            : $"[0:v:0]{pictureSubtitle}overlay[subbed];[subbed]{chain}");
        if (logoInput < 0)
            return graph.Append("[v]").ToString();

        var (x, y) = ImageConversionService.GetOverlayCoordinates(logoPosition);
        graph.Append(",split[base][ref];")
            .Append($"[{logoInput}:v][ref]scale=w='max(2,min(iw,rw/6))':h=-1[logo];")
            .Append($"[base][logo]overlay=x={x}:y={y}[v]");
        return graph.ToString();
    }

    internal readonly record struct CropRect(int Width, int Height, int X, int Y)
    {
        public string ToFilter() => $"crop={Width}:{Height}:{X}:{Y}";
    }

    private static readonly Regex CropDetectRegex = new(@"crop=(-?\d+):(-?\d+):(-?\d+):(-?\d+)", RegexOptions.Compiled);
    private static readonly Regex VideoSizeRegex = new(@"Video:.*?\b(\d{2,5})x(\d{2,5})\b", RegexOptions.Compiled);

    /// <summary>Last valid crop suggestion printed by cropdetect in one sample.</summary>
    internal static CropRect? ParseCropDetect(string stderr)
    {
        CropRect? last = null;
        foreach (Match match in CropDetectRegex.Matches(stderr))
        {
            int w = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int h = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            int x = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            int y = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
            if (w > 0 && h > 0 && x >= 0 && y >= 0)
                last = new CropRect(w, h, x, y);
        }
        return last;
    }

    /// <summary>
    /// Combines per-sample suggestions into the union rectangle, so a dark scene in one
    /// sample can never cut real picture. Returns null when the bars are too small to matter.
    /// </summary>
    internal static CropRect? CombineCropSamples(IReadOnlyCollection<CropRect> samples, int sourceWidth, int sourceHeight)
    {
        if (samples.Count == 0 || sourceWidth <= 0 || sourceHeight <= 0)
            return null;

        int left = samples.Min(s => s.X);
        int top = samples.Min(s => s.Y);
        int right = Math.Min(sourceWidth, samples.Max(s => s.X + s.Width));
        int bottom = Math.Min(sourceHeight, samples.Max(s => s.Y + s.Height));
        int width = (right - left) / 2 * 2;
        int height = (bottom - top) / 2 * 2;
        if (width < sourceWidth / 4 || height < sourceHeight / 4)
            return null; // Mostly black samples: do not trust them.

        // Ignore bars thinner than 1% of the frame (noise/overscan, not letterboxing).
        bool cropsWidth = sourceWidth - width >= Math.Max(4, sourceWidth / 100);
        bool cropsHeight = sourceHeight - height >= Math.Max(4, sourceHeight / 100);
        if (!cropsWidth && !cropsHeight)
            return null;
        if (!cropsWidth) { left = 0; width = sourceWidth / 2 * 2; }
        if (!cropsHeight) { top = 0; height = sourceHeight / 2 * 2; }
        return new CropRect(width, height, left, top);
    }

    internal static List<string> BuildCropDetectArguments(AudioFileItem item, TimeSpan samplePosition, DeinterlaceMode deinterlace)
    {
        var args = new List<string> { "-hide_banner", "-nostats", "-ss", samplePosition.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) };
        AddInputFormatArguments(args, item);
        args.AddRange(["-i", item.FilePath, "-map", "0:v:0", "-an", "-sn", "-frames:v", "48"]);
        string detect = "cropdetect=limit=24:round=2:reset=0";
        args.AddRange(["-vf", GetDeinterlaceFilter(deinterlace) is { } d ? $"{d},{detect}" : detect]);
        args.AddRange(["-f", "null", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"]);
        return args;
    }

    /// <summary>Samples five points of the (segment of the) video and returns a crop filter, or null.</summary>
    private async Task<string?> DetectCropAsync(AudioFileItem item, ConversionPreset preset, CancellationToken cancellationToken)
    {
        TimeSpan start = item.SegmentStart ?? TimeSpan.Zero;
        TimeSpan length = item.SegmentEnd is { } end && end > start ? end - start : item.Duration - start;
        if (length <= TimeSpan.Zero)
            length = TimeSpan.FromMinutes(1);

        var samples = new List<CropRect>();
        int width = item.VideoWidth, height = item.VideoHeight;
        foreach (double fraction in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? stderr = await RunFfmpegCaptureAsync(
                BuildCropDetectArguments(item, start + length * fraction, preset.Deinterlace), TimeSpan.FromSeconds(60), cancellationToken);
            if (stderr is null) continue;
            if (ParseCropDetect(stderr) is { } rect)
                samples.Add(rect);
            // The last size FFmpeg prints is that of the frames cropdetect saw. The item holds the stored
            // size, which has width and height swapped for video a phone recorded upright.
            if (VideoSizeRegex.Matches(stderr).LastOrDefault() is { } size)
            {
                width = int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
                height = int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture);
            }
        }

        var crop = CombineCropSamples(samples, width, height);
        if (crop is not null)
            AppLogService.Write("Crop", $"'{item.FileName}': {width}x{height} -> {crop.Value.ToFilter()} ({samples.Count} mẫu).");
        return crop?.ToFilter();
    }

    private async Task<string?> RunFfmpegCaptureAsync(IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_ffmpegPath)) return null;
        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            process.Start();
            using var registration = timeoutSource.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutSource.Token);
            await process.WaitForExitAsync(timeoutSource.Token);
            return await stderrTask;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null; // One slow sample must not fail the conversion.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLogService.Write("Crop", "Không chạy được FFmpeg cropdetect.", ex);
            return null;
        }
    }

    internal static void AddSoftwareVideoQualityArguments(List<string> args, string codec, int crf)
    {
        args.AddRange(["-crf", crf.ToString(CultureInfo.InvariantCulture)]);
        switch (codec)
        {
            case "libsvtav1":
                args.AddRange(["-preset", "6"]);
                break;
            case "libvpx-vp9":
                args.AddRange(["-b:v", "0"]);
                break;
            default:
                args.AddRange(["-preset", "medium"]);
                break;
        }
    }

    private static List<string> BuildAudioFilters(AudioFileItem item, ConversionPreset preset, LoudnormMeasurement? measurement, bool measurementPass = false)
    {
        var filters = new List<string>();
        if (preset.NormalizeLoudness && item.SegmentStart.HasValue && item.SegmentEnd > item.SegmentStart)
        {
            // Limit samples before loudnorm's lookahead, not only the output muxer.
            string duration = (item.SegmentEnd.Value - item.SegmentStart.Value).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
            filters.Add($"atrim=duration={duration},asetpts=PTS-STARTPTS");
        }

        // DSD Input Optimization (Scarlet Book SACD standard: DSD is 6dB quieter; apply ultrasonic cutoff)
        bool isDsdInput = item.FilePath.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase) ||
                          item.FilePath.EndsWith(".dff", StringComparison.OrdinalIgnoreCase);
        if (isDsdInput)
        {
            filters.Add("volume=6dB");
            filters.Add("lowpass=f=50000");
        }

        bool applyLoudnorm = preset.NormalizeLoudness || measurementPass;
        if (applyLoudnorm)
        {
            filters.Add(measurement == null
                ? "loudnorm=I=-16:TP=-1.5:LRA=11" + (measurementPass ? ":print_format=json" : "")
                : $"loudnorm=I=-16:TP=-1.5:LRA=11:measured_I={measurement.InputI.ToString(CultureInfo.InvariantCulture)}:measured_TP={measurement.InputTp.ToString(CultureInfo.InvariantCulture)}:measured_LRA={measurement.InputLra.ToString(CultureInfo.InvariantCulture)}:measured_thresh={measurement.InputThresh.ToString(CultureInfo.InvariantCulture)}:offset={measurement.Offset.ToString(CultureInfo.InvariantCulture)}:linear=true:print_format=summary");
        }
        if (measurementPass)
            return filters;

        // Sample rate filter. It must come AFTER loudnorm: loudnorm always outputs
        // 192 kHz, so a resampler placed before it would be silently overridden.
        int targetSampleRate = GetTargetSampleRate(preset.Resampling);
        if (targetSampleRate == 0 && applyLoudnorm)
            targetSampleRate = GetDecodedSourceSampleRate(item, isDsdInput);

        string ditherPart = preset.UseTpdfDither ? ":dither_method=triangular" : "";
        if (targetSampleRate > 0)
        {
            filters.Add(preset.UseSoxr
                ? $"aresample={targetSampleRate}:resampler=soxr:precision=28{ditherPart}"
                : $"aresample={targetSampleRate}{ditherPart}");
        }
        else if (preset.UseTpdfDither && preset.BitDepth == BitDepthOption.Bits_16)
        {
            filters.Add("aresample=dither_method=triangular");
        }

        // Short loudnorm outputs can arrive as one frame exceeding FLAC's
        // maximum block size. Reframe without padding or changing samples.
        if (applyLoudnorm && preset.Format == OutputAudioFormat.FLAC)
            filters.Add("asetnsamples=n=4096:p=0");

        return filters;
    }

    /// <summary>
    /// Sample rate FFmpeg decodes the source at. DSD is decoded to PCM at 1/8 of the DSD rate.
    /// Falls back to 48 kHz when the source rate is unknown.
    /// </summary>
    internal static int GetDecodedSourceSampleRate(AudioFileItem item, bool isDsdInput)
    {
        int rate = item.SampleRate;
        if (isDsdInput && rate > 384_000)
            rate /= 8;
        return rate is >= 8_000 and <= 768_000 ? rate : 48_000;
    }

    /// <summary>loudnorm works in floating point; keep a 16-bit source 16-bit when "Original" depth is chosen.</summary>
    private static bool ShouldKeepSixteenBit(AudioFileItem item, ConversionPreset preset) =>
        preset.NormalizeLoudness && preset.BitDepth == BitDepthOption.Original && item.BitsPerSample == 16;

    private static string? WriteChapterMetadataFile(IEnumerable<MediaChapterMarker> markers)
    {
        try
        {
            var validMarkers = markers.Where(marker => marker.End > marker.Start).OrderBy(marker => marker.Start).ToList();
            if (validMarkers.Count == 0)
            {
                return null;
            }

            string directory = Path.Combine(Path.GetTempPath(), "VTMediaConvert", "chapters");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"chapters_{Guid.NewGuid():N}.ffmeta");
            var lines = new List<string> { ";FFMETADATA1" };
            foreach (var marker in validMarkers)
            {
                long start = Math.Max(0, (long)Math.Round(marker.Start.TotalMilliseconds));
                long end = Math.Max(start + 1, (long)Math.Round(marker.End.TotalMilliseconds));
                string title = EscapeFfmetadataValue(marker.Title);
                lines.Add("[CHAPTER]");
                lines.Add("TIMEBASE=1/1000");
                lines.Add($"START={start}");
                lines.Add($"END={end}");
                lines.Add($"title={title}");
            }

            File.WriteAllLines(path, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string EscapeFfmetadataValue(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("=", "\\=", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal)
        .Replace("#", "\\#", StringComparison.Ordinal)
        .Replace("\r", " ", StringComparison.Ordinal)
        .Replace("\n", " ", StringComparison.Ordinal);

    internal sealed class LoudnormMeasurement
    {
        public double InputI { get; init; }
        public double InputTp { get; init; }
        public double InputLra { get; init; }
        public double InputThresh { get; init; }
        public double Offset { get; init; }
    }

    internal static List<string> BuildLoudnessMeasurementArguments(AudioFileItem item, ConversionPreset preset, string? inputPath = null)
    {
        var args = new List<string> { "-hide_banner", "-nostats" };
        AddSourceInputArguments(args, item, inputPath);
        AddSegmentDuration(args, item);
        var filters = BuildAudioFilters(item, preset, null, measurementPass: true);
        // The measured signal must be the same selected track and preprocessed segment
        // that the second pass normalizes.
        args.AddRange(["-map", $"0:a:{GetAudioStreamOrdinal(item, preset)}", "-vn", "-af", string.Join(",", filters), "-f", "null", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"]);
        return args;
    }

    internal static LoudnormMeasurement? ParseLoudnessMeasurement(string stderr)
    {
        // stderr also contains progress and input information. Parse only JSON objects.
        foreach (Match match in Regex.Matches(stderr, @"\{[^{}]*\}"))
        {
            try
            {
                using var document = JsonDocument.Parse(match.Value);
                double ReadMetric(string name)
                {
                    if (!document.RootElement.TryGetProperty(name, out var value)) return double.NaN;
                    return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                        ? number : double.NaN;
                }
                var measurement = new LoudnormMeasurement
                {
                    InputI = ReadMetric("input_i"), InputTp = ReadMetric("input_tp"),
                    InputLra = ReadMetric("input_lra"), InputThresh = ReadMetric("input_thresh"),
                    Offset = ReadMetric("target_offset")
                };
                if (new[] { measurement.InputI, measurement.InputTp, measurement.InputLra, measurement.InputThresh, measurement.Offset }.All(double.IsFinite))
                    return measurement;
            }
            catch (JsonException) { }
        }
        return null;
    }

    private async Task<LoudnormMeasurement?> MeasureLoudnessAsync(AudioFileItem item, ConversionPreset preset, string? inputPath, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };
            foreach (var arg in BuildLoudnessMeasurementArguments(item, preset, inputPath))
                process.StartInfo.ArgumentList.Add(arg);
            process.Start();
            bool registeredForPause = false;
            string stderr;
            using var cancellationRegistration = cancellationToken.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            try
            {
                _pauseCoordinator.Register(process);
                registeredForPause = true;
                Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                stderr = await stderrTask;
            }
            finally
            {
                if (registeredForPause)
                    _pauseCoordinator.Unregister(process);
                else if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }

            return process.ExitCode == 0 ? ParseLoudnessMeasurement(stderr) : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractSignificantError(string rawStderr)
    {
        var lines = rawStderr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string line = lines[i].Trim();
            if (line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Invalid", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("No such", StringComparison.OrdinalIgnoreCase))
            {
                return line;
            }
        }
        return lines.LastOrDefault() ?? "Chuyển đổi thất bại";
    }

    private static void CleanupFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    private static void WriteConversionLog(string outputDirectory, AudioFileItem item, string? message)
    {
        try
        {
            Directory.CreateDirectory(outputDirectory);
            string logPath = Path.Combine(outputDirectory, "conversion.log");
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FAILED | {item.FilePath} | {message}{Environment.NewLine}";
            File.AppendAllText(logPath, line, Encoding.UTF8);
        }
        catch
        {
            // Logging must never hide the original conversion error.
        }
    }

    private void WriteHistory(AudioFileItem item, string outputPath, string status, string? error, ConversionPreset preset, TimeSpan processingDuration, bool gpuUsed)
    {
        try
        {
            var record = new
            {
                Timestamp = DateTimeOffset.Now,
                Input = item.FilePath,
                Output = outputPath,
                Status = status,
                Error = error,
                ProfileKey = ConversionEstimateService.GetProfileKey(preset),
                SourceDurationSeconds = item.Duration.TotalSeconds,
                ProcessingDurationSeconds = processingDuration.TotalSeconds,
                GpuUsed = gpuUsed
            };
            ConversionEstimateService.Append(JsonSerializer.Serialize(record));
        }
        catch
        {
            // History is best-effort and must never affect conversion.
        }
    }

    private static bool VerifyOutputFile(string outputFilePath)
    {
        try
        {
            using var output = TagLib.File.Create(outputFilePath);
            return output.Properties != null && output.Properties.Duration > TimeSpan.Zero;
        }
        catch
        {
            // Some FFmpeg containers are not fully understood by TagLibSharp;
            // the non-empty file check remains a safe fallback.
            return File.Exists(outputFilePath) && new FileInfo(outputFilePath).Length > 0;
        }
    }

    internal static List<string> BuildOutputDecodeVerificationArguments(
        string outputFilePath,
        MediaType mediaType,
        bool deepVerification = true,
        TimeSpan expectedDuration = default)
    {
        var arguments = new List<string> { "-v", "error", "-xerror" };
        if (!deepVerification)
        {
            int sampleStartSeconds = expectedDuration.TotalSeconds > 20
                ? (int)(expectedDuration.TotalSeconds / 2)
                : 0;
            arguments.AddRange(["-ss", sampleStartSeconds.ToString(CultureInfo.InvariantCulture), "-t", "10"]);
        }
        arguments.AddRange(["-i", outputFilePath]);
        if (mediaType == MediaType.Video)
        {
            arguments.AddRange(["-map", "0:v:0", "-map", "0:a:0?"]);
        }
        else
        {
            arguments.AddRange(["-map", "0:a:0"]);
        }
        arguments.AddRange(["-f", "null", "NUL"]);
        return arguments;
    }

    internal static TimeSpan GetDecodeValidationTimeout(TimeSpan duration)
    {
        double seconds = duration.TotalSeconds > 0 ? duration.TotalSeconds * 10 : 120;
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 120, 12 * 60 * 60));
    }

    internal static async Task<string?> VerifyOutputDecodesAsync(
        string outputFilePath,
        MediaType mediaType,
        TimeSpan timeoutDuration,
        CancellationToken cancellationToken,
        bool deepVerification = true,
        TimeSpan expectedDuration = default)
    {
        string ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
            return "Không tìm thấy FFmpeg để kiểm tra khả năng giải mã tệp đầu ra.";
        var startInfo = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in BuildOutputDecodeVerificationArguments(outputFilePath, mediaType, deepVerification, expectedDuration))
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return "Không thể khởi chạy FFmpeg để kiểm tra khả năng giải mã video đầu ra.";

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutDuration);
            using var registration = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); }
                catch (InvalidOperationException) { }
            });
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string stderr = await stderrTask;
            if (process.ExitCode == 0)
                return null;

            string details = string.Join(Environment.NewLine, stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).TakeLast(4));
            return string.IsNullOrWhiteSpace(details)
                ? "FFmpeg không giải mã được các luồng video/audio đầu ra."
                : $"FFmpeg không giải mã được đầu ra:{Environment.NewLine}{details}";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return $"Quá thời gian {timeoutDuration.TotalMinutes:0.#} phút khi kiểm tra giải mã đầu ra.";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"Không thể kiểm tra khả năng giải mã video đầu ra: {ex.GetBaseException().Message}";
        }
    }

    public static string? ResolveFfmpegPath() => FfmpegLocator.ResolveFfmpegPath();

    public void SetFfmpegPath(string path)
    {
        if (File.Exists(path) || path == "ffmpeg")
        {
            _ffmpegPath = path;
        }
    }

    public static string CalculateBufSizePublic(string bitrate) => CalculateBufSize(bitrate);

    private static string CalculateBufSize(string bitrate)
    {
        if (string.IsNullOrWhiteSpace(bitrate)) return "10M";
        if (bitrate.EndsWith("M", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(bitrate.Substring(0, bitrate.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double mbps))
            {
                return $"{(int)(mbps * 2)}M";
            }
        }
        if (bitrate.EndsWith("k", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(bitrate.Substring(0, bitrate.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double kbps))
            {
                return $"{(int)(kbps * 2)}k";
            }
        }
        return bitrate;
    }
}

internal static class PathExtensions
{
    private static readonly object ReservationGate = new();
    private static readonly HashSet<string> ReservedPaths = new(StringComparer.OrdinalIgnoreCase);

    public static string GetUniqueFilePath(string directory, string fileName)
    {
        lock (ReservationGate)
        {
            string root = Path.GetFullPath(directory);
            string fullPath = Path.GetFullPath(Path.Combine(root, fileName));
            string rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (Path.IsPathRooted(fileName) || !fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Tên đầu ra phải nằm trong thư mục xuất đã chọn.", nameof(fileName));
            string parentDirectory = Path.GetDirectoryName(fullPath)!;
            string baseName = Path.GetFileNameWithoutExtension(fullPath);
            string ext = Path.GetExtension(fullPath);
            int counter = 1;
            while (File.Exists(fullPath) || ReservedPaths.Contains(Path.GetFullPath(fullPath)))
            {
                fullPath = Path.Combine(parentDirectory, $"{baseName} ({counter}){ext}");
                counter++;
            }
            ReservedPaths.Add(Path.GetFullPath(fullPath));
            return fullPath;
        }
    }

    public static void ReleaseReservedFilePath(string path)
    {
        lock (ReservationGate)
            ReservedPaths.Remove(Path.GetFullPath(path));
    }
}
