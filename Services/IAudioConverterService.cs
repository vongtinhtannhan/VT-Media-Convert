using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public interface IAudioConverterService
{
    Task<bool> ConvertAsync(
        AudioFileItem item,
        ConversionPreset preset,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<ConversionProgressInfo>? progress = null);

    Task<bool> ConvertAsync(
        AudioFileItem item,
        ConversionPreset preset,
        string outputDirectory,
        CancellationToken cancellationToken,
        IProgress<ConversionProgressInfo>? progress,
        bool deepOutputVerification) => ConvertAsync(item, preset, outputDirectory, cancellationToken, progress);

    bool CheckFfmpegAvailable(out string versionInfo);
}
