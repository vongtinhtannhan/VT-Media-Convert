using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Text.Json;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>ffprobe-based media probe result (accurate for VOB concat, M2TS, VFR).</summary>
public sealed class MediaProbeResult
{
    public List<(TimeSpan Start, TimeSpan End)> Chapters { get; } = new();
    public List<MediaAudioTrack> AudioTracks { get; } = new();
    public List<MediaSubtitleTrack> SubtitleTracks { get; } = new();
    public TimeSpan Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public int SampleRate { get; set; }
    public int BitsPerSample { get; set; }
    public int Channels { get; set; }
    public string AudioCodec { get; set; } = string.Empty;
    public string VideoCodec { get; set; } = string.Empty;
    /// <summary>e.g. yuv420p, yuv420p10le.</summary>
    public string PixelFormat { get; set; } = string.Empty;
    public string VideoProfile { get; set; } = string.Empty;
    /// <summary>Degrees (0, 90, 180, 270) the stored picture is turned when shown; phones record this way.</summary>
    public int Rotation { get; set; }
    /// <summary>Size as shown, which is also what FFmpeg's filters receive.</summary>
    public int DisplayWidth => Rotation is 90 or 270 ? Height : Width;
    public int DisplayHeight => Rotation is 90 or 270 ? Width : Height;
    /// <summary>Transfer characteristic, e.g. bt709, smpte2084 (HDR10/PQ), arib-std-b67 (HLG).</summary>
    public string ColorTransfer { get; set; } = string.Empty;
    public string ColorPrimaries { get; set; } = string.Empty;
    /// <summary>Matrix coefficients, e.g. bt709, smpte170m, bt2020nc. Empty when the stream does not say.</summary>
    public string ColorSpace { get; set; } = string.Empty;
    /// <summary>"tv" (limited) or "pc" (full); empty when unspecified.</summary>
    public string ColorRange { get; set; } = string.Empty;
    /// <summary>True for PQ (HDR10/HDR10+/Dolby Vision with HDR10 base) and HLG video.</summary>
    public bool IsHdr => IsHdrTransfer(ColorTransfer);

    public static bool IsHdrTransfer(string? transfer) =>
        string.Equals(transfer, "smpte2084", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(transfer, "arib-std-b67", StringComparison.OrdinalIgnoreCase);
    public bool HasAudio { get; set; }
    public bool HasVideo { get; set; }
    public bool HasSubtitles { get; set; }
    public int SubtitleStreamCount { get; set; }
    public int ChapterCount => Chapters.Count;
}

public sealed class MediaAudioTrack
{
    public int BitsPerSample { get; init; }
    /// <summary>Ordinal among audio streams; use with FFmpeg's 0:a:N stream specifier.</summary>
    public int StreamIndex { get; init; }
    /// <summary>Absolute stream index reported by the container.</summary>
    public int GlobalStreamIndex { get; init; }
    public string Codec { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public int Channels { get; init; }
    public string ChannelLayout { get; init; } = string.Empty;
    public int SampleRate { get; init; }
    public int Bitrate { get; init; }
    public bool IsDefault { get; init; }
}

public sealed class MediaSubtitleTrack
{
    /// <summary>Ordinal among subtitle streams, used by FFmpeg's 0:s:N selector.</summary>
    public int StreamIndex { get; init; }
    public int GlobalStreamIndex { get; init; }
    public string Codec { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
}

public static class FfprobeService
{
    internal static Task<MediaProbeResult?> ProbeSourceAsync(AudioFileItem item, CancellationToken ct) =>
        item.IsDirectDvdVideoInput
            ? ProbeDvdIsoAsync(item.FilePath, item.DvdVideoTitleNumber, allowFfmpegFallback: true, ct)
            : DiscRipService.IsConcatListPath(item.FilePath)
                ? ProbeConcatAsync(item.FilePath, ct)
                : ProbeAsync(item.FilePath, ct);

    public static async Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default)
        => await ProbeAsync(filePath, null, ct);

    /// <summary>Probe a Blu-ray concat-demuxer playlist as a single logical title.</summary>
    public static async Task<MediaProbeResult?> ProbeConcatAsync(string concatListPath, CancellationToken ct = default)
        => await ProbeAsync(concatListPath, new[] { "-f", "concat", "-safe", "0" }, ct);

