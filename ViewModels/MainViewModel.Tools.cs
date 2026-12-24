using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>Queue helpers: extract tracks, find duplicates, CSV report, extra outputs, tag tidy-up.</summary>
public partial class MainViewModel
{
    private List<AudioFileItem> TargetsOf(AudioFileItem? clicked)
    {
        var ticked = ActiveQueueItems.Where(item => item.IsSelected).ToList();
        if (clicked is not null && !clicked.IsSelected) return [clicked];
        return ticked.Count > 0 ? ticked : clicked is not null ? [clicked] : [];
    }

    private string ToolOutputDirectory(AudioFileItem item) =>
        !SaveInSourceFolder && !string.IsNullOrWhiteSpace(OutputDirectory)
            ? OutputDirectory
            : Path.GetDirectoryName(item.FilePath) ?? Environment.CurrentDirectory;

    // --- Extract audio / subtitle tracks without re-encoding ---

    [RelayCommand]
    public async Task ExtractAudioTracksAsync(AudioFileItem? clicked)
    {
        var videos = TargetsOf(clicked).Where(item => item.IsVideo && File.Exists(item.FilePath)).ToList();
        if (videos.Count == 0) { StatusSummaryText = "Chọn tệp video để tách âm thanh."; return; }

        int written = 0;
        foreach (var item in videos)
        {
            try
            {
                var probe = await FfprobeService.ProbeAsync(item.FilePath);
                if (probe is null || probe.AudioTracks.Count == 0) { AppLogService.Write("Extract", $"Không có track âm thanh: {item.FilePath}"); continue; }
                string baseName = Path.GetFileNameWithoutExtension(item.FilePath);
                foreach (var track in probe.AudioTracks)
                {
                    string label = string.IsNullOrWhiteSpace(track.Language) ? $"audio{track.StreamIndex + 1}" : track.Language;
                    string name = SanitizeFileName($"{baseName}.{label}") + MediaExtractionService.GetAudioCopyExtension(track.Codec);
                    StatusSummaryText = $"Đang tách âm thanh: {name}";
                    await Task.Run(() => FfmpegRunner.WriteAsync(MediaExtractionService.BuildAudioCopyArguments(item.FilePath, track.StreamIndex),
                        ToolOutputDirectory(item), name, probe.Duration, null, CancellationToken.None));
                    written++;
                }
            }
            catch (Exception ex)
            {
                AppLogService.Write("Extract", $"Tách âm thanh thất bại: {item.FilePath}", ex);
                _dialogs.Error(ex.GetBaseException().Message, "Tách âm thanh");
            }
        }
        StatusSummaryText = written > 0 ? $"Đã tách {written} track âm thanh (giữ nguyên chất lượng)." : "Không tách được track âm thanh nào.";
    }

    [RelayCommand]
    public async Task ExtractSubtitleTracksAsync(AudioFileItem? clicked)
    {
        var videos = TargetsOf(clicked).Where(item => item.IsVideo && File.Exists(item.FilePath)).ToList();
        if (videos.Count == 0) { StatusSummaryText = "Chọn tệp video để tách phụ đề."; return; }

        int written = 0, skipped = 0;
        foreach (var item in videos)
        {
            try
            {
                var probe = await FfprobeService.ProbeAsync(item.FilePath);
                if (probe is null) continue;
                string baseName = Path.GetFileNameWithoutExtension(item.FilePath);
                foreach (var track in probe.SubtitleTracks)
                {
                    string? extension = MediaExtractionService.GetSubtitleExtension(track.Codec);
                    if (extension is null) { skipped++; continue; }
                    string label = string.IsNullOrWhiteSpace(track.Language) ? $"sub{track.StreamIndex + 1}" : track.Language;
                    string name = SanitizeFileName($"{baseName}.{label}") + extension;
                    string directory = ToolOutputDirectory(item);
                    string output = PathExtensions.GetUniqueFilePath(directory, name);
                    StatusSummaryText = $"Đang tách phụ đề: {Path.GetFileName(output)}";
                    await new SubtitleService().RunAsync(SubtitleService.BuildExtractArguments(item.FilePath, track.StreamIndex, output));
                    written++;
                }
            }
            catch (Exception ex)
            {
                AppLogService.Write("Extract", $"Tách phụ đề thất bại: {item.FilePath}", ex);
                _dialogs.Error(ex.GetBaseException().Message, "Tách phụ đề");
            }
        }
        StatusSummaryText = $"Đã tách {written} phụ đề" + (skipped > 0 ? $"; bỏ qua {skipped} phụ đề dạng ảnh DVD không xuất được." : ".");
    }

    // --- Duplicates ---

