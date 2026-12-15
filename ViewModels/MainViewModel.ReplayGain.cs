using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>ReplayGain for single tracks and whole albums; the tags go into the original files.</summary>
public partial class MainViewModel
{
    private const string ReplayGainTitle = "ReplayGain 2.0";
    private CancellationTokenSource? _replayGainCts;

    [ObservableProperty]
    private double _replayGainProgress;

    /// <param name="item">The right-clicked row; when it is ticked, every ticked row is scanned.</param>
    [RelayCommand]
    public async Task ScanReplayGain(AudioFileItem? item)
    {
        if (IsReplayGainScanning) return;
        if (IsBlockedByConversion()) return;

        var ticked = ActiveQueueItems.Where(f => f.IsSelected).ToList();
        List<AudioFileItem> targets = item is { IsSelected: false } ? [item]
            : ticked.Count > 0 ? ticked
            : item is not null ? [item]
            : ActiveQueueItems.Take(1).ToList();

        // Video files and tracks cut out of a disc have no original audio file to tag.
        var files = targets
            .Where(f => !f.IsVideo && f.TemporarySourcePath is null && f.DiscTitleIndex is null && File.Exists(f.FilePath))
            .DistinctBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
        {
            _dialogs.Info("Hãy chọn ít nhất một tệp âm thanh (không phải video hoặc track trích từ đĩa).", ReplayGainTitle);
            return;
        }

        var groups = files.GroupBy(AlbumKey, StringComparer.OrdinalIgnoreCase).ToList();
        int albums = groups.Count(g => g.Key.Length > 0 && g.Count() > 1);
        string what = files.Count == 1 ? $"“{Path.GetFileName(files[0].FilePath)}”" : $"{files.Count} tệp";
        string albumText = albums > 0 ? $" Có {albums} album sẽ được tính thêm gain theo album." : string.Empty;
        if (!_dialogs.Confirm($"Đo độ to và ghi thẻ ReplayGain trực tiếp vào tệp gốc của {what}.{albumText}\n\nÂm thanh không bị mã hóa lại. Tiếp tục?", ReplayGainTitle))
            return;
        // A watched file can start converting while the question is on screen.
        if (IsReplayGainScanning || IsBlockedByConversion()) return;

        _replayGainCts = new CancellationTokenSource();
        var token = _replayGainCts.Token;
        IsReplayGainScanning = true;
        ReplayGainProgress = 0;
        int done = 0, written = 0;
        var failed = new List<string>();
        try
        {
            foreach (var group in groups)
            {
                var paths = group.Select(f => f.FilePath).ToList();
                string name = group.Key.Length > 0 && paths.Count > 1 ? $"album “{group.Key}”" : Path.GetFileName(paths[0]);
                ReplayGainSummary = $"Đang đo {name} ({done}/{files.Count})…";

                AlbumReplayGainResult? album = null;
                if (group.Key.Length > 0 && paths.Count > 1)
                {
                    int before = done, size = paths.Count;
                    var progress = new Progress<double>(p => ReplayGainProgress = (before + p * size) * 100 / files.Count);
                    album = await _replayGainService.ScanAlbumAsync(paths, progress, token);
                }

                foreach (string path in paths)
                {
                    // A group that failed as an album still gets its per-track values.
                    var track = album?.Tracks[path] ?? await _replayGainService.ScanAudioAsync(path, token);
                    token.ThrowIfCancellationRequested();
                    if (track is not null && _replayGainService.ApplyTagsToFile(path, track, album))
                        written++;
                    else
                        failed.Add(Path.GetFileName(path));
                    done++;
                    ReplayGainProgress = done * 100d / files.Count;
                }
            }

            ReplayGainSummary = $"Đã ghi thẻ ReplayGain cho {written}/{files.Count} tệp.";
            IsReplayGainScanning = false; // hide the progress bar before the result is shown
            if (failed.Count > 0)
                _dialogs.Warning($"{ReplayGainSummary}\n\nKhông đo hoặc ghi được:\n{string.Join("\n", failed.Take(10))}", ReplayGainTitle);
            else
                _dialogs.Info(ReplayGainSummary, ReplayGainTitle);
        }
        catch (OperationCanceledException)
        {
            ReplayGainSummary = $"Đã dừng. Đã ghi thẻ cho {written}/{files.Count} tệp.";
        }
        finally
        {
            IsReplayGainScanning = false;
            _replayGainCts.Dispose();
            _replayGainCts = null;
            StatusSummaryText = ReplayGainSummary;
        }
    }

    private bool IsBlockedByConversion()
    {
        if (!IsConverting) return false;
        _dialogs.Warning("Đang chuyển đổi — vui lòng chờ hoàn tất trước khi ghi thẻ vào tệp gốc.", ReplayGainTitle);
        return true;
    }

    [RelayCommand]
    public void CancelReplayGainScan() => _replayGainCts?.Cancel();

    private static string AlbumKey(AudioFileItem item)
    {
        string album = item.Album?.Trim() ?? string.Empty;
        return album.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase) ? string.Empty : album;
    }
}
