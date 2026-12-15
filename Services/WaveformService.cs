using System.Diagnostics;
using System.IO;

namespace VTMediaConvert.Services;

public class WaveformService
{
    private readonly string _ffmpegPath;

    public WaveformService()
    {
        _ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
    }

    public async Task<string?> GenerateWaveformImageAsync(string audioFilePath, int width = 800, int height = 120, string hexColor = "#00F5FF", CancellationToken cancellationToken = default)
    {
        if (!FfmpegLocator.IsExecutableAvailable(_ffmpegPath) || !File.Exists(audioFilePath))
            return null;

        string? outputPath = null;
        try
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "VTMediaConvert", "waveforms");
            Directory.CreateDirectory(tempDir);
            outputPath = Path.Combine(tempDir, $"wave_{Guid.NewGuid():N}.png");

            string filter = $"aformat=channel_layouts=mono,showwavespic=s={width}x{height}:colors={hexColor}:scale=sqrt";
            var startInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[] { "-hide_banner", "-y", "-i", audioFilePath, "-lavfi", filter, "-frames:v", "1", "-update", "1", outputPath })                startInfo.ArgumentList.Add(argument);

            using var proc = Process.Start(startInfo);
            if (proc == null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
            using var registration = timeoutCts.Token.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            await Task.WhenAll(stdoutTask, stderrTask);

            if (proc.ExitCode == 0 && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0)
                return outputPath;
        }
        catch (OperationCanceledException) { }
        catch { }

        if (outputPath != null)
        {
            try { File.Delete(outputPath); } catch { }
        }
        return null;
    }

    private static string ResolveFfmpegPath() => FfmpegLocator.ResolveFfmpegPath();
}