    /// <summary>Probe a DVD-Video ISO through FFmpeg's dvdvideo demuxer without mounting it.</summary>
    public static async Task<MediaProbeResult?> ProbeDvdIsoAsync(string isoPath, CancellationToken ct = default) =>
        await ProbeDvdIsoAsync(isoPath, 0, allowFfmpegFallback: true, ct);

    public static async Task<MediaProbeResult?> ProbeDvdIsoAsync(
        string isoPath, int titleNumber, bool allowFfmpegFallback, CancellationToken ct = default)
    {
        var result = await ProbeAsync(isoPath, new[] { "-f", "dvdvideo", "-title", titleNumber.ToString(CultureInfo.InvariantCulture) }, ct);
        if (result is not null) return result;
        return allowFfmpegFallback ? await ProbeDvdIsoWithFfmpegAsync(isoPath, titleNumber, ct) : null;
    }

    private static async Task<MediaProbeResult?> ProbeDvdIsoWithFfmpegAsync(string isoPath, int titleNumber, CancellationToken ct)
    {
        if (!File.Exists(isoPath) && !Directory.Exists(isoPath)) return null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = FfmpegLocator.ResolveFfmpegPath(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[] { "-hide_banner", "-f", "dvdvideo", "-title", titleNumber.ToString(CultureInfo.InvariantCulture), "-i", isoPath, "-t", "0", "-f", "null", "NUL" })
                psi.ArgumentList.Add(argument);

            using var proc = Process.Start(psi);
            if (proc is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var registration = timeout.Token.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });
            string stderr = await proc.StandardError.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);
            return ParseFfmpegInputInfo(stderr);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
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

