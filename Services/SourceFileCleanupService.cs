using System.IO;
using System.Runtime.InteropServices;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>Kết quả của tác vụ xoá file gốc sau chuyển đổi.</summary>
public sealed record SourceCleanupResult(int Deleted, int Skipped, int Failed, IReadOnlyList<string> Errors)
{
    public static SourceCleanupResult Empty { get; } = new(0, 0, 0, Array.Empty<string>());
}

/// <summary>
/// Xoá (mặc định: chuyển vào Thùng rác) file nguồn sau khi chuyển đổi thành công.
/// Chỉ xoá khi chắc chắn an toàn: đầu ra hợp lệ, khác file nguồn, không còn mục nào
/// khác trong hàng đợi dùng chung file nguồn đó, và không phải nguồn đĩa/CUE/ảnh đĩa.
/// </summary>
public static class SourceFileCleanupService
{
    /// <summary>
    /// Chọn các file nguồn có thể xoá. <paramref name="allQueueItems"/> là toàn bộ hàng đợi,
    /// để không xoá file nguồn mà một mục khác (chưa xong) vẫn cần.
    /// </summary>
    public static IReadOnlyList<string> SelectDeletableSources(
        IEnumerable<AudioFileItem> completedItems,
        IEnumerable<AudioFileItem> allQueueItems,
        Func<string, bool>? fileExists = null)
    {
        static bool IsSpecialSource(AudioFileItem item) =>
            // Nguồn từ ảnh đĩa, DVD/Blu-ray hoặc track CUE: một file nguồn chứa nhiều phần, không tự xoá.
            item.IsCueTrack || item.IsDirectDvdVideoInput || !string.IsNullOrWhiteSpace(item.DiscSourcePath) ||
            !string.IsNullOrWhiteSpace(item.TemporarySourcePath) || item.OutputDiscardedContent;

        return Select(
            completedItems.Select(i => new Candidate(i.FilePath, i.OutputFilePath, i.Status == ConversionStatus.Completed, IsSpecialSource(i))),
            allQueueItems.Select(i => (i.FilePath, i.Status == ConversionStatus.Completed)),
            fileExists ?? File.Exists);
    }

    /// <summary>Như trên, cho hàng đợi chuyển đổi ảnh.</summary>
    public static IReadOnlyList<string> SelectDeletableImageSources(
        IEnumerable<ImageFileItem> completedItems,
        IEnumerable<ImageFileItem> allImageItems,
        Func<string, bool>? fileExists = null) =>
        Select(
            // Bộ chuyển đổi chỉ xuất một khung hình: luôn giữ GIF, ảnh động PNG/WebP và TIFF nhiều trang.
            completedItems.Select(i => new Candidate(i.FilePath, i.OutputFilePath,
                i.Status == ImageConversionStatus.Completed,
                i.OutputDiscardedContent || ImageFrameInspector.MayHaveMultipleFrames(i.FilePath))),
            allImageItems.Select(i => (i.FilePath, i.Status == ImageConversionStatus.Completed)),
            fileExists ?? File.Exists);

    private readonly record struct Candidate(string Source, string? Output, bool Completed, bool SpecialSource);

    private static IReadOnlyList<string> Select(
        IEnumerable<Candidate> completed,
        IEnumerable<(string Source, bool Completed)> allItems,
        Func<string, bool> fileExists)
    {
        var all = allItems.ToList();
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in completed)
        {
            if (!IsEligible(item, fileExists)) continue;
            string source = Path.GetFullPath(item.Source);
            if (!seen.Add(source)) continue;

            // Mọi mục dùng chung file nguồn phải đã hoàn tất, nếu không sẽ làm hỏng mục đó.
            if (all.Any(other => SamePath(other.Source, source) && !other.Completed)) continue;

            result.Add(source);
        }
        return result;
    }

    private static bool IsEligible(Candidate item, Func<string, bool> fileExists)
    {
        if (!item.Completed || item.SpecialSource) return false;
        if (string.IsNullOrWhiteSpace(item.Source) || string.IsNullOrWhiteSpace(item.Output)) return false;
        if (SamePath(item.Source, item.Output)) return false;
        if (!fileExists(item.Source) || !fileExists(item.Output)) return false;
        if (IsOnReadOnlyMedia(item.Source)) return false;
        return true;
    }

    private static bool IsOnReadOnlyMedia(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            return new DriveInfo(root).DriveType == DriveType.CDRom;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool SupportsRecycleBin(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Xoá các file đã chọn. <paramref name="useRecycleBin"/> = true để có thể khôi phục.</summary>
    public static SourceCleanupResult DeleteSources(IReadOnlyList<string> sources, bool useRecycleBin, int skipped = 0)
    {
        int deleted = 0, failed = 0;
        var errors = new List<string>();
        foreach (string path in sources)
        {
            if (!File.Exists(path)) { skipped++; continue; } // Đã bị xoá/di chuyển ở nơi khác.
            try
            {
                if (useRecycleBin) MoveToRecycleBin(path);
                else File.Delete(path);
                deleted++;
                AppLogService.Write("SourceCleanup", (useRecycleBin ? "Đã chuyển vào Thùng rác: " : "Đã xoá vĩnh viễn: ") + path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed++;
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                AppLogService.Write("SourceCleanup", $"Không xoá được file gốc '{path}'.", ex);
            }
        }
        return new SourceCleanupResult(deleted, skipped, failed, errors);
    }

    // --- Thùng rác qua SHFileOperation (không cần WinForms/VisualBasic) ---
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    private static void MoveToRecycleBin(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File gốc không còn tồn tại.", path);
        // USB/ổ mạng thường không có Thùng rác: Windows sẽ xoá vĩnh viễn mà không hỏi. Không làm thế.
        if (!SupportsRecycleBin(path))
            throw new InvalidOperationException("Ổ đĩa này không có Thùng rác; đã giữ nguyên file gốc.");
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0", // danh sách kết thúc bằng hai ký tự null
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted)
            throw new IOException($"Windows không chuyển được file vào Thùng rác (mã 0x{rc:X}).");
        if (File.Exists(path))
            throw new IOException("File vẫn còn sau khi chuyển vào Thùng rác (ổ đĩa có thể không hỗ trợ Thùng rác).");
    }
}
