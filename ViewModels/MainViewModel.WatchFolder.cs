using System.IO;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    // --- Watch Folder Commands ---
    [RelayCommand]
    public void ToggleWatchFolder()
    {
        if (IsWatchFolderActive)
        {
            _watchFolderService.Stop();
            IsWatchFolderActive = false;
            WatchFolderStatusText = "Đã dừng giám sát thư mục";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(WatchFolderPath) || !Directory.Exists(WatchFolderPath))
            {
                _dialogs.Warning("Vui lòng chọn một thư mục hợp lệ để theo dõi.", "Chưa chọn thư mục");
                return;
            }
            _watchFolderService.Start(
                WatchFolderPath,
                WatchFolderIncludeSubdirectories,
                WatchFolderExcludePatternsText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            IsWatchFolderActive = true;
            WatchFolderStatusText = $"Đang giám sát: {Path.GetFileName(WatchFolderPath)}";
            if (WatchOutputOverlapsWatchedFolder())
                _dialogs.Warning(
                    "Thư mục đầu ra nằm trong thư mục đang giám sát (hoặc đang bật \"Lưu cạnh file nguồn\"). " +
                    "Ứng dụng sẽ bỏ qua các file do chính nó tạo ra trong phiên này, nhưng nên chọn thư mục đầu ra riêng " +
                    "để tránh file đầu ra bị chuyển đổi lại sau khi khởi động lại.",
                    "Watch Folder");
            SaveSettings();
        }
    }

    [RelayCommand]
    public void BrowseWatchFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục cần tự động giám sát để convert"
        };
        if (dialog.ShowDialog() == true)
        {
            WatchFolderPath = dialog.FolderName;
            WatchFolderStatusText = $"Đã chọn: {Path.GetFileName(WatchFolderPath)} (Bấm Bật để kích hoạt)";
            SaveSettings();
        }
    }

    [RelayCommand]
    public void BrowseWatchFolderOutput()
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục đầu ra cho Watch Folder" };
        if (dialog.ShowDialog() == true)
        {
            WatchFolderOutputDirectory = dialog.FolderName;
            SaveSettings();
        }
    }

    internal async Task ProcessWatchFolderFileAsync(string filePath, CancellationToken token)
    {
        var item = await ImportWatchFolderFileAsync(filePath, token);
        if (item is not null)
            await RunConversionBatchAsync([item], item.PresetOverride, token);
    }

    internal async Task<AudioFileItem?> ImportWatchFolderFileAsync(string filePath, CancellationToken token)
    {
        string fullPath = Path.GetFullPath(filePath);
        await _importGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(fullPath);
            if (!info.Exists || IsProducedOutput(fullPath) ||
                AudioFiles.Any(item => string.Equals(item.OutputFilePath, fullPath, StringComparison.OrdinalIgnoreCase)))
                return null;

            long lastWriteTicks = info.LastWriteTimeUtc.Ticks;
            long length = info.Length;
            var existing = AudioFiles.LastOrDefault(item =>
                item.WatchSourceLastWriteUtcTicks == lastWriteTicks && item.FileSizeBytes == length &&
                string.Equals(item.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                return existing.Status == ConversionStatus.Ready ? existing : null;

            var imported = await _metadataService.ReadMetadataAsync(fullPath);
            token.ThrowIfCancellationRequested();
            if (imported is null) return null;

            imported.WatchSourceLastWriteUtcTicks = lastWriteTicks;
            imported.ImportRootDirectory = _watchFolderService.MonitoredDirectory;
            imported.PresetOverride = (Presets.FirstOrDefault(preset => preset.Id == WatchFolderPresetId) ?? CurrentSettings).Clone();
            imported.OutputDirectoryOverride = string.IsNullOrWhiteSpace(WatchFolderOutputDirectory)
                ? null
                : WatchFolderOutputDirectory;
            AudioFiles.Add(imported);
            SaveQueueSnapshot();
            return imported;
        }
        finally
        {
            _importGate.Release();
        }
    }

    // Output files written by this app instance; survives clearing the queue so the
    // watcher never re-imports its own results.
    private readonly HashSet<string> _producedOutputPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _producedOutputGate = new();

    internal void RememberProducedOutput(string? outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) return;
        lock (_producedOutputGate)
            _producedOutputPaths.Add(Path.GetFullPath(outputPath));
    }

    private bool IsProducedOutput(string fullPath)
    {
        lock (_producedOutputGate)
            if (_producedOutputPaths.Contains(fullPath))
                return true;

        // A dedicated output subfolder inside the watched folder is never a source.
        string? outputRoot = GetWatchOutputRoot();
        string? watchRoot = string.IsNullOrWhiteSpace(WatchFolderPath) ? null : Path.GetFullPath(WatchFolderPath);
        return outputRoot is not null && watchRoot is not null &&
            IsUnder(outputRoot, watchRoot) && IsUnder(fullPath, outputRoot);
    }

    private string? GetWatchOutputRoot()
    {
        if (SaveInSourceFolder) return null;
        string root = string.IsNullOrWhiteSpace(WatchFolderOutputDirectory) ? OutputDirectory : WatchFolderOutputDirectory;
        return string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);
    }

    private bool WatchOutputOverlapsWatchedFolder()
    {
        if (string.IsNullOrWhiteSpace(WatchFolderPath)) return false;
        if (SaveInSourceFolder) return true;
        string? outputRoot = GetWatchOutputRoot();
        string watchRoot = Path.GetFullPath(WatchFolderPath);
        return outputRoot is not null &&
            (PathEquals(outputRoot, watchRoot) || (WatchFolderIncludeSubdirectories && IsUnder(outputRoot, watchRoot)));
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string directory)
    {
        string prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCurrentWatchFolderVersion(AudioFileItem item)
    {
        var info = new FileInfo(item.FilePath);
        return info.Exists && item.FileSizeBytes == info.Length && item.WatchSourceLastWriteUtcTicks == info.LastWriteTimeUtc.Ticks;
    }
}
