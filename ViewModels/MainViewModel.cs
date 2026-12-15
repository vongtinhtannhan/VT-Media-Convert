using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IAudioMetadataService _metadataService;
    private readonly IAudioConverterService _converterService;
    private readonly IDiscRipService _discRipService;
    private readonly IDialogService _dialogs;
    private readonly DiscImageAudioService _discImageService = new();
    private readonly AudioPlayerService _audioPlayer = new();
    private readonly SubtitleService _subtitleService = new();
    private readonly AppUpdateService _appUpdateService = new();
    private readonly SpectralAnalyzerService _spectralAnalyzer = new();
    private readonly MidiTranscriptionService _midiTranscriptionService = new();
    private readonly GpuHardwareAccelerationService _gpuService = new();
    private readonly WaveformService _waveformService = new();
    private readonly ReplayGainService _replayGainService = new();
    private readonly WatchFolderService _watchFolderService = new();
    private readonly WatchFolderImportCoordinator _watchFolderImportCoordinator;
    private readonly ConversionQueueStore _conversionQueueStore;
    private readonly DispatcherTimer _queueSaveTimer;
    private readonly HashSet<AudioFileItem> _trackedQueueItems = new();
    private ConversionPreset? _observedCurrentSettings;
    private readonly object _queueLock = new();
    private CancellationTokenSource? _conversionCts;
    private CancellationTokenSource? _imageOperationCts;
    private CancellationTokenSource? _audioEditOperationCts;
    private CancellationTokenSource? _activeImportCts;
    private readonly SemaphoreSlim _importGate = new(1, 1);
    private readonly SemaphoreSlim _conversionBatchGate = new(1, 1);
    private readonly SemaphoreSlim _queueDispatchGate = new(1, 1);
    private bool _suppressSummaryUpdates;
    private bool _isRestoringQueue;
    private bool _disposed;
    private bool _settingsLoaded;

    // --- Built-in Mini Player State ---
    [ObservableProperty]
    private AudioFileItem? _currentPlayingItem;

    [ObservableProperty]
    private bool _isPlayerBarVisible;

    [ObservableProperty]
    private bool _isVideoPreviewOpen;

    [ObservableProperty]
    private bool _isMidiTranscriptionInProgress;

    [ObservableProperty]
    private string _midiTranscriptionStatus = "Media → MIDI";

    [ObservableProperty]
    private string _videoPreviewPath = string.Empty;

    [ObservableProperty]
    private bool _isPlayingAudio;

    [ObservableProperty]
    private double _playbackPositionSeconds;

    [ObservableProperty]
    private double _playbackDurationSeconds;

    [ObservableProperty]
    private string _playbackPositionFormatted = "00:00";

    [ObservableProperty]
    private string _playbackDurationFormatted = "00:00";

    [ObservableProperty]
    private double _playbackVolume = 0.8;

    [ObservableProperty]
    private bool _isComparingAB;

    [ObservableProperty]
    private string _comparisonModeText = "Bản Gốc";

    [ObservableProperty]
    private bool _canCompareAB;

    // --- Spectral Analyzer State ---
    [ObservableProperty]
    private bool _isAnalyzingSpectrum;

    [ObservableProperty]
    private bool _isSpectrogramModalOpen;

    [ObservableProperty]
    private AudioFileItem? _selectedSpectrumItem;

    [ObservableProperty]
    private string? _currentSpectrogramPath;

    [ObservableProperty]
    private string _spectrogramAnalysisSummary = string.Empty;

    [ObservableProperty]
    private bool _isSuspectedFakeInSpectrum;

    [ObservableProperty]
    private bool _isGeneratingSpectrogram;

    // --- GPU Hardware Acceleration State ---
    [ObservableProperty]
    private GpuHardwareCapabilities? _gpuCapabilities;

    [ObservableProperty]
    private string _gpuStatusBadge = "GPU: Đang kiểm tra...";

    // --- Studio Navigation Tabs (0: Audio, 1: Video & Extract, 2: Disc Rip, 3: Watch Folder) ---
    [ObservableProperty]
    private int _selectedStudioTab = 0;

    [ObservableProperty]
    private bool _isAudioTab = true;

    [ObservableProperty]
    private bool _isVideoTab = false;

    [ObservableProperty]
    private bool _isDiscRipTab = false;

    [ObservableProperty]
    private bool _isWatchFolderTab = false;

    [ObservableProperty]
    private bool _isImageTab = false;

    [ObservableProperty]
    private bool _isAudioEditorTab = false;

    [ObservableProperty]
    private bool _isSidebarVisible = true;

    [ObservableProperty]
    private GridLength _sidebarColumnWidth = new(340);

    [ObservableProperty]
    private ObservableCollection<ConversionPreset> _filteredPresets = new();

    // --- Disc Rip (DVD / Blu-ray) State ---
    [ObservableProperty]
    private DiscRipInfo? _currentDiscInfo;

    private DiscRipInfo? _observedDiscInfo;

    [ObservableProperty]
    private bool _isScanningDisc;

    [ObservableProperty]
    private string _discScanStatusText = "Chưa có đĩa nào được chọn.";

    [ObservableProperty]
    private DiscRipMode _selectedDiscRipMode = DiscRipMode.RemuxLossless;

    public bool IsDiscVideoRipMode => SelectedDiscRipMode != DiscRipMode.AudioExtraction;

    public string DiscContainerCompatibilityHint => SelectedDiscRipMode == DiscRipMode.RemuxLossless &&
        CurrentSettings?.VideoContainer is VideoContainer.MP4 or VideoContainer.MOV
        ? "Remux giữ nguyên codec nguồn; một số codec/track phụ đề DVD có thể không tương thích MP4/MOV. Chọn Transcode để mã hóa tương thích hơn."
        : "Định dạng này được áp dụng cho file video RIP đầu ra.";

    public string SelectedDiscOutputEstimate
    {
        get
        {
            var title = CurrentDiscInfo?.SelectedTitle;
            if (title is null) return "Chọn title để xem ước tính dung lượng đầu ra.";
            long bytes;
            if (SelectedDiscRipMode == DiscRipMode.RemuxLossless)
                bytes = title.FileSizeBytes;
            else if (SelectedDiscRipMode == DiscRipMode.AudioExtraction)
                bytes = EstimateAudioOutputBytes(title.Duration.TotalSeconds, CurrentSettings?.Format ?? OutputAudioFormat.FLAC, CurrentSettings?.Bitrate ?? "320k", 48000, 2, 16);
            else
            {
                var preset = CurrentSettings ?? SelectedPreset;
                string bitrate = preset?.GetEffectiveVideoBitrate() ?? "Auto";
                bytes = EstimateVideoOutputBytes(title.Duration.TotalSeconds, bitrate, preset?.GetEffectiveVideoAudioBitrate() ?? "192k");
                if (bytes <= 0) bytes = (long)(Math.Max(1, title.FileSizeBytes) * 0.65);
            }
            return $"Dung lượng đầu ra ước tính: {FormatHelpers.FormatFileSize(Math.Max(0, bytes))} (tham khảo)";
        }
    }

    partial void OnSelectedDiscRipModeChanged(DiscRipMode value)
    {
        OnPropertyChanged(nameof(SelectedDiscOutputEstimate));
        OnPropertyChanged(nameof(IsDiscVideoRipMode));
        OnPropertyChanged(nameof(DiscContainerCompatibilityHint));
    }

    partial void OnCurrentDiscInfoChanged(DiscRipInfo? value)
    {
        if (_observedDiscInfo is not null) _observedDiscInfo.PropertyChanged -= OnDiscInfoPropertyChanged;
        _observedDiscInfo = value;
        if (_observedDiscInfo is not null) _observedDiscInfo.PropertyChanged += OnDiscInfoPropertyChanged;
        OnPropertyChanged(nameof(SelectedDiscOutputEstimate));
    }

    private void OnDiscInfoPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DiscRipInfo.SelectedTitle) or nameof(DiscRipInfo.Titles))
            OnPropertyChanged(nameof(SelectedDiscOutputEstimate));
    }

    [ObservableProperty]
    private bool _hasDiscLoaded;

    // --- Waveform Trimmer Modal State ---
    [ObservableProperty]
    private bool _isWaveformTrimmerOpen;

    [ObservableProperty]
    private AudioFileItem? _trimmerItem;

    [ObservableProperty]
    private AudioEditSegment? _audioEditCutSegment;

    [ObservableProperty]
    private string? _trimmerWaveformPath;

    [ObservableProperty]
    private double _trimmerStartSeconds;

    [ObservableProperty]
    private double _trimmerEndSeconds;

    [ObservableProperty]
    private string _trimmerStartFormatted = "00:00.0";

    [ObservableProperty]
    private string _trimmerEndFormatted = "00:00.0";

    [ObservableProperty]
    private bool _trimmerIsGeneratingWave;

    // --- Watch Folder State ---
    [ObservableProperty]
    private bool _isWatchFolderActive;

    [ObservableProperty]
    private string _watchFolderPath = string.Empty;

    [ObservableProperty]
    private string _watchFolderStatusText = "Chưa kích hoạt giám sát";

    [ObservableProperty]
    private string _watchFolderExcludePatternsText = "*.tmp;*.part;*.crdownload";

    [ObservableProperty]
    private bool _watchFolderIncludeSubdirectories;

    [ObservableProperty]
    private string _watchFolderPresetId = string.Empty;

    [ObservableProperty]
    private string _watchFolderOutputDirectory = string.Empty;

    // --- Post Conversion Action ---
    [ObservableProperty]
    private PostConversionAction _selectedPostAction = PostConversionAction.None;

    [ObservableProperty]
    private string _customPostCommandPath = string.Empty;

    [ObservableProperty]
    private string _customPostCommandArguments = "\"{OutputDirectory}\"";

    [ObservableProperty]
    private string _updateManifestUrl = string.Empty;

    public bool IsCustomPostCommandSelected => SelectedPostAction == PostConversionAction.CustomCommand;

    partial void OnSelectedPostActionChanged(PostConversionAction value)
    {
        OnPropertyChanged(nameof(IsCustomPostCommandSelected));
    }

    // --- ReplayGain 2.0 State ---
    [ObservableProperty]
    private bool _isReplayGainScanning;

    [ObservableProperty]
    private string _replayGainSummary = string.Empty;

    // --- Batch Tag & Cover Art Editor State ---
    [ObservableProperty]
    private bool _isTagEditorOpen;

    [ObservableProperty]
    private string _tagEditorTitle = string.Empty;

    [ObservableProperty]
    private string _tagEditorArtist = string.Empty;

    [ObservableProperty]
    private string _tagEditorAlbum = string.Empty;

    [ObservableProperty]
    private string _tagEditorYear = string.Empty;

    [ObservableProperty]
    private string _tagEditorGenre = string.Empty;

    [ObservableProperty]
    private string _tagEditorTrack = string.Empty;

    [ObservableProperty]
    private System.Windows.Media.Imaging.BitmapImage? _tagEditorCoverArt;

    [ObservableProperty]
    private byte[]? _tagEditorCoverArtBytes;

    [ObservableProperty]
    private string _tagEditorSelectionSummary = string.Empty;

    // --- Preset Name for Saving Custom Preset ---
    [ObservableProperty]
    private string _newCustomPresetName = string.Empty;

    [ObservableProperty]
    private ObservableCollection<AudioFileItem> _audioFiles = new();

    [ObservableProperty]
    private ObservableCollection<ConversionPreset> _presets = new();

    [ObservableProperty]
    private ConversionPreset? _selectedPreset;

    [ObservableProperty]
    private ConversionPreset _currentSettings = new();

    [ObservableProperty]
    private bool _isCustomSettingsOpen = false;

    [ObservableProperty]
    private string _outputDirectory = string.Empty;

    public string OutputFileNamePreview
    {
        get
        {
            var item = ActiveQueueItems.FirstOrDefault();
            if (item is null) return "Thêm tệp để xem trước tên đầu ra.";
            string extension = CurrentSettings?.Extension ?? Path.GetExtension(item.FilePath);
            return $"Ví dụ: {BuildOutputBaseName(OutputFilePattern, item)}{extension}";
        }
    }

    [ObservableProperty]
    private bool _saveInSourceFolder = false;

    [ObservableProperty]
    private string _outputFilePattern = "{OriginalName}";

    [ObservableProperty]
    private bool _preserveFolderStructure;

    [ObservableProperty]
    private int _maxParallelThreads;

    [ObservableProperty]
    private bool _useAutomaticPerformanceTuning = true;

    [ObservableProperty]
    private bool _deepOutputVerification;

    [ObservableProperty]
    private ObservableCollection<int> _availableCpuThreads = new();

    [ObservableProperty]
    private bool _isConverting = false;

    [ObservableProperty]
    private bool _isQueuePaused;

    [ObservableProperty]
    private bool _isImporting;

    [ObservableProperty]
    private double _overallProgress = 0;

    [ObservableProperty]
    private string _overallProgressText = "Sẵn sàng";

    /// <summary>
    /// Trạng thái tổng hợp dùng cho thanh tiến trình cố định ở đáy cửa sổ.
    /// Nguồn dữ liệu thay đổi theo tab để người dùng luôn thấy đúng tác vụ đang chạy.
    /// </summary>
    public double ActiveTabProgress => IsImageTab ? ImageOverallProgress
        : IsAudioEditorTab ? AudioEditProgress
        : IsAiTab ? AiProgress
        : OverallProgress;

    public string ActiveTabProgressText => IsImageTab ? ImageStatusText
        : IsAudioEditorTab ? AudioEditStatus
        : IsAiTab ? AiStatusText
        : OverallProgressText;

    public bool IsActiveTabProcessing => IsImageTab ? IsImageConverting
        : IsAudioEditorTab ? IsAudioEditing
        : IsAiTab ? IsAiBusy
        : IsConverting || IsImporting;

    public bool IsQueueConversionTab => IsAudioTab || IsVideoTab || IsDiscRipTab;
    public bool IsQueueConversionStartVisible => IsQueueConversionTab && !IsConverting && !IsImporting;
    public bool IsQueueConversionCancelVisible => IsQueueConversionTab && IsConverting;
    public bool IsQueueImportCancelVisible => IsQueueConversionTab && IsImporting;
    public bool IsImageStartVisible => IsImageTab && !IsImageConverting;
    public bool IsImageCancelVisible => IsImageTab && IsImageConverting;
    public bool IsAudioEditorStartVisible => IsAudioEditorTab && !IsAudioEditing;
    public bool IsAudioEditorCancelVisible => IsAudioEditorTab && IsAudioEditing;

    [ObservableProperty]
    private string _statusSummaryText = "Chưa có tệp nào. Kéo thả file/thư mục vào đây để bắt đầu.";

    [ObservableProperty]
    private string _queueSaveStatusText = "";

    [ObservableProperty]
    private string _ffmpegInfoText = "FFmpeg: Đang kiểm tra...";

    [ObservableProperty]
    private bool _isFfmpegAvailable = false;

    [ObservableProperty]
    private bool _isDraggingOver = false;

    // --- Conversion Popup / Modal State ---
    [ObservableProperty]
    private bool _isConversionModalOpen = false;

    [ObservableProperty]
    private bool _isConversionFinished = false;

    [ObservableProperty]
    private bool _isSourceInfoOpen;

    [ObservableProperty]
    private AudioFileItem? _sourceInfoItem;

    [ObservableProperty]
    private string _sourceInfoPath = string.Empty;

    [ObservableProperty]
    private string _currentConvertingFile = string.Empty;

    [ObservableProperty]
    private string _elapsedTimeText = "00:00";

    [ObservableProperty]
    private string _remainingTimeText = "--:--";

    [ObservableProperty]
    private string _currentSpeedText = "0.0x";

    [ObservableProperty]
    private int _completedFilesCount = 0;

    [ObservableProperty]
    private int _totalFilesCount = 0;

    [ObservableProperty]
    private string _finishedSummaryText = string.Empty;

    [ObservableProperty]
    private string _totalDurationFormatted = "00:00";

    [ObservableProperty]
    private string _totalSizeFormatted = "0 MB";

    [ObservableProperty]
    private bool _isAllSelected = false;

    public string LiveOutputPreviewText
    {
        get
        {
            if (CurrentSettings == null) return "Chưa chọn cấu hình";
            string bitDesc = CurrentSettings.BitDepth switch
            {
                BitDepthOption.Bits_16 => "16-bit (CD)",
                BitDepthOption.Bits_24 => "24-bit Hi-Res",
                BitDepthOption.Bits_32Float => "32-bit Float",
                _ => "Độ sâu gốc"
            };
            string resampleDesc = CurrentSettings.Resampling switch
            {
                ResampleQuality.CD_44k => "44.1 kHz",
                ResampleQuality.Studio_48k => "48 kHz",
                ResampleQuality.HiRes_96k => "96 kHz",
                ResampleQuality.HiRes_192k => "192 kHz",
                _ => "Tần số gốc"
            };
            string dsp = CurrentSettings.UseSoxr ? "SoXR 28-bit HQ" : "";
            if (CurrentSettings.UseTpdfDither) dsp += (string.IsNullOrEmpty(dsp) ? "" : " + ") + "TPDF Dither";
            if (CurrentSettings.NormalizeLoudness) dsp += (string.IsNullOrEmpty(dsp) ? "" : " + ") + "EBU R128";
            if (string.IsNullOrEmpty(dsp)) dsp = "DSP Gốc";

            return CurrentSettings.Format switch
            {
                OutputAudioFormat.FLAC => $"FLAC • Mức nén {CurrentSettings.FlacCompressionLevel} • {bitDesc} • {resampleDesc} • {dsp}",
                OutputAudioFormat.MP3 => CurrentSettings.UseVbr ? $"MP3 • VBR V0 (~245 kbps) • {resampleDesc} • {dsp}" : $"MP3 • {CurrentSettings.Bitrate} CBR • {resampleDesc} • {dsp}",
                OutputAudioFormat.OPUS => $"Opus • {CurrentSettings.Bitrate} (VBR) • {resampleDesc} • {dsp}",
                OutputAudioFormat.AAC => $"AAC / M4A • {CurrentSettings.Bitrate} • {resampleDesc} • {dsp}",
                OutputAudioFormat.WAV => $"WAV • {bitDesc} • {resampleDesc}",
                OutputAudioFormat.ALAC => $"ALAC • {bitDesc} • {resampleDesc}",
                _ => $"{CurrentSettings.Format} • {resampleDesc} • {dsp}"
            };
        }
    }

    public IReadOnlyList<OutputAudioFormat> AvailableFormats { get; } = Enum.GetValues<OutputAudioFormat>();
    public IReadOnlyList<string> AvailableBitrates { get; } = new[] { "320k", "256k", "192k", "160k", "128k", "96k", "64k" };
    public IReadOnlyList<int> AvailableFlacLevels { get; } = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
    public IReadOnlyList<ResampleQuality> AvailableResamplings { get; } = Enum.GetValues<ResampleQuality>();
    public IReadOnlyList<BitDepthOption> AvailableBitDepths { get; } = Enum.GetValues<BitDepthOption>();
    private static readonly OutputVideoCodec[] AllVideoCodecs = Enum.GetValues<OutputVideoCodec>();
    private static readonly OutputVideoCodec[] WebMVideoCodecs = AllVideoCodecs.Where(ConversionPreset.IsWebMVideoCodec).ToArray();

    public IReadOnlyList<OutputVideoCodec> AvailableVideoCodecs =>
        CurrentSettings.VideoContainer == VideoContainer.WebM ? WebMVideoCodecs : AllVideoCodecs;
    public IReadOnlyList<VideoContainer> AvailableVideoContainers { get; } = Enum.GetValues<VideoContainer>();
    public IReadOnlyList<VideoResolution> AvailableVideoResolutions { get; } = Enum.GetValues<VideoResolution>();
    public IReadOnlyList<DeinterlaceMode> AvailableDeinterlaceModes { get; } = Enum.GetValues<DeinterlaceMode>();
    public IReadOnlyList<string> AvailableVideoBitrates { get; } = new[]
    {
        "Auto (CRF)",
        "35 Mbps (4K UHD)",
        "20 Mbps (Blu-ray / High)",
        "15 Mbps (Full HD Đẹp)",
        "10 Mbps (Full HD Chuẩn)",
        "8 Mbps (Full HD Gọn)",
        "6 Mbps (Web 1080p)",
        "4 Mbps (720p HD)",
        "2 Mbps (Tiết kiệm)",
        "1 Mbps (Siêu nén)",
        "Tùy chỉnh (Custom)..."
    };
    public IReadOnlyList<VideoAudioCodec> AvailableVideoAudioCodecs =>
        ConversionPreset.GetAudioCodecsForContainer(CurrentSettings.VideoContainer);
    public IReadOnlyList<string> AvailableVideoAudioBitrates { get; } = new[] { "96k", "128k", "160k", "192k", "256k", "320k" };

    public IReadOnlyList<DiscRipMode> AvailableDiscRipModes { get; } = Enum.GetValues<DiscRipMode>();
    public IReadOnlyList<VideoContainer> AvailableDiscVideoContainers { get; } =
        [VideoContainer.MP4, VideoContainer.MKV, VideoContainer.MOV];

    public MainViewModel(
        IAudioMetadataService metadataService,
        IAudioConverterService converterService,
        IDiscRipService? discRipService = null,
        IDialogService? dialogService = null,
        ConversionQueueStore? queueStore = null)
    {
        _metadataService = metadataService;
        _converterService = converterService;
        if (converterService is FfmpegAudioConverterService ffmpegConverter)
            ffmpegConverter.HardwareEncodingDisabled += message => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                GpuStatusBadge = "⚡ CPU Software Mode (GPU báo lỗi)";
                OverallProgressText = message;
            });
        _discRipService = discRipService ?? new DiscRipService();
        _dialogs = dialogService ?? new WpfDialogService();
        _conversionQueueStore = queueStore ?? new ConversionQueueStore();
        _queueSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _queueSaveTimer.Tick += OnQueueSaveTimerTick;
        BindingOperations.EnableCollectionSynchronization(AudioFiles, _queueLock);
        VisibleAudioFiles = new ListCollectionView(AudioFiles) { Filter = item => IsInActiveQueue((AudioFileItem)item) };
        _watchFolderImportCoordinator = new WatchFolderImportCoordinator(
            (filePath, token) => Application.Current.Dispatcher.InvokeAsync(
                () => ProcessWatchFolderFileAsync(filePath, token), DispatcherPriority.Normal, token).Task.Unwrap());

        // Auto detect maximum CPU cores and initialize thread options
        int cpuCores = Environment.ProcessorCount;
        MaxParallelThreads = PerformanceProfile.GetRecommendedWorkerCount();

        var threadOptions = new List<int>();
        foreach (int t in new[] { 1, 2, 4, 6, 8, 12, 16, 24, 32, cpuCores })
        {
            if (t <= cpuCores && !threadOptions.Contains(t))
                threadOptions.Add(t);
        }
        threadOptions.Sort();
        foreach (var t in threadOptions)
            AvailableCpuThreads.Add(t);

        // Default output path: Music/VT_Converted
        string musicFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        OutputDirectory = Path.Combine(string.IsNullOrEmpty(musicFolder) ? Environment.GetFolderPath(Environment.SpecialFolder.Desktop) : musicFolder, "VT_Converted");

        // Load presets
        var presetsList = ConversionPreset.GetDefaultPresets();
        foreach (var p in presetsList)
        {
            Presets.Add(p);
        }

        var defaultPreset = Presets.FirstOrDefault();
        if (defaultPreset != null)
        {
            _selectedPreset = defaultPreset;
            CurrentSettings = defaultPreset.Clone();
        }

        // Load custom user presets
        LoadUserPresets();

        // Update filtered presets for active tab
        UpdateFilteredPresets();

        // Check FFmpeg (fire-and-forget with observed exceptions — never unobserved).
        CheckFfmpegAsync().ContinueWith(t =>
        {
            if (t.IsFaulted)
                System.Diagnostics.Debug.WriteLine($"CheckFfmpeg failed: {t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);

        _audioPlayer.PositionChanged += (s, pos) =>
        {
            PlaybackPositionSeconds = pos.TotalSeconds;
            PlaybackPositionFormatted = FormatHelpers.FormatDuration(pos);
        };
        _audioPlayer.PlaybackStateChanged += (s, playing) =>
        {
            IsPlayingAudio = playing;
            if (CurrentPlayingItem != null) CurrentPlayingItem.IsPlaying = playing;
        };
        _audioPlayer.MediaEnded += (s, e) =>
        {
            IsPlayingAudio = false;
            if (CurrentPlayingItem != null) CurrentPlayingItem.IsPlaying = false;
        };

        // Watch Folder Event Binding
        _watchFolderService.FileDetectedAsync += OnWatchFolderFileDetected;
        _watchFolderService.WatcherError += message =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            _ = dispatcher.InvokeAsync(() => WatchFolderStatusText = message);
        };

        AudioFiles.CollectionChanged += OnQueueCollectionChanged;

        LoadSettings();
        UpdateFilteredPresets();
        RestoreSavedQueue();
        _settingsLoaded = true;
    }

    private void OnQueueCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var item in _trackedQueueItems)
                item.PropertyChanged -= OnQueueItemPropertyChanged;
            _trackedQueueItems.Clear();
        }

        if (e.OldItems is not null)
        {
            foreach (AudioFileItem item in e.OldItems)
            {
                item.PropertyChanged -= OnQueueItemPropertyChanged;
                _trackedQueueItems.Remove(item);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (AudioFileItem item in e.NewItems)
            {
                if (_trackedQueueItems.Add(item))
                    item.PropertyChanged += OnQueueItemPropertyChanged;
            }
        }

        lock (_queueLock)
        {
            if (!_suppressSummaryUpdates)
                UpdateSummary();
        }

        ScheduleQueueSnapshotSave();
        OnPropertyChanged(nameof(OutputFileNamePreview));
        OnPropertyChanged(nameof(SelectedDiscOutputEstimate));
    }

    private void OnQueueItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AudioFileItem.PresetOverride) or nameof(AudioFileItem.Duration)
            or nameof(AudioFileItem.SegmentStart) or nameof(AudioFileItem.SegmentEnd))
            RefreshOutputEstimates();

        if (e.PropertyName is nameof(AudioFileItem.Status)
            or nameof(AudioFileItem.ErrorMessage)
            or nameof(AudioFileItem.OutputFilePath)
            or nameof(AudioFileItem.FilePath)
            or nameof(AudioFileItem.Title)
            or nameof(AudioFileItem.Artist)
            or nameof(AudioFileItem.Album)
            or nameof(AudioFileItem.Track)
            or nameof(AudioFileItem.SegmentStart)
            or nameof(AudioFileItem.SegmentEnd)
            or nameof(AudioFileItem.SuggestedOutputBaseName)
            or nameof(AudioFileItem.MediaType)
            or nameof(AudioFileItem.PresetOverride)
            or nameof(AudioFileItem.VideoCodec)
            or nameof(AudioFileItem.VideoWidth)
            or nameof(AudioFileItem.VideoHeight))
        {
            ScheduleQueueSnapshotSave();
            OnPropertyChanged(nameof(OutputFileNamePreview));
        }
    }

    private void ScheduleQueueSnapshotSave()
    {
        if (_isRestoringQueue || _disposed)
            return;

        _queueSaveTimer.Stop();
        _queueSaveTimer.Start();
    }

    private void OnQueueSaveTimerTick(object? sender, EventArgs e)
    {
        _queueSaveTimer.Stop();
        // Debounced autosave runs on every tab switch and queue edit: keep JSON + disk IO
        // (antivirus, slow/network profile folders, embedded cover art) off the UI thread.
        SaveQueueSnapshot(background: true);
        if (_settingsLoaded && !_disposed) SaveSettings(background: true);
    }

    private void SaveQueueSnapshot(bool background = false)
    {
        if (_isRestoringQueue)
            return;

        if (background && AudioFiles.Count > 0)
        {
            List<AudioFileItem> items;
            lock (_queueLock) items = AudioFiles.ToList();
            var dispatcher = Application.Current?.Dispatcher;
            _conversionQueueStore
                .SaveInBackground(items, CurrentSettings, OutputDirectory, OutputFilePattern, SaveInSourceFolder, PreserveFolderStructure)
                .ContinueWith(_ => dispatcher?.BeginInvoke(() =>
                {
                    QueueSaveStatusText = string.IsNullOrWhiteSpace(_conversionQueueStore.LastSaveError)
                        ? ""
                        : $"Không lưu được hàng đợi: {_conversionQueueStore.LastSaveError}";
                }), TaskScheduler.Default);
            return;
        }

        if (AudioFiles.Count == 0)
        {
            _conversionQueueStore.Clear();
            QueueSaveStatusText = string.IsNullOrWhiteSpace(_conversionQueueStore.LastSaveError)
                ? ""
                : $"Không lưu được hàng đợi: {_conversionQueueStore.LastSaveError}";
            return;
        }

        _conversionQueueStore.Save(
            AudioFiles,
            CurrentSettings,
            OutputDirectory,
            OutputFilePattern,
            SaveInSourceFolder,
            PreserveFolderStructure);
        QueueSaveStatusText = string.IsNullOrWhiteSpace(_conversionQueueStore.LastSaveError)
            ? ""
            : $"Không lưu được hàng đợi: {_conversionQueueStore.LastSaveError}";
    }

    private void RestoreSavedQueue()
    {
        var snapshot = _conversionQueueStore.Load();
        if (snapshot?.Items is not { Count: > 0 })
            return;

        _isRestoringQueue = true;
        const string missingSourceMessage = "Không tìm thấy file nguồn khi khôi phục hàng đợi. Hãy kết nối lại ổ đĩa rồi thử lại.";
        try
        {
            if (snapshot.CurrentSettings is not null)
            {
                var savedPreset = ResolveSavedPreset(snapshot.CurrentSettings);

                // Refresh the combo list so a restored (possibly newly inserted) preset is selectable.
                UpdateFilteredPresets();
                SelectedPreset = savedPreset;
                var restored = snapshot.CurrentSettings.Clone(savedPreset.Name);
                restored.Id = savedPreset.Id;
                CurrentSettings = restored;
            }

            if (!string.IsNullOrWhiteSpace(snapshot.OutputDirectory))
                OutputDirectory = snapshot.OutputDirectory;
            if (!string.IsNullOrWhiteSpace(snapshot.OutputFilePattern))
                OutputFilePattern = snapshot.OutputFilePattern;
            SaveInSourceFolder = snapshot.SaveInSourceFolder;
            PreserveFolderStructure = snapshot.PreserveFolderStructure;

            foreach (var savedItem in snapshot.Items)
            {
                var coverArt = savedItem.CoverArtId is { } coverId
                    ? snapshot.CoverArtOverrides?.GetValueOrDefault(coverId)
                    : null;
                var item = savedItem.ToAudioFileItem(coverArt);
                string sourcePath = item.SourceFilePath ?? item.FilePath;
                bool sourceExists = File.Exists(sourcePath) || (item.IsDirectDvdVideoInput && Directory.Exists(sourcePath));
                if (item.Status == ConversionStatus.Completed && !HasValidCompletedOutput(item.OutputFilePath))
                {
                    if (sourceExists)
                    {
                        item.Status = ConversionStatus.Ready;
                        item.ErrorMessage = "Đầu ra của lần chuyển đổi trước không còn tồn tại hoặc rỗng; có thể chạy lại tác vụ.";
                    }
                    else
                    {
                        item.Status = ConversionStatus.Failed;
                        item.ErrorMessage = "Không tìm thấy cả tệp đầu ra đã hoàn tất lẫn tệp nguồn khi khôi phục hàng đợi.";
                    }
                }
                else if (item.Status != ConversionStatus.Completed && !sourceExists)
                {
                    item.Status = ConversionStatus.Failed;
                    item.ErrorMessage = missingSourceMessage;
                }
                else if (item.Status == ConversionStatus.Cancelled ||
                         (item.Status == ConversionStatus.Failed && item.ErrorMessage == missingSourceMessage))
                {
                    item.Status = ConversionStatus.Ready;
                    item.ErrorMessage = null;
                }

                AudioFiles.Add(item);
            }
        }
        finally
        {
            _isRestoringQueue = false;
        }

        UpdateSummary();
        StatusSummaryText = $"Đã khôi phục {AudioFiles.Count} tác vụ từ phiên trước. Kiểm tra nguồn/đích rồi bấm Bắt đầu để tiếp tục.";
        AppLogService.Write("Queue", $"Đã khôi phục {AudioFiles.Count} mục từ snapshot được lưu lúc {snapshot.SavedAtUtc:O}.");
    }

    partial void OnSelectedPresetChanged(ConversionPreset? value)
    {
        if (value != null)
        {
            CurrentSettings = value.Clone();
        }
    }

    partial void OnCurrentSettingsChanged(ConversionPreset value)
    {
        if (_observedCurrentSettings is not null)
            _observedCurrentSettings.PropertyChanged -= OnCurrentSettingsPropertyChanged;

        _observedCurrentSettings = value;
        if (_observedCurrentSettings is not null)
            _observedCurrentSettings.PropertyChanged += OnCurrentSettingsPropertyChanged;

        UpdateVideoCodecOptions();
        OnPropertyChanged(nameof(OutputFileNamePreview));
        ScheduleQueueSnapshotSave();
        RefreshOutputEstimates();
    }

    private void OnCurrentSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ScheduleQueueSnapshotSave();
        RefreshOutputEstimates();
        if (e.PropertyName == nameof(ConversionPreset.VideoContainer))
        {
            UpdateVideoCodecOptions();
            OnPropertyChanged(nameof(DiscContainerCompatibilityHint));
        }
    }

    private void UpdateVideoCodecOptions()
    {
        if (CurrentSettings.VideoContainer == VideoContainer.WebM)
        {
            if (!ConversionPreset.IsWebMVideoCodec(CurrentSettings.VideoCodec))
                CurrentSettings.VideoCodec = OutputVideoCodec.VP9;
        }

        var allowedAudio = ConversionPreset.GetAudioCodecsForContainer(CurrentSettings.VideoContainer);
        if (!allowedAudio.Contains(CurrentSettings.VideoAudioCodec))
            CurrentSettings.VideoAudioCodec = allowedAudio.Count == 1 ? allowedAudio[0] : VideoAudioCodec.AAC;

        OnPropertyChanged(nameof(AvailableVideoCodecs));
        OnPropertyChanged(nameof(AvailableVideoAudioCodecs));
    }

    partial void OnOutputDirectoryChanged(string value) => ScheduleQueueSnapshotSave();
    partial void OnUpdateManifestUrlChanged(string value) => SaveSettings();
    partial void OnDeepOutputVerificationChanged(bool value) => SaveSettings();
    partial void OnOutputFilePatternChanged(string value)
    {
        OnPropertyChanged(nameof(OutputFileNamePreview));
        ScheduleQueueSnapshotSave();
    }
    partial void OnSaveInSourceFolderChanged(bool value)
    {
        ScheduleQueueSnapshotSave();
        if (_settingsLoaded) SaveSettings();
    }
    partial void OnPreserveFolderStructureChanged(bool value) => ScheduleQueueSnapshotSave();

    partial void OnSelectedStudioTabChanged(int value)
    {
        if (_settingsLoaded) ScheduleQueueSnapshotSave();
        IsAudioTab = (value == 0);
        IsVideoTab = (value == 1);
        IsDiscRipTab = (value == 2);
        if (IsDiscRipTab && AudioCdDrives.Count == 0)
            _ = RefreshAudioCdDrivesInBackgroundAsync();
        IsWatchFolderTab = (value == 3);
        IsImageTab = (value == 4);
        IsAudioEditorTab = (value == 5);
        IsAiTab = (value == 6);
        UpdateFilteredPresets();
        VisibleAudioFiles.Refresh();
        UpdateSummary();
        OnPropertyChanged(nameof(OutputFileNamePreview));
        OnPropertyChanged(nameof(ActiveTabProgress));
        OnPropertyChanged(nameof(ActiveTabProgressText));
        OnPropertyChanged(nameof(IsActiveTabProcessing));
        OnPropertyChanged(nameof(IsQueueConversionTab));
        NotifyActiveActionVisibility();
    }

    partial void OnOverallProgressChanged(double value) => OnPropertyChanged(nameof(ActiveTabProgress));
    partial void OnOverallProgressTextChanged(string value) => OnPropertyChanged(nameof(ActiveTabProgressText));
    partial void OnIsConvertingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActiveTabProcessing));
        NotifyActiveActionVisibility();
    }
    partial void OnIsImportingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActiveTabProcessing));
        NotifyActiveActionVisibility();
    }
    partial void OnImageOverallProgressChanged(double value) => OnPropertyChanged(nameof(ActiveTabProgress));
    partial void OnImageStatusTextChanged(string value) => OnPropertyChanged(nameof(ActiveTabProgressText));
    partial void OnIsImageConvertingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActiveTabProcessing));
        NotifyActiveActionVisibility();
    }
    partial void OnAudioEditProgressChanged(double value) => OnPropertyChanged(nameof(ActiveTabProgress));
    partial void OnAudioEditStatusChanged(string value) => OnPropertyChanged(nameof(ActiveTabProgressText));
    partial void OnIsAudioEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActiveTabProcessing));
        NotifyActiveActionVisibility();
    }

    private void NotifyActiveActionVisibility()
    {
        OnPropertyChanged(nameof(IsQueueConversionStartVisible));
        OnPropertyChanged(nameof(IsQueueConversionCancelVisible));
        OnPropertyChanged(nameof(IsQueueImportCancelVisible));
        OnPropertyChanged(nameof(IsImageStartVisible));
        OnPropertyChanged(nameof(IsImageCancelVisible));
        OnPropertyChanged(nameof(IsAudioEditorStartVisible));
        OnPropertyChanged(nameof(IsAudioEditorCancelVisible));
    }

    partial void OnHasDiscLoadedChanged(bool value)
    {
        NotifyWorkspaceTabVisibilities();
    }

    [RelayCommand]
    public void SelectAudioTab() => SelectedStudioTab = 0;

    [RelayCommand]
    public void SelectVideoTab() => SelectedStudioTab = 1;

    [RelayCommand]
    public void SelectDiscRipTab() => SelectedStudioTab = 2;

    [RelayCommand]
    public void SelectWatchFolderTab() => SelectedStudioTab = 3;

    [RelayCommand]
    public void SelectImageTab() => SelectedStudioTab = 4;

    [RelayCommand]
    public void SelectAudioEditorTab() => SelectedStudioTab = 5;

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarVisible = !IsSidebarVisible;
        SidebarColumnWidth = IsSidebarVisible ? new GridLength(340) : new GridLength(0);
        SaveSettings();
        SaveQueueSnapshot();
    }

    public void UpdateFilteredPresets()
    {
        FilteredPresets.Clear();
        var matching = Presets.Where(p =>
            (SelectedStudioTab == 1 || SelectedStudioTab == 2)
                ? (p.TargetMediaType == MediaType.Video || p.IsAudioExtraction)
                : (p.TargetMediaType == MediaType.Audio && !p.IsAudioExtraction)
        ).ToList();

        foreach (var p in matching)
        {
            FilteredPresets.Add(p);
        }

        if (SelectedPreset == null || !FilteredPresets.Contains(SelectedPreset))
        {
            SelectedPreset = FilteredPresets.FirstOrDefault();
            if (SelectedPreset != null)
            {
                CurrentSettings = SelectedPreset.Clone();
            }
        }
    }

    [RelayCommand]
    public void ToggleCustomSettings()
    {
        if (!IsCustomSettingsOpen && SelectedPreset != null)
        {
            CurrentSettings = SelectedPreset.Clone();
        }
        IsCustomSettingsOpen = !IsCustomSettingsOpen;
    }

    [RelayCommand]
    public void ApplyCustomSettings()
    {
        SyncCustomSettingsToPreset();
        IsCustomSettingsOpen = false;
    }

    [RelayCommand]
    public void CancelCustomSettings()
    {
        if (SelectedPreset != null)
        {
            CurrentSettings = SelectedPreset.Clone();
        }
        IsCustomSettingsOpen = false;
    }

    [RelayCommand]
    public void ResetToDefaultPreset()
    {
        // Reset to the first built-in preset only. (Previously this also called
        // LoadSettings(), which immediately overwrote the reset — self-defeating.)
        var defaultPreset = Presets.FirstOrDefault(p => !p.Id.StartsWith("custom", StringComparison.OrdinalIgnoreCase)
                                                     && !p.Id.StartsWith("user_preset_", StringComparison.OrdinalIgnoreCase));
        if (defaultPreset != null)
        {
            SelectedPreset = defaultPreset;
            CurrentSettings = defaultPreset.Clone();
        }
    }

    private void SyncCustomSettingsToPreset()
    {
        if (CurrentSettings == null) return;

        // 1. Check if CurrentSettings matches an existing standard preset
        var standard = Presets.FirstOrDefault(p => p.Id != "custom_user_preset" &&
            p.Format == CurrentSettings.Format &&
            p.Bitrate == CurrentSettings.Bitrate &&
            p.FlacCompressionLevel == CurrentSettings.FlacCompressionLevel &&
            p.UseVbr == CurrentSettings.UseVbr &&
            p.Resampling == CurrentSettings.Resampling &&
            p.BitDepth == CurrentSettings.BitDepth &&
            p.UseSoxr == CurrentSettings.UseSoxr &&
            p.UseTpdfDither == CurrentSettings.UseTpdfDither &&
            p.NormalizeLoudness == CurrentSettings.NormalizeLoudness &&
            p.UseDualPassLoudness == CurrentSettings.UseDualPassLoudness &&
            p.VbrQuality == CurrentSettings.VbrQuality &&
            p.PreserveCoverArt == CurrentSettings.PreserveCoverArt &&
            p.PreserveMetadata == CurrentSettings.PreserveMetadata);

        if (standard != null)
        {
            SelectedPreset = standard;
            return;
        }

        // 2. Otherwise create or update dedicated Custom preset
        var custom = Presets.FirstOrDefault(p => p.Id == "custom_user_preset");
        if (custom == null)
        {
            custom = new ConversionPreset { Id = "custom_user_preset" };
            Presets.Insert(0, custom);
        }

        string bitDesc = CurrentSettings.BitDepth switch
        {
            BitDepthOption.Bits_16 => "16-bit",
            BitDepthOption.Bits_24 => "24-bit",
            BitDepthOption.Bits_32Float => "32-bit Float",
            _ => "Gốc"
        };

        string resampleDesc = CurrentSettings.Resampling switch
        {
            ResampleQuality.CD_44k => "44.1 kHz",
            ResampleQuality.Studio_48k => "48 kHz",
            ResampleQuality.HiRes_96k => "96 kHz",
            ResampleQuality.HiRes_192k => "192 kHz",
            _ => "Gốc"
        };

        string formatDetail = CurrentSettings.Format switch
        {
            OutputAudioFormat.FLAC => $"FLAC • Mức nén {CurrentSettings.FlacCompressionLevel} ({bitDesc} / {resampleDesc})",
            OutputAudioFormat.MP3 => CurrentSettings.UseVbr ? $"MP3 • VBR V0 ({resampleDesc})" : $"MP3 • {CurrentSettings.Bitrate} CBR ({resampleDesc})",
            OutputAudioFormat.OPUS => $"Opus • {CurrentSettings.Bitrate} ({resampleDesc})",
            OutputAudioFormat.AAC => $"AAC • {CurrentSettings.Bitrate} ({resampleDesc})",
            OutputAudioFormat.WAV => $"WAV • {bitDesc} / {resampleDesc}",
            OutputAudioFormat.ALAC => $"ALAC • {bitDesc} / {resampleDesc}",
            _ => $"{CurrentSettings.Format} • {resampleDesc}"
        };

        custom.Name = $"⚙️ Tùy chỉnh: {formatDetail}";
        custom.Description = "Cấu hình tùy biến cá nhân hiện tại";
        custom.Format = CurrentSettings.Format;
        custom.Bitrate = CurrentSettings.Bitrate;
        custom.UseVbr = CurrentSettings.UseVbr;
        custom.VbrQuality = CurrentSettings.VbrQuality;
        custom.FlacCompressionLevel = CurrentSettings.FlacCompressionLevel;
        custom.Resampling = CurrentSettings.Resampling;
        custom.BitDepth = CurrentSettings.BitDepth;
        custom.UseSoxr = CurrentSettings.UseSoxr;
        custom.UseTpdfDither = CurrentSettings.UseTpdfDither;
        custom.NormalizeLoudness = CurrentSettings.NormalizeLoudness;
        custom.UseDualPassLoudness = CurrentSettings.UseDualPassLoudness;
        custom.PreserveCoverArt = CurrentSettings.PreserveCoverArt;
        custom.PreserveMetadata = CurrentSettings.PreserveMetadata;

        SelectedPreset = custom;
    }

    [RelayCommand]
    public void OpenConversionModal()
    {
        IsConversionModalOpen = true;
    }

    [RelayCommand]
    public void CloseConversionModal()
    {
        IsConversionModalOpen = false;
    }

    private async Task CheckFfmpegAsync()
    {
        var probe = await Task.Run(() =>
        {
            bool available = _converterService.CheckFfmpegAvailable(out string version);
            return (available, version);
        });

        if (probe.available)
        {
            IsFfmpegAvailable = true;
            FfmpegInfoText = $"FFmpeg: {probe.version} (Auto {Environment.ProcessorCount} Cores)";
            await InitializeGpuAsync();
        }
        else
        {
            IsFfmpegAvailable = false;
            FfmpegInfoText = "FFmpeg: Chưa tìm thấy. Vui lòng cài đặt FFmpeg!";
            GpuStatusBadge = "GPU: Cần FFmpeg";
        }
    }

    private async Task InitializeGpuAsync()
    {
        try
        {
            string localFfmpeg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "ffmpeg.exe");
            if (!File.Exists(localFfmpeg))
            {
                string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links\ffmpeg.exe");
                if (File.Exists(winget)) localFfmpeg = winget;
                else localFfmpeg = "ffmpeg";
            }

            var caps = await _gpuService.DetectCapabilitiesAsync(localFfmpeg);
            GpuCapabilities = caps;
            GpuStatusBadge = caps.BadgeDescription;
        }
        catch
        {
            GpuStatusBadge = "⚡ CPU Software Mode";
        }
    }

    private void ReindexAudioFiles()
    {
        int index = 0;
        foreach (var item in ActiveQueueItems)
            item.Index = ++index;
    }

    private void UpdateSummary()
    {
        ReindexAudioFiles();
        var items = ActiveQueueItems.ToArray();
        int count = items.Length;
        if (count == 0)
        {
            StatusSummaryText = "Chưa có tệp nào • Kéo thả tệp hoặc thư mục vào đây";
            TotalDurationFormatted = "00:00";
            TotalSizeFormatted = "0 MB";
            IsAllSelected = false;
        }
        else
        {
            long totalBytes = items.Sum(f => f.FileSizeBytes);
            double totalSecs = items.Sum(f => f.Duration.TotalSeconds);
            var totalDuration = TimeSpan.FromSeconds(totalSecs);
            int hiResCount = items.Count(f => f.IsHiRes);
            string hiResText = hiResCount > 0 ? $" ({hiResCount} Hi-Res)" : "";

            TotalSizeFormatted = FormatHelpers.FormatFileSize(totalBytes);
            TotalDurationFormatted = totalDuration.TotalHours >= 1
                ? $"{(int)totalDuration.TotalHours}:{totalDuration.Minutes:D2}:{totalDuration.Seconds:D2}"
                : $"{totalDuration.Minutes:D2}:{totalDuration.Seconds:D2}";

            StatusSummaryText = $"{count} tệp{hiResText} • {TotalDurationFormatted} • {TotalSizeFormatted}";
            IsAllSelected = items.All(f => f.IsSelected);
        }
        OnPropertyChanged(nameof(HasFiles));
        NotifyWorkspaceTabVisibilities();
        RefreshOutputEstimates();
    }

    public ICollectionView VisibleAudioFiles { get; }
    private bool IsInActiveQueue(AudioFileItem item) => IsVideoTab ? item.IsVideo : !IsAudioTab || !item.IsVideo;
    private IEnumerable<AudioFileItem> ActiveQueueItems => AudioFiles.Where(IsInActiveQueue);
    public bool HasFiles => ActiveQueueItems.Any();
    public bool IsQueueHeaderVisible => IsStandardQueueTab && HasFiles;
    public bool IsStandardQueueTab => !IsDiscRipTab && !IsImageTab && !IsAudioEditorTab && !IsAiTab;
    public bool IsPresetBlockVisible => IsStandardQueueTab;
    public bool IsQueueEmptyVisible => IsStandardQueueTab && !HasFiles;
    public bool IsQueueListVisible => IsStandardQueueTab && HasFiles;
    public bool IsDiscRipDropzoneVisible => IsDiscRipTab && !HasDiscLoaded;
    public bool IsDiscRipExplorerVisible => IsDiscRipTab && HasDiscLoaded;

    public void NotifyWorkspaceTabVisibilities()
    {
        OnPropertyChanged(nameof(IsStandardQueueTab));
        OnPropertyChanged(nameof(IsPresetBlockVisible));
        OnPropertyChanged(nameof(IsQueueHeaderVisible));
        OnPropertyChanged(nameof(IsQueueEmptyVisible));
        OnPropertyChanged(nameof(IsQueueListVisible));
        OnPropertyChanged(nameof(IsDiscRipDropzoneVisible));
        OnPropertyChanged(nameof(IsDiscRipExplorerVisible));
    }

    [RelayCommand]
    public async Task AddFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp âm thanh cần chuyển đổi",
            Multiselect = true,
            Filter = "Tất cả file hỗ trợ (*.flac;*.wav;*.dsf;*.dff;*.ape;*.wv;*.m4a;*.mp3;*.ogg;*.opus;*.cue;*.iso;*.nrg;*.bin)|*.flac;*.wav;*.dsf;*.dff;*.ape;*.wv;*.m4a;*.mp3;*.ogg;*.opus;*.cue;*.iso;*.nrg;*.bin|Audio CD image (*.cue;*.iso;*.nrg;*.bin)|*.cue;*.iso;*.nrg;*.bin|Hi-Res & Lossless (*.flac;*.wav;*.dsf;*.dff;*.ape;*.wv)|*.flac;*.wav;*.dsf;*.dff;*.ape;*.wv|Tất cả tệp (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            await ImportCategorizedPathsAsync(dialog.FileNames);
        }
    }

    [RelayCommand]
    public async Task ConvertMediaToMidi()
    {
        if (IsMidiTranscriptionInProgress) return;

        var openDialog = new OpenFileDialog
        {
            Title = "Chọn tệp âm thanh hoặc video để nhận diện giai điệu",
            Multiselect = false,
            Filter = "Tệp media hỗ trợ|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m2ts;*.vob;*.ts|Tất cả tệp (*.*)|*.*"
        };
        if (openDialog.ShowDialog() != true) return;

        var saveDialog = new SaveFileDialog
        {
            Title = "Lưu tệp Standard MIDI",
            Filter = "MIDI (*.mid)|*.mid|MIDI (*.midi)|*.midi",
            DefaultExt = ".mid",
            AddExtension = true,
            InitialDirectory = ResolveFileOutputDirectory(openDialog.FileName, OutputDirectory, SaveInSourceFolder),
            FileName = Path.GetFileNameWithoutExtension(openDialog.FileName) + ".mid",
            OverwritePrompt = true
        };
        if (saveDialog.ShowDialog() != true) return;

        IsMidiTranscriptionInProgress = true;
        MidiTranscriptionStatus = "Đang phân tích...";
        try
        {
            var progress = new Progress<MidiTranscriptionProgress>(value =>
                MidiTranscriptionStatus = $"Đang phân tích: {TimeSpan.FromSeconds(value.ElapsedSeconds):mm\\:ss}");
            var result = await _midiTranscriptionService.ConvertAsync(openDialog.FileName, saveDialog.FileName, progress);
            _dialogs.Info(
                $"Đã tạo MIDI với {result.NoteCount:N0} nốt từ khoảng {TimeSpan.FromSeconds(result.AnalyzedDurationSeconds):mm\\:ss} âm thanh.\n\n{result.OutputPath}\n\nLưu ý: bản hiện tại tập trung vào giai điệu đơn âm (giọng hát/nhạc cụ lead); chưa tách được hợp âm hoặc nhiều nhạc cụ cùng lúc.",
                "Xuất MIDI thành công");
        }
        catch (Exception ex)
        {
            _dialogs.Error($"Không thể chuyển media sang MIDI: {ex.GetBaseException().Message}", "Chuyển media sang MIDI");
        }
        finally
        {
            IsMidiTranscriptionInProgress = false;
            MidiTranscriptionStatus = "Media → MIDI";
        }
    }

    [RelayCommand]
    public async Task AddFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục chứa nhạc (hỗ trợ quét đệ quy các thư mục con)"
        };

        if (dialog.ShowDialog() == true)
        {
            await ImportCategorizedPathsAsync(new[] { dialog.FolderName });
        }
    }

    private const int MaxImportedFilesPerFolder = 25000;

    public Task ProcessImportedPathsAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default) =>
        ImportPathsAsync(paths, routeByType: false, cancellationToken);

    internal Task ImportCategorizedPathsAsync(IEnumerable<string> paths) => ImportPathsAsync(paths, routeByType: true, default);

    private async Task ImportPathsAsync(IEnumerable<string> paths, bool routeByType, CancellationToken cancellationToken,
        ImportRequest? request = null)
    {
        await _importGate.WaitAsync(cancellationToken);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeImportCts = linkedCts;
        IsImporting = true;
        OverallProgress = 0;
        OverallProgressText = "Đang quét và nhập tệp...";
        try
        {
            await ProcessImportedPathsCoreAsync(paths, routeByType, linkedCts.Token, request);
        }
        finally
        {
            _activeImportCts = null;
            IsImporting = false;
            _importGate.Release();
        }
    }

    [RelayCommand]
    public void CancelImport() => _activeImportCts?.Cancel();

    private async Task ProcessImportedPathsCoreAsync(IEnumerable<string> paths, bool routeByType, CancellationToken cancellationToken,
        ImportRequest? request)
    {
        var fileList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var importRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folderCueSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cueTracks = new List<CueTrackInfo>();
        var discImageTracks = new List<(string ImagePath, CueTrackInfo Track)>();
        var discImageErrors = new List<string>();
        var imagePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action? selectDropTab = null;
        int initialTab = SelectedStudioTab;

        void CollectFile(string path, string? root)
        {
            path = Path.GetFullPath(path);
            if (root is not null)
                importRoots.TryAdd(path, root);

            string extension = Path.GetExtension(path);
            if (routeByType && ImageConversionService.IsSupported(path))
            {
                selectDropTab ??= SelectImageTab;
                imagePaths.Add(path);
            }
            else if (extension.Equals(".cue", StringComparison.OrdinalIgnoreCase))
            {
                var cue = CueSheetParser.Parse(path);
                if (cue is null) return;
                selectDropTab ??= SelectAudioTab;

                var nrgImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var track in cue.Tracks.Where(track => File.Exists(track.AudioFilePath)))
                {
                    // NRG track boundaries must come from the Nero chunk table, not CUE timings.
                    if (track.AudioFilePath.EndsWith(".nrg", StringComparison.OrdinalIgnoreCase))
                    {
                        if (nrgImages.Add(track.AudioFilePath))
                            CollectFile(track.AudioFilePath, root);
                        continue;
                    }

                    if (root is not null)
                    {
                        importRoots.TryAdd(track.AudioFilePath, root);
                        folderCueSources.Add(track.AudioFilePath);
                    }

                    if (_discImageService.IsDiscImage(track.AudioFilePath))
                        discImageTracks.Add((track.AudioFilePath, track));
                    else
                        cueTracks.Add(track);
                }

                if (cue.Tracks.Count == 0 && File.Exists(cue.ReferencedAudioFile))
                {
                    if (root is not null)
                        importRoots.TryAdd(cue.ReferencedAudioFile, root);
                    fileList.Add(cue.ReferencedAudioFile);
                }
            }
            else if (_discImageService.IsDiscImage(path))
            {
                selectDropTab ??= SelectAudioTab;
                try
                {
                    var tracks = _discImageService.GetTracks(path);
                    if (tracks.Count == 0)
                        discImageErrors.Add($"{Path.GetFileName(path)}: không tìm thấy track âm thanh CD (cần file .cue đi kèm hoặc ảnh CDDA thô).");
                    discImageTracks.AddRange(tracks.Select(track => (path, track)));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    discImageErrors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }
            else if (_metadataService.IsSupportedExtension(extension))
            {
                selectDropTab ??= AudioMetadataService.IsVideoExtension(extension) ? SelectVideoTab : SelectAudioTab;
                fileList.Add(path);
            }
        }

        var explicitlySelectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                explicitlySelectedFiles.Add(Path.GetFullPath(path));
                CollectFile(path, null);
            }
            else if (Directory.Exists(path))
            {
                try
                {
                    string root = Path.GetFullPath(path);
                    var scan = await Task.Run(() =>
                    {
                        var found = new List<string>();
                        bool reachedLimit = false;
                        var options = new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            IgnoreInaccessible = true,
                            AttributesToSkip = FileAttributes.ReparsePoint
                        };
                        foreach (string candidate in Directory.EnumerateFiles(root, "*.*", options))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (found.Count == MaxImportedFilesPerFolder)
                            {
                                reachedLimit = true;
                                break;
                            }
                            found.Add(candidate);
                        }
                        return (Files: found, ReachedLimit: reachedLimit);
                    }, cancellationToken);

                    if (scan.ReachedLimit)
                        _dialogs.Warning($"Đã giới hạn lượt quét ở {MaxImportedFilesPerFolder:N0} file trong thư mục '{path}'. Hãy quét các thư mục con riêng nếu cần nạp thêm.", "Giới hạn lượt nhập");

                    foreach (var file in scan.Files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CollectFile(file, root);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _dialogs.Warning($"Lỗi khi quét thư mục: {ex.Message}", "Thông báo");
                }
            }
        }

        // A CUE sheet found by a folder scan stands in for its audio file unless that file was picked too.
        bool IsWholeFileRequested(string path) => !folderCueSources.Contains(path) || explicitlySelectedFiles.Contains(path);
        request?.Record(fileList.Where(IsWholeFileRequested), cueTracks.Select(track => track.AudioFilePath),
            discImageTracks.Select(pair => pair.ImagePath), imagePaths);

        if (routeByType)
        {
            if (request is { StartConversion: true, HasMedia: true })
            {
                // "--start" converts with the current settings, so an open audio/video tab stays.
                if (!IsQueueConversionTab || IsDiscRipTab)
                {
                    if (request.IsVideoOnly) SelectVideoTab(); else SelectAudioTab();
                }
            }
            else if (SelectedStudioTab == initialTab)
                selectDropTab?.Invoke();
            if (imagePaths.Count > 0)
                await AddImagePathsAsync(imagePaths);
            if (selectDropTab is null)
                OverallProgressText = "Không tìm thấy tệp được hỗ trợ.";
        }

        var existingPaths = new HashSet<string>(AudioFiles.Where(item => !item.IsCueTrack).Select(item => item.FilePath),
            StringComparer.OrdinalIgnoreCase);
        var toAdd = fileList.Where(path => !existingPaths.Contains(path) && IsWholeFileRequested(path)).ToList();
        var existingCueKeys = new HashSet<string>(
            AudioFiles.Where(f => f.IsCueTrack).Select(f => $"{f.FilePath}|{f.Track}"),
            StringComparer.OrdinalIgnoreCase);
        cueTracks = cueTracks
            .Where(track => existingCueKeys.Add($"{track.AudioFilePath}|{track.TrackNumber}"))
            .ToList();

        var existingDiscTrackKeys = new HashSet<string>(
            AudioFiles.Where(f => !string.IsNullOrEmpty(f.SourceFilePath))
                .Select(f => $"{f.SourceFilePath}|{f.Track}"),
            StringComparer.OrdinalIgnoreCase);
        discImageTracks = discImageTracks
            .Where(pair => existingDiscTrackKeys.Add($"{pair.ImagePath}|{pair.Track.TrackNumber}"))
            .ToList();

        string discErrorSuffix = discImageErrors.Count == 0 ? string.Empty : " Lỗi ảnh đĩa: " + string.Join("; ", discImageErrors);
        if (toAdd.Count == 0 && cueTracks.Count == 0 && discImageTracks.Count == 0)
        {
            if (discImageErrors.Count > 0)
                OverallProgressText = "Không nhập được." + discErrorSuffix;
            else if (routeByType && selectDropTab is not null)
                OverallProgressText = imagePaths.Count > 0 ? "Đã xử lý tệp ảnh." : "Không có tệp mới để thêm.";
            return;
        }

        OverallProgressText = $"Đang nạp thông tin {toAdd.Count + cueTracks.Count + discImageTracks.Count} mục...";

        var metadataPaths = toAdd
            .Concat(cueTracks.Select(track => track.AudioFilePath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var metadataResults = new AudioFileItem?[metadataPaths.Length];
        int metadataProcessed = 0;
        int lastReportedPercent = -1;
        IProgress<double> metadataProgress = new Progress<double>(value => OverallProgress = value);
        await Parallel.ForEachAsync(
            Enumerable.Range(0, metadataPaths.Length),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Math.Min(Environment.ProcessorCount, 8), 1, 8),
                CancellationToken = cancellationToken
            },
            async (index, token) =>
            {
                token.ThrowIfCancellationRequested();
                metadataResults[index] = await _metadataService.ReadMetadataAsync(metadataPaths[index]);
                int done = Interlocked.Increment(ref metadataProcessed);
                // One UI post per percent: thousands of Normal-priority posts would starve input.
                int percent = metadataPaths.Length == 0 ? 100 : (int)(done * 100L / metadataPaths.Length);
                int previous = Volatile.Read(ref lastReportedPercent);
                if (percent > previous && Interlocked.CompareExchange(ref lastReportedPercent, percent, previous) == previous)
                    metadataProgress.Report(percent);
            });
        var metadataByPath = metadataPaths
            .Select((path, index) => new { path, item = metadataResults[index] })
            .Where(result => result.item != null)
            .ToDictionary(result => result.path, result => result.item!, StringComparer.OrdinalIgnoreCase);

        _suppressSummaryUpdates = true;
        try
        {
            int addedSinceYield = 0;
            async Task AddToQueueAsync(AudioFileItem qItem)
            {
                qItem.ImportRootDirectory = importRoots.GetValueOrDefault(qItem.SourceFilePath ?? qItem.FilePath);
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.Invoke(() => AudioFiles.Add(qItem));
                    return;
                }
                AudioFiles.Add(qItem);
                // Thousands of adds in one go block input (tab clicks feel frozen):
                // let the dispatcher process input and rendering between chunks.
                if (dispatcher != null && ++addedSinceYield >= 100)
                {
                    addedSinceYield = 0;
                    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                }
            }

            foreach (var path in toAdd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (metadataByPath.TryGetValue(path, out var item))
                    await AddToQueueAsync(item);
            }

            foreach (var track in cueTracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!metadataByPath.TryGetValue(track.AudioFilePath, out var sourceItem))
                    continue;

                var item = CreateCueTrackItem(sourceItem);

                item.Title = string.IsNullOrWhiteSpace(track.Title) ? item.Title : track.Title;
                item.Artist = string.IsNullOrWhiteSpace(track.Performer) ? item.Artist : track.Performer;
                item.Track = (uint)track.TrackNumber;
                item.SegmentStart = track.StartTime;
                item.SegmentEnd = track.EndTime ?? (item.Duration > track.StartTime ? item.Duration : null);
                if (item.SegmentEnd.HasValue && item.SegmentEnd.Value > item.SegmentStart.Value)
                {
                    item.Duration = item.SegmentEnd.Value - item.SegmentStart.Value;
                    item.DurationFormatted = FormatHelpers.FormatDuration(item.Duration);
                }
                item.SuggestedOutputBaseName = $"{track.TrackNumber:00} - {SanitizeFileName(item.Title)}";
                await AddToQueueAsync(item);
            }

            var imageMetadata = UseOnlineDiscLookup
                ? await LookupDiscImageMetadataAsync(discImageTracks, cancellationToken)
                : new Dictionary<string, VTMediaConvert.Services.AudioCd.DiscMetadata>(StringComparer.OrdinalIgnoreCase);

            foreach (var (imagePath, track) in discImageTracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (imageMetadata.TryGetValue(imagePath, out var onlineInfo) && onlineInfo.Track(track.TrackNumber) is { } onlineTrack &&
                    IsPlaceholderTrackTitle(track.Title))
                {
                    track.Title = onlineTrack.Title;
                    if (string.IsNullOrWhiteSpace(track.Performer)) track.Performer = onlineTrack.Artist;
                }
                string wavPath;
                try
                {
                    wavPath = await Task.Run(() => _discImageService.ExtractTrackToWav(imagePath, track, cancellationToken), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    OverallProgressText = $"Không thể đọc track {track.TrackNumber:00} từ {Path.GetFileName(imagePath)}: {ex.Message}";
                    continue;
                }

                var item = await _metadataService.ReadMetadataAsync(wavPath);
                if (item == null)
                {
                    DiscImageAudioService.TryDelete(wavPath);
                    continue;
                }

                item.SourceFilePath = imagePath;
                item.TemporarySourcePath = wavPath;
                item.FileName = $"{Path.GetFileNameWithoutExtension(imagePath)} - Track {track.TrackNumber:00}";
                item.Title = string.IsNullOrWhiteSpace(track.Title) ? item.Title : track.Title;
                item.Artist = string.IsNullOrWhiteSpace(track.Performer) ? item.Artist : track.Performer;
                string? cueForImage = _discImageService.FindCueForImage(imagePath);
                var imageCue = cueForImage == null ? null : CueSheetParser.Parse(cueForImage);
                item.Album = !string.IsNullOrWhiteSpace(imageCue?.AlbumTitle) ? imageCue!.AlbumTitle
                    : imageMetadata.TryGetValue(imagePath, out var albumInfo) && albumInfo.Album.Length > 0 ? albumInfo.Album
                    : Path.GetFileNameWithoutExtension(imagePath);
                if (imageMetadata.TryGetValue(imagePath, out var releaseInfo))
                {
                    if (releaseInfo.Year > 0 && item.Year == 0) item.Year = (uint)releaseInfo.Year;
                    if (releaseInfo.CoverArt is { Length: > 0 } cover && item.CoverArtOverrideBytes is null)
                        item.CoverArtOverrideBytes = cover;
                }
                item.Track = (uint)track.TrackNumber;
                item.SuggestedOutputBaseName = $"{track.TrackNumber:00} - {SanitizeFileName(item.Title)}";
                await AddToQueueAsync(item);
            }
        }
        finally
        {
            _suppressSummaryUpdates = false;
        }

        UpdateSummary();
        OverallProgressText = $"Đã thêm {toAdd.Count + cueTracks.Count + discImageTracks.Count} mục vào hàng đợi." + discErrorSuffix;
    }

    internal static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(ch => invalid.Contains(ch) ? '_' : ch)).Trim();
    }

    [RelayCommand]
    public void RemoveSelected()
    {
        if (IsConverting)
        {
            _dialogs.Warning("Đang chuyển đổi — vui lòng chờ hoàn tất hoặc bấm Dừng trước khi sửa hàng đợi.", "Đang chuyển đổi");
            return;
        }
        var selected = ActiveQueueItems.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            if (HasFiles)
                _dialogs.Info("Vui lòng tick chọn ít nhất một mục trước khi xóa.", "Chưa chọn mục");
            return;
        }

        foreach (var item in selected)
        {
            DiscImageAudioService.TryDelete(item.TemporarySourcePath);
            AudioFiles.Remove(item);
        }
        UpdateSummary();
    }

    [RelayCommand]
    public void ClearAll()
    {
        if (IsConverting) return;
        var items = ActiveQueueItems.ToArray();
        bool priorSuppression = _suppressSummaryUpdates;
        _suppressSummaryUpdates = true;
        try
        {
            foreach (var item in items)
                DiscImageAudioService.TryDelete(item.TemporarySourcePath);

            if (items.Length == AudioFiles.Count)
                AudioFiles.Clear();
            else
                for (int index = AudioFiles.Count - 1; index >= 0; index--)
                    if (IsInActiveQueue(AudioFiles[index])) AudioFiles.RemoveAt(index);
        }
        finally { _suppressSummaryUpdates = priorSuppression; }
        OverallProgress = 0;
        OverallProgressText = "Sẵn sàng";
        UpdateSummary();
    }

    [RelayCommand]
    public void SelectOutputFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục lưu file sau khi chuyển đổi",
            InitialDirectory = OutputDirectory
        };

        if (dialog.ShowDialog() == true)
        {
            OutputDirectory = dialog.FolderName;
        }
    }

    [RelayCommand]
    public void OpenOutputFolder()
    {
        try
        {
            string directory = ResolveActiveOutputFolder();
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _dialogs.Error($"Không thể mở thư mục: {ex.Message}", "Lỗi");
        }
    }

    private string ResolveActiveOutputFolder()
    {
        if (IsAiTab && (SelectedAiJob ?? AiJobs.FirstOrDefault()) is { } ai)
            return Path.GetDirectoryName(ai.OutputFilePath) ?? ResolveFileOutputDirectory(ai.FilePath, OutputDirectory, SaveInSourceFolder);
        if (IsImageTab && ImageFiles.FirstOrDefault() is { } image)
            return Path.GetDirectoryName(image.OutputFilePath) ?? ResolveFileOutputDirectory(image.FilePath, OutputDirectory, SaveInSourceFolder);
        if (IsAudioEditorTab && GetAudioEditSource() is { } audio)
            return ResolveFileOutputDirectory(audio.FilePath, OutputDirectory, SaveInSourceFolder);
        if (IsDiscRipTab && CurrentDiscInfo is { } disc && SaveInSourceFolder)
            return ResolveDiscOutputDirectory(disc.SourcePath, OutputDirectory);
        if (IsWatchFolderTab)
            return SaveInSourceFolder && Directory.Exists(WatchFolderPath) ? WatchFolderPath
                : !SaveInSourceFolder && !string.IsNullOrWhiteSpace(WatchFolderOutputDirectory) ? WatchFolderOutputDirectory : OutputDirectory;
        if ((IsAudioTab || IsVideoTab) && (ActiveQueueItems.FirstOrDefault(item => item.IsSelected) ?? ActiveQueueItems.FirstOrDefault()) is { } media)
            return Path.GetDirectoryName(media.OutputFilePath) ?? ResolveOutputDirectory(media, OutputDirectory, SaveInSourceFolder, PreserveFolderStructure);
        return OutputDirectory;
    }

    [RelayCommand]
    public void ExportDiagnostics()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Xuất gói chẩn đoán",
            Filter = "Gói chẩn đoán VT Media Convert (*.zip)|*.zip",
            FileName = $"VTMediaConvert-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            AddExtension = true,
            DefaultExt = ".zip"
        };

        if (dialog.ShowDialog() != true) return;
        try
        {
            DiagnosticsExportService.CreateArchive(dialog.FileName, FfmpegLocator.ResolveFfmpegPath());
            _dialogs.Info("Đã xuất gói chẩn đoán. Gói này có log ứng dụng và thông tin môi trường cơ bản; không chứa tệp media hay settings.json.", "Xuất chẩn đoán");
        }
        catch (Exception ex)
        {
            AppLogService.Write("Diagnostics", "Không thể xuất gói chẩn đoán.", ex);
            _dialogs.Error($"Không thể xuất gói chẩn đoán: {ex.GetBaseException().Message}", "Xuất chẩn đoán");
        }
    }

    [RelayCommand]
    public async Task CheckForAppUpdateAsync()
    {
        try
        {
            // Không cấu hình manifest riêng thì hỏi kho ứng dụng của nhà phát hành.
            if (string.IsNullOrWhiteSpace(UpdateManifestUrl))
            {
                await CheckStoreForUpdateInteractiveAsync();
                return;
            }
            var currentVersion = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0);
            var update = await _appUpdateService.CheckAndDownloadAsync(UpdateManifestUrl.Trim(), currentVersion);
            if (update is null)
            {
                _dialogs.Info("Bạn đang dùng phiên bản mới nhất.", "Cập nhật");
                return;
            }
            if (!_dialogs.Confirm($"Đã tải phiên bản {update.Version} và xác minh SHA-256. Mở trình cài đặt?\n\nSHA-256: {update.Sha256}\n\nHãy đóng ứng dụng nếu trình cài đặt yêu cầu.", "Sẵn sàng cập nhật")) return;
            Process.Start(new ProcessStartInfo { FileName = update.InstallerPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogService.Write("Update", "Kiểm tra hoặc tải cập nhật thất bại.", ex);
            _dialogs.Error(ex.GetBaseException().Message, "Lỗi cập nhật");
        }
    }

    [RelayCommand]
    public void SelectAll()
    {
        foreach (var file in ActiveQueueItems)
            file.IsSelected = true;
        IsAllSelected = true;
    }

    [RelayCommand]
    public void DeselectAll()
    {
        foreach (var file in ActiveQueueItems)
            file.IsSelected = false;
        IsAllSelected = false;
    }

    [RelayCommand]
    public void ToggleSelectAll()
    {
        bool target = !ActiveQueueItems.All(f => f.IsSelected);
        foreach (var file in ActiveQueueItems)
            file.IsSelected = target;
        IsAllSelected = target;
    }

    [RelayCommand]
    public void OpenFileLocation(AudioFileItem? item)
    {
        if (item == null || string.IsNullOrEmpty(item.FilePath)) return;
        try
        {
            if (File.Exists(item.FilePath))
            {
                Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
            }
        }
        catch (Exception ex)
        {
            AppLogService.Write("UI", "Không mở được vị trí tệp.", ex);
        }
    }

    [RelayCommand]
    public void PlayFilePreview(AudioFileItem? item)
    {
        if (item == null || string.IsNullOrEmpty(item.FilePath) || !File.Exists(item.FilePath)) return;

        if (CurrentPlayingItem == item && IsPlayingAudio)
        {
            _audioPlayer.Pause();
            return;
        }

        if (CurrentPlayingItem != null)
            CurrentPlayingItem.IsPlaying = false;

        CurrentPlayingItem = item;
        item.IsPlaying = true;
        IsPlayerBarVisible = true;
        IsComparingAB = false;
        ComparisonModeText = "Bản Gốc (Source)";
        CanCompareAB = !string.IsNullOrEmpty(item.OutputFilePath) && File.Exists(item.OutputFilePath);

        _audioPlayer.Play(item.FilePath);
        PlaybackDurationSeconds = item.Duration.TotalSeconds;
        PlaybackDurationFormatted = item.DurationFormatted;
    }

    [RelayCommand]
    public void PreviewSelectedMedia()
    {
        var item = AudioFiles.FirstOrDefault(file => file.IsSelected && file.IsVideo)
            ?? AudioFiles.FirstOrDefault(file => file.IsVideo);
        if (item is null)
        {
            _dialogs.Info("Chọn hoặc thêm tệp video trước khi mở xem trước.", "Xem trước video");
            return;
        }
        if (!File.Exists(item.FilePath))
        {
            _dialogs.Warning("Không tìm thấy tệp video nguồn.", "Xem trước video");
            return;
        }
        VideoPreviewPath = item.FilePath;
        IsVideoPreviewOpen = true;
    }

    [RelayCommand]
    public void CloseVideoPreview() => IsVideoPreviewOpen = false;

    [RelayCommand]
    public void AttachExternalSubtitle()
    {
        var targets = AudioFiles.Where(item => item.IsVideo && item.IsSelected).ToList();
        if (targets.Count == 0)
        {
            var firstVideo = AudioFiles.FirstOrDefault(item => item.IsVideo);
            if (firstVideo is not null) targets.Add(firstVideo);
        }
        if (targets.Count == 0) { _dialogs.Info("Hãy thêm video vào hàng đợi trước.", "Gắn phụ đề"); return; }

        var dialog = new OpenFileDialog
        {
            Title = "Chọn phụ đề ngoài để nhúng vào video",
            Filter = "Phụ đề văn bản/ảnh (*.srt;*.ass;*.ssa;*.sup;*.idx)|*.srt;*.ass;*.ssa;*.sup;*.idx|Tất cả tệp (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        foreach (var target in targets) target.ExternalSubtitlePath = dialog.FileName;
        SaveQueueSnapshot();
        StatusSummaryText = $"Đã gắn phụ đề {Path.GetFileName(dialog.FileName)} cho {targets.Count} video.";
    }

    [RelayCommand]
    public async Task ExtractSubtitleAsync()
    {
        var item = AudioFiles.FirstOrDefault(file => file.IsVideo && file.IsSelected)
            ?? AudioFiles.FirstOrDefault(file => file.IsVideo);
        if (item is null) { _dialogs.Info("Hãy thêm video vào hàng đợi trước.", "Trích xuất phụ đề"); return; }
        int subtitleIndex = item.SelectedSubtitleStreamIndex ?? CurrentSettings?.SubtitleStreamIndex ?? -1;
        if (subtitleIndex < 0) { _dialogs.Warning("Chọn track phụ đề trong cấu hình/preset trước khi trích xuất.", "Chưa chọn track"); return; }

        var dialog = new SaveFileDialog
        {
            Title = "Lưu phụ đề trích xuất",
            Filter = "SubRip (*.srt)|*.srt|Advanced SubStation Alpha (*.ass)|*.ass|PGS Blu-ray (*.sup)|*.sup",
            AddExtension = true,
            DefaultExt = ".srt",
            InitialDirectory = ResolveOutputDirectory(item, OutputDirectory, SaveInSourceFolder, PreserveFolderStructure),
            FileName = $"{Path.GetFileNameWithoutExtension(item.FilePath)}.srt"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await _subtitleService.RunAsync(SubtitleService.BuildExtractArguments(item.FilePath, subtitleIndex, dialog.FileName));
            if (!File.Exists(dialog.FileName) || new FileInfo(dialog.FileName).Length == 0)
                throw new InvalidDataException("FFmpeg không tạo được tệp phụ đề hoặc tệp rỗng.");
            _dialogs.Info($"Đã trích xuất phụ đề: {dialog.FileName}", "Hoàn tất");
        }
        catch (Exception ex) { AppLogService.Write("Subtitle", "Trích xuất subtitle thất bại.", ex); _dialogs.Error(ex.GetBaseException().Message, "Lỗi trích xuất subtitle"); }
    }

    [RelayCommand]
    public async Task ConvertSubtitleAsync()
    {
        var open = new OpenFileDialog { Title = "Chọn phụ đề nguồn", Filter = "Phụ đề SRT/ASS (*.srt;*.ass;*.ssa)|*.srt;*.ass;*.ssa", CheckFileExists = true };
        if (open.ShowDialog() != true) return;
        var save = new SaveFileDialog
        {
            Title = "Lưu phụ đề đã chuyển đổi",
            Filter = "SubRip (*.srt)|*.srt|Advanced SubStation Alpha (*.ass)|*.ass",
            AddExtension = true,
            DefaultExt = ".srt",
            InitialDirectory = ResolveFileOutputDirectory(open.FileName, OutputDirectory, SaveInSourceFolder),
            FileName = Path.GetFileNameWithoutExtension(open.FileName) + "_converted.srt"
        };
        if (save.ShowDialog() != true) return;
        if (string.Equals(open.FileName, save.FileName, StringComparison.OrdinalIgnoreCase))
        {
            _dialogs.Warning("Hãy chọn tên khác để giữ tệp phụ đề nguồn.", "Chuyển đổi phụ đề");
            return;
        }
        try
        {
            await _subtitleService.RunAsync(SubtitleService.BuildConvertArguments(open.FileName, save.FileName));
            if (!File.Exists(save.FileName) || new FileInfo(save.FileName).Length == 0)
                throw new InvalidDataException("Không tạo được phụ đề đầu ra hợp lệ.");
            _dialogs.Info($"Đã chuyển đổi phụ đề: {save.FileName}", "Hoàn tất");
        }
        catch (Exception ex) { AppLogService.Write("Subtitle", "Chuyển đổi subtitle thất bại.", ex); _dialogs.Error(ex.GetBaseException().Message, "Lỗi chuyển đổi subtitle"); }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        if (CurrentPlayingItem == null) return;
        _audioPlayer.TogglePlayPause();
    }

    [RelayCommand]
    public void StopPlayback()
    {
        _audioPlayer.Stop();
        if (CurrentPlayingItem != null)
            CurrentPlayingItem.IsPlaying = false;
    }

    [RelayCommand]
    public void ClosePlayerBar()
    {
        _audioPlayer.Stop();
        if (CurrentPlayingItem != null)
            CurrentPlayingItem.IsPlaying = false;
        IsPlayerBarVisible = false;
    }

    [RelayCommand]
    public void SeekPlayback(double positionSeconds)
    {
        _audioPlayer.Seek(TimeSpan.FromSeconds(positionSeconds));
    }

    [RelayCommand]
    public void ToggleABComparison()
    {
        if (CurrentPlayingItem == null || string.IsNullOrEmpty(CurrentPlayingItem.OutputFilePath) || !File.Exists(CurrentPlayingItem.OutputFilePath))
        {
            _dialogs.Info("Bài hát này chưa được chuyển đổi hoặc tệp đầu ra không còn tồn tại trên đĩa.", "Chưa có file chuyển đổi");
            return;
        }

        IsComparingAB = !IsComparingAB;
        if (IsComparingAB)
        {
            ComparisonModeText = $"Bản Đã Chuyển ({SelectedPreset?.Format ?? OutputAudioFormat.FLAC})";
            _audioPlayer.SwitchTrackSeamless(CurrentPlayingItem.OutputFilePath);
        }
        else
        {
            ComparisonModeText = "Bản Gốc (Source)";
            _audioPlayer.SwitchTrackSeamless(CurrentPlayingItem.FilePath);
        }
    }

    partial void OnPlaybackVolumeChanged(double value)
    {
        _audioPlayer.Volume = value;
    }

    // --- FFmpeg manual-install guidance while unsigned downloads remain disabled ---
    [RelayCommand]
    public Task DownloadFfmpeg()
    {
        _dialogs.Warning(
            $"{FfmpegDownloaderService.DisabledReason}\n\nHãy cài FFmpeg từ nguồn chính thức theo cách thủ công, rồi đặt ffmpeg.exe trong thư mục tools cạnh ứng dụng hoặc thêm FFmpeg vào PATH của Windows.",
            "FFmpeg cần cài thủ công");
        return Task.CompletedTask;
    }

    // --- 3. Spectral Analyzer & Fake Hi-Res Detector Command ---
    [RelayCommand]
    public async Task DetectFakeHiRes(AudioFileItem? item)
    {
        item ??= (CurrentPlayingItem is { } playing && IsInActiveQueue(playing) ? playing : null)
            ?? ActiveQueueItems.FirstOrDefault(f => f.IsSelected) ?? ActiveQueueItems.FirstOrDefault();
        if (item == null)
        {
            _dialogs.Info("Vui lòng chọn một bài hát để kiểm tra phổ tần số.", "Chưa chọn tệp");
            return;
        }

        SelectedSpectrumItem = item;
        CurrentSpectrogramPath = item.SpectrogramImagePath;
        SpectrogramAnalysisSummary = "Đang phân tích phổ tần số và xuất hình ảnh Spectrogram...";
        IsGeneratingSpectrogram = true;
        IsAnalyzingSpectrum = true;
        IsSpectrogramModalOpen = true;

        var result = await _spectralAnalyzer.AnalyzeAsync(item);
        IsAnalyzingSpectrum = false;

        item.IsSuspectedFakeHiRes = result.IsSuspectedFakeHiRes;
        item.SpectralAnalysisSummary = result.SummaryText;
        item.SpectrogramImagePath = result.SpectrogramImagePath;

        CurrentSpectrogramPath = result.SpectrogramImagePath;
        SpectrogramAnalysisSummary = result.SummaryText;
        IsSuspectedFakeInSpectrum = result.IsSuspectedFakeHiRes;
        IsGeneratingSpectrogram = false;
    }

    [RelayCommand]
    public void CloseSpectrogramModal()
    {
        IsSpectrogramModalOpen = false;
    }

    [RelayCommand]
    public void OpenSpectrogramImageInViewer()
    {
        if (!string.IsNullOrEmpty(CurrentSpectrogramPath) && File.Exists(CurrentSpectrogramPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = CurrentSpectrogramPath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _dialogs.Warning($"Không thể mở ảnh: {ex.Message}", "Lỗi");
            }
        }
    }

    [RelayCommand]
    public void CopySpectrogramToClipboard()
    {
        if (!string.IsNullOrEmpty(CurrentSpectrogramPath) && File.Exists(CurrentSpectrogramPath))
        {
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(CurrentSpectrogramPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                Clipboard.SetImage(bitmap);
                _dialogs.Info("Đã sao chép hình ảnh phổ tần số vào Clipboard thành công!", "Thông báo");
            }
            catch (Exception ex)
            {
                _dialogs.Warning($"Không thể sao chép ảnh: {ex.Message}", "Lỗi");
            }
        }
    }

    // --- 4. Batch Tag & Artwork Editor Commands ---
    [RelayCommand]
    public void OpenTagEditor(AudioFileItem? item = null)
    {
        if (item != null)
        {
            foreach (var f in ActiveQueueItems)
                f.IsSelected = (f == item);
        }

        var selected = ActiveQueueItems.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
            selected = ActiveQueueItems.ToList();

        if (selected.Count == 0)
        {
            _dialogs.Info("Vui lòng thêm hoặc chọn bài hát để sửa thông tin Tag/Bìa.", "Chưa có bài hát");
            return;
        }

        TagEditorSelectionSummary = selected.Count == 1
            ? $"Đang chỉnh sửa bài hát: {selected[0].Title}"
            : $"Đang áp dụng cho {selected.Count} bài hát trong hàng đợi";

        var first = selected.First();
        TagEditorArtist = selected.All(s => s.Artist == first.Artist) ? first.Artist : string.Empty;
        TagEditorAlbum = selected.All(s => s.Album == first.Album) ? first.Album : string.Empty;
        TagEditorGenre = selected.All(s => s.Genre == first.Genre) ? first.Genre : string.Empty;
        TagEditorYear = selected.All(s => s.Year == first.Year && s.Year > 0) ? first.Year.ToString() : string.Empty;
        TagEditorCoverArt = first.CoverArtThumbnail;
        TagEditorCoverArtBytes = null;
        IsTagEditorOpen = true;
    }

    [RelayCommand]
    public void PickTagEditorCoverArt()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn ảnh bìa Album (Cover Art)",
            Filter = "Tệp hình ảnh (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp|Tất cả tệp (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(dialog.FileName);
                var thumbnail = FormatHelpers.BytesToBitmapImage(bytes, 200)
                    ?? throw new InvalidDataException("Không đọc được ảnh bìa đã chọn.");
                TagEditorCoverArtBytes = bytes;
                TagEditorCoverArt = thumbnail;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _dialogs.Warning(ex.Message, "Ảnh bìa");
            }
        }
    }

    [RelayCommand]
    public void ApplyTagEditor()
    {
        var selected = ActiveQueueItems.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0) selected = ActiveQueueItems.ToList();

        uint.TryParse(TagEditorYear, out uint parsedYear);

        foreach (var item in selected)
        {
            if (!string.IsNullOrWhiteSpace(TagEditorArtist)) item.Artist = TagEditorArtist.Trim();
            if (!string.IsNullOrWhiteSpace(TagEditorAlbum)) item.Album = TagEditorAlbum.Trim();
            if (!string.IsNullOrWhiteSpace(TagEditorGenre)) item.Genre = TagEditorGenre.Trim();
            if (parsedYear > 0) item.Year = parsedYear;
            if (TagEditorCoverArtBytes is { Length: > 0 } cover)
            {
                item.CoverArtOverrideBytes = cover;
                item.HasCoverArt = true;
                item.CoverArtThumbnail = TagEditorCoverArt;
            }
        }
        ScheduleQueueSnapshotSave();
        IsTagEditorOpen = false;
        _dialogs.Info($"Đã cập nhật siêu dữ liệu thành công cho {selected.Count} bài hát!", "Cập nhật thành công");
    }

    [RelayCommand]
    public void CloseTagEditor()
    {
        IsTagEditorOpen = false;
    }

    // --- 5. Presets Manager Commands ---
    [RelayCommand]
    public void SaveCurrentAsNewPreset()
    {
        if (CurrentSettings == null) return;
        string name = string.IsNullOrWhiteSpace(NewCustomPresetName) ? $"Hồ sơ {DateTime.Now:HH:mm dd/MM}" : NewCustomPresetName.Trim();
        var preset = CurrentSettings.Clone(name);
        preset.Id = $"user_preset_{Guid.NewGuid():N}";
        Presets.Insert(0, preset);
        SelectedPreset = preset;
        NewCustomPresetName = string.Empty;
        SaveUserPresets();
        _dialogs.Info($"Đã lưu hồ sơ \"{name}\" thành công! Hồ sơ này sẽ được lưu giữ vĩnh viễn.", "Lưu Preset");
    }

    [RelayCommand]
    public void ExportCurrentPreset()
    {
        var preset = CurrentSettings ?? SelectedPreset;
        if (preset is null) return;
        var dialog = new SaveFileDialog { Title = "Xuất hồ sơ chuyển đổi", Filter = "VT preset (*.vtmpreset.json)|*.vtmpreset.json|JSON (*.json)|*.json", FileName = $"{SanitizeFileName(preset.Name)}.vtmpreset.json" };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(preset, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { AppLogService.Write("Preset", "Không thể xuất preset.", ex); _dialogs.Error(ex.GetBaseException().Message, "Xuất preset"); }
    }

    [RelayCommand]
    public void ImportPreset()
    {
        var dialog = new OpenFileDialog { Title = "Nhập hồ sơ chuyển đổi", Filter = "VT preset (*.vtmpreset.json;*.json)|*.vtmpreset.json;*.json|JSON (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var preset = JsonSerializer.Deserialize<ConversionPreset>(File.ReadAllText(dialog.FileName));
            if (preset is null || string.IsNullOrWhiteSpace(preset.Name)) throw new InvalidDataException("Tệp không chứa một hồ sơ chuyển đổi hợp lệ.");
            preset.Id = $"user_preset_{Guid.NewGuid():N}";
            Presets.Insert(0, preset);
            SelectedPreset = preset;
            SaveUserPresets();
            _dialogs.Info($"Đã nhập hồ sơ ‘{preset.Name}’.", "Nhập preset");
        }
        catch (Exception ex) { AppLogService.Write("Preset", $"Không thể nhập preset '{Path.GetFileName(dialog.FileName)}'.", ex); _dialogs.Error(ex.GetBaseException().Message, "Nhập preset"); }
    }

    [RelayCommand]
    public void DeleteCustomPreset(ConversionPreset? preset)
    {
        preset ??= SelectedPreset;
        if (preset != null && Presets.Contains(preset) && preset.Id.StartsWith("user_preset_"))
        {
            Presets.Remove(preset);
            SaveUserPresets();
            SelectedPreset = Presets.FirstOrDefault();
            _dialogs.Info($"Đã xóa hồ sơ \"{preset.Name}\".", "Xóa Preset");
        }
    }

    [RelayCommand]
    public void RemoveItem(AudioFileItem? item)
    {
        if (item != null && AudioFiles.Contains(item))
        {
            if (IsConverting && item.Status == ConversionStatus.Converting)
            {
                _dialogs.Warning("Mục này đang được chuyển đổi — không thể xóa giữa chừng.", "Đang chuyển đổi");
                return;
            }
            DiscImageAudioService.TryDelete(item.TemporarySourcePath);
            AudioFiles.Remove(item);
            UpdateSummary();
        }
    }

    [RelayCommand]
    public async Task StartConversion()
    {
        if (IsConverting) return;

        var items = ActiveQueueItems.ToArray();
        if (items.Length == 0)
        {
            _dialogs.Info("Vui lòng thêm ít nhất một tệp vào tab hiện tại để bắt đầu chuyển đổi.", "Chưa có tệp");
            return;
        }

        await RunConversionBatchAsync(items, CurrentSettings ?? SelectedPreset, persistSettings: true);
    }

    private async Task RunConversionBatchAsync(
        IReadOnlyList<AudioFileItem> requestedItems, ConversionPreset? preset, CancellationToken? watchSessionToken = null,
        bool persistSettings = false)
    {
        // ReplayGain rewrites the source files, so nothing may read them meanwhile.
        if (watchSessionToken is null && IsReplayGainScanning)
        {
            _dialogs.Warning("Đang ghi thẻ ReplayGain vào tệp gốc — vui lòng chờ hoàn tất hoặc dừng quét rồi chuyển đổi.", ReplayGainTitle);
            return;
        }

        if (watchSessionToken is { } token)
            await _conversionBatchGate.WaitAsync(token);
        else if (!await _conversionBatchGate.WaitAsync(0))
            return;

        try
        {
            // A watched file is not dropped: it waits for the scan to end.
            while (watchSessionToken is { } waiting && IsReplayGainScanning)
                await Task.Delay(500, waiting);
            watchSessionToken?.ThrowIfCancellationRequested();
            if (_disposed) return;

            var queuedItems = AudioFiles.ToHashSet();
            var batch = requestedItems.Where(item => queuedItems.Contains(item) &&
                (watchSessionToken is null || item.Status == ConversionStatus.Ready)).ToList();
            if (watchSessionToken is not null)
            {
                batch.RemoveAll(item =>
                {
                    if (IsCurrentWatchFolderVersion(item)) return false;
                    item.Status = ConversionStatus.Cancelled;
                    item.ErrorMessage = "Tệp nguồn đã thay đổi trước khi bắt đầu chuyển đổi.";
                    return true;
                });
            }
            if (batch.Count > 0)
                await ConvertBatchAsync(batch, preset?.Clone(), persistSettings);
        }
        finally
        {
            _conversionBatchGate.Release();
        }
    }

    private async Task ConvertBatchAsync(IReadOnlyList<AudioFileItem> batch, ConversionPreset? activePreset, bool persistSettings)
    {
        if (!IsFfmpegAvailable)
        {
            _dialogs.Error("Không tìm thấy FFmpeg trên hệ thống. Vui lòng kiểm tra lại cài đặt FFmpeg.", "Lỗi FFmpeg");
            return;
        }

        if (activePreset == null)
        {
            _dialogs.Warning("Vui lòng chọn hoặc tùy chỉnh một định dạng đầu ra.", "Chưa chọn định dạng");
            return;
        }

        var filesToConvert = batch.Where(f => f.Status != ConversionStatus.Completed).ToList();
        bool resetCompletedItems = filesToConvert.Count == 0;
        if (resetCompletedItems)
            filesToConvert = batch.ToList();

        string outputDirectory = OutputDirectory;
        bool saveInSourceFolder = SaveInSourceFolder;
        bool preserveFolderStructure = PreserveFolderStructure;
        if (!TryPrepareOutputDirectory(filesToConvert, outputDirectory, saveInSourceFolder, preserveFolderStructure, out string preflightError))
        {
            _dialogs.Warning(preflightError, "Kiểm tra trước khi chuyển đổi");
            return;
        }

        if (persistSettings)
            SaveSettings();

        if (resetCompletedItems)
        {
            // Reset all if all were already completed
            foreach (var f in filesToConvert)
            {
                f.Status = ConversionStatus.Ready;
                f.Progress = 0;
                f.ErrorMessage = null;
            }
        }

        IsConverting = true;
        if (IsQueuePaused)
            ResumeQueue();
        IsConversionFinished = false;
        IsConversionModalOpen = true; // Open the modern conversion progress popup!

        _conversionCts = new CancellationTokenSource();
        var token = _conversionCts.Token;

        int totalCount = filesToConvert.Count;
        TotalFilesCount = totalCount;
        CompletedFilesCount = 0;
        int completedCount = 0;
        int failedCount = 0;
        int cancelledCount = 0;
        int processedCount = 0;
        var stopwatch = Stopwatch.StartNew();
        var progressSync = new object();

        OverallProgress = 0;
        var timeEstimates = filesToConvert.Select(item =>
        {
            var preset = item.PresetOverride ?? activePreset;
            bool gpu = preset.TargetMediaType == MediaType.Video && preset.UseGpuAcceleration &&
                _converterService is FfmpegAudioConverterService ffmpeg && ffmpeg.GpuCapabilities?.HasHardwareEncoder == true;
            return ConversionEstimateService.Estimate(preset, item.Duration.TotalSeconds, gpu);
        }).ToList();
        string estimateSuffix = timeEstimates.Count > 0 && timeEstimates.All(estimate => estimate.HasValue)
            ? $" • Dự kiến {FormatHelpers.FormatDuration(TimeSpan.FromSeconds(timeEstimates.Sum(estimate => estimate!.Value.TotalSeconds)))} (theo lịch sử máy này)"
            : " • Chưa đủ lịch sử tương ứng để dự báo thời gian";
        string targetLabel = activePreset.TargetMediaType == MediaType.Video
            ? $"{activePreset.VideoContainer} ({activePreset.VideoCodec})"
            : $"{activePreset.Format} ({activePreset.Extension})";
        OverallProgressText = $"Đang chuyển đổi {totalCount} tệp sang {targetLabel}...{estimateSuffix}";
        ElapsedTimeText = "00:00";
        RemainingTimeText = "Đang tính...";
        CurrentSpeedText = "Đang bắt đầu...";

        // Multi-threaded parallel processing using SemaphoreSlim
        int maxDegreeOfParallelism = UseAutomaticPerformanceTuning
            ? PerformanceProfile.GetRecommendedWorkerCount(filesToConvert.Any(item => (item.PresetOverride ?? activePreset).UseGpuAcceleration))
            : Math.Clamp(MaxParallelThreads, 1, 32);
        using var semaphore = new SemaphoreSlim(maxDegreeOfParallelism);

        var tasks = filesToConvert.Select(async item =>
        {
            bool semaphoreAcquired = false;
            try
            {
                await semaphore.WaitAsync(token);
                semaphoreAcquired = true;
                await _queueDispatchGate.WaitAsync(token);
                _queueDispatchGate.Release();
                if (token.IsCancellationRequested)
                {
                    item.Status = ConversionStatus.Cancelled;
                    Interlocked.Increment(ref cancelledCount);
                    return;
                }

                item.Status = ConversionStatus.Converting;
                item.Progress = 0;
                item.ErrorMessage = null;
                CurrentConvertingFile = $"{item.Title} - {item.Artist}";

                var itemPreset = item.PresetOverride ?? activePreset;
                if (itemPreset.TargetMediaType == MediaType.Video &&
                    !string.IsNullOrWhiteSpace(item.ExternalSubtitlePath) && !File.Exists(item.ExternalSubtitlePath))
                    throw new FileNotFoundException("Không tìm thấy tệp phụ đề ngoài đã gắn với video.", item.ExternalSubtitlePath);
                string targetDir = ResolveOutputDirectory(item, outputDirectory, saveInSourceFolder, preserveFolderStructure);

                // A name built from the pattern is rebuilt every run; names set by CUE/disc import stay.
                if (item.SuggestedOutputBaseName is null || item.IsOutputBaseNameFromPattern)
                {
                    item.SuggestedOutputBaseName = BuildOutputBaseName(item);
                    item.IsOutputBaseNameFromPattern = true;
                }
                var progressReporter = new Progress<ConversionProgressInfo>(p =>
                {
                    item.Progress = p.Percentage;
                    item.Speed = p.Speed;
                    if (!string.IsNullOrEmpty(p.Speed))
                        CurrentSpeedText = p.Speed;

                    lock (progressSync)
                        UpdateOverallProgressFromItems(filesToConvert, totalCount, stopwatch.Elapsed);
                });

                bool success = false;
                const int maxAutomaticRetries = 2;
                for (int attempt = 0; attempt <= maxAutomaticRetries; attempt++)
                {
                    success = await _converterService.ConvertAsync(
                        item,
                        itemPreset,
                        targetDir,
                        token,
                        progressReporter,
                        DeepOutputVerification);
                    if (success || item.Status != ConversionStatus.Failed || attempt == maxAutomaticRetries ||
                        !ShouldAutomaticallyRetry(item.ErrorMessage))
                    {
                        break;
                    }

                    AppLogService.Write("Queue", $"Tự thử lại lần {attempt + 1}/{maxAutomaticRetries} cho '{item.FileName}'. Lỗi: {item.ErrorMessage}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt + 1), token);
                    item.Status = ConversionStatus.Converting;
                    item.Progress = 0;
                    item.ErrorMessage = null;
                }

                if (success)
                {
                    await VerifyConvertedOutputAsync(item, itemPreset, token, DeepOutputVerification);
                    if (item.Status == ConversionStatus.Failed)
                        Interlocked.Increment(ref failedCount);
                    else
                    {
                        RememberProducedOutput(item.OutputFilePath);
                        int done = Interlocked.Increment(ref completedCount);
                        CompletedFilesCount = done;
                    }
                }
                else if (item.Status == ConversionStatus.Failed)
                {
                    Interlocked.Increment(ref failedCount);
                }
                else if (item.Status == ConversionStatus.Cancelled)
                {
                    Interlocked.Increment(ref cancelledCount);
                }
            }
            catch (OperationCanceledException)
            {
                item.Status = ConversionStatus.Cancelled;
                Interlocked.Increment(ref cancelledCount);
            }
            catch (Exception ex)
            {
                item.Status = ConversionStatus.Failed;
                item.ErrorMessage = ex.Message;
                Interlocked.Increment(ref failedCount);
            }
            finally
            {
                if (semaphoreAcquired)
                    semaphore.Release();

                int processed = Interlocked.Increment(ref processedCount);
                var elapsed = stopwatch.Elapsed;
                ElapsedTimeText = FormatHelpers.FormatDuration(elapsed);
                lock (progressSync)
                    UpdateOverallProgressFromItems(filesToConvert, totalCount, elapsed, processed);
            }
        });

        try
        {
            await Task.WhenAll(tasks);
            stopwatch.Stop();

            IsConversionFinished = true;
            ElapsedTimeText = FormatHelpers.FormatDuration(stopwatch.Elapsed);
            RemainingTimeText = "00:00";

            if (token.IsCancellationRequested)
            {
                OverallProgressText = "Đã dừng chuyển đổi theo yêu cầu.";
                FinishedSummaryText = "Đã tạm dừng chuyển đổi theo yêu cầu.";
            }
            else
            {
                OverallProgress = 100;
                OverallProgressText = $"Hoàn tất {CompletedFilesCount}/{totalCount} tệp trong {FormatHelpers.FormatDuration(stopwatch.Elapsed)}!" + (failedCount > 0 ? $" ({failedCount} lỗi)" : "");
                string duration = FormatHelpers.FormatDuration(stopwatch.Elapsed);
                FinishedSummaryText = CompletedFilesCount == 0
                    ? $"Không chuyển đổi được tệp nào ({failedCount}/{totalCount} tệp lỗi). Kiểm tra thông báo lỗi trong bảng danh sách."
                    : failedCount > 0
                        ? $"Đã chuyển đổi {CompletedFilesCount}/{totalCount} tệp trong {duration}.\n(Lưu ý: Có {failedCount} tệp lỗi, kiểm tra bảng danh sách)"
                        : $"Xuất sắc! Đã chuyển đổi thành công {CompletedFilesCount}/{totalCount} tệp trong thời gian {duration}.";
                var completedItems = filesToConvert.Where(item => item.Status == ConversionStatus.Completed).ToList();
                ExecutePostConversionAction(completedItems);
                string cleanupSummary = await CleanupConvertedSourcesAsync(completedItems);
                if (cleanupSummary.Length > 0)
                    FinishedSummaryText += cleanupSummary;
                // Watch-folder batches convert one file at a time: only notify them about failures.
                if (persistSettings || failedCount > 0)
                    RaiseNotification(failedCount > 0 ? "Chuyển đổi xong (có lỗi)" : "Chuyển đổi xong",
                        $"{CompletedFilesCount}/{totalCount} tệp thành công trong {duration}" + (failedCount > 0 ? $", {failedCount} tệp lỗi." : "."),
                        warning: failedCount > 0);
            }
        }
        catch (OperationCanceledException)
        {
            IsConversionFinished = true;
            OverallProgressText = "Đã hủy chuyển đổi.";
            FinishedSummaryText = "Đã hủy tác vụ chuyển đổi.";
        }
        finally
        {
            bool hadFailures = failedCount > 0 && !token.IsCancellationRequested;
            if (IsQueuePaused)
            {
                try
                {
                    if (_converterService is FfmpegAudioConverterService ffmpeg)
                        ffmpeg.ResumeActiveProcesses();
                }
                catch (Exception ex)
                {
                    AppLogService.Write("Queue", "Lỗi khôi phục tiến trình FFmpeg khi kết thúc hàng đợi.", ex);
                }
                IsQueuePaused = false;
                _queueDispatchGate.Release();
            }
            IsConverting = false;
            HasUnseenFailure |= hadFailures;
            _conversionCts?.Dispose();
            _conversionCts = null;
            SaveQueueSnapshot();
        }
    }

    private void UpdateOverallProgressFromItems(IReadOnlyCollection<AudioFileItem> items, int totalCount, TimeSpan elapsed, int? processedCount = null)
    {
        if (totalCount <= 0) return;
        double completedUnits = items.Sum(item => item.Status is ConversionStatus.Completed or ConversionStatus.Failed or ConversionStatus.Cancelled
            ? 100d
            : Math.Clamp(item.Progress, 0, 100));
        double progress = Math.Clamp(completedUnits / totalCount, 0, 100);
        OverallProgress = progress;
        ElapsedTimeText = FormatHelpers.FormatDuration(elapsed);

        if (progress >= 99.99)
        {
            RemainingTimeText = "00:00";
        }
        else if (progress > 0.01)
        {
            double remainingSeconds = elapsed.TotalSeconds * (100 - progress) / progress;
            RemainingTimeText = FormatHelpers.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, remainingSeconds)));
        }
        else
        {
            RemainingTimeText = "Đang tính...";
        }

        int done = processedCount ?? items.Count(item => item.Status is ConversionStatus.Completed or ConversionStatus.Failed or ConversionStatus.Cancelled);
        OverallProgressText = $"Đã xử lý {done}/{totalCount} tệp ({progress:0.0}%) • Còn lại: {RemainingTimeText}";
    }

    [RelayCommand]
    public void PauseQueue()
    {
        if (!IsConverting || IsQueuePaused) return;
        // Workers hold the gate only for an instant; wait briefly instead of silently ignoring the click.
        if (!_queueDispatchGate.Wait(TimeSpan.FromSeconds(2)))
        {
            _dialogs.Warning("Hàng đợi đang bận, vui lòng thử tạm dừng lại.", "Tạm dừng");
            return;
        }
        try
        {
            if (_converterService is FfmpegAudioConverterService ffmpeg)
                ffmpeg.PauseActiveProcesses();
            IsQueuePaused = true;
            OverallProgressText = "Đã tạm dừng hàng đợi và các tiến trình FFmpeg đang chạy.";
            AppLogService.Write("Queue", "Người dùng tạm dừng toàn bộ hàng đợi và tiến trình FFmpeg đang chạy.");
        }
        catch (Exception ex)
        {
            _queueDispatchGate.Release();
            _dialogs.Error($"Không thể tạm dừng tiến trình chuyển đổi: {ex.Message}", "Tạm dừng thất bại");
        }
    }

    [RelayCommand]
    public void ResumeQueue()
    {
        if (!IsQueuePaused) return;
        try
        {
            if (_converterService is FfmpegAudioConverterService ffmpeg)
                ffmpeg.ResumeActiveProcesses();
            IsQueuePaused = false;
            _queueDispatchGate.Release();
            OverallProgressText = "Đang tiếp tục hàng đợi...";
            AppLogService.Write("Queue", "Người dùng tiếp tục hàng đợi và các tiến trình FFmpeg.");
        }
        catch (Exception ex)
        {
            _dialogs.Error($"Không thể tiếp tục một tiến trình FFmpeg: {ex.Message}", "Tiếp tục thất bại");
        }
    }

    private static bool ShouldAutomaticallyRetry(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage)) return true;
        string error = errorMessage.ToLowerInvariant();
        return !new[] { "no such file", "cannot find the file", "could not find file", "không tìm thấy tệp phụ đề", "invalid data found", "permission denied", "no space left", "disk full", "does not contain any stream" }
            .Any(error.Contains);
    }

    [RelayCommand]
    public void CancelConversion()
    {
        if (!IsConverting || _conversionCts == null) return;
        _conversionCts.Cancel();
        OverallProgressText = "Đang dừng các tác vụ...";
        CurrentSpeedText = "Đang dừng...";
    }

    [RelayCommand]
    public async Task RetryFailed()
    {
        if (IsConverting)
            return;

        var failed = ActiveQueueItems.Where(f => f.Status == ConversionStatus.Failed).ToArray();
        foreach (var item in failed)
        {
            item.Status = ConversionStatus.Ready;
            item.Progress = 0;
            item.ErrorMessage = null;
        }

        await RunConversionBatchAsync(failed, CurrentSettings ?? SelectedPreset, persistSettings: true);
    }

    internal static string ResolveFileOutputDirectory(string sourcePath, string outputDirectory, bool saveInSourceFolder) =>
        saveInSourceFolder ? Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? outputDirectory : outputDirectory;

    private static string ResolveDiscOutputDirectory(string sourcePath, string outputDirectory)
    {
        string directory = Directory.Exists(sourcePath) ? Path.GetFullPath(sourcePath)
            : ResolveFileOutputDirectory(sourcePath, outputDirectory, saveInSourceFolder: true);
        string? root = Path.GetPathRoot(directory);
        return root is { Length: >= 2 } && root[1] == ':' && new DriveInfo(root).DriveType == DriveType.CDRom
            ? outputDirectory : directory;
    }

    internal static string ResolveOutputDirectory(AudioFileItem item, string outputDirectory, bool saveInSourceFolder, bool preserveFolderStructure)
    {
        string sourcePath = item.SourceFilePath ?? item.FilePath;
        if (saveInSourceFolder)
            return item.DiscSourcePath is { Length: > 0 } discSource
                ? ResolveDiscOutputDirectory(discSource, outputDirectory)
                : ResolveFileOutputDirectory(sourcePath, outputDirectory, saveInSourceFolder: true);

        string? outputOverride = item.OutputDirectoryOverride;
        string targetRoot = !string.IsNullOrWhiteSpace(outputOverride) ? outputOverride : outputDirectory;

        if (preserveFolderStructure)
        {
            string sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(item.ImportRootDirectory))
            {
                string relative = Path.GetRelativePath(item.ImportRootDirectory, sourceDirectory);
                if (relative == ".")
                    return targetRoot;
                if (!Path.IsPathRooted(relative) && relative != ".." &&
                    !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    return Path.Combine(targetRoot, relative);
            }

            string parentName = Path.GetFileName(sourceDirectory);
            if (!string.IsNullOrWhiteSpace(parentName))
                targetRoot = Path.Combine(targetRoot, SanitizeFileName(parentName));
        }

        return targetRoot;
    }

    internal static bool HasValidCompletedOutput(string? outputFilePath)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
            return false;

        try
        {
            return File.Exists(outputFilePath) && new FileInfo(outputFilePath).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool TryPrepareOutputDirectory(IReadOnlyCollection<AudioFileItem> items, string outputDirectory,
        bool saveInSourceFolder, bool preserveFolderStructure, out string error)
    {
        error = string.Empty;
        try
        {
            var outputDirectories = items.Select(item => ResolveOutputDirectory(item, outputDirectory, saveInSourceFolder, preserveFolderStructure))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (string directory in outputDirectories)
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, $".vt-write-test-{Guid.NewGuid():N}.tmp");
                using (File.Create(probe)) { }
                File.Delete(probe);
            }

            foreach (var volumeGroup in items.GroupBy(item =>
                         Path.GetPathRoot(Path.GetFullPath(ResolveOutputDirectory(item, outputDirectory, saveInSourceFolder, preserveFolderStructure))) ?? string.Empty,
                         StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(volumeGroup.Key))
                    continue;

                var drive = new DriveInfo(volumeGroup.Key);
                long estimatedBytes = 0;
                foreach (var item in volumeGroup)
                {
                    long itemEstimate = EstimateConversionOutputBytes(item);
                    estimatedBytes = estimatedBytes > long.MaxValue - itemEstimate
                        ? long.MaxValue
                        : estimatedBytes + itemEstimate;
                }

                long required = estimatedBytes > long.MaxValue - 100L * 1024 * 1024
                    ? long.MaxValue
                    : estimatedBytes + 100L * 1024 * 1024;
                if (drive.AvailableFreeSpace < required)
                {
                    error = $"Không đủ dung lượng trên ổ {volumeGroup.Key}. Cần khoảng {FormatHelpers.FormatFileSize(required)}, còn {FormatHelpers.FormatFileSize(drive.AvailableFreeSpace)}.";
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"Không thể ghi vào thư mục xuất: {ex.Message}";
            return false;
        }
    }

    private long EstimateConversionOutputBytes(AudioFileItem item)
    {
        var preset = item.PresetOverride ?? CurrentSettings;
        double duration = Math.Max(1, item.Duration.TotalSeconds);
        if (preset is null || preset.IsStreamCopy || preset.IsCrfMode)
            return Math.Max(1L * 1024 * 1024, (long)(Math.Max(1, item.FileSizeBytes) * 1.25));

        if (preset.TargetMediaType == MediaType.Video)
        {
            long estimate = EstimateVideoOutputBytes(duration, preset.GetEffectiveVideoBitrate(), preset.GetEffectiveVideoAudioBitrate());
            return estimate > 0 ? estimate : Math.Max(1L * 1024 * 1024, (long)(Math.Max(1, item.FileSizeBytes) * 1.25));
        }

        if (preset.IsLossless)
        {
            int sampleRate = preset.Resampling switch
            {
                ResampleQuality.CD_44k => 44_100,
                ResampleQuality.Studio_48k => 48_000,
                ResampleQuality.HiRes_96k => 96_000,
                ResampleQuality.HiRes_192k => 192_000,
                _ => item.SampleRate > 0 ? item.SampleRate : 44_100
            };
            int bitsPerSample = preset.BitDepth switch
            {
                BitDepthOption.Bits_16 => 16,
                BitDepthOption.Bits_24 => 24,
                BitDepthOption.Bits_32Float => 32,
                _ => item.BitsPerSample > 0 ? item.BitsPerSample : 16
            };
            return EstimateAudioOutputBytes(duration, preset.Format, preset.Bitrate, sampleRate, item.Channels, bitsPerSample);
        }

        return EstimateAudioOutputBytes(duration, preset.Format, preset.Bitrate, item.SampleRate, item.Channels, item.BitsPerSample);
    }

    private static double ParseBitrateBits(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        string normalized = value.Trim().ToLowerInvariant();
        double multiplier = normalized.EndsWith("m", StringComparison.Ordinal) ? 1_000_000 :
            normalized.EndsWith("k", StringComparison.Ordinal) ? 1_000 : 1;
        string number = multiplier == 1 ? normalized : normalized[..^1];
        return double.TryParse(number, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double rate) ? rate * multiplier : 0;
    }

    internal static long EstimateVideoOutputBytes(double durationSeconds, string videoBitrate, string audioBitrate)
    {
        double videoBits = ParseBitrateBits(videoBitrate);
        if (videoBits <= 0 || durationSeconds <= 0) return 0;
        double audioBits = ParseBitrateBits(audioBitrate);
        double estimate = durationSeconds * (videoBits + Math.Max(0, audioBits)) / 8 * 1.15;
        return estimate >= long.MaxValue ? long.MaxValue : (long)Math.Ceiling(estimate);
    }

    internal static async Task VerifyConvertedOutputAsync(
        AudioFileItem item,
        ConversionPreset preset,
        CancellationToken cancellationToken,
        bool deepOutputVerification)
    {
        string? outputPath = item.OutputFilePath;
        if (string.IsNullOrWhiteSpace(outputPath) || !File.Exists(outputPath))
        {
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = "Không tìm thấy tệp đầu ra sau khi tiến trình FFmpeg báo hoàn tất.";
            item.VerificationSummary = item.ErrorMessage;
            return;
        }

        if (new FileInfo(outputPath).Length <= 0)
        {
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = "Tệp đầu ra rỗng (0 byte); tác vụ không được xem là thành công.";
            item.VerificationSummary = item.ErrorMessage;
            return;
        }

        try
        {
            var probe = await FfprobeService.ProbeAsync(outputPath, cancellationToken);
            if (probe is null)
            {
                item.VerificationSummary = deepOutputVerification
                    ? "FFmpeg đã giải mã toàn bộ đầu ra. Không đọc được metadata/thời lượng."
                    : "FFmpeg đã giải mã mẫu đầu ra. Không đọc được metadata/thời lượng.";
                return;
            }

            bool expectedStreamExists = preset.TargetMediaType == MediaType.Video ? probe.HasVideo : probe.HasAudio;
            if (!expectedStreamExists)
            {
                item.Status = ConversionStatus.Failed;
                item.ErrorMessage = $"Đầu ra thiếu luồng {(preset.TargetMediaType == MediaType.Video ? "video" : "audio")} bắt buộc.";
                item.VerificationSummary = item.ErrorMessage;
                return;
            }

            if (preset.TargetMediaType == MediaType.Video && item.Channels > 0 && !probe.HasAudio)
            {
                item.Status = ConversionStatus.Failed;
                item.ErrorMessage = "Đầu ra thiếu luồng audio dù nguồn có audio.";
                item.VerificationSummary = item.ErrorMessage;
                return;
            }
            bool subtitleWasRequested = preset.TargetMediaType == MediaType.Video && !preset.BurnInSubtitle &&
                (FfmpegAudioConverterService.GetSelectedSubtitleOrdinal(item, preset).HasValue ||
                 !string.IsNullOrWhiteSpace(item.ExternalSubtitlePath));
            if (subtitleWasRequested && !probe.HasSubtitles)
            {
                item.Status = ConversionStatus.Failed;
                item.ErrorMessage = "Đầu ra thiếu track phụ đề đã chọn.";
                item.VerificationSummary = item.ErrorMessage;
                return;
            }
            TimeSpan expectedDuration = FfmpegAudioConverterService.GetOutputDuration(item, preset);
            if (expectedDuration > TimeSpan.Zero && probe.Duration > TimeSpan.Zero)
            {
                TimeSpan tolerance = TimeSpan.FromSeconds(Math.Max(2, expectedDuration.TotalSeconds * 0.05));
                if (Math.Abs((probe.Duration - expectedDuration).TotalSeconds) > tolerance.TotalSeconds)
                {
                    item.Status = ConversionStatus.Failed;
                    item.ErrorMessage = $"Thời lượng đầu ra ({FormatHelpers.FormatDuration(probe.Duration)}) lệch đáng kể so với dự kiến ({FormatHelpers.FormatDuration(expectedDuration)}).";
                    item.VerificationSummary = item.ErrorMessage;
                    return;
                }
            }
            if (Path.GetExtension(outputPath).Equals(".mkv", StringComparison.OrdinalIgnoreCase) &&
                item.ChapterMarkers.Count > 0 && !preset.ChangesSpeed && probe.ChapterCount == 0)
            {
                item.Status = ConversionStatus.Failed;
                item.ErrorMessage = "Đầu ra MKV không có chapter marks như yêu cầu.";
                item.VerificationSummary = item.ErrorMessage;
                return;
            }

            string durationText = probe.Duration > TimeSpan.Zero ? FormatHelpers.FormatDuration(probe.Duration) : "không xác định thời lượng";
            string decodeLevel = deepOutputVerification ? "đã giải mã toàn bộ" : "đã giải mã mẫu 10 giây";
            item.VerificationSummary = $"Đã xác minh ({decodeLevel}): {(probe.HasVideo ? "có video" : "không video")}, {(probe.HasAudio ? "có audio" : "không audio")}, {durationText}.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            item.VerificationSummary = "Đã xuất tệp; bỏ qua xác minh do yêu cầu dừng.";
        }
        catch (Exception ex)
        {
            item.VerificationSummary = $"Đã xuất tệp; xác minh không hoàn tất: {ex.Message}";
        }
    }

    internal static long EstimateAudioOutputBytes(double durationSeconds, OutputAudioFormat format, string bitrate, int sampleRate, int channels, int bitsPerSample)
    {
        double estimate;
        if (format == OutputAudioFormat.WAV)
        {
            estimate = Math.Max(1, durationSeconds) * Math.Max(44100, sampleRate) * Math.Clamp(channels, 1, 8) * Math.Clamp(bitsPerSample, 16, 64) / 8d;
        }
        else if (format == OutputAudioFormat.FLAC)
        {
            estimate = Math.Max(1, durationSeconds) * Math.Max(44100, sampleRate) * Math.Clamp(channels, 1, 8) * Math.Clamp(bitsPerSample, 16, 24) / 8d * 1.1;
        }
        else
        {
            double bitrateBits = 320_000;
            string value = bitrate.Trim().ToLowerInvariant();
            if (value.EndsWith('k') && double.TryParse(value[..^1], out double kbps)) bitrateBits = kbps * 1000;
            else if (double.TryParse(value, out double bps)) bitrateBits = bps;
            estimate = Math.Max(1, durationSeconds) * bitrateBits / 8d * 1.25;
        }
        return estimate >= long.MaxValue ? long.MaxValue : (long)Math.Ceiling(estimate);
    }

    private static bool TryCheckOutputSpace(string outputDirectory, long estimatedBytes, out string error)
    {
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(outputDirectory);
            string? root = Path.GetPathRoot(Path.GetFullPath(outputDirectory));
            if (string.IsNullOrEmpty(root)) return true;
            var drive = new DriveInfo(root);
            long required = Math.Max(64L * 1024 * 1024, estimatedBytes) + 64L * 1024 * 1024;
            if (drive.AvailableFreeSpace >= required) return true;
            error = $"Dung lượng trống có thể không đủ. Ước tính cần {FormatHelpers.FormatFileSize(required)}, hiện còn {FormatHelpers.FormatFileSize(drive.AvailableFreeSpace)}.";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Không thể kiểm tra dung lượng thư mục xuất: {ex.Message}";
            return false;
        }
    }

    private void LoadSettings()
    {
        // IO lives in UserSettingsStore; the VM only applies values.
        var settings = UserSettingsStore.Load();
        if (settings == null)
            return;
        if (Enum.IsDefined(settings.ImageFormat)) SelectedImageFormat = settings.ImageFormat;
        if (Enum.IsDefined(settings.ImageQuality)) SelectedImageQuality = settings.ImageQuality;
        if (Enum.IsDefined(settings.ImageResize)) SelectedImageResize = settings.ImageResize;
        StripExifMetadata = settings.ImageStripExif;
        IsLosslessImage = settings.ImageLossless;
        if (settings.SelectedStudioTab is 0 or 1)
            SelectedStudioTab = settings.SelectedStudioTab;
        WatchFolderPath = settings.WatchFolderPath;
        WatchFolderExcludePatternsText = string.IsNullOrWhiteSpace(settings.WatchFolderExcludePatterns)
            ? "*.tmp;*.part;*.crdownload"
            : settings.WatchFolderExcludePatterns;
        WatchFolderIncludeSubdirectories = settings.WatchFolderIncludeSubdirectories;
        UseOnlineDiscLookup = settings.UseOnlineDiscLookup;
        CdReadOffsetSamples = Math.Clamp(settings.CdReadOffsetSamples, -3000, 3000);
        CdVerifyRip = settings.CdVerifyRip;
        NotifyOnQueueComplete = settings.NotifyOnQueueComplete;
        MinimizeToTrayWhenWatching = settings.MinimizeToTrayWhenWatching;
        WatchFolderPresetId = settings.WatchFolderPresetId;
        WatchFolderOutputDirectory = settings.WatchFolderOutputDirectory;
        SelectedPostAction = settings.SelectedPostAction;
        CustomPostCommandPath = settings.CustomPostCommandPath;
        CustomPostCommandArguments = settings.CustomPostCommandArguments;
        UpdateManifestUrl = settings.UpdateManifestUrl;
        if (!string.IsNullOrWhiteSpace(settings.OutputDirectory))
            OutputDirectory = settings.OutputDirectory;
        SaveInSourceFolder = settings.SaveInSourceFolder;
        if (settings.MaxParallelThreads > 0)
            MaxParallelThreads = Math.Clamp(settings.MaxParallelThreads, 1, 32);
        UseAutomaticPerformanceTuning = settings.UseAutomaticPerformanceTuning;
        DeepOutputVerification = settings.DeepOutputVerification;
        DeleteSourceAfterConversion = settings.DeleteSourceAfterConversion;
        DeleteImageSourceAfterConversion = settings.DeleteImageSourceAfterConversion;
        DeleteSourceToRecycleBin = settings.DeleteSourceToRecycleBin;
        IsSidebarVisible = settings.IsSidebarVisible;
        SidebarColumnWidth = IsSidebarVisible ? new GridLength(340) : new GridLength(0);
        if (!string.IsNullOrWhiteSpace(settings.OutputFilePattern))
            OutputFilePattern = settings.OutputFilePattern;
        PreserveFolderStructure = settings.PreserveFolderStructure;
        if (settings.CurrentSettings != null)
            SelectedPreset = ResolveSavedPreset(settings.CurrentSettings);
    }

    /// <summary>
    /// The list entry for settings saved by an earlier session: the preset they are identical to,
    /// otherwise the single custom entry.
    /// </summary>
    private ConversionPreset ResolveSavedPreset(ConversionPreset saved)
    {
        if (Presets.FirstOrDefault(preset => preset.Matches(saved)) is { } match)
            return match;

        var custom = saved.Clone();
        custom.Id = "custom_user_preset";
        if (string.IsNullOrWhiteSpace(custom.Name))
            custom.Name = "⚙️ Cấu hình đã lưu";
        else if (Presets.Any(preset => preset.Id != custom.Id && preset.Name == custom.Name))
            custom.Name = $"⚙️ Đã chỉnh: {custom.Name}";

        if (Presets.FirstOrDefault(preset => preset.Id == custom.Id) is { } previous)
            Presets.Remove(previous);
        Presets.Insert(0, custom);
        return custom;
    }

    private void SaveSettings(bool background = false)
    {
        if (!_settingsLoaded) return;
        var data = new UserSettingsData
        {
            OutputDirectory = OutputDirectory,
            SaveInSourceFolder = SaveInSourceFolder,
            MaxParallelThreads = MaxParallelThreads,
            UseAutomaticPerformanceTuning = UseAutomaticPerformanceTuning,
            DeepOutputVerification = DeepOutputVerification,
            DeleteSourceAfterConversion = DeleteSourceAfterConversion,
            DeleteImageSourceAfterConversion = DeleteImageSourceAfterConversion,
            DeleteSourceToRecycleBin = DeleteSourceToRecycleBin,
            IsSidebarVisible = IsSidebarVisible,
            OutputFilePattern = OutputFilePattern,
            PreserveFolderStructure = PreserveFolderStructure,
            WatchFolderPath = WatchFolderPath,
            WatchFolderExcludePatterns = WatchFolderExcludePatternsText,
            WatchFolderIncludeSubdirectories = WatchFolderIncludeSubdirectories,
            UseOnlineDiscLookup = UseOnlineDiscLookup,
            CdReadOffsetSamples = CdReadOffsetSamples,
            CdVerifyRip = CdVerifyRip,
            NotifyOnQueueComplete = NotifyOnQueueComplete,
            MinimizeToTrayWhenWatching = MinimizeToTrayWhenWatching,
            WatchFolderPresetId = WatchFolderPresetId,
            WatchFolderOutputDirectory = WatchFolderOutputDirectory,
            SelectedPostAction = SelectedPostAction,
            CustomPostCommandPath = CustomPostCommandPath,
            CustomPostCommandArguments = CustomPostCommandArguments,
            UpdateManifestUrl = UpdateManifestUrl,
            CurrentSettings = CurrentSettings?.Clone(),
            SelectedStudioTab = SelectedStudioTab is 0 or 1 ? SelectedStudioTab : 0,
            ImageFormat = SelectedImageFormat,
            ImageQuality = SelectedImageQuality,
            ImageResize = SelectedImageResize,
            ImageStripExif = StripExifMetadata,
            ImageLossless = IsLosslessImage
        };
        if (background) _ = UserSettingsStore.SaveInBackground(data);
        else UserSettingsStore.Save(data);
    }

    private void LoadUserPresets()
    {
        var list = UserSettingsStore.LoadUserPresets();
        if (list == null) return;
        foreach (var p in list)
        {
            if (!Presets.Any(x => x.Id == p.Id))
                Presets.Insert(0, p);
        }
    }

    private void SaveUserPresets()
    {
        UserSettingsStore.SaveUserPresets(Presets);
    }

    private static AudioFileItem CreateCueTrackItem(AudioFileItem source)
    {
        return new AudioFileItem
        {
            FilePath = source.FilePath,
            FileName = source.FileName,
            FileSizeBytes = source.FileSizeBytes,
            FileSizeFormatted = source.FileSizeFormatted,
            Title = source.Title,
            Artist = source.Artist,
            Album = source.Album,
            Year = source.Year,
            Track = source.Track,
            Genre = source.Genre,
            Duration = source.Duration,
            DurationFormatted = source.DurationFormatted,
            SampleRate = source.SampleRate,
            BitsPerSample = source.BitsPerSample,
            Channels = source.Channels,
            Bitrate = source.Bitrate,
            AudioFormatDescription = source.AudioFormatDescription,
            IsHiRes = source.IsHiRes,
            HasCoverArt = source.HasCoverArt,
            CoverArtThumbnail = source.CoverArtThumbnail,
            MediaType = source.MediaType,
            VideoWidth = source.VideoWidth,
            VideoHeight = source.VideoHeight,
            VideoResolutionFormatted = source.VideoResolutionFormatted,
            VideoCodec = source.VideoCodec,
            VideoFps = source.VideoFps,
            Status = ConversionStatus.Ready
        };
    }

    internal static string BuildOutputBaseName(string pattern, AudioFileItem item)
    {
        string result = pattern;
        result = result.Replace("{OriginalName}", Path.GetFileNameWithoutExtension(item.FilePath), StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Title}", string.IsNullOrWhiteSpace(item.Title) ? Path.GetFileNameWithoutExtension(item.FilePath) : item.Title, StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Artist}", string.IsNullOrWhiteSpace(item.Artist) ? "Unknown Artist" : item.Artist, StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Album}", string.IsNullOrWhiteSpace(item.Album) ? "Unknown Album" : item.Album, StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Track}", item.Track > 0 ? item.Track.ToString("00") : "01", StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Year}", item.Year > 0 ? item.Year.ToString() : string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{BitDepth}", item.BitsPerSample > 0 ? $"{item.BitsPerSample}bit" : "", StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{SampleRate}", item.SampleRate > 0 ? $"{item.SampleRate / 1000.0:0.#}kHz" : "", StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Date}", DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Resolution}", item.IsVideo ? item.VideoResolutionFormatted : string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Chapter}", item.DiscChapterIndex is int chapter ? $"Chapter {chapter:00}" : string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{MediaType}", item.IsVideo ? "Video" : "Audio", StringComparison.OrdinalIgnoreCase);
        result = result.Replace("{Codec}", string.IsNullOrWhiteSpace(item.VideoCodec) ? item.Extension.TrimStart('.').ToUpperInvariant() : item.VideoCodec, StringComparison.OrdinalIgnoreCase);

        var parts = result.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        var sanitizedParts = parts.Select(SanitizeFileName).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        string combined = string.Join(Path.DirectorySeparatorChar, sanitizedParts);
        return string.IsNullOrWhiteSpace(combined) ? Path.GetFileNameWithoutExtension(item.FilePath) : combined;
    }

    private string BuildOutputBaseName(AudioFileItem item) => BuildOutputBaseName(OutputFilePattern, item);

    private void ExecutePostConversionAction(IEnumerable<AudioFileItem> completedItems)
    {
        try
        {
            string actualOutputDirectory = ResolveCompletedOutputDirectory(completedItems) ?? OutputDirectory;
            switch (SelectedPostAction)
            {
                case PostConversionAction.OpenOutputFolder:
                    if (Directory.Exists(actualOutputDirectory))
                        Process.Start(new ProcessStartInfo("explorer.exe", actualOutputDirectory) { UseShellExecute = true });
                    break;
                case PostConversionAction.PlayBeep:
                    System.Media.SystemSounds.Asterisk.Play();
                    break;
                case PostConversionAction.ShutdownPc:
                    if (_dialogs.Confirm("Máy tính sẽ tắt sau 60 giây. Bạn có thể hủy bằng lệnh shutdown /a. Tiếp tục?", "Xác nhận tắt máy"))
                        Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 60 /c \"VT Media Convert: Đã hoàn tất chuyển đổi thành công.\"") { CreateNoWindow = true, UseShellExecute = false });
                    break;
                case PostConversionAction.CustomCommand:
                    ExecuteCustomPostCommand(actualOutputDirectory);
                    break;
            }
        }
        catch (Exception ex) { AppLogService.Write("PostAction", "Tác vụ sau chuyển đổi thất bại.", ex); }
    }

    private static string? ResolveCompletedOutputDirectory(IEnumerable<AudioFileItem> completedItems) =>
        completedItems
            .Where(item => !string.IsNullOrWhiteSpace(item.OutputFilePath))
            .Select(item => Path.GetDirectoryName(item.OutputFilePath!))
            .FirstOrDefault(directory => !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory));

    private void ExecuteCustomPostCommand(string actualOutputDirectory)
    {
        string executable = CustomPostCommandPath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            _dialogs.Warning("Hãy chọn đường dẫn tới tệp chương trình tồn tại trước khi bật lệnh tùy chỉnh.", "Lệnh sau chuyển đổi");
            return;
        }
        if (!_dialogs.Confirm($"Cho phép chạy chương trình bên ngoài sau khi chuyển đổi?\n\n{executable}", "Xác nhận chạy lệnh ngoài")) return;

        string args = CustomPostCommandArguments
            .Replace("{OutputDirectory}", QuoteCommandArgument(actualOutputDirectory), StringComparison.OrdinalIgnoreCase)
            .Replace("{CompletedCount}", CompletedFilesCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(executable),
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Windows không khởi chạy được chương trình đã chọn.");
        AppLogService.Write("PostAction", $"Đã khởi chạy lệnh hậu xử lý (PID {process.Id}).");
    }

    internal static string QuoteCommandArgument(string value)
    {
        var builder = new System.Text.StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
                builder.Append('\\', backslashes * 2 + 1).Append('"');
            else
                builder.Append('\\', backslashes).Append(c);
            backslashes = 0;
        }
        // Backslashes before the closing quote must be doubled so they don't escape it.
        builder.Append('\\', backslashes * 2).Append('"');
        return builder.ToString();
    }

    // --- Queue Management Commands ---
    [RelayCommand]
    public void MoveItemUp(AudioFileItem? item)
    {
        if (item == null || IsConverting) return;
        MoveQueueItem(item, -1);
    }

    [RelayCommand]
    public void MoveItemDown(AudioFileItem? item)
    {
        if (item == null || IsConverting) return;
        MoveQueueItem(item, 1);
    }

    private void MoveQueueItem(AudioFileItem item, int offset)
    {
        var visible = ActiveQueueItems.ToList();
        int index = visible.IndexOf(item);
        if (index < 0 || index + offset < 0 || index + offset >= visible.Count) return;
        AudioFiles.Move(AudioFiles.IndexOf(item), AudioFiles.IndexOf(visible[index + offset]));
    }

    // --- Waveform Trimmer Commands ---
    [RelayCommand]
    public void ShowSourceInfo(AudioFileItem? item)
    {
        if (item is null) return;
        SourceInfoItem = item;
        SourceInfoPath = item.SourceFilePath ?? item.FilePath;
        IsSourceInfoOpen = true;
    }

    [RelayCommand]
    public void CloseSourceInfo()
    {
        IsSourceInfoOpen = false;
        SourceInfoItem = null;
        SourceInfoPath = string.Empty;
    }

    [RelayCommand]
    public async Task OpenWaveformTrimmer(AudioFileItem? item)
    {
        var target = item ?? (CurrentPlayingItem is { } playing && IsInActiveQueue(playing) ? playing : null)
            ?? ActiveQueueItems.FirstOrDefault(f => f.IsSelected) ?? ActiveQueueItems.FirstOrDefault();
        if (target == null) return;

        TrimmerItem = target;
        TrimmerStartSeconds = target.SegmentStart?.TotalSeconds ?? 0;
        TrimmerEndSeconds = target.SegmentEnd?.TotalSeconds ?? target.Duration.TotalSeconds;
        TrimmerStartFormatted = FormatHelpers.FormatDuration(TimeSpan.FromSeconds(TrimmerStartSeconds));
        TrimmerEndFormatted = FormatHelpers.FormatDuration(TimeSpan.FromSeconds(TrimmerEndSeconds));
        IsWaveformTrimmerOpen = true;

        TrimmerIsGeneratingWave = true;
        TrimmerWaveformPath = await _waveformService.GenerateWaveformImageAsync(target.FilePath);
        TrimmerIsGeneratingWave = false;
    }

    [RelayCommand]
    public void CloseWaveformTrimmer()
    {
        IsWaveformTrimmerOpen = false;
    }

    [RelayCommand]
    public void ApplyTrimmerSelection()
    {
        if (AudioEditCutSegment != null)
        {
            AudioEditCutSegment.StartSeconds = Math.Max(0, TrimmerStartSeconds);
            AudioEditCutSegment.EndSeconds = Math.Min(AudioEditCutSegment.SourceDuration.TotalSeconds, Math.Max(TrimmerStartSeconds, TrimmerEndSeconds));
            AudioEditCutSegment = null;
        }
        else if (TrimmerItem != null)
        {
            TrimmerItem.SegmentStart = TimeSpan.FromSeconds(TrimmerStartSeconds);
            TrimmerItem.SegmentEnd = TimeSpan.FromSeconds(TrimmerEndSeconds);
            TrimmerItem.Duration = TimeSpan.FromSeconds(Math.Max(0, TrimmerEndSeconds - TrimmerStartSeconds));
            TrimmerItem.DurationFormatted = FormatHelpers.FormatDuration(TrimmerItem.Duration);
        }
        IsWaveformTrimmerOpen = false;
    }

    // --- ReplayGain 2.0 Command ---
    // --- Disc Rip (DVD / Blu-ray) Commands ---
    [RelayCommand]
    public async Task SelectDiscIsoAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp ảnh đĩa ISO DVD hoặc Blu-ray",
            Filter = "Tệp ảnh đĩa (*.iso;*.img)|*.iso;*.img|Tất cả tệp (*.*)|*.*",
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            await ScanDiscSourceAsync(dialog.FileName);
        }
    }

    [RelayCommand]
    public async Task SelectDiscFolderAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục đĩa DVD (VIDEO_TS) hoặc Blu-ray (BDMV)",
            Multiselect = false
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            await ScanDiscSourceAsync(dialog.FolderName);
        }
    }

    public async Task ScanDiscSourceAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        IsScanningDisc = true;
        DiscScanStatusText = "Đang kiểm tra và đọc cấu trúc đĩa...";

        var progress = new Progress<string>(msg =>
        {
            DiscScanStatusText = msg;
        });

        try
        {
            var disc = await _discRipService.ScanDiscSourceAsync(path, progress);
            if (disc != null && disc.Titles.Count > 0)
            {
                CurrentDiscInfo = disc;
                HasDiscLoaded = true;
                DiscScanStatusText = $"Đã nạp đĩa {disc.DiscLabel} ({disc.DiscType}): {disc.Titles.Count} tựa phim, {disc.TotalSizeFormatted}";
            }
            else
            {
                HasDiscLoaded = false;
                string scanError = _discRipService.LastError ?? "Không tìm thấy nội dung video DVD/Blu-ray hợp lệ trong nguồn này.";
                DiscScanStatusText = scanError;
                _dialogs.Warning(
                    scanError,
                    "Thông báo");
            }
        }
        catch (Exception ex)
        {
            HasDiscLoaded = false;
            DiscScanStatusText = $"Lỗi khi đọc đĩa: {ex.Message}";
            _dialogs.Error(
                $"Đã xảy ra lỗi khi đọc nguồn đĩa:\n{ex.Message}",
                "Lỗi đọc đĩa");
        }
        finally
        {
            IsScanningDisc = false;
        }
    }

    [RelayCommand]
    public async Task EjectDiscAsync()
    {
        if (CurrentDiscInfo != null)
        {
            if (CurrentDiscInfo.SourceType == DiscSourceType.IsoFile && !string.IsNullOrEmpty(CurrentDiscInfo.SourcePath))
            {
                await _discRipService.DismountIsoAsync(CurrentDiscInfo.SourcePath);
            }
            CurrentDiscInfo = null;
            HasDiscLoaded = false;
            DiscScanStatusText = "Đã tháo nguồn đĩa.";
        }
    }

    [RelayCommand]
    public void AddDiscTitleToQueue(DiscTitleItem? title)
    {
        title ??= CurrentDiscInfo?.SelectedTitle;
        if (title == null || CurrentDiscInfo == null) return;

        GetOrAddDiscQueueItem(CurrentDiscInfo, title, null, out bool added);
        UpdateSummary();
        StatusSummaryText = added
            ? $"Đã thêm {title.Name} vào danh sách chuyển đổi!"
            : $"{title.Name} đã có trong hàng đợi.";
    }

    private AudioFileItem GetOrAddDiscQueueItem(DiscRipInfo disc, DiscTitleItem title, DiscChapterItem? chapter, out bool added)
    {
        var existing = AudioFiles.FirstOrDefault(item => item.DiscTitleIndex == title.TitleIndex &&
            item.DiscChapterIndex == chapter?.ChapterIndex &&
            string.Equals(item.DiscSourcePath, disc.SourcePath, StringComparison.OrdinalIgnoreCase));

        added = existing is null;
        if (existing is not null)
            return existing;

        var item = chapter is null
            ? _discRipService.CreateQueueItemFromDiscTitle(disc, title)
            : _discRipService.CreateQueueItemFromDiscChapter(disc, title, chapter);
        AudioFiles.Add(item);
        return item;
    }

    [RelayCommand]
    public void SelectAllDiscTitles()
    {
        if (CurrentDiscInfo is null) return;
        foreach (var title in CurrentDiscInfo.Titles) title.IsSelected = true;
    }

    [RelayCommand]
    public void DeselectAllDiscTitles()
    {
        if (CurrentDiscInfo is null) return;
        foreach (var title in CurrentDiscInfo.Titles) title.IsSelected = false;
    }

    [RelayCommand]
    public void AddSelectedDiscTitlesToQueue() => CollectSelectedDiscItems();

    private IReadOnlyList<AudioFileItem> CollectSelectedDiscItems()
    {
        if (CurrentDiscInfo is not { } disc) return [];

        var items = new List<AudioFileItem>();
        int addedCount = 0;

        void Collect(DiscTitleItem title, DiscChapterItem? chapter)
        {
            items.Add(GetOrAddDiscQueueItem(disc, title, chapter, out bool added));
            if (added) addedCount++;
        }

        foreach (var title in disc.Titles)
        {
            var chapters = title.Chapters.Where(chapter => chapter.IsSelected).ToList();
            if (chapters.Count != 0)
                foreach (var chapter in chapters)
                    Collect(title, chapter);
            else if (title.IsSelected)
                Collect(title, null);
        }
        UpdateSummary();
        StatusSummaryText = items.Count == 0
            ? "Chưa chọn title nào."
            : $"Đã thêm {addedCount} title/chapter vào hàng đợi; mục trùng được bỏ qua.";
        return items;
    }

    [RelayCommand]
    public async Task StartSelectedDiscRipAsync()
    {
        if (IsConverting) return;
        await RunDiscBatchAsync(CollectSelectedDiscItems());
    }

    private async Task RunDiscBatchAsync(IReadOnlyList<AudioFileItem> items)
    {
        if (items.Count == 0) return;
        var preset = CurrentSettings.Clone();
        preset.IsStreamCopy = SelectedDiscRipMode == DiscRipMode.RemuxLossless;
        preset.IsAudioExtraction = SelectedDiscRipMode == DiscRipMode.AudioExtraction;
        preset.TargetMediaType = preset.IsAudioExtraction ? MediaType.Audio : MediaType.Video;
        if (preset.IsAudioExtraction)
            preset.Format = OutputAudioFormat.FLAC;

        foreach (var item in items)
            item.PresetOverride = preset;

        SelectVideoTab();
        await RunConversionBatchAsync(items, preset);
    }

    [RelayCommand]
    public async Task StartDiscRipAsync(DiscTitleItem? title = null)
    {
        if (IsConverting || CurrentDiscInfo is not { } disc) return;
        var titleToRip = title ?? disc.SelectedTitle ?? disc.Titles.FirstOrDefault(t => t.IsMainFeature) ?? disc.Titles.FirstOrDefault();
        if (titleToRip == null) return;

        await RunDiscBatchAsync([GetOrAddDiscQueueItem(disc, titleToRip, null, out _)]);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _queueSaveTimer.Stop();
        SaveQueueSnapshot();
        SaveSettings();
        _conversionQueueStore.Flush(TimeSpan.FromSeconds(3));
        _queueSaveTimer.Tick -= OnQueueSaveTimerTick;
        if (_observedCurrentSettings is not null)
            _observedCurrentSettings.PropertyChanged -= OnCurrentSettingsPropertyChanged;
        _disposed = true;
        try { _conversionCts?.Cancel(); } catch { }
        try { _imageOperationCts?.Cancel(); } catch { }
        try { _audioEditOperationCts?.Cancel(); } catch { }
        try { _replayGainCts?.Cancel(); } catch { }
        try { _videoToolCts?.Cancel(); } catch { }
        StopAiOperation();
        try { _activeImportCts?.Cancel(); } catch { }
        _audioPlayer.Dispose();
        _watchFolderService.Dispose();
        if (CurrentDiscInfo?.SourceType == DiscSourceType.IsoFile && !string.IsNullOrEmpty(CurrentDiscInfo?.SourcePath))
        {
            _discRipService.DismountIsoAsync(CurrentDiscInfo.SourcePath).ContinueWith(t =>
            {
                if (t.IsFaulted)
                    System.Diagnostics.Debug.WriteLine($"Dismount on exit failed: {t.Exception?.GetBaseException().Message}");
            }, TaskScheduler.Default);
        }
        try { _trimPlayerService?.Dispose(); } catch { }
        // Temporary CD-image WAVs are not part of the saved queue, so they are useless after exit.
        foreach (var item in AudioFiles.ToArray())
            DiscImageAudioService.TryDelete(item.TemporarySourcePath);
        try { _conversionCts?.Dispose(); } catch { }
        try { _imageOperationCts?.Dispose(); } catch { }
        try { _audioEditOperationCts?.Dispose(); } catch { }
    }

    private Task OnWatchFolderFileDetected(string filePath, CancellationToken token) =>
        _watchFolderImportCoordinator.EnqueueAsync(filePath, token);
}