    internal static MediaProbeResult? ParseFfmpegInputInfo(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return null;
        // What follows describes FFmpeg's output, whose streams would be counted a second time.
        if (Regex.Match(stderr, @"^(?:Stream mapping:|Output #)", RegexOptions.Multiline) is { Success: true } outputPart)
            stderr = stderr[..outputPart.Index];

        var result = new MediaProbeResult();
        var durationMatch = Regex.Match(stderr, @"Duration:\s*(\d{2}):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.IgnoreCase);
        if (durationMatch.Success &&
            int.TryParse(durationMatch.Groups[1].Value, out int hours) &&
            int.TryParse(durationMatch.Groups[2].Value, out int minutes) &&
            double.TryParse(durationMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
            result.Duration = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);

        foreach (Match line in Regex.Matches(stderr, @"^\s*Stream #.*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            string stream = line.Value;
            if (!result.HasVideo && stream.Contains("Video:", StringComparison.OrdinalIgnoreCase))
            {
                result.HasVideo = true;
                result.VideoCodec = Regex.Match(stream, @"Video:\s*([^,\s]+)", RegexOptions.IgnoreCase).Groups[1].Value;
                var dimensions = Regex.Match(stream, @"\b(?<width>\d{2,5})x(?<height>\d{2,5})\b");
                if (dimensions.Success)
                {
                    int.TryParse(dimensions.Groups["width"].Value, out int width);
                    int.TryParse(dimensions.Groups["height"].Value, out int height);
                    result.Width = width;
                    result.Height = height;
                }
                // "Video: hevc (Main 10) (hev1 / 0x31766568), yuv420p10le(tv), ... 25 fps, 25 tbr"
                result.VideoProfile = Regex.Match(stream, @"Video:\s*[^,\s]+\s+\((?<profile>[^)/]+)\)", RegexOptions.IgnoreCase).Groups["profile"].Value;
                result.PixelFormat = Regex.Match(stream, @"Video:[^,]*(?:\([^)]*\)[^,]*)*,\s*(?<format>[a-z][a-z0-9]*)", RegexOptions.IgnoreCase).Groups["format"].Value;
                var rate = Regex.Match(stream, @"(?<rate>\d+(?:\.\d+)?)(?<kilo>k?) fps\b");
                if (rate.Success)
                    result.Fps = double.Parse(rate.Groups["rate"].Value, CultureInfo.InvariantCulture) * (rate.Groups["kilo"].Length > 0 ? 1000 : 1);
                result.Rotation = ReadRotation(stderr, line.Index + line.Length);
                // e.g. "yuv420p10le(tv, bt2020nc/bt2020/smpte2084)" = space/primaries/transfer
                var color = Regex.Match(stream, @"\((?:tv|pc)?,?\s*(?<space>[\w-]+)/(?<primaries>[\w-]+)/(?<transfer>[\w-]+)");
                if (color.Success)
                {
                    result.ColorSpace = color.Groups["space"].Value;
                    result.ColorPrimaries = color.Groups["primaries"].Value;
                    result.ColorTransfer = color.Groups["transfer"].Value;
                }
                else
                {
                    // FFmpeg prints one name when all three tags are equal: "yuv420p(tv, bt709, progressive)".
                    var single = Regex.Match(stream, @"yuv\w*\((?:tv|pc),\s*(?<name>bt709|bt470bg|smpte170m|smpte240m|bt2020nc|bt2020c)\b");
                    if (single.Success)
                    {
                        result.ColorSpace = result.ColorPrimaries = single.Groups["name"].Value;
                        result.ColorTransfer = single.Groups["name"].Value is "bt2020nc" or "bt2020c" ? string.Empty : single.Groups["name"].Value;
                    }
                }
                var range = Regex.Match(stream, @"yuv\w*\((?<range>tv|pc)\b");
                if (range.Success) result.ColorRange = range.Groups["range"].Value;
            }
            if (stream.Contains("Audio:", StringComparison.OrdinalIgnoreCase))
            {
                var audioMatch = Regex.Match(stream, @"Stream #\d+:(?<global>\d+)(?:\[[^]]+\])?(?:\((?<language>[^)]+)\))?:\s*Audio:\s*(?<codec>[^,\s]+)(?<details>.*)$", RegexOptions.IgnoreCase);
                if (audioMatch.Success)
                {
                    int ordinal = result.AudioTracks.Count;
                    int.TryParse(audioMatch.Groups["global"].Value, out int globalIndex);
                    string details = audioMatch.Groups["details"].Value;
                    var sampleRateMatch = Regex.Match(details, @"(?<rate>\d+)\s*Hz", RegexOptions.IgnoreCase);
                    var bitrateMatch = Regex.Match(details, @"(?<rate>\d+)\s*kb/s", RegexOptions.IgnoreCase);
                    var channelsMatch = Regex.Match(details, @",\s*(?<layout>mono|stereo|\d+(?:\.\d+)?(?:\([^)]*\))?)(?=\s*,|\s*$)");
                    int.TryParse(sampleRateMatch.Groups["rate"].Value, out int sampleRate);
                    int.TryParse(bitrateMatch.Groups["rate"].Value, out int bitrateKbps);
                    var precision = Regex.Match(details, @"\b[suf](?<bits>8|16|24|32|64)p?(?:\s*\((?<raw>\d+)\s*bit\))?");
                    int.TryParse(precision.Groups["raw"].Success ? precision.Groups["raw"].Value : precision.Groups["bits"].Value, out int bitsPerSample);
                    string codec = audioMatch.Groups["codec"].Value;
                    if (bitsPerSample == 0)
                        bitsPerSample = codec switch
                        {
                            "pcm_f32le" or "pcm_f32be" => 32,
                            "pcm_f64le" or "pcm_f64be" => 64,
                            _ => 0
                        };
                    result.AudioTracks.Add(new MediaAudioTrack
                    {
                        StreamIndex = ordinal,
                        GlobalStreamIndex = globalIndex,
                        Codec = codec,
                        Language = audioMatch.Groups["language"].Value,
                        SampleRate = sampleRate,
                        BitsPerSample = bitsPerSample,
                        Bitrate = bitrateKbps * 1000,
                        ChannelLayout = channelsMatch.Groups["layout"].Value,
                        Channels = ParseChannelCount(channelsMatch.Groups["layout"].Value),
                        IsDefault = details.Contains("(default)", StringComparison.OrdinalIgnoreCase)
                    });
                    if (ordinal == 0)
                    {
                        result.AudioCodec = codec;
                        result.BitsPerSample = bitsPerSample;
                        result.SampleRate = sampleRate;
                        result.Channels = result.AudioTracks[0].Channels;
                    }
                    result.HasAudio = true;
                }
            }
            if (stream.Contains("Subtitle:", StringComparison.OrdinalIgnoreCase))
            {
                result.HasSubtitles = true;
                var subtitleMatch = Regex.Match(stream, @"Stream #\d+:(?<global>\d+)(?:\[[^]]+\])?(?:\((?<language>[^)]+)\))?:\s*Subtitle:\s*(?<codec>[^,\s]+)(?<details>.*)$", RegexOptions.IgnoreCase);
                if (subtitleMatch.Success)
                {
                    int.TryParse(subtitleMatch.Groups["global"].Value, out int globalIndex);
                    result.SubtitleTracks.Add(new MediaSubtitleTrack
                    {
                        StreamIndex = result.SubtitleTracks.Count,
                        GlobalStreamIndex = globalIndex,
                        Language = subtitleMatch.Groups["language"].Value,
                        Codec = subtitleMatch.Groups["codec"].Value,
                        IsDefault = subtitleMatch.Groups["details"].Value.Contains("(default)", StringComparison.OrdinalIgnoreCase),
                        IsForced = subtitleMatch.Groups["details"].Value.Contains("(forced)", StringComparison.OrdinalIgnoreCase)
                    });
                    result.SubtitleStreamCount = result.SubtitleTracks.Count;
                }
            }
        }

        foreach (Match chapter in Regex.Matches(stderr,
                     @"Chapter #\d+:\d+: start (?<start>\d+(?:\.\d+)?), end (?<end>\d+(?:\.\d+)?)",
                     RegexOptions.IgnoreCase))
        {
            if (double.TryParse(chapter.Groups["start"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double start) &&
                double.TryParse(chapter.Groups["end"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double end) && end > start)
                result.Chapters.Add((TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end)));
        }

        return result.HasVideo || result.HasAudio || result.HasSubtitles ? result : null;
    }

    /// <summary>The rotation FFmpeg lists under a stream, before the next stream starts.</summary>
    private static int ReadRotation(string stderr, int streamEnd)
    {
        int next = stderr.IndexOf("Stream #", streamEnd, StringComparison.Ordinal);
        string details = next < 0 ? stderr[streamEnd..] : stderr[streamEnd..next];
        var rotation = Regex.Match(details, @"rotation of (?<degrees>-?\d+(?:\.\d+)?) degrees");
        return rotation.Success ? NormalizeRotation(double.Parse(rotation.Groups["degrees"].Value, CultureInfo.InvariantCulture)) : 0;
    }

    private static int NormalizeRotation(double degrees) => (((int)Math.Round(degrees) % 360) + 360) % 360;

    private static int ReadRotation(JsonElement stream)
    {
        if (!stream.TryGetProperty("side_data_list", out var sideData)) return 0;
        foreach (var entry in sideData.EnumerateArray())
        {
            if (entry.TryGetProperty("rotation", out var rotation) && rotation.TryGetDouble(out double degrees))
                return NormalizeRotation(degrees);
        }
        return 0;
    }

    private static int ParseChannelCount(string layout)
    {
        if (string.IsNullOrWhiteSpace(layout)) return 0;
        string normalized = layout.Split('(')[0];
        return normalized switch
        {
            "mono" => 1,
            "stereo" => 2,
            "2.1" => 3,
            "3.0" => 3,
            "4.0" => 4,
            "5.0" => 5,
            "5.1" => 6,
            "7.1" => 8,
            _ => int.TryParse(normalized.Split('.')[0], out int count) ? count : 0
        };
    }

    private static async Task<MediaProbeResult?> ProbeAsync(string filePath, IReadOnlyList<string>? inputOptions, CancellationToken ct)
    {
        string? ffprobe = FfmpegLocator.ResolveFfprobePath();
        bool isDvdVideoInput = inputOptions?.Contains("dvdvideo", StringComparer.OrdinalIgnoreCase) == true;
        if (!File.Exists(filePath) && !(isDvdVideoInput && Directory.Exists(filePath))) return null;
        if (ffprobe is null)
            return await ProbeWithFfmpegAsync(filePath, inputOptions, ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        CancellationToken probeToken = timeout.Token;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffprobe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters" }
                         .Concat(inputOptions ?? Array.Empty<string>()).Append(filePath))
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null) return null;
            using var reg = probeToken.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(probeToken);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(probeToken);
            await proc.WaitForExitAsync(probeToken);
            string json = await stdoutTask;
            _ = await stderrTask;
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json)) return null;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var result = new MediaProbeResult();

            if (root.TryGetProperty("format", out var format) &&
                format.TryGetProperty("duration", out var durEl) &&
                double.TryParse(durEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double secs) &&
                secs > 0)
            {
                result.Duration = TimeSpan.FromSeconds(secs);
            }

            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    string codecType = s.TryGetProperty("codec_type", out var t) ? t.GetString() ?? "" : "";
                    if (codecType == "video" && !result.HasVideo)
                    {
                        result.HasVideo = true;
                        if (s.TryGetProperty("width", out var w)) result.Width = w.GetInt32();
                        if (s.TryGetProperty("height", out var h)) result.Height = h.GetInt32();
                        if (s.TryGetProperty("codec_name", out var vc)) result.VideoCodec = vc.GetString() ?? "";
                        if (s.TryGetProperty("pix_fmt", out var pixelEl)) result.PixelFormat = pixelEl.GetString() ?? "";
                        if (s.TryGetProperty("profile", out var profileEl)) result.VideoProfile = profileEl.ToString();
                        result.Rotation = ReadRotation(s);
                        if (s.TryGetProperty("color_transfer", out var transferEl)) result.ColorTransfer = transferEl.GetString() ?? "";
                        if (s.TryGetProperty("color_primaries", out var primariesEl)) result.ColorPrimaries = primariesEl.GetString() ?? "";
                        if (s.TryGetProperty("color_space", out var spaceEl)) result.ColorSpace = spaceEl.GetString() ?? "";
                        if (s.TryGetProperty("color_range", out var rangeEl)) result.ColorRange = rangeEl.GetString() ?? "";
                        string fps = s.TryGetProperty("avg_frame_rate", out var f) ? f.GetString() ?? "" : "";
                        var parts = fps.Split('/');
                        if (parts.Length == 2 &&
                            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double n) &&
                            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d != 0)
                            result.Fps = n / d;
                        if (result.Duration == TimeSpan.Zero &&
                            s.TryGetProperty("duration", out var sd) &&
                            double.TryParse(sd.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ssecs) && ssecs > 0)
                            result.Duration = TimeSpan.FromSeconds(ssecs);
                    }
                    else if (codecType == "audio")
                    {
                        string language = "";
                        string title = "";
                        if (s.TryGetProperty("tags", out var tags))
                        {
                            if (tags.TryGetProperty("language", out var lang)) language = lang.GetString() ?? "";
                            if (tags.TryGetProperty("title", out var titleTag)) title = titleTag.GetString() ?? "";
                        }
                        int globalIndex = s.TryGetProperty("index", out var indexEl) && indexEl.TryGetInt32(out int parsedIndex) ? parsedIndex : result.AudioTracks.Count;
                        string codec = s.TryGetProperty("codec_name", out var codecEl) ? codecEl.GetString() ?? "" : "";
                        int channels = s.TryGetProperty("channels", out var channelEl) && channelEl.TryGetInt32(out int parsedChannels) ? parsedChannels : 0;
                        string channelLayout = s.TryGetProperty("channel_layout", out var layoutEl) ? layoutEl.GetString() ?? "" : "";
                        int sampleRate = s.TryGetProperty("sample_rate", out var rateEl) && int.TryParse(rateEl.GetString(), out int parsedRate) ? parsedRate : 0;
                        int bitrate = s.TryGetProperty("bit_rate", out var bitRateEl) && int.TryParse(bitRateEl.GetString(), out int parsedBitrate) ? parsedBitrate : 0;
                        int bitsPerSample = 0;
                        if (s.TryGetProperty("bits_per_raw_sample", out var rawBits)) int.TryParse(rawBits.ToString(), out bitsPerSample);
                        if (bitsPerSample <= 0 && s.TryGetProperty("bits_per_sample", out var bits)) int.TryParse(bits.ToString(), out bitsPerSample);
                        bool isDefault = s.TryGetProperty("disposition", out var disposition) && disposition.TryGetProperty("default", out var defaultEl) && defaultEl.TryGetInt32(out int defaultValue) && defaultValue != 0;
                        result.AudioTracks.Add(new MediaAudioTrack
                        {
                            StreamIndex = result.AudioTracks.Count,
                            GlobalStreamIndex = globalIndex,
                            Codec = codec,
                            Language = language,
                            Title = title,
                            Channels = channels,
                            ChannelLayout = channelLayout,
                            SampleRate = sampleRate,
                            BitsPerSample = bitsPerSample,
                            Bitrate = bitrate,
                            IsDefault = isDefault
                        });
                        result.HasAudio = true;
                        if (result.AudioTracks.Count == 1)
                        {
                            result.SampleRate = sampleRate;
                            result.Channels = channels;
                            result.AudioCodec = codec;
                            result.BitsPerSample = bitsPerSample;
                        }
                        if (result.Duration == TimeSpan.Zero &&
                            s.TryGetProperty("duration", out var ad) &&
                            double.TryParse(ad.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double asecs) && asecs > 0)
                            result.Duration = TimeSpan.FromSeconds(asecs);
                    }
                    else if (codecType == "subtitle")
                    {
                        result.HasSubtitles = true;
                        string language = "";
                        string title = "";
                        if (s.TryGetProperty("tags", out var subtitleTags))
                        {
                            if (subtitleTags.TryGetProperty("language", out var lang)) language = lang.GetString() ?? "";
                            if (subtitleTags.TryGetProperty("title", out var titleTag)) title = titleTag.GetString() ?? "";
                        }
                        int globalIndex = s.TryGetProperty("index", out var indexEl) && indexEl.TryGetInt32(out int parsedIndex) ? parsedIndex : result.SubtitleTracks.Count;
                        string codec = s.TryGetProperty("codec_name", out var codecEl) ? codecEl.GetString() ?? "" : "";
                        bool isDefault = s.TryGetProperty("disposition", out var disposition) && disposition.TryGetProperty("default", out var defaultEl) && defaultEl.TryGetInt32(out int defaultValue) && defaultValue != 0;
                        bool isForced = s.TryGetProperty("disposition", out disposition) && disposition.TryGetProperty("forced", out var forcedEl) && forcedEl.TryGetInt32(out int forcedValue) && forcedValue != 0;
                        result.SubtitleTracks.Add(new MediaSubtitleTrack
                        {
                            StreamIndex = result.SubtitleTracks.Count,
                            GlobalStreamIndex = globalIndex,
                            Codec = codec,
                            Language = language,
                            Title = title,
                            IsDefault = isDefault,
                            IsForced = isForced
                        });
                        result.SubtitleStreamCount = result.SubtitleTracks.Count;
                    }
                }
            }

