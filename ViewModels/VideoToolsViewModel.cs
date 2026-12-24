using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>One row of the merge list; length and shape are filled in once the file has been probed.</summary>
public sealed partial class MergeVideo(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);

    [ObservableProperty] private int _number;
    [ObservableProperty] private string _detail = "Đang đọc thông tin…";
    /// <summary>True while a dragged row is hovering over this one.</summary>
    [ObservableProperty] private bool _isDropTarget;
    internal MediaProbeResult? Probe { get; set; }
}

/// <summary>What the video tools need from the main window.</summary>
internal interface IVideoToolsHost
{
    IDialogService Dialogs { get; }

    /// <summary>Folder for the output of this source, from the current save settings.</summary>
    string ResolveOutputDirectory(string sourcePath);

    /// <summary>A copy, so later preset changes do not reach a running job.</summary>
    ConversionPreset CloneCurrentSettings();

    void ReportFailure();
}

/// <summary>The "video tools" window: cut a video, export a GIF, join videos.</summary>
public sealed partial class VideoToolsViewModel : ObservableObject
{
    private const string VideoToolsTitle = "Công cụ video";
    private const string VideoFileFilter = "Video|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.ts;*.m2ts;*.wmv|Tất cả tệp|*.*";
    private readonly IVideoToolsHost _host;
    private CancellationTokenSource? _videoToolCts;

