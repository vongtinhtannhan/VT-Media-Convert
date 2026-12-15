using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public interface IAudioMetadataService
{
    Task<AudioFileItem?> ReadMetadataAsync(string filePath);
    bool IsSupportedExtension(string extension);
    IReadOnlyList<string> SupportedExtensions { get; }
}
