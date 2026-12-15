using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.Helpers;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    private readonly AudioEditService _audioEditService = new();
    private AudioPlayerService? _trimPlayerService;

    // --- SHARED STUDIO PROPERTIES ---
    [ObservableProperty] private bool _isAudioCutMode = true;
    [ObservableProperty] private OutputAudioFormat _audioEditFormat = OutputAudioFormat.MP3;
    [ObservableProperty] private string _audioEditBitrate = "320k";
    [ObservableProperty] private bool _isAudioEditing;
    [ObservableProperty] private double _audioEditProgress;
    [ObservableProperty] private string _audioEditStatus = "Chọn chế độ Cắt hoặc Ghép để bắt đầu.";

    public bool IsAudioMergeMode => !IsAudioCutMode;
    public IReadOnlyList<OutputAudioFormat> AvailableAudioEditFormats { get; } = new[]
    {
        OutputAudioFormat.MP3,
        OutputAudioFormat.FLAC,
        OutputAudioFormat.WAV,
        OutputAudioFormat.AAC,
        OutputAudioFormat.OPUS
    };
    public IReadOnlyList<string> AvailableAudioEditBitrates { get; } = new[] { "320k", "256k", "192k", "128k" };
    public IReadOnlyList<double> AvailableFadeOptions { get; } = new[] { 0.0, 0.5, 1.0, 2.0, 3.0, 5.0 };
    public IReadOnlyList<double> AvailableGapOptions { get; } = new[] { 0.5, 1.0, 1.5, 2.0, 3.0 };

    [RelayCommand]
    public void SelectAudioCutMode()
    {
        IsAudioCutMode = true;
        OnPropertyChanged(nameof(IsAudioMergeMode));
        AudioEditStatus = HasTrimFile ? $"Đang mở file: {TrimSegment!.FileName}" : "Chọn một file audio để cắt & tỉa.";
    }

    [RelayCommand]
    public void SelectAudioMergeMode()
    {
        IsAudioCutMode = false;
        OnPropertyChanged(nameof(IsAudioMergeMode));
        UpdateMergeSummary();
    }

    // =========================================================================
    // 1. CHẾ ĐỘ 1: CẮT & TỈA AUDIO (AUDIO CUTTER / TRIMMER)
    // =========================================================================
    [ObservableProperty] private AudioEditSegment? _trimSegment;
    [ObservableProperty] private string? _trimWaveformPath;
    [ObservableProperty] private bool _trimIsGeneratingWave;
    [ObservableProperty] private bool _isTrimPlaying;
    [ObservableProperty] private double _trimPlayheadSeconds;
    [ObservableProperty] private double _trimStartSeconds;
    [ObservableProperty] private double _trimEndSeconds;
    [ObservableProperty] private double _trimFadeInSeconds = 0;
    [ObservableProperty] private double _trimFadeOutSeconds = 0;
    [ObservableProperty] private bool _trimLoopSelection;
    /// <summary>Khi có giá trị, player tự dừng (hoặc lặp nếu bật Lặp) khi kim phát chạm mốc này.</summary>
    private double? _playStopAtSeconds;
    private bool _playingSelection;
    private const double EdgePreviewSeconds = 3.0;

    public bool HasTrimFile => TrimSegment != null && !string.IsNullOrWhiteSpace(TrimSegment.FilePath);
    public double TrimSourceDurationSeconds => TrimSegment?.SourceDuration.TotalSeconds ?? 0;
    public double TrimSelectionDuration => Math.Max(0, TrimEndSeconds - TrimStartSeconds);
    public string TrimSourceDurationFormatted => TrimSegment?.SourceDurationFormatted ?? "00:00";
    public string TrimPlayheadFormatted => TrimTimeHelper.Format(TrimPlayheadSeconds);
    public string TrimStartFormatted => TrimTimeHelper.Format(TrimStartSeconds);
    public string TrimEndFormatted => TrimTimeHelper.Format(TrimEndSeconds);
    public string TrimSelectionDurationFormatted => TrimTimeHelper.Format(TrimSelectionDuration);

    /// <summary>Ô nhập thời gian trực tiếp (mm:ss.fff). Giá trị sai sẽ bị bỏ qua và ô tự trả về giá trị cũ.</summary>
    public string TrimStartInput
    {
        get => TrimStartFormatted;
        set
        {
            if (HasTrimFile && TrimTimeHelper.TryParse(value, out double sec))
                TrimStartSeconds = Math.Clamp(sec, 0, Math.Max(0, TrimEndSeconds - 0.1));
            OnPropertyChanged();
        }
    }

    public string TrimEndInput
    {
        get => TrimEndFormatted;
        set
        {
            if (HasTrimFile && TrimTimeHelper.TryParse(value, out double sec))
                TrimEndSeconds = Math.Clamp(sec, Math.Min(TrimSourceDurationSeconds, TrimStartSeconds + 0.1), TrimSourceDurationSeconds);
            OnPropertyChanged();
        }
    }

    // Kéo tay IN/OUT trên waveform, nhập tay hay bấm nút đều đi qua đây nên giao diện luôn đồng bộ.
    partial void OnTrimStartSecondsChanged(double value) { NotifyTrimCalculations(); }
    partial void OnTrimEndSecondsChanged(double value) { NotifyTrimCalculations(); }

    private void EnsureTrimPlayerInitialized()
    {
        if (_trimPlayerService != null) return;
        _trimPlayerService = new AudioPlayerService();
        _trimPlayerService.PositionChanged += (s, pos) =>
        {
            TrimPlayheadSeconds = pos.TotalSeconds;
            OnPropertyChanged(nameof(TrimPlayheadFormatted));

            if (_playStopAtSeconds is double stopAt && TrimPlayheadSeconds >= stopAt)
            {
                if (_playingSelection && TrimLoopSelection)
                {
                    _trimPlayerService?.Play(TrimSegment!.FilePath, TimeSpan.FromSeconds(TrimStartSeconds));
                }
                else
                {
                    _playStopAtSeconds = null;
                    _playingSelection = false;
                    PauseTrimAudio();
                }
            }
        };
        _trimPlayerService.PlaybackStateChanged += (s, isPlaying) =>
        {
            IsTrimPlaying = isPlaying;
        };
        _trimPlayerService.MediaEnded += (s, e) =>
        {
            IsTrimPlaying = false;
            TrimPlayheadSeconds = 0;
            OnPropertyChanged(nameof(TrimPlayheadFormatted));
        };
    }

    [RelayCommand]
    public async Task OpenTrimFileDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp âm thanh cần cắt",
            Filter = "Audio Files|*.flac;*.wav;*.mp3;*.m4a;*.aac;*.ogg;*.opus;*.wma|All Files|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        await LoadTrimAudioFileAsync(dialog.FileName);
    }

    public async Task LoadTrimAudioFileAsync(string filePath)
    {
        if (!File.Exists(filePath)) return;
        EnsureTrimPlayerInitialized();
        _trimPlayerService?.Stop();

        var meta = await _metadataService.ReadMetadataAsync(filePath);
        double duration = meta?.Duration.TotalSeconds ?? 0;
        if (duration <= 0)
        {
            _dialogs.Warning("Không thể đọc thời lượng của tệp âm thanh này.", "Cắt Audio");
            return;
        }

        var segment = new AudioEditSegment
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta.Title : Path.GetFileNameWithoutExtension(filePath),
            Artist = meta?.Artist ?? "Không rõ nghệ sĩ",
            SourceDuration = TimeSpan.FromSeconds(duration),
            SampleRate = meta?.SampleRate ?? 0,
            BitsPerSample = meta?.BitsPerSample ?? 0,
            Channels = meta?.Channels ?? 0,
            StartSeconds = 0,
            EndSeconds = duration
        };

        TrimSegment = segment;
        TrimStartSeconds = 0;
        TrimEndSeconds = duration;
        TrimPlayheadSeconds = 0;
        TrimFadeInSeconds = 0;
        TrimFadeOutSeconds = 0;
        _playStopAtSeconds = null;
        _playingSelection = false;

        NotifyTrimCalculations();
        OnPropertyChanged(nameof(HasTrimFile));
        OnPropertyChanged(nameof(TrimSourceDurationSeconds));
        OnPropertyChanged(nameof(TrimSourceDurationFormatted));

        AudioEditStatus = $"Đã nạp: {segment.FileName} ({TrimSourceDurationFormatted})";

        // Generate waveform
        TrimIsGeneratingWave = true;
        TrimWaveformPath = await _waveformService.GenerateWaveformImageAsync(filePath, width: 900, height: 140, hexColor: "#00F5FF");
        TrimIsGeneratingWave = false;
    }

    private void NotifyTrimCalculations()
    {
        OnPropertyChanged(nameof(TrimSelectionDuration));
        OnPropertyChanged(nameof(TrimStartFormatted));
        OnPropertyChanged(nameof(TrimEndFormatted));
        OnPropertyChanged(nameof(TrimSelectionDurationFormatted));
        OnPropertyChanged(nameof(TrimStartInput));
        OnPropertyChanged(nameof(TrimEndInput));
    }

    [RelayCommand]
    public void TogglePlayPauseTrim()
    {
        if (!HasTrimFile) return;
        EnsureTrimPlayerInitialized();
        if (IsTrimPlaying)
        {
            _trimPlayerService?.Pause();
        }
        else
        {
            _playStopAtSeconds = null;
            _playingSelection = false;
            _trimPlayerService?.Play(TrimSegment!.FilePath, TimeSpan.FromSeconds(TrimPlayheadSeconds));
        }
    }

    [RelayCommand]
    public void StopTrimAudio()
    {
        EnsureTrimPlayerInitialized();
        _playStopAtSeconds = null;
        _playingSelection = false;
        _trimPlayerService?.Stop();
        TrimPlayheadSeconds = TrimStartSeconds;
        OnPropertyChanged(nameof(TrimPlayheadFormatted));
    }

    [RelayCommand]
    public void PlayTrimSelection()
    {
        if (!HasTrimFile) return;
        EnsureTrimPlayerInitialized();
        _playingSelection = true;
        _playStopAtSeconds = TrimEndSeconds;
        TrimPlayheadSeconds = TrimStartSeconds;
        OnPropertyChanged(nameof(TrimPlayheadFormatted));
        _trimPlayerService?.Play(TrimSegment!.FilePath, TimeSpan.FromSeconds(TrimStartSeconds));
    }

    /// <summary>Nghe thử 3 giây quanh điểm cắt: "start" = ngay sau điểm đầu, "end" = ngay trước điểm cuối.</summary>
    [RelayCommand]
    public void PreviewTrimEdge(string which)
    {
        if (!HasTrimFile) return;
        EnsureTrimPlayerInitialized();
        double from, to;
        if (which == "end")
        {
            to = TrimEndSeconds;
            from = Math.Max(TrimStartSeconds, to - EdgePreviewSeconds);
        }
        else
        {
            from = TrimStartSeconds;
            to = Math.Min(TrimEndSeconds, from + EdgePreviewSeconds);
        }
        _playingSelection = false;
        _playStopAtSeconds = to;
        TrimPlayheadSeconds = from;
        OnPropertyChanged(nameof(TrimPlayheadFormatted));
        _trimPlayerService?.Play(TrimSegment!.FilePath, TimeSpan.FromSeconds(from));
    }

    /// <summary>Tua tương đối (dùng cho phím mũi tên).</summary>
    public void SeekTrimBy(double deltaSeconds) => SeekTrimTo(TrimPlayheadSeconds + deltaSeconds);

    [RelayCommand]
    public void SeekTrimToStart() => SeekTrimTo(TrimStartSeconds);

    [RelayCommand]
    public void PauseTrimAudio()
    {
        _trimPlayerService?.Pause();
    }

    [RelayCommand]
    public void SeekTrimTo(double seconds)
    {
        if (!HasTrimFile) return;
        EnsureTrimPlayerInitialized();
        seconds = Math.Clamp(seconds, 0, TrimSourceDurationSeconds);
        if (_playStopAtSeconds is double stopAt && seconds >= stopAt)
        {
            _playStopAtSeconds = null;
            _playingSelection = false;
        }
        TrimPlayheadSeconds = seconds;
        OnPropertyChanged(nameof(TrimPlayheadFormatted));
        if (IsTrimPlaying)
        {
            _trimPlayerService?.Play(TrimSegment!.FilePath, TimeSpan.FromSeconds(seconds));
        }
    }

    [RelayCommand]
    public void SetTrimStartCurrent()
    {
        if (!HasTrimFile) return;
        double newStart = Math.Min(TrimPlayheadSeconds, TrimEndSeconds - 0.1);
        TrimStartSeconds = Math.Max(0, newStart);
        NotifyTrimCalculations();
    }

    [RelayCommand]
    public void SetTrimEndCurrent()
    {
        if (!HasTrimFile) return;
        double newEnd = Math.Max(TrimPlayheadSeconds, TrimStartSeconds + 0.1);
        TrimEndSeconds = Math.Min(TrimSourceDurationSeconds, newEnd);
        NotifyTrimCalculations();
    }

    [RelayCommand]
    public void AdjustTrimStart(string deltaStr)
    {
        if (!HasTrimFile || !double.TryParse(deltaStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double delta) || !double.IsFinite(delta)) return;
        double newStart = Math.Clamp(TrimStartSeconds + delta, 0, Math.Max(0, TrimEndSeconds - 0.1));
        TrimStartSeconds = newStart;
        NotifyTrimCalculations();
    }

    [RelayCommand]
    public void AdjustTrimEnd(string deltaStr)
    {
        if (!HasTrimFile || !double.TryParse(deltaStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double delta) || !double.IsFinite(delta)) return;
        double minimum = Math.Min(TrimStartSeconds + 0.1, TrimSourceDurationSeconds);
        double newEnd = Math.Clamp(TrimEndSeconds + delta, minimum, TrimSourceDurationSeconds);
        TrimEndSeconds = newEnd;
        NotifyTrimCalculations();
    }

    [RelayCommand]
    public void ResetTrimPoints()
    {
        if (!HasTrimFile) return;
        TrimStartSeconds = 0;
        TrimEndSeconds = TrimSourceDurationSeconds;
        TrimFadeInSeconds = 0;
        TrimFadeOutSeconds = 0;
        NotifyTrimCalculations();
    }

    [RelayCommand]
    public async Task ExportTrimAudio()
    {
        if (!HasTrimFile || IsAudioEditing) return;
        if (TrimSelectionDuration <= 0)
        {
            _dialogs.Warning("Thời lượng đoạn cắt phải lớn hơn 0.", "Cắt Audio");
            return;
        }

        long estimatedBytes = EstimateAudioOutputBytes(TrimSelectionDuration, AudioEditFormat, AudioEditBitrate,
            (int)(TrimSegment!.SampleRate > 0 ? TrimSegment.SampleRate : 44100),
            TrimSegment.Channels, TrimSegment.BitsPerSample);
        string directory = ResolveFileOutputDirectory(TrimSegment!.FilePath, OutputDirectory, SaveInSourceFolder);
        if (!TryCheckOutputSpace(directory, estimatedBytes, out string spaceError))
        {
            AudioEditStatus = spaceError;
            _dialogs.Warning(spaceError, "Kiểm tra dung lượng");
            return;
        }

        IsAudioEditing = true;
        AudioEditProgress = 0;
        AudioEditStatus = "Đang cắt và xuất tệp âm thanh...";
        _audioEditOperationCts?.Cancel();
        _audioEditOperationCts?.Dispose();
        _audioEditOperationCts = new CancellationTokenSource();

        try
        {
            string output = await _audioEditService.TrimAsync(
                TrimSegment!.FilePath,
                TrimStartSeconds,
                TrimEndSeconds,
                TrimFadeInSeconds,
                TrimFadeOutSeconds,
                AudioEditFormat,
                AudioEditBitrate,
                directory,
                _audioEditOperationCts.Token,
                new Progress<double>(p => AudioEditProgress = p),
                AudioEditNoiseReduction);

            AudioEditStatus = $"Xuất file thành công: {Path.GetFileName(output)}";
            _dialogs.Info($"Đã xuất đoạn cắt thành công:\n{output}", "Cắt Audio Hoàn Tất");
        }
        catch (OperationCanceledException)
        {
            AudioEditStatus = "Đã dừng xuất audio.";
        }
        catch (Exception ex)
        {
            AudioEditStatus = $"Lỗi: {ex.Message}";
            _dialogs.Warning(AudioEditStatus, "Lỗi Cắt Audio");
        }
        finally
        {
            IsAudioEditing = false;
        }
    }

    // --- Noise reduction & split by silence (tape / vinyl digitising) ---
    public IReadOnlyList<NoiseReductionLevel> AvailableNoiseReductionLevels { get; } = Enum.GetValues<NoiseReductionLevel>();
    public IReadOnlyList<double> AvailableSilenceThresholds { get; } = [-30, -35, -40, -45, -50, -60];
    [ObservableProperty] private NoiseReductionLevel _audioEditNoiseReduction = NoiseReductionLevel.Off;
    [ObservableProperty] private double _splitSilenceThresholdDb = -40;
    [ObservableProperty] private double _splitMinSilenceSeconds = 2;
    [ObservableProperty] private double _splitMinTrackSeconds = 30;

    [RelayCommand]
    public async Task SplitTrimFileBySilence()
    {
        if (!HasTrimFile || IsAudioEditing || TrimSegment is null) return;
        double total = TrimSegment.SourceDuration.TotalSeconds;
        if (total <= 0)
        {
            _dialogs.Warning("Không xác định được thời lượng tệp.", "Tách theo khoảng lặng");
            return;
        }

        string directory = ResolveFileOutputDirectory(TrimSegment.FilePath, OutputDirectory, SaveInSourceFolder);
        long estimatedBytes = EstimateAudioOutputBytes(total, AudioEditFormat, AudioEditBitrate,
            TrimSegment.SampleRate > 0 ? TrimSegment.SampleRate : 44100, TrimSegment.Channels, TrimSegment.BitsPerSample);
        if (!TryCheckOutputSpace(directory, estimatedBytes, out string spaceError))
        {
            AudioEditStatus = spaceError;
            _dialogs.Warning(spaceError, "Kiểm tra dung lượng");
            return;
        }

        IsAudioEditing = true;
        AudioEditProgress = 0;
        AudioEditStatus = "Đang dò khoảng lặng và tách bài...";
        _audioEditOperationCts?.Cancel();
        _audioEditOperationCts?.Dispose();
        _audioEditOperationCts = new CancellationTokenSource();
        try
        {
            var options = new AudioEditService.SilenceSplitOptions(SplitSilenceThresholdDb,
                Math.Clamp(SplitMinSilenceSeconds, 0.3, 30), Math.Clamp(SplitMinTrackSeconds, 1, 1800));
            var outputs = await _audioEditService.SplitBySilenceAsync(TrimSegment.FilePath, total, options,
                AudioEditFormat, AudioEditBitrate, directory, AudioEditNoiseReduction, _audioEditOperationCts.Token,
                new Progress<double>(p => AudioEditProgress = p));
            AudioEditStatus = $"Đã tách thành {outputs.Count} bài.";
            _dialogs.Info($"Đã tách thành {outputs.Count} bài vào:\n{directory}\n\nNếu bị tách sai: tăng 'Im lặng tối thiểu' hoặc hạ ngưỡng (ví dụ -50 dB).",
                "Tách theo khoảng lặng");
        }
        catch (OperationCanceledException)
        {
            AudioEditStatus = "Đã dừng tách bài.";
        }
        catch (Exception ex)
        {
            AudioEditStatus = $"Lỗi: {ex.Message}";
            _dialogs.Warning(AudioEditStatus, "Tách theo khoảng lặng");
        }
        finally
        {
            IsAudioEditing = false;
        }
    }

    // =========================================================================
    // 2. CHẾ ĐỘ 2: GHÉP NỐI NHIỀU AUDIO (AUDIO MERGER / JOINER)
    // =========================================================================
    [ObservableProperty] private ObservableCollection<AudioEditSegment> _mergeSegments = new();
    [ObservableProperty] private AudioMergeTransitionMode _mergeTransition = AudioMergeTransitionMode.Direct;
    [ObservableProperty] private double _mergeSilenceGapSeconds = 1.0;
    [ObservableProperty] private bool _normalizeMergeLoudness;
    [ObservableProperty] private AudioEditSegment? _selectedMergeSegment;

    public bool HasMergeSegments => MergeSegments.Count > 0;
    public double TotalMergeSeconds => MergeSegments.Sum(s => s.DurationSeconds) +
        (MergeTransition == AudioMergeTransitionMode.SilenceGap && MergeSegments.Count > 1
            ? (MergeSegments.Count - 1) * MergeSilenceGapSeconds
            : 0);
    public string TotalMergeDurationFormatted => TimeSpan.FromSeconds(TotalMergeSeconds).ToString(@"hh\:mm\:ss");
    public int TotalMergeCount => MergeSegments.Count;

    [RelayCommand]
    public async Task AddMergeFiles()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Chọn các tệp âm thanh cần ghép nối",
            Filter = "Audio Files|*.flac;*.wav;*.mp3;*.m4a;*.aac;*.ogg;*.opus;*.wma|All Files|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        await AddMergePathsAsync(dialog.FileNames);
    }

    [RelayCommand]
    public async Task AddMergeFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục chứa nhạc cần ghép nối" };
        if (dialog.ShowDialog() != true) return;
        var files = Directory.EnumerateFiles(dialog.FolderName, "*.*", SearchOption.TopDirectoryOnly);
        await AddMergePathsAsync(files);
    }

    public async Task AddMergePathsAsync(IEnumerable<string> paths)
    {
        var files = paths.Where(path => File.Exists(path) && AudioMetadataService.IsAudioExtension(Path.GetExtension(path)));

        foreach (var path in files)
        {
            var meta = await _metadataService.ReadMetadataAsync(path);
            double duration = meta?.Duration.TotalSeconds ?? 0;
            if (duration <= 0) continue;

            var seg = new AudioEditSegment
            {
                DisplayIndex = MergeSegments.Count + 1,
                FilePath = path,
                FileName = Path.GetFileName(path),
                Title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta.Title : Path.GetFileNameWithoutExtension(path),
                Artist = meta?.Artist ?? "Không rõ nghệ sĩ",
                SourceDuration = TimeSpan.FromSeconds(duration),
                SampleRate = meta?.SampleRate ?? 0,
                BitsPerSample = meta?.BitsPerSample ?? 0,
                Channels = meta?.Channels ?? 0,
                StartSeconds = 0,
                EndSeconds = duration
            };
            MergeSegments.Add(seg);
        }
        ReindexMergeSegments();
        UpdateMergeSummary();
    }

    [RelayCommand]
    public void RemoveMergeSegment(AudioEditSegment? segment)
    {
        if (segment == null) return;
        MergeSegments.Remove(segment);
        ReindexMergeSegments();
        UpdateMergeSummary();
    }

    [RelayCommand]
    public void ClearMergeSegments()
    {
        if (IsAudioEditing) return;
        MergeSegments.Clear();
        UpdateMergeSummary();
    }

    [RelayCommand]
    public void MoveMergeSegmentUp(AudioEditSegment? segment)
    {
        if (segment == null) return;
        int idx = MergeSegments.IndexOf(segment);
        if (idx > 0)
        {
            MergeSegments.Move(idx, idx - 1);
            ReindexMergeSegments();
            UpdateMergeSummary();
        }
    }

    [RelayCommand]
    public void MoveMergeSegmentDown(AudioEditSegment? segment)
    {
        if (segment == null) return;
        int idx = MergeSegments.IndexOf(segment);
        if (idx >= 0 && idx < MergeSegments.Count - 1)
        {
            MergeSegments.Move(idx, idx + 1);
            ReindexMergeSegments();
            UpdateMergeSummary();
        }
    }

    public void MoveAudioEditSegment(AudioEditSegment source, AudioEditSegment target)
    {
        int from = MergeSegments.IndexOf(source);
        int to = MergeSegments.IndexOf(target);
        if (from >= 0 && to >= 0 && from != to)
        {
            MergeSegments.Move(from, to);
            ReindexMergeSegments();
            UpdateMergeSummary();
        }
    }

    private void ReindexMergeSegments()
    {
        for (int i = 0; i < MergeSegments.Count; i++)
        {
            MergeSegments[i].DisplayIndex = i + 1;
        }
    }

    private void UpdateMergeSummary()
    {
        OnPropertyChanged(nameof(HasMergeSegments));
        OnPropertyChanged(nameof(TotalMergeCount));
        OnPropertyChanged(nameof(TotalMergeSeconds));
        OnPropertyChanged(nameof(TotalMergeDurationFormatted));
        if (!IsAudioEditing)
        {
            AudioEditStatus = MergeSegments.Count == 0
                ? "Thêm các file audio để ghép nối."
                : $"{MergeSegments.Count} bài hát • Tổng thời lượng: {TotalMergeDurationFormatted}";
        }
    }

    [RelayCommand]
    public async Task RenderAudioMerge()
    {
        if (IsAudioEditing || MergeSegments.Count == 0) return;
        long estimatedBytes = EstimateAudioOutputBytes(TotalMergeSeconds, AudioEditFormat, AudioEditBitrate,
            MergeSegments.Max(s => Math.Max(s.SampleRate, 44100)),
            MergeSegments.Max(s => Math.Max(s.Channels, 1)), MergeSegments.Max(s => Math.Max(s.BitsPerSample, 16)));
        string directory = ResolveFileOutputDirectory(MergeSegments[0].FilePath, OutputDirectory, SaveInSourceFolder);
        if (!TryCheckOutputSpace(directory, estimatedBytes, out string spaceError))
        {
            AudioEditStatus = spaceError;
            _dialogs.Warning(spaceError, "Kiểm tra dung lượng");
            return;
        }
        IsAudioEditing = true;
        AudioEditProgress = 0;
        AudioEditStatus = $"Đang ghép {MergeSegments.Count} tệp âm thanh...";
        _audioEditOperationCts?.Cancel();
        _audioEditOperationCts?.Dispose();
        _audioEditOperationCts = new CancellationTokenSource();

        try
        {
            string output = await _audioEditService.RenderAsync(
                MergeSegments.ToList(),
                AudioEditFormat,
                AudioEditBitrate,
                directory,
                _audioEditOperationCts.Token,
                new Progress<double>(p => AudioEditProgress = p),
                MergeTransition,
                MergeSilenceGapSeconds,
                NormalizeMergeLoudness);

            AudioEditStatus = $"Ghép nối hoàn tất: {Path.GetFileName(output)}";
            _dialogs.Info($"Đã ghép {MergeSegments.Count} tệp âm thanh thành công:\n{output}", "Ghép Audio Hoàn Tất");
        }
        catch (OperationCanceledException)
        {
            AudioEditStatus = "Đã dừng ghép nối audio.";
        }
        catch (Exception ex)
        {
            AudioEditStatus = $"Lỗi: {ex.Message}";
            _dialogs.Warning(AudioEditStatus, "Lỗi Ghép Audio");
        }
        finally
        {
            IsAudioEditing = false;
        }
    }

    private AudioEditSegment? GetAudioEditSource() => IsAudioCutMode ? TrimSegment : MergeSegments.FirstOrDefault();

    [RelayCommand]
    public void CancelAudioEdit()
    {
        if (!IsAudioEditing) return;
        try { _audioEditOperationCts?.Cancel(); } catch { }
        AudioEditStatus = "Đang dừng xử lý audio...";
    }

    /// <summary>Điểm vào chung cho nút tác vụ ở thanh đáy, tự chọn Cắt hoặc Ghép.</summary>
    [RelayCommand]
    public Task RenderActiveAudioEdit() => IsAudioCutMode ? ExportTrimAudio() : RenderAudioMerge();
}
