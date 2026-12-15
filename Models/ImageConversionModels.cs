using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.Models;

public enum ImageOutputFormat
{
    JPEG,
    PNG,
    WebP,
    BMP,
    TIFF,
    AVIF
}

public enum ImageQuality
{
    Small,
    Balanced,
    High,
    Maximum
}

public enum ImageResizePreset
{
    Original,
    Max2160,
    Max1440,
    Max1080,
    Max720
}

public enum ImageConversionStatus
{
    Ready,
    Converting,
    Completed,
    Failed,
    Cancelled
}

public partial class ImageFileItem : ObservableObject
{
    [ObservableProperty] private string _filePath = string.Empty;
    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private long _fileSizeBytes;
    [ObservableProperty] private ImageConversionStatus _status = ImageConversionStatus.Ready;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string? _outputFilePath;
    [ObservableProperty] private long _outputFileSizeBytes;
    [ObservableProperty] private string? _errorMessage;

    /// <summary>The output was cropped or watermarked, so the source must not be deleted.</summary>
    public bool OutputDiscardedContent { get; set; }

    public string FileSizeFormatted => FormatSize(FileSizeBytes);
    public string OutputFileSizeFormatted => OutputFileSizeBytes > 0 ? FormatSize(OutputFileSizeBytes) : string.Empty;

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.0} KB";
        return $"{bytes / (1024d * 1024):0.0} MB";
    }
}
