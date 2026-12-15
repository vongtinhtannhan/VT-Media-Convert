using System.IO;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public class AudioMetadataService : IAudioMetadataService
{
    private static readonly HashSet<string> _audioExts = new(StringComparer.OrdinalIgnoreCase)
    {
        // Audio
        ".flac", ".wav", ".wave", ".aiff", ".aif",
        ".dsf", ".dff", ".ape", ".wv", ".tta",
        ".m4a", ".alac", ".mp3", ".ogg", ".opus", ".wma", ".aac"
    };

    private static readonly HashSet<string> _videoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".ts", ".wmv", ".m4v",
        ".m2ts", ".vob", ".mpg", ".mpeg"
    };

    public IReadOnlyList<string> SupportedExtensions => [.. _audioExts, .. _videoExts, ".iso", ".nrg", ".bin"];

    internal static bool IsAudioExtension(string extension) => _audioExts.Contains(extension);
    internal static bool IsVideoExtension(string extension) => _videoExts.Contains(extension);

    public bool IsSupportedExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return false;
        if (!extension.StartsWith('.')) extension = "." + extension;
        return IsAudioExtension(extension) || IsVideoExtension(extension) ||
            extension.Equals(".iso", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".nrg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".bin", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<AudioFileItem?> ReadMetadataAsync(string filePath)
    {
        if (!File.Exists(filePath)) return null;

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        bool isVideo = IsVideoExtension(ext);

        var audioItem = await Task.Run(() =>
        {
            try
            {
                var fileInfo = new FileInfo(filePath);

                var item = new AudioFileItem
                {
                    FilePath = filePath,
                    FileName = fileInfo.Name,
                    FileSizeBytes = fileInfo.Length,
                    FileSizeFormatted = FormatHelpers.FormatFileSize(fileInfo.Length),
                    Title = Path.GetFileNameWithoutExtension(filePath),
                    Status = ConversionStatus.Ready,
                    MediaType = isVideo ? MediaType.Video : MediaType.Audio
                };

                try
                {
                    using var tagFile = TagLib.File.Create(filePath);
                    if (tagFile != null)
                    {
                        if (!string.IsNullOrWhiteSpace(tagFile.Tag?.Title))
                            item.Title = tagFile.Tag.Title.Trim();

                        if (!string.IsNullOrWhiteSpace(tagFile.Tag?.FirstPerformer))
                            item.Artist = tagFile.Tag.FirstPerformer.Trim();
                        else if (!string.IsNullOrWhiteSpace(tagFile.Tag?.FirstAlbumArtist))
                            item.Artist = tagFile.Tag.FirstAlbumArtist.Trim();

                        if (!string.IsNullOrWhiteSpace(tagFile.Tag?.Album))
                            item.Album = tagFile.Tag.Album.Trim();

                        item.Year = tagFile.Tag?.Year ?? 0;
                        item.Track = tagFile.Tag?.Track ?? 0;
                        item.Genre = tagFile.Tag?.FirstGenre ?? string.Empty;

                        if (tagFile.Properties != null)
                        {
                            item.Duration = tagFile.Properties.Duration;
                            item.SampleRate = tagFile.Properties.AudioSampleRate;
                            item.BitsPerSample = tagFile.Properties.BitsPerSample;
                            item.Channels = tagFile.Properties.AudioChannels;
                            item.Bitrate = tagFile.Properties.AudioBitrate;

                            if (isVideo)
                            {
                                item.VideoWidth = tagFile.Properties.VideoWidth;
                                item.VideoHeight = tagFile.Properties.VideoHeight;

                                if (item.VideoWidth >= 3800 || item.VideoHeight >= 2100)
                                    item.VideoResolutionFormatted = "4K UHD";
                                else if (item.VideoWidth >= 2500 || item.VideoHeight >= 1400)
                                    item.VideoResolutionFormatted = "2K QHD";
                                else if (item.VideoWidth >= 1900 || item.VideoHeight >= 1000)
                                    item.VideoResolutionFormatted = "1080p FHD";
                                else if (item.VideoWidth >= 1200 || item.VideoHeight >= 700)
                                    item.VideoResolutionFormatted = "720p HD";
                                else if (item.VideoWidth > 0)
                                    item.VideoResolutionFormatted = $"{item.VideoWidth}x{item.VideoHeight}";
                                else
                                    item.VideoResolutionFormatted = "Video Track";
                            }
                        }

                        // Extract Cover Art / Thumbnail (keep raw bytes for re-embed on convert).
                        var pictures = tagFile.Tag?.Pictures;
                        if (pictures != null && pictures.Length > 0)
                        {
                            var frontCover = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures[0];
                            if (frontCover.Data?.Data != null && frontCover.Data.Data.Length > 0)
                            {
                                item.HasCoverArt = true;
                                item.CoverArtBytes = frontCover.Data.Data;
                                item.CoverArtThumbnail = FormatHelpers.BytesToBitmapImage(item.CoverArtBytes);
                            }
                        }
                    }
                }
                catch
                {
                    // Fallback for files without standard tags
                }

                // Calculate DurationFormatted
                item.DurationFormatted = FormatHelpers.FormatDuration(item.Duration);
                // Format Description
                if (isVideo)
                {
                    string res = string.IsNullOrEmpty(item.VideoResolutionFormatted) ? "Video" : item.VideoResolutionFormatted;
                    string audioPart = item.Channels > 0 ? (item.Channels == 2 ? "Stereo" : $"{item.Channels}ch") : "Audio";
                    item.AudioFormatDescription = $"🎬 {ext.TrimStart('.').ToUpper()} • {res} • {audioPart}";
                }
                else
                {
                    bool isDsd = ext is ".dsf" or ".dff";
                    if (isDsd)
                    {
                        item.IsHiRes = true;
                        string dsdType = item.SampleRate switch
                        {
                            >= 11289600 => "DSD256 (11.2 MHz)",
                            >= 5644800 => "DSD128 (5.6 MHz)",
                            >= 2822400 => "DSD64 (2.8 MHz)",
                            _ => "DSD Hi-Res"
                        };
                        item.AudioFormatDescription = $"{ext.TrimStart('.').ToUpper()} • {dsdType} • 1-bit";
                    }
                    else
                    {
                        item.IsHiRes = item.SampleRate > 48000 || item.BitsPerSample > 16;
                        string bitText = item.BitsPerSample > 0 ? $"{item.BitsPerSample}-bit / " : string.Empty;
                        string rateText = item.SampleRate > 0 ? $"{item.SampleRate / 1000.0:0.#} kHz" : string.Empty;
                        string channelText = item.Channels switch
                        {
                            1 => "Mono",
                            2 => "Stereo",
                            > 2 => $"{item.Channels}ch Surround",
                            _ => ""
                        };

                        var parts = new List<string> { ext.TrimStart('.').ToUpper() };
                        if (!string.IsNullOrEmpty(bitText) || !string.IsNullOrEmpty(rateText))
                            parts.Add($"{bitText}{rateText}".Trim());
                        if (!string.IsNullOrEmpty(channelText))
                            parts.Add(channelText);

                        item.AudioFormatDescription = string.Join(" • ", parts);
                    }
                }

                return item;
            }
            catch
            {
                return null;
            }
        }).ConfigureAwait(false);

        // ffprobe enrichment: TagLib is unreliable for VOB concat, M2TS, VFR.
        if (audioItem != null && (audioItem.Duration == TimeSpan.Zero || (isVideo && audioItem.VideoWidth == 0)))
        {
            try
            {
                var probe = await FfprobeService.ProbeAsync(filePath).ConfigureAwait(false);
                if (probe != null)
                {
                    if (audioItem.Duration == TimeSpan.Zero && probe.Duration > TimeSpan.Zero)
                        audioItem.Duration = probe.Duration;
                    if (isVideo && audioItem.VideoWidth == 0 && probe.Width > 0)
                    {
                        audioItem.VideoWidth = probe.Width;
                        audioItem.VideoHeight = probe.Height;
                        if (!string.IsNullOrWhiteSpace(probe.VideoCodec))
                            audioItem.VideoCodec = probe.VideoCodec;
                        if (probe.Fps > 0) audioItem.VideoFps = probe.Fps;
                        audioItem.VideoResolutionFormatted =
                            probe.Width >= 3800 || probe.Height >= 2100 ? "4K UHD" :
                            probe.Width >= 2500 || probe.Height >= 1400 ? "2K QHD" :
                            probe.Width >= 1900 || probe.Height >= 1000 ? "1080p FHD" :
                            probe.Width >= 1200 || probe.Height >= 700 ? "720p HD" :
                            $"{probe.Width}x{probe.Height}";
                        string res = audioItem.VideoResolutionFormatted;
                        string audioPart = audioItem.Channels > 0 ? (audioItem.Channels == 2 ? "Stereo" : $"{audioItem.Channels}ch") : "Audio";
                        audioItem.AudioFormatDescription = $"🎬 {ext.TrimStart('.').ToUpper()} • {res} • {audioPart}";
                    }
                    if (audioItem.SampleRate == 0 && probe.SampleRate > 0) audioItem.SampleRate = probe.SampleRate;
                    if (audioItem.Channels == 0 && probe.Channels > 0) audioItem.Channels = probe.Channels;
                    audioItem.DurationFormatted = FormatHelpers.FormatDuration(audioItem.Duration);
                    if (!ext.Equals(".dsf", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".dff", StringComparison.OrdinalIgnoreCase))
                        audioItem.IsHiRes = audioItem.SampleRate > 48000 || audioItem.BitsPerSample > 16;
                }
            }
            catch (Exception ex)
            {
                AppLogService.Write("Metadata", "ffprobe bổ sung thông tin video thất bại.", ex);
            }
        }

        return audioItem;
    }
}
