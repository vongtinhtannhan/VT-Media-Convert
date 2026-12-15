using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    private readonly AiImageService _aiImageService = new();
    private CancellationTokenSource? _aiOperation;

    [ObservableProperty] private bool _isAiTab;
    [ObservableProperty] private bool _isAiVideoMode;
    [ObservableProperty] private bool _isAiBusy;
    [ObservableProperty] private bool _isAiEngineInstalled;
    [ObservableProperty] private string _aiEngineStatus = "Chưa cài Real-ESRGAN.";
    [ObservableProperty] private string _aiStatusText = "Kéo thả hoặc thêm ảnh JPG, PNG, WebP.";
    [ObservableProperty] private double _aiProgress;
    [ObservableProperty] private AiImagePreset _selectedAiPreset = AiImageService.Presets[0];
    [ObservableProperty] private int _selectedAiScale = 2;
    [ObservableProperty] private ImageOutputFormat _selectedAiFormat = ImageOutputFormat.PNG;
    [ObservableProperty] private AiImageJob? _selectedAiJob;
    [ObservableProperty] private BitmapSource? _aiPreviewBefore;
    [ObservableProperty] private BitmapSource? _aiPreviewAfter;
    [ObservableProperty] private string? _aiPreviewCaption;
    [ObservableProperty] private bool _isAiProgressOpen;
    [ObservableProperty] private string? _aiOperationTitle;
    [ObservableProperty] private string? _aiActiveFile;

    public ObservableCollection<AiImageJob> AiJobs { get; } = [];
    public IReadOnlyList<AiImagePreset> AiPresets => AiImageService.Presets;
    public IReadOnlyList<int> AiScales { get; } = [2, 4];
    public IReadOnlyList<ImageOutputFormat> AiFormats { get; } = [ImageOutputFormat.PNG, ImageOutputFormat.JPEG, ImageOutputFormat.WebP];
    public bool IsAiImageMode => !IsAiVideoMode;
    public bool CanEditAi => !IsAiBusy;
    public bool CanRunAi => CanEditAi && IsAiEngineInstalled;
    public bool CanRemoveAiJobs => CanEditAi && SelectedAiJob is not null;
    public bool IsAiStartVisible => IsAiTab && IsAiImageMode && IsAiEngineInstalled && !IsAiBusy;
    public bool IsAiStopVisible => IsAiTab && IsAiBusy;
    public bool HasAiPreview => AiPreviewAfter is not null;

    [RelayCommand]
    private void SelectAiTab()
    {
        SelectedStudioTab = 6;
        if (!IsAiBusy) RefreshAiEngineStatus();
    }

    [RelayCommand]
    private void SelectAiImageMode() => IsAiVideoMode = false;

    partial void OnIsAiTabChanged(bool value)
    {
        if (!value) IsAiProgressOpen = false;
        NotifyAiActions();
    }
    partial void OnIsAiVideoModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsAiImageMode));
        NotifyAiActions();
    }
    partial void OnIsAiBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditAi));
        OnPropertyChanged(nameof(CanRunAi));
        OnPropertyChanged(nameof(CanRemoveAiJobs));
        OnPropertyChanged(nameof(IsActiveTabProcessing));
        NotifyAiActions();
    }
    partial void OnIsAiEngineInstalledChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRunAi));
        NotifyAiActions();
    }
    partial void OnAiProgressChanged(double value) => OnPropertyChanged(nameof(ActiveTabProgress));
    partial void OnAiStatusTextChanged(string value) => OnPropertyChanged(nameof(ActiveTabProgressText));
    partial void OnAiPreviewAfterChanged(BitmapSource? value) => OnPropertyChanged(nameof(HasAiPreview));
    partial void OnSelectedAiJobChanged(AiImageJob? value)
    {
        OnPropertyChanged(nameof(CanRemoveAiJobs));
        ClearAiPreview();
    }

    private void NotifyAiActions()
    {
        OnPropertyChanged(nameof(IsAiStartVisible));
        OnPropertyChanged(nameof(IsAiStopVisible));
    }

    [RelayCommand]
    private void OpenAiProgress() => IsAiProgressOpen = true;

    [RelayCommand]
    private void CloseAiProgress() => IsAiProgressOpen = false;

    private void RefreshAiEngineStatus()
    {
        IsAiEngineInstalled = _aiImageService.IsInstalled;
        AiEngineStatus = IsAiEngineInstalled ? "Real-ESRGAN đã cài đặt." : "Chưa cài Real-ESRGAN (43 MB).";
    }

    [RelayCommand]
    private Task InstallAiEngine() => RunAiOperationAsync("Cài đặt engine", async token =>
    {
        IProgress<(double Value, string Message)> progress = new Progress<(double Value, string Message)>(update =>
        {
            AiProgress = update.Value;
            AiEngineStatus = update.Message;
            AiStatusText = update.Message;
        });
        try
        {
            await Task.Run(() => _aiImageService.InstallAsync((value, message) => progress.Report((value, message)), token), token);
        }
        finally { RefreshAiEngineStatus(); }
    });

    [RelayCommand]
    private async Task AddAiImages()
    {
        if (!CanEditAi || IsAiVideoMode) return;
        var picker = new OpenFileDialog { Multiselect = true, Title = "Thêm ảnh vào hàng đợi AI", Filter = "Ảnh JPG, PNG, WebP|*.jpg;*.jpeg;*.png;*.webp" };
        if (picker.ShowDialog() == true) await AddAiPathsAsync(picker.FileNames);
    }

    public Task AddAiPathsAsync(IEnumerable<string> paths)
    {
        if (IsAiVideoMode)
        {
            AiStatusText = "Nâng cấp video sẽ có ở giai đoạn tiếp theo.";
            return Task.CompletedTask;
        }

        return RunAiOperationAsync("Thêm ảnh", async token =>
        {
            AiStatusText = "Đang đọc thông tin ảnh…";
            var settings = CurrentAiSettings();
            var known = new HashSet<string>(AiJobs.Select(item => item.FilePath), StringComparer.OrdinalIgnoreCase);
            string[] input = paths.ToArray();
            string[] candidates = await Task.Run(() => input.SelectMany(path => Directory.Exists(path)
                    ? Directory.EnumerateFiles(path) : new[] { path })
                .Where(AiImageService.IsSupported).Select(Path.GetFullPath).Where(known.Add).ToArray(), token);
            int added = 0;
            int failed = 0;
            foreach (string path in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var (width, height) = await AiImageService.ReadSizeAsync(path, token);
                    AiJobs.Add(new AiImageJob(path, settings, width, height));
                    added++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    AppLogService.Write("AI", $"Không thể đọc ảnh '{path}'.", ex);
                }
                AiProgress = 100d * (added + failed) / candidates.Length;
            }
            SelectedAiJob ??= AiJobs.FirstOrDefault();
            AiStatusText = added + failed == 0 ? "Không có ảnh JPG, PNG hoặc WebP mới."
                : $"Đã thêm {added} ảnh · {failed} tệp không đọc được.";
        });
    }

    [RelayCommand]
    private void ApplyAiSettings()
    {
        if (!CanEditAi || SelectedAiJob is not { } job) return;
        var updated = new AiImageJob(job.FilePath, CurrentAiSettings(), job.Width, job.Height);
        AiJobs[AiJobs.IndexOf(job)] = updated;
        SelectedAiJob = updated;
    }

    [RelayCommand]
    private void RemoveAiJobs(IList? selection)
    {
        if (!CanRemoveAiJobs || selection is null) return;
        var selected = selection.OfType<AiImageJob>().ToArray();
        foreach (var job in selected) AiJobs.Remove(job);
        SelectedAiJob = AiJobs.FirstOrDefault();
        AiStatusText = $"Đã xóa {selected.Length} mục · còn {AiJobs.Count} ảnh trong hàng đợi.";
    }

    [RelayCommand]
    private Task PreviewAiImage()
    {
        if (!CanRunAi || SelectedAiJob is not { } job) return Task.CompletedTask;
        ClearAiPreview();
        return RunAiOperationAsync("Xem trước ảnh", async token =>
        {
            AiActiveFile = job.FileName;
            IProgress<(double Value, string Message)> progress = new Progress<(double Value, string Message)>(update =>
            {
                AiProgress = update.Value;
                AiStatusText = update.Message;
            });
            var preview = await Task.Run(() => _aiImageService.PreviewAsync(job,
                (value, message) => progress.Report((value, message)), token), token);
            if (SelectedAiJob == job)
            {
                AiPreviewBefore = preview.Before;
                AiPreviewAfter = preview.After;
                AiPreviewCaption = $"{job.FileName} · {job.PresetText}";
            }
            AiProgress = 100;
            AiStatusText = "Đã tạo bản xem trước.";
        });
    }

    [RelayCommand]
    private Task StartAiImages() => RunAiJobsAsync(AiJobs.Where(job => job.Status == ImageConversionStatus.Ready).ToArray());

    [RelayCommand]
    private Task RetryAiImage() => SelectedAiJob is { Status: ImageConversionStatus.Failed or ImageConversionStatus.Cancelled } job
        ? RunAiJobsAsync([job]) : Task.CompletedTask;

    private Task RunAiJobsAsync(IReadOnlyList<AiImageJob> jobs)
    {
        if (!CanRunAi) return Task.CompletedTask;
        if (jobs.Count == 0)
        {
            AiStatusText = "Không có ảnh đang chờ. Chọn ảnh lỗi hoặc đã dừng để thử lại.";
            return Task.CompletedTask;
        }
        string outputDirectory = OutputDirectory;
        bool saveInSourceFolder = SaveInSourceFolder;
        return RunAiOperationAsync("Nâng cấp ảnh", async token =>
        {
            OpenAiProgress();
            int completed = 0;
            int failed = 0;
            foreach (var job in jobs)
            {
                token.ThrowIfCancellationRequested();
                job.Status = ImageConversionStatus.Converting;
                job.Progress = 0;
                job.StatusText = "Đang chuẩn bị…";
                int index = completed + failed;
                AiActiveFile = $"{index + 1}/{jobs.Count} · {job.FileName}";
                IProgress<(double Value, string Message)> progress = new Progress<(double Value, string Message)>(update =>
                {
                    job.Progress = update.Value;
                    job.StatusText = update.Message;
                    AiProgress = (100d * index + update.Value) / jobs.Count;
                    AiStatusText = $"{index + 1}/{jobs.Count} · {update.Message}";
                });
                try
                {
                    string directory = ResolveFileOutputDirectory(job.FilePath, outputDirectory, saveInSourceFolder);
                    job.OutputFilePath = await Task.Run(() => _aiImageService.ConvertAsync(job, directory,
                        (value, message) => progress.Report((value, message)), token), token);
                    job.Status = ImageConversionStatus.Completed;
                    job.StatusText = "Hoàn tất";
                    completed++;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    job.Status = ImageConversionStatus.Cancelled;
                    job.StatusText = "Đã dừng";
                    throw;
                }
                catch (Exception ex)
                {
                    job.Status = ImageConversionStatus.Failed;
                    job.StatusText = ex.GetBaseException().Message;
                    AppLogService.Write("AI", $"Không thể nâng cấp '{job.FilePath}'.", ex);
                    failed++;
                }
                if (job.Status == ImageConversionStatus.Completed) job.Progress = 100;
                AiProgress = 100d * (completed + failed) / jobs.Count;
            }
            AiStatusText = $"Đã xử lý {jobs.Count} ảnh · {completed} thành công · {failed} lỗi.";
        });
    }

    [RelayCommand]
    private void StopAiOperation() => _aiOperation?.Cancel();

    [RelayCommand]
    private void OpenAiOutput()
    {
        if (SelectedAiJob?.OutputFilePath is not { } output || !File.Exists(output))
        {
            OpenOutputFolder();
            return;
        }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{output}\"") { UseShellExecute = true }); }
        catch (Exception ex) { AiStatusText = $"Không thể mở thư mục đầu ra. {ex.GetBaseException().Message}"; }
    }

    private async Task RunAiOperationAsync(string operation, Func<CancellationToken, Task> action)
    {
        if (IsAiBusy) return;
        using var cancellation = new CancellationTokenSource();
        _aiOperation = cancellation;
        AiOperationTitle = operation;
        AiActiveFile = null;
        IsAiBusy = true;
        AiProgress = 0;
        try { await action(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { AiStatusText = "Đã dừng tác vụ AI."; }
        catch (Exception ex)
        {
            AiStatusText = $"{operation} thất bại. {ex.GetBaseException().Message}";
            AppLogService.Write("AI", $"{operation} thất bại.", ex);
        }
        finally
        {
            _aiOperation = null;
            IsAiBusy = false;
        }
    }

    private AiImageSettings CurrentAiSettings() => new(SelectedAiPreset, SelectedAiScale, SelectedAiFormat);

    private void ClearAiPreview()
    {
        AiPreviewBefore = null;
        AiPreviewAfter = null;
        AiPreviewCaption = null;
    }
}
