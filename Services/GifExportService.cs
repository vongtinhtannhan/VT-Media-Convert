using System.IO;

namespace VTMediaConvert.Services;

/// <summary>Turns a short piece of a video into an animated GIF with its own colour palette.</summary>
public sealed class GifExportService
{
    public const int DefaultWidth = 480;
    public const int DefaultFps = 12;
    public static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(60);

    public Task<string> ExportAsync(string input, TimeSpan start, TimeSpan duration, int width, int fps,
        string outputDirectory, CancellationToken token) =>
        ExportAsync(input, start, duration, width, fps, outputDirectory, null, token);

    internal Task<string> ExportAsync(string input, TimeSpan start, TimeSpan duration, int width, int fps,
        string outputDirectory, IProgress<double>? progress, CancellationToken token)
    {
        if (duration <= TimeSpan.Zero)
            return Task.FromException<string>(new InvalidOperationException("Điểm kết thúc phải nằm sau điểm bắt đầu."));
        if (duration > MaximumDuration)
            return Task.FromException<string>(new InvalidOperationException(
                "GIF chỉ nên ngắn: hãy chọn đoạn không quá 60 giây."));

        width = Math.Clamp(width, 16, 1920);
        fps = Math.Clamp(fps, 1, 30);
        string[] args =
        [
            "-ss", FfmpegRunner.Seconds(start), "-t", FfmpegRunner.Seconds(duration), "-i", input,
            "-filter_complex",
            $"[0:v:0]fps={fps},scale={width}:-1:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse",
            "-loop", "0", "-an"
        ];
        return FfmpegRunner.WriteAsync(args, outputDirectory, Path.GetFileNameWithoutExtension(input) + ".gif",
            duration, progress, token);
    }
}
