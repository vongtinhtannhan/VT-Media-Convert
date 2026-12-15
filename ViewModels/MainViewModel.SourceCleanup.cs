using CommunityToolkit.Mvvm.ComponentModel;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>Tác vụ xoá file gốc sau khi chuyển đổi thành công (audio/video và ảnh).</summary>
public partial class MainViewModel
{
    /// <summary>Xoá file nguồn sau khi tệp audio/video đã được chuyển đổi và xác minh thành công.</summary>
    [ObservableProperty]
    private bool _deleteSourceAfterConversion;

    /// <summary>Xoá ảnh gốc sau khi chuyển đổi ảnh thành công.</summary>
    [ObservableProperty]
    private bool _deleteImageSourceAfterConversion;

    /// <summary>true: chuyển vào Thùng rác (khôi phục được); false: xoá vĩnh viễn. Dùng chung cho cả hai.</summary>
    [ObservableProperty]
    private bool _deleteSourceToRecycleBin = true;

    private bool _suppressCleanupConfirm;

    partial void OnDeleteSourceAfterConversionChanged(bool value)
    {
        if (!_settingsLoaded || _suppressCleanupConfirm) return;
        if (value && !ConfirmEnableCleanup(
                "Không áp dụng cho track CUE, ảnh đĩa, DVD/Blu-ray và đĩa CD. File gốc cũng được giữ lại khi tệp đầu ra bỏ mất hình, track tiếng hoặc phụ đề."))
        {
            _suppressCleanupConfirm = true;
            DeleteSourceAfterConversion = false;
            _suppressCleanupConfirm = false;
            return;
        }
        SaveSettings();
    }

    partial void OnDeleteImageSourceAfterConversionChanged(bool value)
    {
        if (!_settingsLoaded || _suppressCleanupConfirm) return;
        if (value && !ConfirmEnableCleanup("Áp dụng cho thẻ Chuyển đổi ảnh. Ứng dụng luôn giữ lại ảnh gốc dạng GIF, ảnh động PNG/WebP và TIFF nhiều trang."))
        {
            _suppressCleanupConfirm = true;
            DeleteImageSourceAfterConversion = false;
            _suppressCleanupConfirm = false;
            return;
        }
        SaveSettings();
    }

    private bool ConfirmEnableCleanup(string scopeNote) => _dialogs.Confirm(
        "Sau mỗi lần chuyển đổi thành công, file gốc sẽ bị xoá " +
        (DeleteSourceToRecycleBin ? "(chuyển vào Thùng rác, có thể khôi phục)." : "VĨNH VIỄN, không thể khôi phục.") +
        "\n\nChỉ xoá khi tệp đầu ra đã tạo xong, khác file gốc và không còn mục nào khác dùng chung file gốc đó. " +
        scopeNote + "\n\nBật tính năng này?",
        "Xoá file gốc sau chuyển đổi");

    partial void OnDeleteSourceToRecycleBinChanged(bool value)
    {
        if (!_settingsLoaded || _suppressCleanupConfirm) return;
        if (!value && (DeleteSourceAfterConversion || DeleteImageSourceAfterConversion) && !_dialogs.Confirm(
                "File gốc sẽ bị xoá VĨNH VIỄN (không qua Thùng rác) sau khi chuyển đổi. Tiếp tục?",
                "Xoá vĩnh viễn file gốc"))
        {
            _suppressCleanupConfirm = true;
            DeleteSourceToRecycleBin = true;
            _suppressCleanupConfirm = false;
            return;
        }
        SaveSettings();
    }

    /// <summary>
    /// Chạy sau khi hàng đợi hoàn tất (không chạy khi người dùng huỷ). Trả về dòng tóm tắt
    /// để nối vào thông báo hoàn tất, hoặc chuỗi rỗng nếu tính năng tắt / không có gì để xoá.
    /// </summary>
    private Task<string> CleanupConvertedSourcesAsync(IReadOnlyList<AudioFileItem> completedItems)
    {
        if (!DeleteSourceAfterConversion || completedItems.Count == 0) return Task.FromResult(string.Empty);
        List<AudioFileItem> snapshot;
        lock (_queueLock)
            snapshot = AudioFiles.ToList();
        int distinct = completedItems.Select(i => i.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return RunCleanupAsync(() => SourceFileCleanupService.SelectDeletableSources(completedItems, snapshot), distinct, "\n");
    }

    /// <summary>Xoá ảnh gốc sau khi chuyển đổi ảnh (không chạy khi người dùng dừng).</summary>
    private Task<string> CleanupConvertedImageSourcesAsync(IReadOnlyList<ImageFileItem> completedItems)
    {
        if (!DeleteImageSourceAfterConversion || completedItems.Count == 0) return Task.FromResult(string.Empty);
        var snapshot = ImageFiles.ToList();
        int distinct = completedItems.Select(i => i.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return RunCleanupAsync(() => SourceFileCleanupService.SelectDeletableImageSources(completedItems, snapshot), distinct, " · ");
    }

    private async Task<string> RunCleanupAsync(Func<IReadOnlyList<string>> select, int distinctSources, string separator)
    {
        bool recycle = DeleteSourceToRecycleBin;
        try
        {
            var result = await Task.Run(() =>
            {
                var sources = select();
                return SourceFileCleanupService.DeleteSources(sources, recycle, Math.Max(0, distinctSources - sources.Count));
            });

            if (result.Deleted == 0 && result.Failed == 0)
                return result.Skipped > 0 ? separator + "Giữ nguyên file gốc (không đủ điều kiện xoá an toàn)." : string.Empty;

            string text = separator + (recycle
                ? $"Đã chuyển {result.Deleted} file gốc vào Thùng rác."
                : $"Đã xoá vĩnh viễn {result.Deleted} file gốc.");
            if (result.Skipped > 0) text += $" Giữ lại {result.Skipped} file không đủ điều kiện.";
            if (result.Failed > 0)
                text += $" {result.Failed} file không xoá được: {string.Join("; ", result.Errors.Take(3))}";
            return text;
        }
        catch (Exception ex)
        {
            AppLogService.Write("SourceCleanup", "Tác vụ xoá file gốc thất bại.", ex);
            return separator + "Không xoá được file gốc (chi tiết trong app.log).";
        }
    }
}
