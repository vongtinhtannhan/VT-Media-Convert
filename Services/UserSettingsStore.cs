using System.IO;
using System.Text.Json;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>
/// Persisted user settings DTO (extracted from MainViewModel to shrink the God-ViewModel).
/// </summary>
public sealed class UserSettingsData
{
    public string OutputDirectory { get; set; } = string.Empty;
    public bool SaveInSourceFolder { get; set; }
    public int MaxParallelThreads { get; set; }
    public bool UseAutomaticPerformanceTuning { get; set; } = true;
    public bool DeepOutputVerification { get; set; }
    /// <summary>Xoá file gốc sau khi chuyển đổi thành công.</summary>
    public bool DeleteSourceAfterConversion { get; set; }
    /// <summary>Xoá vào Thùng rác thay vì xoá vĩnh viễn.</summary>
    /// <summary>Xoá ảnh gốc sau khi chuyển đổi ảnh thành công.</summary>
    public bool DeleteImageSourceAfterConversion { get; set; }
    public bool DeleteSourceToRecycleBin { get; set; } = true;
    public bool IsSidebarVisible { get; set; } = true;
    public string OutputFilePattern { get; set; } = "{OriginalName}";
    public bool PreserveFolderStructure { get; set; }
    public ConversionPreset? CurrentSettings { get; set; }
    public string WatchFolderExcludePatterns { get; set; } = string.Empty;
    public string WatchFolderPath { get; set; } = string.Empty;
    public bool WatchFolderIncludeSubdirectories { get; set; }
    public string WatchFolderPresetId { get; set; } = string.Empty;
    public string WatchFolderOutputDirectory { get; set; } = string.Empty;
    public PostConversionAction SelectedPostAction { get; set; }
    public string CustomPostCommandPath { get; set; } = string.Empty;
    public string CustomPostCommandArguments { get; set; } = string.Empty;
    public string UpdateManifestUrl { get; set; } = string.Empty;
    /// <summary>Look up CDs / CD images on MusicBrainz, Cover Art Archive and AccurateRip.</summary>
    public bool UseOnlineDiscLookup { get; set; } = true;
    public int CdReadOffsetSamples { get; set; }
    public bool CdVerifyRip { get; set; } = true;
    public bool NotifyOnQueueComplete { get; set; } = true;
    public bool MinimizeToTrayWhenWatching { get; set; } = true;
    /// <summary>Last used audio (0) / video (1) conversion tab.</summary>
    public int SelectedStudioTab { get; set; }

    // Image conversion tab
    public ImageOutputFormat ImageFormat { get; set; } = ImageOutputFormat.WebP;
    public ImageQuality ImageQuality { get; set; } = ImageQuality.High;
    public ImageResizePreset ImageResize { get; set; } = ImageResizePreset.Original;
    public bool ImageStripExif { get; set; } = true;
    public bool ImageLossless { get; set; }
}

/// <summary>
/// Single place for settings.json / user_presets.json IO (best-effort, never throws).
/// </summary>
public static class UserSettingsStore
{
    public static string SettingsPath => Path.Combine(AppPaths.RoamingDirectory, "settings.json");

    public static string UserPresetsPath => Path.Combine(AppPaths.RoamingDirectory, "user_presets.json");

    /// <summary>
    /// Builds System.Text.Json metadata for the startup DTOs on a background thread.
    /// The first cold deserialization costs ~150 ms; done in parallel with building the
    /// main window, the ViewModel's later Load() calls on the UI thread become cheap.
    /// </summary>
    public static Task WarmUpAsync() => Task.Run(() =>
    {
        try
        {
            var options = JsonSerializerOptions.Default;
            options.GetTypeInfo(typeof(UserSettingsData));
            options.GetTypeInfo(typeof(List<ConversionPreset>));
            options.GetTypeInfo(typeof(PersistedConversionQueue));
            // Exercise the reader/converters once with a tiny document.
            JsonSerializer.Deserialize<UserSettingsData>("{}");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            AppLogService.Write("Startup", "Không làm nóng được bộ đọc cài đặt (không ảnh hưởng chức năng).", ex);
        }
    });

    public static UserSettingsData? Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            return JsonSerializer.Deserialize<UserSettingsData>(File.ReadAllText(SettingsPath));
        }
        catch (Exception ex)
        {
            AppLogService.Write("Settings", "Không thể đọc settings.json; sẽ dùng giá trị mặc định.", ex);
            return null;
        }
    }

    private static readonly object SettingsWriteLock = new();
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };
    private static long _settingsSequence;
    private static long _settingsWritten;

    public static void Save(UserSettingsData data) =>
        SaveCore(data, Interlocked.Increment(ref _settingsSequence));

    /// <summary>
    /// Serializes and writes on a background thread. <paramref name="data"/> must be a
    /// snapshot the caller no longer mutates. Ordered with <see cref="Save"/>: an older
    /// snapshot never overwrites a newer one.
    /// </summary>
    public static Task SaveInBackground(UserSettingsData data)
    {
        long sequence = Interlocked.Increment(ref _settingsSequence);
        return Task.Run(() => SaveCore(data, sequence));
    }

    private static void SaveCore(UserSettingsData data, long sequence)
    {
        string json;
        try { json = JsonSerializer.Serialize(data, IndentedOptions); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            AppLogService.Write("Settings", "Không thể tuần tự hoá cài đặt.", ex);
            return;
        }
        lock (SettingsWriteLock)
        {
            if (sequence <= _settingsWritten) return;
            AtomicWrite(SettingsPath, json);
            _settingsWritten = sequence;
        }
    }

    public static List<ConversionPreset>? LoadUserPresets()
    {
        try
        {
            if (!File.Exists(UserPresetsPath)) return null;
            return JsonSerializer.Deserialize<List<ConversionPreset>>(File.ReadAllText(UserPresetsPath));
        }
        catch (Exception ex)
        {
            AppLogService.Write("Settings", "Không thể đọc user_presets.json.", ex);
            return null;
        }
    }

    public static void SaveUserPresets(IEnumerable<ConversionPreset> presets)
    {
        try
        {
            var userPresets = presets.Where(p => p.Id.StartsWith("user_preset_", StringComparison.Ordinal)).ToList();
            AtomicWrite(UserPresetsPath, JsonSerializer.Serialize(userPresets, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            AppLogService.Write("Settings", "Không thể serialize preset người dùng.", ex);
        }
    }

    private static void AtomicWrite(string path, string content)
    {
        string? temporaryPath = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogService.Write("Settings", $"Không thể lưu '{Path.GetFileName(path)}'.", ex);
        }
        finally
        {
            try { if (temporaryPath != null && File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (Exception ex) { AppLogService.Write("Settings", "Không thể dọn file settings tạm.", ex); }
        }
    }
}
