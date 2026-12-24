using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VTMediaConvert.Services;

/// <summary>Runs one FFmpeg job into a new file, with progress, cancel and clean-up.</summary>
internal static partial class FfmpegRunner
{
    [GeneratedRegex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex TimePattern();

    /// <param name="arguments">Everything except the output path.</param>
    /// <returns>The file written. An existing file is never overwritten.</returns>
    public static async Task<string> WriteAsync(IReadOnlyList<string> arguments, string outputDirectory, string fileName,
        TimeSpan expectedDuration, IProgress<double>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(outputDirectory);
        string output = PathExtensions.GetUniqueFilePath(outputDirectory, fileName);
        bool finished = false;
        try
        {
            var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            var options = new List<string>();
            FfmpegAudioConverterService.AddMp4Arguments(options, output, videoCodec: null);
            if (Path.GetExtension(output).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                options.AddRange(PcmAudioEncoding.GetLargeWavArguments(expectedDuration, 0, 0));
            foreach (string argument in new[] { "-y", "-hide_banner", "-nostdin" }.Concat(arguments).Concat(options).Append(output))
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Không chạy được FFmpeg.");
            using var kill = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });

            var tail = new Queue<string>();
            while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
            {
                var match = TimePattern().Match(line);
                if (match.Success && expectedDuration > TimeSpan.Zero)
                {
                    double seconds = int.Parse(match.Groups[1].Value) * 3600 + int.Parse(match.Groups[2].Value) * 60 +
                                     double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                    progress?.Report(Math.Clamp(seconds / expectedDuration.TotalSeconds * 100, 0, 100));
                }
                else if (!string.IsNullOrWhiteSpace(line))
                {
                    tail.Enqueue(line);
                    if (tail.Count > 8) tail.Dequeue();
                }
            }
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                throw new InvalidOperationException("FFmpeg không tạo được tệp:\n" + string.Join("\n", tail));

            progress?.Report(100);
            finished = true;
            return output;
        }
        finally
        {
            if (!finished)
                try { if (File.Exists(output)) File.Delete(output); } catch { }
            PathExtensions.ReleaseReservedFilePath(output);
        }
    }

    public static string Seconds(TimeSpan value) => value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
