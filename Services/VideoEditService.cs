using System.Globalization;
using System.IO;
using System.Text;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public enum VideoTrimMode { FastCopy, Precise }

/// <summary>Cuts a piece out of a video and joins videos end to end.</summary>
public sealed class VideoEditService
{
    /// <remarks>FastCopy keeps the original streams, so it can only cut at keyframes.</remarks>
    public Task<string> TrimAsync(string input, TimeSpan start, TimeSpan end, VideoTrimMode mode, string outputDirectory,
        CancellationToken token) => TrimAsync(input, start, end, mode, outputDirectory, null, token);

    internal Task<string> TrimAsync(string input, TimeSpan start, TimeSpan end, VideoTrimMode mode, string outputDirectory,
        IProgress<double>? progress, CancellationToken token)
    {
        if (start < TimeSpan.Zero || end <= start)
            return Task.FromException<string>(new InvalidOperationException("Điểm kết thúc phải nằm sau điểm bắt đầu."));

        string extension = Path.GetExtension(input).ToLowerInvariant();
        var args = new List<string>
        {
            "-ss", FfmpegRunner.Seconds(start), "-i", input, "-t", FfmpegRunner.Seconds(end - start),
            "-map", "0:v:0", "-map", "0:a?"
        };
        if (mode == VideoTrimMode.FastCopy)
        {
            args.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero"]);
        }
        else
        {
            if (extension is not (".mp4" or ".mkv" or ".mov")) extension = ".mp4";
            args.AddRange(["-c:v", "libx264", "-crf", "18", "-preset", "medium", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k"]);
        }
        string name = Path.GetFileNameWithoutExtension(input) + " (cắt)" + extension;
        return FfmpegRunner.WriteAsync(args, outputDirectory, name, end - start, progress, token);
    }

    /// <summary>
    /// True when the files can be joined as they are: same codecs, picture format, size, rotation,
    /// frame rate and sound layout.
    /// </summary>
    public static bool CanConcatWithoutEncoding(IReadOnlyList<MediaProbeResult> probes)
    {
        if (probes.Count == 0) return false;
        var first = probes[0];
        // What could not be read cannot be called equal; joining different streams breaks playback.
        if (first.PixelFormat.Length == 0 || first.Fps <= 0) return false;
        return probes.All(p =>
            p.VideoCodec == first.VideoCodec && p.Width == first.Width && p.Height == first.Height &&
            p.PixelFormat == first.PixelFormat && p.VideoProfile == first.VideoProfile && p.Rotation == first.Rotation &&
            Math.Abs(p.Fps - first.Fps) < 0.01 && p.HasAudio == first.HasAudio &&
            p.AudioCodec == first.AudioCodec && p.SampleRate == first.SampleRate && p.Channels == first.Channels);
    }

    /// <summary>
    /// Joins the videos in order. When they differ, everything is re-encoded to the frame of the
    /// first one (H.264/AAC, using the preset's quality), padding other shapes with black.
    /// </summary>
    public async Task<string> MergeAsync(IReadOnlyList<string> inputs, ConversionPreset preset, string outputDirectory,
        IProgress<double>? progress, CancellationToken token)
    {
        if (inputs.Count < 2)
            throw new InvalidOperationException("Cần ít nhất hai video để ghép.");

        var probes = new List<MediaProbeResult>();
        foreach (string input in inputs)
        {
            var probe = await FfprobeService.ProbeAsync(input, token);
            if (probe is null || !probe.HasVideo)
                throw new InvalidOperationException($"Không đọc được video “{Path.GetFileName(input)}”.");
            probes.Add(probe);
        }
        var total = TimeSpan.FromTicks(probes.Sum(p => p.Duration.Ticks));
        string stem = Path.GetFileNameWithoutExtension(inputs[0]) + " (ghép)";

        if (CanConcatWithoutEncoding(probes))
        {
            string list = Path.Combine(Path.GetTempPath(), $"vtmc-merge-{Guid.NewGuid():N}.txt");
            try
            {
                var lines = inputs.Select(path => $"file '{Path.GetFullPath(path).Replace("'", @"'\''")}'");
                await File.WriteAllLinesAsync(list, lines, new UTF8Encoding(false), token);
                return await FfmpegRunner.WriteAsync(
                    ["-f", "concat", "-safe", "0", "-i", list, "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy"],
                    outputDirectory, stem + Path.GetExtension(inputs[0]).ToLowerInvariant(), total, progress, token);
            }
            finally
            {
                try { File.Delete(list); } catch { }
            }
        }

        var args = BuildReencodeArguments(inputs, probes, preset.VideoCrf);
        return await FfmpegRunner.WriteAsync(args, outputDirectory, stem + ".mp4", total, progress, token);
    }

    private static List<string> BuildReencodeArguments(IReadOnlyList<string> inputs, List<MediaProbeResult> probes, int crf)
    {
        int width = probes[0].DisplayWidth / 2 * 2, height = probes[0].DisplayHeight / 2 * 2;
        string fps = (probes[0].Fps > 0 ? probes[0].Fps : 30).ToString("0.###", CultureInfo.InvariantCulture);
        bool withSound = probes.Any(p => p.HasAudio);

        var args = new List<string>();
        foreach (string input in inputs)
            args.AddRange(["-i", input]);

        // Every part needs a sound track for the join, so silent ones get generated silence.
        var soundInput = new int[inputs.Count];
        int next = inputs.Count;
        for (int i = 0; i < inputs.Count; i++)
        {
            soundInput[i] = i;
            if (!withSound || probes[i].HasAudio) continue;
            args.AddRange(["-f", "lavfi", "-t", FfmpegRunner.Seconds(probes[i].Duration), "-i", "anullsrc=r=48000:cl=stereo"]);
            soundInput[i] = next++;
        }

        var graph = new StringBuilder();
        var parts = new StringBuilder();
        for (int i = 0; i < inputs.Count; i++)
        {
            graph.Append($"[{i}:v:0]scale={width}:{height}:force_original_aspect_ratio=decrease,")
                .Append($"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},format=yuv420p[v{i}];");
            parts.Append($"[v{i}]");
            if (!withSound) continue;
            graph.Append($"[{soundInput[i]}:a:0]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[a{i}];");
            parts.Append($"[a{i}]");
        }
        graph.Append(parts).Append($"concat=n={inputs.Count}:v=1:a={(withSound ? 1 : 0)}[v]{(withSound ? "[a]" : "")}");

        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[v]"]);
        if (withSound)
            args.AddRange(["-map", "[a]", "-c:a", "aac", "-b:a", "192k"]);
        args.AddRange(["-c:v", "libx264", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-preset", "medium"]);
        return args;
    }
}