            if (root.TryGetProperty("chapters", out var chapters))
            {
                foreach (var chapter in chapters.EnumerateArray())
                {
                    if (chapter.TryGetProperty("start_time", out var startElement) &&
                        chapter.TryGetProperty("end_time", out var endElement) &&
                        double.TryParse(startElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double start) &&
                        double.TryParse(endElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double end) && end > start)
                        result.Chapters.Add((TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end)));
                }
            }

            if (result.Duration == TimeSpan.Zero && !result.HasVideo && !result.HasAudio) return null;
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return null; }
        catch { return null; }
    }

    internal static async Task<MediaProbeResult?> ProbeWithFfmpegAsync(string filePath, IReadOnlyList<string>? inputOptions, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = FfmpegLocator.ResolveFfmpegPath(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string argument in new[] { "-hide_banner" }.Concat(inputOptions ?? Array.Empty<string>()).Concat(new[] { "-i", filePath, "-t", "0", "-f", "null", "NUL" }))
                psi.ArgumentList.Add(argument);
            using var process = Process.Start(psi);
            if (process is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var registration = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
            string stderr = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return ParseFfmpegInputInfo(stderr);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLogService.Write("Probe", $"FFmpeg fallback probe thất bại cho '{Path.GetFileName(filePath)}'.", ex);
            return null;
        }
    }
}
