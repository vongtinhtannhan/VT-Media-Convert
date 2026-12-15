using System.IO;
using System.Text.Json;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>Uses recent, successful local conversions to estimate work time for matching profiles.</summary>
public static class ConversionEstimateService
{
    private static string HistoryPath => Path.Combine(AppPaths.RoamingDirectory, "history.jsonl");

    public static string GetProfileKey(ConversionPreset preset) => preset.TargetMediaType == MediaType.Video
        ? $"Video:{preset.VideoCodec}:{preset.VideoResolution}:{preset.GetEffectiveVideoBitrate()}:{preset.VideoAudioCodec}:{preset.VideoAudioBitrate}"
        : $"Audio:{preset.Format}:{preset.Bitrate}:{preset.UseVbr}";

    public static TimeSpan? Estimate(ConversionPreset preset, double mediaSeconds, bool gpuUsed)
    {
        if (mediaSeconds <= 0 || !File.Exists(HistoryPath)) return null;
        string key = GetProfileKey(preset);
        var ratios = new List<double>();
        try
        {
            foreach (string line in File.ReadLines(HistoryPath).TakeLast(500))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("Status", out var statusElement) || statusElement.GetString() != "Completed" ||
                        !root.TryGetProperty("ProfileKey", out var keyElement) || keyElement.GetString() != key ||
                        !root.TryGetProperty("GpuUsed", out var gpuElement) || gpuElement.GetBoolean() != gpuUsed ||
                        !root.TryGetProperty("SourceDurationSeconds", out var sourceElement) || !sourceElement.TryGetDouble(out double sourceSeconds) || sourceSeconds <= 0 ||
                        !root.TryGetProperty("ProcessingDurationSeconds", out var processingElement) || !processingElement.TryGetDouble(out double processingSeconds) || processingSeconds <= 0)
                        continue;
                    double ratio = processingSeconds / sourceSeconds;
                    if (double.IsFinite(ratio) && ratio > 0 && ratio < 100)
                        ratios.Add(ratio);
                }
                catch (JsonException) { }
            }
        }
        catch (IOException ex) { AppLogService.Write("Estimate", "Không đọc được lịch sử tốc độ chuyển đổi.", ex); }

        if (ratios.Count == 0) return null;
        ratios.Sort();
        double median = ratios[ratios.Count / 2];
        return TimeSpan.FromSeconds(Math.Clamp(mediaSeconds * median, 1, TimeSpan.MaxValue.TotalSeconds));
    }
}
