using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

internal static class VideoTestFiles
{
    /// <summary>A plain-colour H.264 clip, with a tone unless <paramref name="audio"/> is false.</summary>
    public static async Task<string> CreateAsync(string directory, string name, double seconds = 3,
        int width = 160, int height = 96, bool audio = true, string colour = "blue")
    {
        string path = Path.Combine(directory, name);
        var args = new List<string> { "-f", "lavfi", "-i", $"color={colour}:s={width}x{height}:r=25:d={Invariant(seconds)}" };
        if (audio) args.AddRange(["-f", "lavfi", "-i", $"sine=frequency=500:duration={Invariant(seconds)}"]);
        args.AddRange(["-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p"]);
        if (audio) args.AddRange(["-c:a", "aac", "-shortest"]);
        args.AddRange(["-y", path]);
        await TestHost.RunFfmpegAsync(args);
        return path;
    }

    private static string Invariant(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static ConversionPreset Preset() => new()
    {
        TargetMediaType = MediaType.Video, VideoCodec = OutputVideoCodec.H264, VideoContainer = VideoContainer.MP4,
        UseGpuAcceleration = false, ToneMapHdrToSdr = false
    };

    public static async Task<AudioFileItem> ItemAsync(string path)
    {
        var probe = (await FfprobeService.ProbeAsync(path))!;
        return new AudioFileItem
        {
            FilePath = path, FileName = Path.GetFileName(path), MediaType = MediaType.Video,
            Duration = probe.Duration, Channels = probe.Channels, VideoWidth = probe.Width, VideoHeight = probe.Height
        };
    }

    public static async Task<MediaProbeResult> ProbeAsync(string path) => (await FfprobeService.ProbeAsync(path))!;

    /// <summary>One frame as a PNG, for looking at pixels.</summary>
    public static async Task<string> FrameAsync(string video, double atSeconds, string directory)
    {
        string path = Path.Combine(directory, $"frame-{Guid.NewGuid():N}.png");
        await TestHost.RunFfmpegAsync(["-ss", Invariant(atSeconds), "-i", video, "-frames:v", "1", "-update", "1", "-y", path]);
        return path;
    }
}
