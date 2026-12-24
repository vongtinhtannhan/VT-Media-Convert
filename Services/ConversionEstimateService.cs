using System.IO;
using System.Text.Json;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>Uses recent, successful local conversions to estimate work time for matching profiles.</summary>
public static class ConversionEstimateService
{
    private const int RecentEntries = 500;
    private const int KeptEntries = 2000;
    // An entry is about 300-600 bytes, so the file is rewritten once in a few thousand conversions.
    private const long TrimAboveBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();

    private static string HistoryPath => Path.Combine(AppPaths.RoamingDirectory, "history.jsonl");

    public static string GetProfileKey(ConversionPreset preset) => preset.TargetMediaType == MediaType.Video
        ? $"Video:{preset.VideoCodec}:{preset.VideoResolution}:{preset.GetEffectiveVideoBitrate()}:{preset.VideoAudioCodec}:{preset.VideoAudioBitrate}"
        : $"Audio:{preset.Format}:{preset.Bitrate}:{preset.UseVbr}";

    /// <summary>Reads the newest entries once; use the result for a whole batch.</summary>
    public static ConversionHistory LoadRecent()
    {
        var ratios = new Dictionary<(string Profile, bool Gpu), List<double>>();
        try
        {
            lock (Gate)
            {
                if (File.Exists(HistoryPath))
                    foreach (string line in File.ReadLines(HistoryPath).TakeLast(RecentEntries))
                        AddRatio(ratios, line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogService.Write("Estimate", "Không đọc được lịch sử tốc độ chuyển đổi.", ex);
        }
        return new ConversionHistory(ratios.ToDictionary(pair => pair.Key, pair =>
        {
            pair.Value.Sort();
            return pair.Value[pair.Value.Count / 2];
        }));
    }

    /// <summary>Adds one JSON line, dropping the oldest entries once the file has grown large.</summary>
    internal static void Append(string json)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(AppPaths.RoamingDirectory);
            File.AppendAllText(HistoryPath, json + Environment.NewLine);
            if (new FileInfo(HistoryPath).Length <= TrimAboveBytes) return;

            string temporary = HistoryPath + ".tmp";
            File.WriteAllLines(temporary, File.ReadLines(HistoryPath).TakeLast(KeptEntries));
            File.Move(temporary, HistoryPath, overwrite: true);
        }
    }

    private static void AddRatio(Dictionary<(string, bool), List<double>> ratios, string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("Status", out var statusElement) || statusElement.GetString() != "Completed" ||
                !root.TryGetProperty("ProfileKey", out var keyElement) || keyElement.GetString() is not { } key ||
                !root.TryGetProperty("GpuUsed", out var gpuElement) ||
                !root.TryGetProperty("SourceDurationSeconds", out var sourceElement) || !sourceElement.TryGetDouble(out double sourceSeconds) || sourceSeconds <= 0 ||
                !root.TryGetProperty("ProcessingDurationSeconds", out var processingElement) || !processingElement.TryGetDouble(out double processingSeconds) || processingSeconds <= 0)
                return;
            double ratio = processingSeconds / sourceSeconds;
            if (!double.IsFinite(ratio) || ratio is <= 0 or >= 100) return;

            var group = (key, gpuElement.GetBoolean());
            if (!ratios.TryGetValue(group, out var list)) ratios[group] = list = [];
            list.Add(ratio);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { } // a damaged line is skipped
    }
}

/// <summary>Median processing time per second of media, by profile and encoder type.</summary>
public sealed class ConversionHistory(IReadOnlyDictionary<(string Profile, bool Gpu), double> medians)
{
    public TimeSpan? Estimate(ConversionPreset preset, double mediaSeconds, bool gpuUsed) =>
        mediaSeconds > 0 && medians.TryGetValue((ConversionEstimateService.GetProfileKey(preset), gpuUsed), out double median)
            ? TimeSpan.FromSeconds(Math.Clamp(mediaSeconds * median, 1, TimeSpan.MaxValue.TotalSeconds))
            : null;
}
