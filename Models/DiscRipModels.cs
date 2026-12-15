using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.Models;

public enum DiscType
{
    Unknown,
    DVD,
    Bluray
}

public enum DiscSourceType
{
    IsoFile,
    Folder
}

public enum DiscRipMode
{
    RemuxLossless,  // Fast passthrough (copy stream, zero quality loss, ~1-2 mins)
    Transcode,      // Re-encode with H.264/H.265/AV1 & Bitrate/CRF, GPU accelerated
    AudioExtraction // Extract soundtrack to FLAC/WAV/MP3
}

public partial class DiscAudioTrack : ObservableObject
{
    [ObservableProperty]
    private int _streamIndex;

    [ObservableProperty]
    private string _language = "Unknown";

    [ObservableProperty]
    private string _format = "AC3 5.1";

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private int _channels;

    [ObservableProperty]
    private string _channelLayout = string.Empty;

    [ObservableProperty]
    private int _sampleRate;

    [ObservableProperty]
    private int _bitrate;

    [ObservableProperty]
    private bool _isDefault;

    public string DisplayName
    {
        get
        {
            var details = new List<string> { Format };
            if (!string.IsNullOrWhiteSpace(ChannelLayout)) details.Add(ChannelLayout);
            else if (Channels > 0) details.Add($"{Channels} ch");
            if (SampleRate > 0) details.Add($"{SampleRate / 1000d:0.#} kHz");
            var label = string.IsNullOrWhiteSpace(Title) ? Language : $"{Language} — {Title}";
            if (IsDefault) label += " · Mặc định";
            return $"{label} ({string.Join(", ", details)})";
        }
    }

    public override string ToString() => DisplayName;
}

public partial class DiscSubtitleTrack : ObservableObject
{
    [ObservableProperty]
    private int _streamIndex;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _language = "Unknown";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _format = "SubRip";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _title = string.Empty;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private bool _isDefault;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayName))]
    private bool _isForced;

    public string DisplayName
    {
        get
        {
            string label = string.IsNullOrWhiteSpace(Title) ? Language : $"{Language} — {Title}";
            if (IsDefault) label += " · Mặc định";
            if (IsForced) label += " · Forced";
            return $"{label} ({Format})";
        }
    }

    public override string ToString() => DisplayName;
}

public partial class DiscChapterItem : ObservableObject
{
    [ObservableProperty] private int _chapterIndex;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private TimeSpan _start;
    [ObservableProperty] private TimeSpan _end;
    [ObservableProperty] private bool _isSelected;

    public TimeSpan Duration => End > Start ? End - Start : TimeSpan.Zero;
    public string DisplayName => $"Chapter {ChapterIndex:00}  ·  {Start:hh\\:mm\\:ss} – {End:hh\\:mm\\:ss}";
}

public partial class DiscTitleItem : ObservableObject
{
    [ObservableProperty]
    private int _titleIndex;

    [ObservableProperty]
    private string _name = "Title 1";

    [ObservableProperty]
    private TimeSpan _duration = TimeSpan.Zero;

    [ObservableProperty]
    private string _durationFormatted = "00:00:00";

    [ObservableProperty]
    private string _resolution = "1920x1080";

    [ObservableProperty]
    private string _videoCodec = "H.264 / AVC";

    [ObservableProperty]
    private long _fileSizeBytes;

    [ObservableProperty]
    private string _fileSizeFormatted = "0 GB";

    [ObservableProperty]
    private bool _isMainFeature;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private ObservableCollection<DiscAudioTrack> _audioTracks = new();

    [ObservableProperty]
    private DiscAudioTrack? _selectedAudioTrack;

    [ObservableProperty]
    private ObservableCollection<DiscChapterItem> _chapters = new();

    [ObservableProperty]
    private ObservableCollection<DiscSubtitleTrack> _subtitleTracks = new();

    [ObservableProperty]
    private DiscSubtitleTrack? _selectedSubtitleTrack;

    /// <summary>
    /// Physical file paths on disc (e.g. list of VTS_01_1.VOB... or single BDMV .m2ts file)
    /// </summary>
    public List<string> StreamFiles { get; set; } = new();

    /// <summary>
    /// Concatenation string or direct input path for FFmpeg
    /// </summary>
    public string FfmpegInputPath { get; set; } = string.Empty;

    /// <summary>Use FFmpeg's DVD-Video demuxer to read a DVD ISO directly, without mounting it.</summary>
    public bool IsDirectDvdVideoInput { get; set; }

    /// <summary>DVD-Video title number passed to FFmpeg's dvdvideo demuxer (zero selects automatically).</summary>
    public int DvdVideoTitleNumber { get; set; }

    public bool HasChapters => Chapters.Count > 0;

    /// <summary>Blu-ray playlist identifier, when this title was read from an MPLS playlist.</summary>
    public string? BlurayPlaylistId { get; set; }
}

public partial class DiscRipInfo : ObservableObject
{
    [ObservableProperty]
    private string _sourcePath = string.Empty;

    [ObservableProperty]
    private DiscSourceType _sourceType = DiscSourceType.IsoFile;

    [ObservableProperty]
    private DiscType _discType = DiscType.DVD;

    [ObservableProperty]
    private string _discLabel = "DISC_MEDIA";

    [ObservableProperty]
    private string? _mountedDriveLetter;

    [ObservableProperty]
    private string _discRootPath = string.Empty;

    [ObservableProperty]
    private string _totalSizeFormatted = "0 GB";

    [ObservableProperty]
    private ObservableCollection<DiscTitleItem> _titles = new();

    [ObservableProperty]
    private DiscTitleItem? _selectedTitle;

    public bool IsBluray => DiscType == DiscType.Bluray;
    public bool IsDvd => DiscType == DiscType.DVD;
}
