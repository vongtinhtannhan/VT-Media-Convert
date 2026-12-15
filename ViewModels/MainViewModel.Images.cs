using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    private readonly ImageConversionService _imageConversionService = new();

    [ObservableProperty] private ObservableCollection<ImageFileItem> _imageFiles = new();
    [ObservableProperty] private ImageOutputFormat _selectedImageFormat = ImageOutputFormat.WebP;
    [ObservableProperty] private ImageQuality _selectedImageQuality = ImageQuality.High;
    [ObservableProperty] private ImageResizePreset _selectedImageResize = ImageResizePreset.Original;
    [ObservableProperty] private bool _stripExifMetadata = true;
    [ObservableProperty] private bool _isLosslessImage;
    [ObservableProperty] private bool _isImageConverting;
    [ObservableProperty] private bool _isImageImporting;
    [ObservableProperty] private double _imageOverallProgress;
    [ObservableProperty] private string _imageStatusText = "Chưa thêm ảnh nào.";

    public IReadOnlyList<ImageOutputFormat> AvailableImageFormats { get; } = Enum.GetValues<ImageOutputFormat>();
    public IReadOnlyList<ImageQuality> AvailableImageQualities { get; } = Enum.GetValues<ImageQuality>();
    public IReadOnlyList<ImageResizePreset> AvailableImageResizes { get; } = Enum.GetValues<ImageResizePreset>();
    partial void OnSelectedImageFormatChanged(ImageOutputFormat value) => SaveImageSettings();
    partial void OnSelectedImageQualityChanged(ImageQuality value) => SaveImageSettings();
    partial void OnSelectedImageResizeChanged(ImageResizePreset value) => SaveImageSettings();
    partial void OnStripExifMetadataChanged(bool value) => SaveImageSettings();
    partial void OnIsLosslessImageChanged(bool value) => SaveImageSettings();
    private void SaveImageSettings() { if (_settingsLoaded) ScheduleQueueSnapshotSave(); }

    public bool HasImageFiles => ImageFiles.Count > 0;
    public int ImageFilesCount => ImageFiles.Count;

    [RelayCommand]
    public void AddImageFiles()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Chọn tệp hình ảnh để chuyển đổi",
            Filter = "Ảnh (JPG, PNG, WebP, AVIF, HEIC, BMP, TIFF)|*.jpg;*.jpeg;*.png;*.webp;*.avif;*.heic;*.heif;*.bmp;*.tif;*.tiff;*.gif|Tất cả tệp|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        var existing = new HashSet<string>(ImageFiles.Select(f => f.FilePath), StringComparer.OrdinalIgnoreCase);
        foreach (var path in dialog.FileNames.Where(ImageConversionService.IsSupported).Where(p => existing.Add(p)))
        {
            var info = new FileInfo(path);
            ImageFiles.Add(new ImageFileItem { FilePath = path, FileName = info.Name, FileSizeBytes = info.Length });
        }
        UpdateImageSummary();
    }

    [RelayCommand]
    public async Task AddImageFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục chứa hình ảnh" };
        if (dialog.ShowDialog() != true) return;
        await AddImagePathsAsync([dialog.FolderName]);
    }

    public async Task AddImagePathsAsync(IEnumerable<string> paths)
    {
        var existing = new HashSet<string>(ImageFiles.Select(f => f.FilePath), StringComparer.OrdinalIgnoreCase);
        string[] inputPaths = paths.ToArray();
        IsImageImporting = true;
        ImageStatusText = "Đang quét tệp ảnh nền...";
        try
        {
            var candidates = await Task.Run(() => EnumerateImageCandidates(inputPaths, existing));
            const int batchSize = 256;
            for (int offset = 0; offset < candidates.Count; offset += batchSize)
            {
                foreach (var item in candidates.Skip(offset).Take(batchSize)) ImageFiles.Add(item);
                ImageStatusText = $"Đã nạp {Math.Min(offset + batchSize, candidates.Count)}/{candidates.Count} ảnh...";
                await Task.Yield();
            }
            UpdateImageSummary();
        }
        catch (Exception ex)
        {
            ImageStatusText = $"Không thể nạp ảnh: {ex.GetBaseException().Message}";
        }
        finally { IsImageImporting = false; }
    }

    private static List<ImageFileItem> EnumerateImageCandidates(IEnumerable<string> paths, HashSet<string> existing)
    {
        var result = new List<ImageFileItem>();
        foreach (string path in paths)
        {
            try
            {
                IEnumerable<string> candidates = Directory.Exists(path)
                    ? Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly)
                    : [path];
                foreach (string candidate in candidates)
                {
                    if (!ImageConversionService.IsSupported(candidate) || !existing.Add(candidate)) continue;
                    try
                    {
                        var info = new FileInfo(candidate);
                        if (info.Exists) result.Add(new ImageFileItem { FilePath = info.FullName, FileName = info.Name, FileSizeBytes = info.Length });
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or FileNotFoundException) { }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or DirectoryNotFoundException) { }
        }
        return result;
    }

    [RelayCommand]
    public void RemoveImageFile(ImageFileItem? item)
    {
        if (item == null || IsImageConverting) return;
        ImageFiles.Remove(item);
        UpdateImageSummary();
    }

    [RelayCommand]
    public void ClearImageFiles()
    {
        if (IsImageConverting) return;
        ImageFiles.Clear();
        UpdateImageSummary();
    }

    [RelayCommand]
    public void OpenItemOutputFolder(ImageFileItem? item)
    {
        string? target = item?.OutputFilePath;
        try
        {
            if (!string.IsNullOrEmpty(target) && File.Exists(target))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{target}\"",
                    UseShellExecute = true
                });
                return;
            }

            string directory = item is null ? OutputDirectory : ResolveFileOutputDirectory(item.FilePath, OutputDirectory, SaveInSourceFolder);
            if (Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{directory}\"",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            AppLogService.Write("ImageOutput", "Không thể mở thư mục đầu ra trong Explorer.", ex);
            _dialogs.Warning($"Không thể mở thư mục đầu ra.\n\n{ex.GetBaseException().Message}", "Mở thư mục đầu ra");
        }
    }

    [RelayCommand]
    public Task StartImageConversion() => RunImageBatchAsync(ImageFiles.ToArray());

    private async Task RunImageBatchAsync(IReadOnlyList<ImageFileItem> requested)
    {
        if (IsImageConverting || IsImageImporting) return;
        var ready = requested.Where(f => f.Status != ImageConversionStatus.Completed).ToList();
        if (ready.Count == 0) return;
        string output = OutputDirectory;
        bool saveInSourceFolder = SaveInSourceFolder;
        var format = SelectedImageFormat;
        var quality = SelectedImageQuality;
        var resize = SelectedImageResize;
        bool stripExif = StripExifMetadata;
        bool isLossless = IsLosslessImage;
        var edits = CurrentImageEdits();
        var jobs = ready.Select(item => (Item: item, Directory: ResolveFileOutputDirectory(item.FilePath, output, saveInSourceFolder))).ToArray();
        if (!TryCheckImageOutputSpace(jobs, out string spaceError))
        {
            ImageStatusText = spaceError;
            _dialogs.Warning(spaceError, "Kiểm tra dung lượng");
            return;
        }
        IsImageConverting = true;
        ImageOverallProgress = 0;
        _imageOperationCts?.Cancel();
        _imageOperationCts?.Dispose();
        _imageOperationCts = new CancellationTokenSource();
        var token = _imageOperationCts.Token;
        int completed = 0;
        int failed = 0;
        bool hadFailures = false;
        int workerCount = UseAutomaticPerformanceTuning
            ? Math.Clamp(PerformanceProfile.GetRecommendedWorkerCount(false), 1, 3)
            : Math.Clamp(MaxParallelThreads, 1, 4);
        using var semaphore = new SemaphoreSlim(workerCount, workerCount);

        try
        {
            async Task ConvertOneAsync(ImageFileItem item, string directory)
            {
                bool acquired = false;
                try
                {
                    await semaphore.WaitAsync(token);
                    acquired = true;
                    bool succeeded = await _imageConversionService.ConvertAsync(
                        item, format, quality, resize, directory, token, stripExif, isLossless, edits: edits);
                    if (!succeeded) Interlocked.Increment(ref failed);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    item.Status = ImageConversionStatus.Cancelled;
                    throw;
                }
                catch (Exception ex)
                {
                    item.Status = ImageConversionStatus.Failed;
                    item.ErrorMessage = ex.GetBaseException().Message;
                    Interlocked.Increment(ref failed);
                    AppLogService.Write("ImageConversion", $"Không thể chuyển đổi ảnh '{item.FileName}'.", ex);
                }
                finally
                {
                    if (acquired)
                    {
                        semaphore.Release();
                        int done = Interlocked.Increment(ref completed);
                        ImageOverallProgress = ready.Count == 0 ? 100 : done * 100d / ready.Count;
                        ImageStatusText = $"Đã xử lý {done}/{ready.Count} ảnh · lỗi {Volatile.Read(ref failed)}";
                    }
                }
            }
            await Task.WhenAll(jobs.Select(job => ConvertOneAsync(job.Item, job.Directory)));
            string summary = $"Hoàn tất: {ready.Count - failed} thành công, {failed} lỗi / {ready.Count} ảnh";
            var converted = ready.Where(item => item.Status == ImageConversionStatus.Completed).ToList();
            if (DeleteImageSourceAfterConversion && converted.Count > 0)
                ImageStatusText = summary + " · Đang xử lý file gốc...";
            summary += await CleanupConvertedImageSourcesAsync(converted);
            ImageStatusText = summary;
            hadFailures = failed > 0;
        }
        catch (OperationCanceledException)
        {
            ImageStatusText = $"Đã dừng: {completed}/{ready.Count} ảnh";
        }
        finally
        {
            IsImageConverting = false;
            HasUnseenFailure |= hadFailures;
        }
    }

    private static bool TryCheckImageOutputSpace(IEnumerable<(ImageFileItem Item, string Directory)> jobs, out string error)
    {
        error = string.Empty;
        try
        {
            foreach (var volume in jobs.GroupBy(job => Path.GetPathRoot(Path.GetFullPath(job.Directory)), StringComparer.OrdinalIgnoreCase))
            {
                long estimate = volume.Sum(job => Math.Max(16L * 1024 * 1024, Math.Max(1, job.Item.FileSizeBytes) * 4));
                if (!TryCheckOutputSpace(volume.First().Directory, estimate, out error)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or OverflowException)
        {
            error = $"Không thể kiểm tra dung lượng thư mục xuất: {ex.Message}";
            return false;
        }
    }

    [RelayCommand]
    public void CancelImageConversion()
    {
        if (!IsImageConverting) return;
        try { _imageOperationCts?.Cancel(); } catch { }
        ImageStatusText = "Đang dừng chuyển đổi ảnh...";
    }

    private void UpdateImageSummary()
    {
        OnPropertyChanged(nameof(HasImageFiles));
        OnPropertyChanged(nameof(ImageFilesCount));
        ImageStatusText = ImageFiles.Count == 0 ? "Chưa thêm ảnh nào." : $"{ImageFiles.Count} ảnh trong hàng đợi";
    }
}
