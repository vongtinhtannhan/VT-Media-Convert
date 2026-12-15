using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.Models;

public sealed record MediaChapterMarker(TimeSpan Start, TimeSpan End, string Title);

public partial class AudioFileItem : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [ObservableProperty]
    private int _index = 1;

    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private long _fileSizeBytes;

    [ObservableProperty]
    private string _fileSizeFormatted = "0 MB";

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _artist = "Unknown Artist";

    [ObservableProperty]
    private string _album = "Unknown Album";

    [ObservableProperty]
    private uint _year;

    [ObservableProperty]
    private uint _track;

    [ObservableProperty]
    private string _genre = string.Empty;

    [ObservableProperty]
    private TimeSpan _duration = TimeSpan.Zero;

    [ObservableProperty]
    private string _durationFormatted = "00:00";

    [ObservableProperty]
    private int _sampleRate;

    [ObservableProperty]
    private int _bitsPerSample;

    [ObservableProperty]
    private int _channels;

    [ObservableProperty]
    private int _bitrate;

    private string _audioFormatDescription = string.Empty;

    public string AudioFormatDescription
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_audioFormatDescription))
                return _audioFormatDescription;

            if (IsVideo)
            {
                string res = VideoResolutionFormatted;
                if (string.IsNullOrEmpty(res)) res = "Video";
                string ext = string.IsNullOrEmpty(Extension) ? "VIDEO" : Extension.TrimStart('.').ToUpperInvariant();
                return $"🎬 {ext} • {res} • {(Channels > 0 ? (Channels == 2 ? "Stereo" : $"{Channels}ch") : "Audio")}";
            }

            return string.Empty;
        }
        set
        {
            SetProperty(ref _audioFormatDescription, value);
            OnPropertyChanged(nameof(AudioFormatDescription));
        }
    }

    [ObservableProperty]
    private bool _isHiRes;

    [ObservableProperty]
    private byte[]? _coverArtBytes;

    [ObservableProperty]
    private bool _hasCoverArt;

    [ObservableProperty]
    private BitmapImage? _coverArtThumbnail;

    public byte[]? CoverArtOverrideBytes { get; set; }

    [ObservableProperty]
    private ConversionStatus _status = ConversionStatus.Ready;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _speed = string.Empty;

    [ObservableProperty]
    private string? _outputFilePath;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string _verificationSummary = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private TimeSpan? _segmentStart;

    [ObservableProperty]
    private TimeSpan? _segmentEnd;

    [ObservableProperty]
    private string? _suggestedOutputBaseName;

    /// <summary>Original image/audio path when FilePath points to a temporary extracted track.</summary>
    [ObservableProperty]
    private string? _sourceFilePath;

    /// <summary>True when <see cref="SuggestedOutputBaseName"/> came from the file name pattern.</summary>
    public bool IsOutputBaseNameFromPattern { get; set; }

    public string? ImportRootDirectory { get; set; }
    public long? WatchSourceLastWriteUtcTicks { get; set; }

    /// <summary>Marks ISO sources that must be opened with FFmpeg's DVD-Video demuxer.</summary>
    public bool IsDirectDvdVideoInput { get; set; }

    /// <summary>Stable source/title identity for DVD/Blu-ray queue items that share one disc path.</summary>
    public string? DiscSourcePath { get; set; }
    public int? DiscTitleIndex { get; set; }
    public int DvdVideoTitleNumber { get; set; }
    public int? DvdVideoChapterStart { get; set; }
    public int? DvdVideoChapterEnd { get; set; }
    public int? DiscChapterIndex { get; set; }
    /// <summary>Audio stream ordinal selected in the source title (relative to audio streams).</summary>
    public int? SelectedAudioStreamIndex { get; set; }
    /// <summary>Subtitle stream ordinal selected in the source title (relative to subtitle streams).</summary>
    public int? SelectedSubtitleStreamIndex { get; set; }
    /// <summary>Subtitle codec/format selected from a disc title (for example PGS or VobSub).</summary>
    public string? SelectedSubtitleFormat { get; set; }
    private ConversionPreset? _presetOverride;

    /// <summary>Settings used for this row instead of the common preset.</summary>
    public ConversionPreset? PresetOverride
    {
        get => _presetOverride;
        set
        {
            if (SetProperty(ref _presetOverride, value))
                OnPropertyChanged(nameof(PresetLabel));
        }
    }

    public string PresetLabel => PresetOverride?.Name ?? string.Empty;

    /// <summary>
    /// The last output was sped up, made louder or quieter, branded, had text burned in, or dropped
    /// the picture or a track, so the source is kept.
    /// </summary>
    public bool OutputDiscardedContent { get; set; }

    /// <summary>Predicted output size ("≈ 4 MB"), or "—" when it cannot be known.</summary>
    [ObservableProperty]
    private string _outputEstimateText = string.Empty;
    public string? OutputDirectoryOverride { get; set; }
    public string? ExternalSubtitlePath { get; set; }
    public List<MediaChapterMarker> ChapterMarkers { get; set; } = new();

    /// <summary>Temporary PCM source generated from an ISO/NRG image.</summary>
    [ObservableProperty]
    private string? _temporarySourcePath;

    [ObservableProperty]
    private bool _isSuspectedFakeHiRes;

    [ObservableProperty]
    private string _spectralAnalysisSummary = string.Empty;

    [ObservableProperty]
    private string? _spectrogramImagePath;

    [ObservableProperty]
    private bool _isPlaying;

    // --- Video Media Metadata ---
    [ObservableProperty]
    private MediaType _mediaType = MediaType.Audio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoResolutionFormatted))]
    private int _videoWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoResolutionFormatted))]
    private int _videoHeight;

    private string? _customVideoResolutionFormatted;

    public string VideoResolutionFormatted
    {
        get
        {
            if (!string.IsNullOrEmpty(_customVideoResolutionFormatted))
                return _customVideoResolutionFormatted;
            if (VideoWidth >= 3800 || VideoHeight >= 2100) return "4K UHD";
            if (VideoWidth >= 2500 || VideoHeight >= 1400) return "2K QHD";
            if (VideoWidth >= 1900 || VideoHeight >= 1000) return "1080p FHD";
            if (VideoWidth >= 1200 || VideoHeight >= 700) return "720p HD";
            if (VideoWidth > 0) return $"{VideoWidth}x{VideoHeight}";
            return string.Empty;
        }
        set
        {
            SetProperty(ref _customVideoResolutionFormatted, value);
            OnPropertyChanged(nameof(VideoResolutionFormatted));
        }
    }

    [ObservableProperty]
    private string _videoCodec = string.Empty;

    [ObservableProperty]
    private double _videoFps;

    public bool IsVideo => MediaType == MediaType.Video;

    public bool IsCueTrack => SegmentStart.HasValue;

    public string Extension => Path.GetExtension(FilePath).ToLowerInvariant();

    public string StatusText => Status switch
    {
        ConversionStatus.Ready => "Sẵn sàng",
        ConversionStatus.Converting => "Đang chuyển...",
        ConversionStatus.Completed => "Hoàn thành",
        ConversionStatus.Failed => "Lỗi",
        ConversionStatus.Cancelled => "Đã hủy",
        _ => "Sẵn sàng"
    };

    partial void OnStatusChanged(ConversionStatus value)
    {
        OnPropertyChanged(nameof(StatusText));
    }
}
