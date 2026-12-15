using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public class SpectralAnalysisResult
{
    public bool IsSuspectedFakeHiRes { get; set; }
    public double EstimatedCutoffKhz { get; set; }
    public string SummaryText { get; set; } = string.Empty;
    public double DynamicRangeDb { get; set; }
    public string? SpectrogramImagePath { get; set; }
}

public class SpectralAnalyzerService
{
    private readonly string? _ffmpegPath;
    private static readonly Regex FlatFactorRegex = new(@"Flat factor:\s*([\d\.]+)", RegexOptions.Compiled);
    private static readonly Regex PeakLevelRegex = new(@"Peak level dB:\s*(-?[\d\.]+)", RegexOptions.Compiled);
    private static readonly Regex RmsLevelRegex = new(@"RMS level dB:\s*(-?[\d\.]+)", RegexOptions.Compiled);

    /// <summary>Configurable silence threshold (dBFS) for the &gt;20kHz band. Default -75.</summary>
    public double FakeHiResThresholdDb { get; set; } = -75.0;

    public SpectralAnalyzerService()
    {
        _ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
    }

    public async Task<SpectralAnalysisResult> AnalyzeAsync(AudioFileItem item, CancellationToken cancellationToken = default)
    {
        var result = new SpectralAnalysisResult();

        if (!FfmpegLocator.IsExecutableAvailable(_ffmpegPath) || !File.Exists(item.FilePath))
        {
            result.SummaryText = "Không tìm thấy công cụ FFmpeg hoặc tệp âm thanh không tồn tại.";
            return result;
        }

        // Generate high-definition spectrogram image
        result.SpectrogramImagePath = await GenerateSpectrogramAsync(item, cancellationToken);

        // Analyze frequency spectrum
        if (item.SampleRate < 48000 && item.BitsPerSample <= 16)
        {
            result.EstimatedCutoffKhz = (double)item.SampleRate / 2000.0;
            result.SummaryText = $"Định dạng tiêu chuẩn CD ({item.SampleRate / 1000.0:0.0} kHz / {item.BitsPerSample}-bit). Giới hạn tần số Nyquist đạt {result.EstimatedCutoffKhz:0.0} kHz.";
            return result;
        }

        try
        {
            // Sample a 15-second representative segment from the middle of the song
            double seekSec = item.Duration.TotalSeconds > 60 ? item.Duration.TotalSeconds * 0.35 : 5.0;

            // Probe High-frequency energy (>20kHz) using highpass filter
            var startInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[] { "-y", "-hide_banner", "-ss", seekSec.ToString("0.##", CultureInfo.InvariantCulture), "-t", "12", "-i", item.FilePath, "-af", "highpass=f=20000,astats=metadata=1:reset=1", "-f", "null", "-" })
                startInfo.ArgumentList.Add(argument);

            using var process = new Process { StartInfo = startInfo };
            process.Start();

            using var registration = cancellationToken.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            });
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            string output = await stderrTask;

            // Check RMS level of >20kHz band
            var rmsMatch = RmsLevelRegex.Matches(output);
            double highFreqRms = -100.0;
            if (rmsMatch.Count > 0 && double.TryParse(rmsMatch[^1].Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsedRms))
            {
                highFreqRms = parsedRms;
            }

            // If a 96kHz or 192kHz file has RMS energy above 20kHz lower than threshold,
            // the frequencies above 20kHz are dead silence (a classic signature of MP3 upscaled to Hi-Res FLAC).
            if (highFreqRms < FakeHiResThresholdDb && item.SampleRate >= 88200)
            {
                result.IsSuspectedFakeHiRes = true;
                result.EstimatedCutoffKhz = 20.0;
                result.SummaryText = $"⚠️ PHÁT HIỆN HI-RES ẢO (UPSCALED): Năng lượng dải trên 20 kHz rỗng hoàn toàn ({highFreqRms:0.0} dBFS). Tệp này có dấu hiệu được upscale giả từ nguồn MP3 hoặc CD thông thường.";
            }
            else
            {
                result.IsSuspectedFakeHiRes = false;
                result.EstimatedCutoffKhz = Math.Min(item.SampleRate / 2000.0, 48.0);
                result.SummaryText = $"✓ CHUẨN HI-RES THẬT: Dải tần mở rộng liên tục trên 20 kHz (Năng lượng RMS dải cao: {highFreqRms:0.0} dBFS).";
            }

            return result;
        }
        catch (Exception ex)
        {
            result.SummaryText = $"Lỗi phân tích phổ: {ex.Message}";
            return result;
        }
    }

    public async Task<string?> GenerateSpectrogramAsync(AudioFileItem item, CancellationToken cancellationToken = default)
    {
        if (!FfmpegLocator.IsExecutableAvailable(_ffmpegPath) || !File.Exists(item.FilePath))
            return null;

        string? outImg = null;
        try
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "VTMediaConvert_Spectrums");
            Directory.CreateDirectory(tempDir);

            string safeName = Path.GetFileNameWithoutExtension(item.FilePath);
            outImg = Path.Combine(tempDir, $"{safeName}_spectrum_{DateTime.Now.Ticks}.png");

            double seekSec = item.Duration.TotalSeconds > 90 ? item.Duration.TotalSeconds * 0.15 : 0;
            double duration = item.Duration.TotalSeconds > 0
                ? Math.Clamp(item.Duration.TotalSeconds - seekSec, 0.1, 90.0)
                : 90.0;

            var startInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[] { "-y", "-hide_banner", "-ss", seekSec.ToString("0.##", CultureInfo.InvariantCulture), "-t", duration.ToString("0.##", CultureInfo.InvariantCulture), "-i", item.FilePath, "-lavfi", "showspectrumpic=s=1024x480:mode=combined:color=magma:legend=1:fscale=lin", "-update", "1", outImg })
                startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo);
            if (process != null)
            {
                using var registration = cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                });
                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdoutTask, stderrTask);
                if (File.Exists(outImg) && new FileInfo(outImg).Length > 1000)
                {
                    return outImg;
                }
            }
        }
        catch { }

        if (outImg != null)
        {
            try { File.Delete(outImg); } catch { }
        }

        return null;
    }

    private static string? ResolveFfmpeg() => FfmpegLocator.ResolveFfmpegPath();
}
