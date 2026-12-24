using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    /// <summary>
    /// Files opened from Explorer (context menu, "Open with", drop on the exe) or a script.
    /// Opening files uses the same type-based routing as dropping files on the window.
    /// With <paramref name="startConversion"/>, only the passed files are converted, including
    /// ones that were already queued; without any path the whole conversion queue starts.
    /// </summary>
    public async Task HandleCommandLineAsync(IReadOnlyList<string> paths, bool startConversion,
        string? presetName = null, string? outputDirectory = null)
    {
        if (!ApplyCommandLineSettings(presetName, outputDirectory)) return;
        if (paths.Count == 0)
        {
            if (startConversion && AudioFiles.Count > 0)
                await RunConversionBatchAsync(AudioFiles.ToArray(), CurrentSettings ?? SelectedPreset, persistSettings: true, unattended: true);
            return;
        }

        var request = new ImportRequest(startConversion);
        if (!await ImportPathsAsync(paths, routeByType: true, default, request) || !startConversion) return;

        var media = AudioFiles.Where(request.Includes).ToArray();
        var images = ImageFiles.Where(image => request.Images.Contains(image.FilePath)).ToArray();
        if (media.Length > 0)
            await RunConversionBatchAsync(media, CurrentSettings ?? SelectedPreset, persistSettings: true, unattended: true);
        if (images.Length > 0)
            await RunImageBatchAsync(images);
    }

    /// <summary>The sources one import resolved to, whether or not they were new to the queue.</summary>
    private sealed class ImportRequest(bool startConversion)
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _cueSources = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _discImages = new(StringComparer.OrdinalIgnoreCase);

        public bool StartConversion { get; } = startConversion;
        public HashSet<string> Images { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool HasMedia => _files.Count + _cueSources.Count + _discImages.Count > 0;
        public bool IsVideoOnly => _cueSources.Count + _discImages.Count == 0 &&
            _files.All(file => AudioMetadataService.IsVideoExtension(Path.GetExtension(file)));

        public void Record(IEnumerable<string> files, IEnumerable<string> cueSources, IEnumerable<string> discImages,
            IEnumerable<string> images)
        {
            _files.UnionWith(files);
            _cueSources.UnionWith(cueSources);
            _discImages.UnionWith(discImages);
            Images.UnionWith(images);
        }

        public bool Includes(AudioFileItem item) =>
            item.SourceFilePath is { Length: > 0 } image ? _discImages.Contains(image)
            : item.IsCueTrack ? _cueSources.Contains(item.FilePath)
            : _files.Contains(item.FilePath);
    }
}