    [RelayCommand]
    public async Task SelectDuplicatesAsync()
    {
        var items = ActiveQueueItems.ToList();
        if (items.Count < 2) { StatusSummaryText = "Cần ít nhất 2 tệp trong hàng đợi để tìm trùng lặp."; return; }
        StatusSummaryText = "Đang tìm tệp trùng lặp…";
        var paths = items.Select(item => item.FilePath).ToList();
        var groups = await Task.Run(() => DuplicateFinder.FindGroups(paths));

        foreach (var item in items) item.IsSelected = false;
        int marked = 0;
        foreach (var group in groups)
        {
            // Keep the first of each group; tick the rest so one click on "Xóa" removes the copies.
            foreach (string path in group.Skip(1))
                foreach (var item in items.Where(i => string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase)))
                { item.IsSelected = true; marked++; }
        }
        StatusSummaryText = marked == 0
            ? "Không có tệp trùng lặp nào trong hàng đợi."
            : $"Tìm thấy {groups.Count} nhóm trùng; đã chọn {marked} bản sao (giữ lại bản đầu mỗi nhóm).";
    }

    // --- CSV report ---

    [RelayCommand]
    public void ExportReport()
    {
        var items = AudioFiles.Where(item => item.Status != ConversionStatus.Ready).ToList();
        if (items.Count == 0) items = AudioFiles.ToList();
        if (items.Count == 0) { StatusSummaryText = "Hàng đợi trống, không có gì để xuất báo cáo."; return; }

        var dialog = new SaveFileDialog
        {
            Title = "Xuất báo cáo chuyển đổi",
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"bao-cao-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var rows = items.Select(item => new ConversionReportService.Row(
                item.FileName, item.FilePath, item.StatusText, item.OutputFilePath,
                item.FileSizeBytes, SafeLength(item.OutputFilePath), item.ErrorMessage));
            // UTF-8 with BOM so Excel shows Vietnamese correctly.
            File.WriteAllText(dialog.FileName, ConversionReportService.BuildCsv(rows), new UTF8Encoding(true));
            StatusSummaryText = $"Đã xuất báo cáo {items.Count} tệp.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogService.Write("Report", "Không ghi được báo cáo.", ex);
            _dialogs.Error(ex.Message, "Xuất báo cáo");
        }
    }

    private static long SafeLength(string? path)
    {
        try { return !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (IOException) { return 0; }
    }

    // --- One source, several outputs ---

    /// <summary>Adds a copy of each target row that converts with <paramref name="preset"/>.</summary>
    public void AddOutputVariant(ConversionPreset preset, AudioFileItem? clicked = null)
    {
        int added = 0;
        var sources = TargetsOf(clicked).ToList();
        EditQueueInBulk(() => sources.ForEach(source =>
        {
            var copy = PersistedQueueItem.FromItem(source).ToAudioFileItem(source.CoverArtOverrideBytes);
            copy.Id = Guid.NewGuid().ToString();
            copy.Status = ConversionStatus.Ready;
            copy.Progress = 0;
            copy.ErrorMessage = null;
            copy.OutputFilePath = null;
            copy.IsSelected = false;
            copy.PresetOverride = preset.Clone();
            AudioFiles.Add(copy);
            added++;
        }));
        ScheduleQueueSnapshotSave();
        StatusSummaryText = added > 0 ? $"Đã thêm {added} đầu ra “{preset.Name}”." : "Chọn tệp để thêm đầu ra.";
    }

    // --- Tag tidy-up for the selected rows ---

    [RelayCommand]
    public void FillTagsFromFileNames(AudioFileItem? clicked)
    {
        int changed = 0;
        foreach (var item in TargetsOf(clicked))
        {
            if (!TagNormalizer.TryParseFileName(Path.GetFileNameWithoutExtension(item.FilePath), out string artist, out string title)) continue;
            if (IsBlankTag(item.Artist)) item.Artist = artist;
            if (IsBlankTag(item.Title)) item.Title = title;
            changed++;
        }
        FinishTagEdit(changed, "điền thẻ từ tên tệp");
    }

    [RelayCommand]
    public void NumberTracksInOrder(AudioFileItem? clicked)
    {
        var targets = TargetsOf(clicked);
        // Queue order, not click order.
        var ordered = ActiveQueueItems.Where(targets.Contains).ToList();
        uint number = 1;
        foreach (var item in ordered) item.Track = number++;
        FinishTagEdit(ordered.Count, "đánh số track");
    }

    [RelayCommand]
    public void TitleCaseTags(AudioFileItem? clicked)
    {
        int changed = 0;
        foreach (var item in TargetsOf(clicked))
        {
            if (!string.IsNullOrWhiteSpace(item.Title)) item.Title = TagNormalizer.ToTitleCase(item.Title);
            if (!string.IsNullOrWhiteSpace(item.Artist)) item.Artist = TagNormalizer.ToTitleCase(item.Artist);
            if (!string.IsNullOrWhiteSpace(item.Album)) item.Album = TagNormalizer.ToTitleCase(item.Album);
            changed++;
        }
        FinishTagEdit(changed, "viết hoa chữ đầu");
    }

    private static bool IsBlankTag(string? value) =>
        string.IsNullOrWhiteSpace(value) || value is "Unknown Artist" or "Unknown Album";

    private void FinishTagEdit(int changed, string what)
    {
        ScheduleQueueSnapshotSave();
        StatusSummaryText = changed > 0 ? $"Đã {what} cho {changed} tệp." : $"Không có tệp nào phù hợp để {what}.";
    }

    // --- Command line: --preset / --output ---

    /// <summary>Applies --preset and --output. False when the named preset or folder is unusable, so nothing runs with the wrong settings.</summary>
    internal bool ApplyCommandLineSettings(string? presetName, string? outputDirectory)
    {
        if (!string.IsNullOrWhiteSpace(presetName))
        {
            string wanted = presetName.Trim();
            var preset = Presets.FirstOrDefault(p => string.Equals(p.Name, wanted, StringComparison.OrdinalIgnoreCase))
                         ?? Presets.FirstOrDefault(p => p.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase));
            if (preset is null)
            {
                StatusSummaryText = $"Không tìm thấy preset “{wanted}”.";
                AppLogService.Write("CommandLine", $"Không tìm thấy preset '{wanted}'.");
                return false;
            }
            SelectedPreset = preset;
        }
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            try
            {
                string full = Path.GetFullPath(outputDirectory.Trim());
                Directory.CreateDirectory(full);
                OutputDirectory = full;
                SaveInSourceFolder = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                StatusSummaryText = $"Thư mục đầu ra không dùng được: {outputDirectory}";
                AppLogService.Write("CommandLine", "Thư mục --output không hợp lệ.", ex);
                return false;
            }
        }
        return true;
    }
}
