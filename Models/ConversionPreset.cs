using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.Models;

public enum MediaType
{
    Audio,
    Video
}

public enum OutputAudioFormat
{
    MP3,
    FLAC,
    AAC,
    OPUS,
    OGG,
    WAV,
    ALAC
}

public enum OutputVideoCodec
{
    H264,
    HEVC_H265,
    AV1,
    VP9,
    Copy
}

public enum VideoAudioCodec
{
    AAC,
    AC3,
    Opus,
    FLAC,
    ALAC,
    PCM
}

public enum SubtitleHandling
{
    None,
    Selected,
    AllCompatible
}

public enum PostConversionAction
{
    None,
    OpenOutputFolder,
    PlayBeep,
    ShutdownPc,
    CustomCommand
}

public enum VideoContainer
{
    MP4,
    MKV,
    WebM,
    MOV
}

/// <summary>How interlaced (DVD/TV) video is handled when re-encoding.</summary>
public enum DeinterlaceMode
{
    /// <summary>Never deinterlace.</summary>
    Off,
    /// <summary>Deinterlace only frames flagged as interlaced (progressive sources are untouched).</summary>
    Auto,
    /// <summary>Deinterlace every frame (for sources with missing/wrong interlace flags).</summary>
    Always
}

public enum VideoResolution
{
    Original,
    Res_4K,     // 3840x2160
    Res_2K,     // 2560x1440
    Res_1080p,  // 1920x1080
    Res_720p,   // 1280x720
    Res_480p    // 854x480
}

public enum ResampleQuality
{
    None,       // Keep original sample rate
    CD_44k,     // 44,100 Hz
    Studio_48k, // 48,000 Hz
    HiRes_96k,  // 96,000 Hz
    HiRes_192k  // 192,000 Hz
}

public enum BitDepthOption
{
    Original,
    Bits_16,
    Bits_24,
    Bits_32Float
}

public enum VideoRotation { None, Clockwise90, Rotate180, CounterClockwise90 }