    internal VideoToolsViewModel(IVideoToolsHost host) => _host = host;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoToolFile), nameof(VideoToolFileName))]
    private string? _videoToolFile;

    [ObservableProperty] private double _videoToolDurationSeconds;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(VideoSelectionText))] private double _videoMarkInSeconds;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(VideoSelectionText))] private double _videoMarkOutSeconds;
    [ObservableProperty] private bool _isVideoToolBusy;
    [ObservableProperty] private double _videoToolProgress;
    [ObservableProperty] private string _videoToolStatus = string.Empty;
    [ObservableProperty] private int _gifWidth = GifExportService.DefaultWidth;
    [ObservableProperty] private int _gifFps = GifExportService.DefaultFps;

    public ObservableCollection<MergeVideo> MergeVideos { get; } = [];
    public bool HasVideoToolFile => !string.IsNullOrWhiteSpace(VideoToolFile);
    public string VideoToolFileName => HasVideoToolFile ? Path.GetFileName(VideoToolFile!) : "Chưa mở video";
    public string VideoSelectionText =>
        $"Đoạn chọn: {Clock(VideoMarkInSeconds)} → {Clock(VideoMarkOutSeconds)} (dài {Clock(Math.Max(0, VideoMarkOutSeconds - VideoMarkInSeconds))})";

    private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss\.f");

    // Moving one mark past the other drags it along, so the selection is never inside out.
    partial void OnVideoMarkInSecondsChanged(double value)
    {
        if (value > VideoMarkOutSeconds) VideoMarkOutSeconds = value;
    }

    partial void OnVideoMarkOutSecondsChanged(double value)
    {
        if (value < VideoMarkInSeconds) VideoMarkInSeconds = value;
    }

    [RelayCommand]
    public async Task ChooseVideoToolFile()
    {
        var dialog = new OpenFileDialog { Title = "Mở video cần cắt", Filter = VideoFileFilter };
        if (dialog.ShowDialog() == true) await OpenVideoToolFileAsync(dialog.FileName);
    }

    public async Task OpenVideoToolFileAsync(string path)
    {
        var probe = await FfprobeService.ProbeAsync(path);
        if (probe is null || !probe.HasVideo || probe.Duration <= TimeSpan.Zero)
        {
            _host.Dialogs.Warning($"Không đọc được video “{Path.GetFileName(path)}”.", VideoToolsTitle);
            return;
        }
        // Length and marks first: the window reacts to the file change and reads them.
        VideoToolDurationSeconds = probe.Duration.TotalSeconds;
        VideoMarkInSeconds = 0;
        VideoMarkOutSeconds = probe.Duration.TotalSeconds;
        VideoToolFile = path;
        VideoToolStatus = string.Empty;
    }

    [RelayCommand]
    public Task TrimVideoFast() => TrimSelectionAsync(VideoTrimMode.FastCopy);

    [RelayCommand]
    public Task TrimVideoPrecise() => TrimSelectionAsync(VideoTrimMode.Precise);

    private Task TrimSelectionAsync(VideoTrimMode mode)
    {
        if (VideoToolFile is not { } file) return Task.CompletedTask;
        var start = TimeSpan.FromSeconds(VideoMarkInSeconds);
        var end = TimeSpan.FromSeconds(VideoMarkOutSeconds);
        string directory = _host.ResolveOutputDirectory(file);
        return RunVideoToolAsync("Đang cắt video…",
            (progress, token) => new VideoEditService().TrimAsync(file, start, end, mode, directory, progress, token));
    }

    [RelayCommand]
    public Task ExportGif()
    {
        if (VideoToolFile is not { } file) return Task.CompletedTask;
        var start = TimeSpan.FromSeconds(VideoMarkInSeconds);
        var length = TimeSpan.FromSeconds(VideoMarkOutSeconds - VideoMarkInSeconds);
        int width = GifWidth, fps = GifFps;
        string directory = _host.ResolveOutputDirectory(file);
        return RunVideoToolAsync("Đang tạo GIF…",
            (progress, token) => new GifExportService().ExportAsync(file, start, length, width, fps, directory, progress, token));
    }

    [RelayCommand]
    public void ChooseMergeVideos()
    {
        var dialog = new OpenFileDialog { Title = "Chọn video cần ghép", Filter = VideoFileFilter, Multiselect = true };
        if (dialog.ShowDialog() == true) AddMergeVideos(dialog.FileNames);
    }

    [ObservableProperty] private string _mergeSummaryText = "Thêm ít nhất hai video để ghép.";

    public void AddMergeVideos(IEnumerable<string> paths)
    {
        var added = new List<MergeVideo>();
        foreach (string path in paths.Where(p => AudioMetadataService.IsVideoExtension(Path.GetExtension(p).ToLowerInvariant())))
        {
            var video = new MergeVideo(path);
            MergeVideos.Add(video);
            added.Add(video);
        }
        RenumberMergeVideos();
        _ = ProbeMergeVideosAsync(added);
    }

    private void RenumberMergeVideos()
    {
        for (int i = 0; i < MergeVideos.Count; i++) MergeVideos[i].Number = i + 1;
        RefreshMergeSummary();
    }

    private void RefreshMergeSummary()
    {
        var probes = MergeVideos.Select(v => v.Probe).ToList();
        MergeSummaryText = probes.Count >= 2 && probes.Any(p => p is null)
            ? $"{probes.Count} video. Đang đọc thông tin…"
            : MergeSummary.Describe(probes.Select(p => p!).ToList()).Text;
    }

    private async Task ProbeMergeVideosAsync(IEnumerable<MergeVideo> videos)
    {
        foreach (var video in videos)
        {
            MediaProbeResult? probe = null;
            try { probe = await FfprobeService.ProbeAsync(video.Path); }
            catch (Exception ex) { AppLogService.Write("VideoTools", $"Không đọc được {video.Path}", ex); }
            video.Probe = probe;
            video.Detail = probe is { HasVideo: true }
                ? $"{probe.Duration:hh\\:mm\\:ss} • {probe.DisplayWidth}x{probe.DisplayHeight} • {(probe.Fps > 0 ? probe.Fps.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " fps • " : "")}{probe.VideoCodec}"
                : "Không đọc được video này";
            RefreshMergeSummary();
        }
    }

    [RelayCommand]
    public void RemoveMergeVideo(MergeVideo? video)
    {
        if (video is null || IsVideoToolBusy) return;
        MergeVideos.Remove(video);
        RenumberMergeVideos();
    }

    [RelayCommand]
    public void MoveMergeVideoUp(MergeVideo? video) => MoveMergeVideo(video, -1);

    [RelayCommand]
    public void MoveMergeVideoDown(MergeVideo? video) => MoveMergeVideo(video, 1);

    public void MoveMergeVideo(MergeVideo? video, int offset)
    {
        if (video is null || IsVideoToolBusy) return;
        int from = MergeVideos.IndexOf(video), to = from + offset;
        if (from >= 0 && to >= 0 && to < MergeVideos.Count)
        {
            MergeVideos.Move(from, to);
            RenumberMergeVideos();
        }
    }

    /// <summary>Drop: <paramref name="moved"/> takes the place of <paramref name="target"/>; null target sends it to the end.</summary>
    public void MoveMergeVideoTo(MergeVideo? moved, MergeVideo? target)
    {
        if (moved is null || IsVideoToolBusy) return;
        int from = MergeVideos.IndexOf(moved);
        int to = target is null ? MergeVideos.Count - 1 : MergeVideos.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        MergeVideos.Move(from, to);
        RenumberMergeVideos();
    }

    [RelayCommand]
    public Task MergeSelectedVideos()
    {
        var inputs = MergeVideos.Select(v => v.Path).ToList();
        if (inputs.Count < 2)
        {
            _host.Dialogs.Info("Hãy thêm ít nhất hai video.", VideoToolsTitle);
            return Task.CompletedTask;
        }
        var preset = _host.CloneCurrentSettings();
        string directory = _host.ResolveOutputDirectory(inputs[0]);
        return RunVideoToolAsync($"Đang ghép {inputs.Count} video…",
            (progress, token) => new VideoEditService().MergeAsync(inputs, preset, directory, progress, token));
    }

    [RelayCommand]
    public void CancelVideoTool() => _videoToolCts?.Cancel();

    private async Task RunVideoToolAsync(string status, Func<IProgress<double>, CancellationToken, Task<string>> work)
    {
        if (IsVideoToolBusy) return;
        _videoToolCts = new CancellationTokenSource();
        var token = _videoToolCts.Token;
        IsVideoToolBusy = true;
        VideoToolProgress = 0;
        VideoToolStatus = status;
        bool failed = false;
        try
        {
            var progress = new Progress<double>(value => VideoToolProgress = value);
            string output = await Task.Run(() => work(progress, token), token);
            VideoToolProgress = 100;
            VideoToolStatus = $"Đã tạo: {output}";
        }
        catch (OperationCanceledException)
        {
            VideoToolStatus = "Đã dừng.";
        }
        catch (Exception ex)
        {
            failed = true;
            AppLogService.Write("VideoTools", status, ex);
            VideoToolStatus = "Không hoàn tất được.";
            _host.Dialogs.Warning(ex.GetBaseException().Message, VideoToolsTitle);
        }
        finally
        {
            IsVideoToolBusy = false;
            if (failed) _host.ReportFailure();
            _videoToolCts.Dispose();
            _videoToolCts = null;
        }
    }
}