public partial class ConversionPreset : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    // --- Media Type Category ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLossless))]
    [NotifyPropertyChangedFor(nameof(IsFlac))]
    [NotifyPropertyChangedFor(nameof(IsMp3))]
    [NotifyPropertyChangedFor(nameof(IsOpus))]
    [NotifyPropertyChangedFor(nameof(IsAac))]
    [NotifyPropertyChangedFor(nameof(IsWav))]
    [NotifyPropertyChangedFor(nameof(HasBitrate))]
    [NotifyPropertyChangedFor(nameof(IsVideoMode))]
    private MediaType _targetMediaType = MediaType.Audio;

    // --- Audio Settings ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLossless))]
    [NotifyPropertyChangedFor(nameof(IsFlac))]
    [NotifyPropertyChangedFor(nameof(IsMp3))]
    [NotifyPropertyChangedFor(nameof(IsOpus))]
    [NotifyPropertyChangedFor(nameof(IsAac))]
    [NotifyPropertyChangedFor(nameof(IsWav))]
    [NotifyPropertyChangedFor(nameof(HasBitrate))]
    private OutputAudioFormat _format = OutputAudioFormat.MP3;

    [ObservableProperty]
    private string _bitrate = "320k"; // e.g. 320k, 256k, 192k, 128k

    [ObservableProperty]
    private bool _useVbr = false;

    [ObservableProperty]
    private int _vbrQuality = 0; // 0 is highest for LAME (V0)

    [ObservableProperty]
    private int _flacCompressionLevel = 8; // 0 (fastest) to 8 (highest compression)

    [ObservableProperty]
    private ResampleQuality _resampling = ResampleQuality.None;

    [ObservableProperty]
    private BitDepthOption _bitDepth = BitDepthOption.Original;

    [ObservableProperty]
    private bool _useSoxr = true; // Use libsoxr studio resampler

    [ObservableProperty]
    private bool _useTpdfDither = true; // High-grade TPDF dithering when reducing bit depth

    [ObservableProperty]
    private bool _normalizeLoudness = false; // EBU R128 loudness normalization

    [ObservableProperty]
    private bool _useDualPassLoudness;

    [ObservableProperty]
    private bool _preserveCoverArt = true;

    [ObservableProperty]
    private bool _preserveMetadata = true;

    // --- Video Settings ---
    [ObservableProperty]
    private OutputVideoCodec _videoCodec = OutputVideoCodec.H264;

    [ObservableProperty]
    private VideoContainer _videoContainer = VideoContainer.MP4;

    [ObservableProperty]
    private VideoResolution _videoResolution = VideoResolution.Original;

    /// <summary>Off: a picture smaller than the chosen resolution keeps its own size.</summary>
    [ObservableProperty]
    private bool _allowUpscale;

    [ObservableProperty]
    private int _videoCrf = 22; // 18-28

    [ObservableProperty]
    private DeinterlaceMode _deinterlace = DeinterlaceMode.Auto;

    [ObservableProperty]
    private bool _autoCropBlackBars;

    /// <summary>Convert HDR (PQ/HLG) sources to SDR BT.709 so they do not look washed out.</summary>
    [ObservableProperty]
    private bool _toneMapHdrToSdr = true;

    /// <summary>Compute the video bitrate so the output stays under <see cref="TargetFileSizeMb"/>.</summary>
    [ObservableProperty]
    private bool _useTargetFileSize;

    /// <summary>Target size in MB (1 MB = 1,000,000 bytes), e.g. 25 for Zalo/Gmail.</summary>
    [ObservableProperty]
    private double _targetFileSizeMb = 25;

    [ObservableProperty]
    private string _videoBitrate = "Auto (CRF)"; // Auto (CRF), 35M, 20M, 15M, 10M, 8M, 6M, 4M, 2M, 1M

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoAudioLossless))]
    [NotifyPropertyChangedFor(nameof(HasVideoAudioBitrate))]
    private VideoAudioCodec _videoAudioCodec = VideoAudioCodec.AAC;

    [ObservableProperty]
    private string _videoAudioBitrate = "192k";

    [ObservableProperty]
    private int _audioStreamIndex = -1;

    [ObservableProperty]
    private int _subtitleStreamIndex = -1;

    [ObservableProperty]
    private SubtitleHandling _subtitleHandling = SubtitleHandling.None;

    partial void OnVideoBitrateChanged(string value)
    {
        UseCustomVideoBitrate = value != null && value.Contains("Tùy chỉnh", StringComparison.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(IsCrfMode));
    }

    [ObservableProperty]
    private bool _useCustomVideoBitrate = false;

    partial void OnUseCustomVideoBitrateChanged(bool value)
    {
        OnPropertyChanged(nameof(IsCrfMode));
    }

    [ObservableProperty]
    private string _customVideoBitrateText = "8000k";

    public bool IsCrfMode => !UseCustomVideoBitrate && (string.IsNullOrWhiteSpace(VideoBitrate) || VideoBitrate.StartsWith("Auto", StringComparison.OrdinalIgnoreCase));

    [ObservableProperty]
    private bool _useGpuAcceleration = true;

    [ObservableProperty]
    private bool _isAudioExtraction = false;

    [ObservableProperty]
    private bool _isStreamCopy = false;

    // --- Video adjustments; every default leaves the picture and sound as they are ---
    [ObservableProperty]
    private VideoRotation _rotation = VideoRotation.None;

    [ObservableProperty]
    private bool _flipHorizontal;

    /// <summary>Draw the chosen subtitle into the picture instead of adding a subtitle track.</summary>
    [ObservableProperty]
    private bool _burnInSubtitle;

    /// <summary>0.25 to 4; 1 keeps the original speed.</summary>
    [ObservableProperty]
    private double _playbackSpeed = 1;

    /// <summary>-30 to +30 dB; 0 keeps the original volume.</summary>
    [ObservableProperty]
    private double _volumeGainDb;

    [ObservableProperty]
    private string? _logoPath;

    [ObservableProperty]
    private OverlayPosition _logoPosition = OverlayPosition.TopRight;

    public bool ChangesSpeed => TargetMediaType == MediaType.Video && Math.Abs(PlaybackSpeed - 1) > 0.001;
    public bool HasLogo => TargetMediaType == MediaType.Video && !string.IsNullOrWhiteSpace(LogoPath);

    public string Extension
    {
        get
        {
            if (TargetMediaType == MediaType.Video)
            {
                return VideoContainer switch
                {
                    VideoContainer.MP4 => ".mp4",
                    VideoContainer.MKV => ".mkv",
                    VideoContainer.WebM => ".webm",
                    VideoContainer.MOV => ".mov",
                    _ => ".mp4"
                };
            }

            return Format switch
            {
                OutputAudioFormat.MP3 => ".mp3",
                OutputAudioFormat.FLAC => ".flac",
                OutputAudioFormat.AAC => ".m4a",
                OutputAudioFormat.OPUS => ".opus",
                OutputAudioFormat.OGG => ".ogg",
                OutputAudioFormat.WAV => ".wav",
                OutputAudioFormat.ALAC => ".m4a",
                _ => ".mp3"
            };
        }
    }

    public bool IsLossless => TargetMediaType == MediaType.Audio && Format is OutputAudioFormat.FLAC or OutputAudioFormat.WAV or OutputAudioFormat.ALAC;
    public bool IsFlac => TargetMediaType == MediaType.Audio && Format == OutputAudioFormat.FLAC;
    public bool IsMp3 => TargetMediaType == MediaType.Audio && Format == OutputAudioFormat.MP3;
    public bool IsOpus => TargetMediaType == MediaType.Audio && Format == OutputAudioFormat.OPUS;
    public bool IsAac => TargetMediaType == MediaType.Audio && Format == OutputAudioFormat.AAC;
    public bool IsWav => TargetMediaType == MediaType.Audio && Format == OutputAudioFormat.WAV;
    public bool HasBitrate => TargetMediaType == MediaType.Audio && Format is OutputAudioFormat.MP3 or OutputAudioFormat.AAC or OutputAudioFormat.OPUS or OutputAudioFormat.OGG;
    public bool IsVideoMode => TargetMediaType == MediaType.Video;
    public bool IsVideoAudioLossless => VideoAudioCodec is VideoAudioCodec.FLAC or VideoAudioCodec.ALAC or VideoAudioCodec.PCM;
    public bool HasVideoAudioBitrate => !IsVideoAudioLossless;

    /// <summary>Audio bitrate for size estimates / target-size maths (lossless tracks have no setting; assume ~900k).</summary>
    public string GetEffectiveVideoAudioBitrate() => IsVideoAudioLossless ? "900k" : VideoAudioBitrate;

    /// <summary>Audio codecs a video container can hold.</summary>
    public static IReadOnlyList<VideoAudioCodec> GetAudioCodecsForContainer(VideoContainer container) => container switch
    {
        VideoContainer.WebM => [VideoAudioCodec.Opus],
        VideoContainer.MKV => [VideoAudioCodec.AAC, VideoAudioCodec.AC3, VideoAudioCodec.Opus, VideoAudioCodec.FLAC, VideoAudioCodec.ALAC, VideoAudioCodec.PCM],
        VideoContainer.MOV => [VideoAudioCodec.AAC, VideoAudioCodec.AC3, VideoAudioCodec.ALAC, VideoAudioCodec.PCM],
        _ => [VideoAudioCodec.AAC, VideoAudioCodec.AC3, VideoAudioCodec.Opus, VideoAudioCodec.FLAC, VideoAudioCodec.ALAC]
    };

    /// <summary>Extra encoder args; lossless FLAC always uses the highest standard compression level (8).</summary>
    internal static string[] GetVideoAudioExtraArgs(VideoAudioCodec codec) =>
        codec == VideoAudioCodec.FLAC ? ["-compression_level", "8"] : [];

    /// <summary>ffmpeg encoder name and whether it takes -b:a.</summary>
    internal static (string Encoder, bool UsesBitrate) GetVideoAudioEncoder(VideoAudioCodec codec) => codec switch
    {
        VideoAudioCodec.AC3 => ("ac3", true),
        VideoAudioCodec.Opus => ("libopus", true),
        VideoAudioCodec.FLAC => ("flac", false),
        VideoAudioCodec.ALAC => ("alac", false),
        VideoAudioCodec.PCM => ("pcm_s24le", false),
        _ => ("aac", true)
    };

    internal static bool IsWebMVideoCodec(OutputVideoCodec codec) =>
        codec is OutputVideoCodec.VP9 or OutputVideoCodec.AV1 or OutputVideoCodec.Copy;

    public string GetEffectiveVideoBitrate()
    {
        if (UseCustomVideoBitrate && !string.IsNullOrWhiteSpace(CustomVideoBitrateText))
        {
            string raw = CustomVideoBitrateText.Trim();
            if (int.TryParse(raw, out int num))
                return $"{num}k";
            return raw;
        }

        if (string.IsNullOrWhiteSpace(VideoBitrate) || VideoBitrate.StartsWith("Auto", StringComparison.OrdinalIgnoreCase))
            return "Auto";

        if (VideoBitrate.StartsWith("35 Mbps", StringComparison.OrdinalIgnoreCase)) return "35M";
        if (VideoBitrate.StartsWith("20 Mbps", StringComparison.OrdinalIgnoreCase)) return "20M";
        if (VideoBitrate.StartsWith("15 Mbps", StringComparison.OrdinalIgnoreCase)) return "15M";
        if (VideoBitrate.StartsWith("10 Mbps", StringComparison.OrdinalIgnoreCase)) return "10M";
        if (VideoBitrate.StartsWith("8 Mbps", StringComparison.OrdinalIgnoreCase)) return "8M";
        if (VideoBitrate.StartsWith("6 Mbps", StringComparison.OrdinalIgnoreCase)) return "6M";
        if (VideoBitrate.StartsWith("4 Mbps", StringComparison.OrdinalIgnoreCase)) return "4M";
        if (VideoBitrate.StartsWith("2 Mbps", StringComparison.OrdinalIgnoreCase)) return "2M";
        if (VideoBitrate.StartsWith("1 Mbps", StringComparison.OrdinalIgnoreCase)) return "1M";

        return VideoBitrate;
    }

    public ConversionPreset Clone(string? newName = null)
    {
        return new ConversionPreset
        {
            Id = this.Id,
            Name = newName ?? this.Name,
            Description = this.Description,
            TargetMediaType = this.TargetMediaType,
            Format = this.Format,
            Bitrate = this.Bitrate,
            UseVbr = this.UseVbr,
            VbrQuality = this.VbrQuality,
            FlacCompressionLevel = this.FlacCompressionLevel,
            Resampling = this.Resampling,
            BitDepth = this.BitDepth,
            UseSoxr = this.UseSoxr,
            UseTpdfDither = this.UseTpdfDither,
            NormalizeLoudness = this.NormalizeLoudness,
            UseDualPassLoudness = this.UseDualPassLoudness,
            PreserveCoverArt = this.PreserveCoverArt,
            PreserveMetadata = this.PreserveMetadata,
            VideoCodec = this.VideoCodec,
            VideoContainer = this.VideoContainer,
            VideoResolution = this.VideoResolution,
            AllowUpscale = this.AllowUpscale,
            VideoCrf = this.VideoCrf,
            Deinterlace = this.Deinterlace,
            AutoCropBlackBars = this.AutoCropBlackBars,
            ToneMapHdrToSdr = this.ToneMapHdrToSdr,
            UseTargetFileSize = this.UseTargetFileSize,
            TargetFileSizeMb = this.TargetFileSizeMb,
            VideoBitrate = this.VideoBitrate,
            VideoAudioCodec = this.VideoAudioCodec,
            VideoAudioBitrate = this.VideoAudioBitrate,
            AudioStreamIndex = this.AudioStreamIndex,
            SubtitleStreamIndex = this.SubtitleStreamIndex,
            SubtitleHandling = this.SubtitleHandling,
            UseCustomVideoBitrate = this.UseCustomVideoBitrate,
            CustomVideoBitrateText = this.CustomVideoBitrateText,
            UseGpuAcceleration = this.UseGpuAcceleration,
            IsAudioExtraction = this.IsAudioExtraction,
            IsStreamCopy = this.IsStreamCopy,
            Rotation = this.Rotation,
            FlipHorizontal = this.FlipHorizontal,
            BurnInSubtitle = this.BurnInSubtitle,
            PlaybackSpeed = this.PlaybackSpeed,
            VolumeGainDb = this.VolumeGainDb,
            LogoPath = this.LogoPath,
            LogoPosition = this.LogoPosition
        };
    }

    public override string ToString() => Name;

    /// <summary>True when both are the same preset in everything but id and description.</summary>
    public bool Matches(ConversionPreset other)
    {
        static string Fingerprint(ConversionPreset preset)
        {
            var copy = preset.Clone();
            copy.Id = string.Empty;
            copy.Description = string.Empty;
            return System.Text.Json.JsonSerializer.Serialize(copy);
        }

        return Fingerprint(this) == Fingerprint(other);
    }

    public static List<ConversionPreset> GetDefaultPresets()
    {
        var presets = new List<ConversionPreset>
        {
            // === AUDIO FLAGSHIP PRESETS ===
            new()
            {
                Name = "MP3 — 320 kbps (LAME CBR Cực Phẩm)",
                Description = "Chất lượng MP3 cao nhất, tương thích 100% mọi thiết bị, xe hơi, máy nghe nhạc.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.MP3,
                Bitrate = "320k",
                UseVbr = false,
                Resampling = ResampleQuality.CD_44k,
                BitDepth = BitDepthOption.Bits_16,
                UseSoxr = true,
                UseTpdfDither = true
            },
            new()
            {
                Name = "MP3 — V0 VBR (~245 kbps Extreme)",
                Description = "Chuẩn VBR cao nhất của LAME, chất lượng gần như 320k nhưng dung lượng nhỏ hơn ~25%.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.MP3,
                UseVbr = true,
                VbrQuality = 0,
                Resampling = ResampleQuality.CD_44k,
                BitDepth = BitDepthOption.Bits_16,
                UseSoxr = true,
                UseTpdfDither = true
            },
            new()
            {
                Name = "FLAC — 16-bit / 44.1kHz (Chuẩn đĩa CD)",
                Description = "Hạ từ DSD/Hi-Res 24-bit về chuẩn CD Lossless dùng SoXR + TPDF Dither, nén Level 8.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.FLAC,
                FlacCompressionLevel = 8,
                Resampling = ResampleQuality.CD_44k,
                BitDepth = BitDepthOption.Bits_16,
                UseSoxr = true,
                UseTpdfDither = true
            },
            new()
            {
                Name = "FLAC — Giữ nguyên Hi-Res (Nén Level 8)",
                Description = "Chuyển từ DSD/WAV/APE sang FLAC nguyên vẹn độ phân giải Hi-Res gốc, nén tối đa không suy hao.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.FLAC,
                FlacCompressionLevel = 8,
                Resampling = ResampleQuality.None,
                BitDepth = BitDepthOption.Original
            },
            new()
            {
                Name = "Opus — 192 kbps (Trong suốt Audiophile)",
                Description = "Codec lossy thế hệ mới tốt nhất hiện nay, trong suốt tương đương bản gốc và MP3 320k.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.OPUS,
                Bitrate = "192k",
                UseVbr = true,
                Resampling = ResampleQuality.Studio_48k,
                UseSoxr = true
            },
            new()
            {
                Name = "AAC / M4A — 256 kbps (Apple High Quality)",
                Description = "Chuẩn iTunes Plus, tối ưu xuất sắc cho iPhone, iPad, Mac và CarPlay.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.AAC,
                Bitrate = "256k",
                UseVbr = false,
                Resampling = ResampleQuality.CD_44k,
                UseSoxr = true
            },
            new()
            {
                Name = "ALAC — Apple Lossless (M4A)",
                Description = "Định dạng Lossless nguyên vẹn chất lượng dành cho hệ sinh thái Apple Music / iOS.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.ALAC,
                Resampling = ResampleQuality.None,
                BitDepth = BitDepthOption.Original
            },
            new()
            {
                Name = "WAV — 16-bit PCM Uncompressed",
                Description = "Âm thanh không nén, phù hợp sản xuất âm thanh, DJ và phần mềm DAW.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.WAV,
                Resampling = ResampleQuality.CD_44k,
                BitDepth = BitDepthOption.Bits_16,
                UseSoxr = true,
                UseTpdfDither = true
            },

            // === VIDEO & MULTIMEDIA PRESETS ===
            new()
            {
                Name = "MP4 • H.264 Phổ thông (Tương thích 100% thiết bị)",
                Description = "Chuẩn tương thích cao nhất cho Smart TV, điện thoại, máy tính, Youtube, Web. Tự động dùng GPU.",
                TargetMediaType = MediaType.Video,
                VideoCodec = OutputVideoCodec.H264,
                VideoContainer = VideoContainer.MP4,
                VideoResolution = VideoResolution.Original,
                VideoCrf = 22,
                UseGpuAcceleration = true
            },
            new()
            {
                Name = "MP4 • H.265 (HEVC) Siêu nén (GPU Accelerated)",
                Description = "Chuẩn nén thế hệ mới giảm 40-50% dung lượng so với H.264 mà vẫn giữ trọn độ nét. Tăng tốc GPU.",
                TargetMediaType = MediaType.Video,
                VideoCodec = OutputVideoCodec.HEVC_H265,
                VideoContainer = VideoContainer.MP4,
                VideoResolution = VideoResolution.Original,
                VideoCrf = 24,
                UseGpuAcceleration = true
            },
            new()
            {
                Name = "MP4 • 1080p Web/TV (H.264, 8 Mbps)",
                Description = "Hồ sơ cân bằng cho Web/TV: H.264 1080p, bitrate mục tiêu 8 Mbps và AAC 192 kbps.",
                TargetMediaType = MediaType.Video,
                VideoCodec = OutputVideoCodec.H264,
                VideoContainer = VideoContainer.MP4,
                VideoResolution = VideoResolution.Res_1080p,
                VideoBitrate = "8 Mbps (Full HD Gọn)",
                VideoAudioBitrate = "192k",
                UseGpuAcceleration = true
            },
            new()
            {
                Name = "MP4 • 720p Thiết bị di động (H.264, 4 Mbps)",
                Description = "Hồ sơ dung lượng vừa cho điện thoại/tablet: H.264 720p, 4 Mbps và AAC 160 kbps.",
                TargetMediaType = MediaType.Video,
                VideoCodec = OutputVideoCodec.H264,
                VideoContainer = VideoContainer.MP4,
                VideoResolution = VideoResolution.Res_720p,
                VideoBitrate = "4 Mbps (720p HD)",
                VideoAudioBitrate = "160k",
                UseGpuAcceleration = true
            },
            new()
            {
                Name = "MP4 • 480p Tiết kiệm dung lượng (H.264, 2 Mbps)",
                Description = "Hồ sơ tương thích rộng với dung lượng thấp: H.264 480p, 2 Mbps và AAC 128 kbps.",
                TargetMediaType = MediaType.Video,
                VideoCodec = OutputVideoCodec.H264,
                VideoContainer = VideoContainer.MP4,
                VideoResolution = VideoResolution.Res_480p,
                VideoBitrate = "2 Mbps (Tiết kiệm)",
                VideoAudioBitrate = "128k",
                UseGpuAcceleration = true
            },
            new()
            {
                Name = "MKV • AV1 Đỉnh cao (Chất lượng cao nhất)",
                Description = "Chuẩn mã hóa tương lai mã nguồn mở, độ nét tuyệt đỉnh ở dung lượng cực thấp.",
                TargetMediaType = MediaType.Video,
                VideoCodec = OutputVideoCodec.AV1,
                VideoContainer = VideoContainer.MKV,
                VideoResolution = VideoResolution.Original,
                VideoCrf = 26,
                UseGpuAcceleration = true
            },
            new()
            {
                Name = "Trích xuất Âm thanh Lossless (Stream Copy siêu tốc)",
                Description = "Tách thẳng luồng âm thanh gốc từ video không re-encode, bảo toàn 100% chất lượng trong 1 giây.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.AAC,
                IsAudioExtraction = true,
                IsStreamCopy = true
            },
            new()
            {
                Name = "Trích xuất Video sang FLAC Hi-Res",
                Description = "Trích xuất và giải mã âm thanh từ Video/Concert/Phim ca nhạc sang chuẩn FLAC 24-bit phòng thu.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.FLAC,
                FlacCompressionLevel = 8,
                IsAudioExtraction = true
            },
            new()
            {
                Name = "Trích xuất Video sang MP3 320k Studio",
                Description = "Tách âm thanh từ video sang MP3 320 kbps chất lượng cao nhất, dễ nghe trên mọi thiết bị.",
                TargetMediaType = MediaType.Audio,
                Format = OutputAudioFormat.MP3,
                Bitrate = "320k",
                IsAudioExtraction = true
            }
        };

        // Saved settings refer to presets by id, so built-in ids must not change between launches.
        foreach (var preset in presets)
            preset.Id = "builtin_" + preset.Name;
        return presets;
    }
}
