using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public class DiscRipService : IDiscRipService
{
    private readonly HashSet<string> _mountedIsos = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastError;

    public string? LastError => _lastError;

    public async Task<DiscRipInfo?> ScanDiscSourceAsync(
        string sourcePath, 
        IProgress<string>? progress = null, 
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return null;

        _lastError = null;

        progress?.Report("Đang kiểm tra nguồn đĩa...");

        string discRoot = sourcePath;
        string? mountedDrive = null;
        DiscSourceType sourceType = DiscSourceType.Folder;

        if (File.Exists(sourcePath))
        {
            string ext = Path.GetExtension(sourcePath);
            if (ext.Equals(".iso", StringComparison.OrdinalIgnoreCase) || 
                ext.Equals(".img", StringComparison.OrdinalIgnoreCase))
            {
                sourceType = DiscSourceType.IsoFile;
                progress?.Report("Đang gắn tệp ISO vào ổ đĩa ảo Windows...");
                mountedDrive = await MountIsoAsync(sourcePath);
                if (string.IsNullOrEmpty(mountedDrive))
                {
                    // FFmpeg's dvdvideo demuxer can read DVD-Video ISO images directly.
                    // This also supports DVD ISOs when Windows mounting is unavailable.
                    var directDvd = await ScanDvdIsoDirectAsync(sourcePath, progress, cancellationToken);
                    if (directDvd != null) return directDvd;
                    _lastError = $"Không thể mount ISO bằng Windows hoặc đọc trực tiếp như DVD-Video. {_lastError}";
                    progress?.Report($"Không thể nạp ISO: {_lastError}");
                    return null;
                }
                discRoot = mountedDrive;
            }
        }

        bool scanSucceeded = false;
        try
        {
            var discInfo = new DiscRipInfo
            {
                SourcePath = sourcePath,
                SourceType = sourceType,
                MountedDriveLetter = mountedDrive,
                DiscRootPath = discRoot,
                DiscLabel = Path.GetFileNameWithoutExtension(sourcePath)
            };

            progress?.Report("Đang phân tích cấu trúc đĩa (DVD / Blu-ray)...");

            // Identify whether it is DVD or Blu-ray. Disc images are sometimes wrapped in
            // an extra directory, so search a bounded number of levels instead of root only.
            string? videoTsDir = FindDirectory(discRoot, "VIDEO_TS");
            string? bdmvDir = FindDirectory(discRoot, "BDMV");

            if (bdmvDir != null)
            {
                discInfo.DiscType = DiscType.Bluray;
                await ScanBlurayTitlesAsync(discInfo, bdmvDir, progress, cancellationToken);
            }
            else if (videoTsDir != null)
            {
                discInfo.DiscType = DiscType.DVD;
                await ScanDvdTitlesAsync(discInfo, videoTsDir, progress, cancellationToken);
            }
            else
            {
            // Fallback: check if there are .vob files or .m2ts files anywhere in root
                var allVobs = await Task.Run(() => EnumerateFilesSafe(discRoot, "*.vob").ToList(), cancellationToken);
                if (allVobs.Count > 0)
                {
                    discInfo.DiscType = DiscType.DVD;
                    await ScanDvdFilesFallbackAsync(discInfo, allVobs, progress);
                }
                else
                {
                    var allM2ts = await Task.Run(() => EnumerateFilesSafe(discRoot, "*.m2ts").ToList(), cancellationToken);
                    if (allM2ts.Count > 0)
                    {
                        discInfo.DiscType = DiscType.Bluray;
                        await ScanBlurayFilesFallbackAsync(discInfo, allM2ts, progress);
                    }
                    else
                    {
                        _lastError = "Không tìm thấy VIDEO_TS, BDMV, VOB hoặc M2TS trong nguồn đã chọn.";
                        progress?.Report(_lastError);
                        return null;
                    }
                }
            }

        // Calculate total size
            if (discInfo.Titles.Count == 0)
            {
                _lastError = discInfo.DiscType switch
                {
                    DiscType.DVD => "Không nhận diện được DVD title/PGC. Cần cấu trúc VIDEO_TS/IFO hợp lệ và FFmpeg dvdvideo đọc được nguồn.",
                    DiscType.Bluray => "Không nhận diện được Blu-ray playlist. Cần BDMV/PLAYLIST/*.mpls hợp lệ cùng các clip tương ứng trong BDMV/STREAM.",
                    _ => "Đã nhận diện cấu trúc đĩa nhưng không tìm thấy title/playlist hợp lệ để chuyển đổi."
                };
                progress?.Report(_lastError);
                return null;
            }

            long totalBytes = discInfo.Titles
                .SelectMany(title => title.StreamFiles)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(File.Exists)
                .Sum(path => new FileInfo(path).Length);
            discInfo.TotalSizeFormatted = FormatHelpers.FormatFileSize(totalBytes);

        // Select main feature by default
            discInfo.SelectedTitle = discInfo.Titles.FirstOrDefault(t => t.IsMainFeature) ?? discInfo.Titles.FirstOrDefault();

            progress?.Report($"Phân tích xong: nhận diện {discInfo.Titles.Count} title/playlist.");
            scanSucceeded = true;
            return discInfo;
        }
        finally
        {
            if (!scanSucceeded && sourceType == DiscSourceType.IsoFile && !string.IsNullOrWhiteSpace(mountedDrive))
                await DismountIsoAsync(sourcePath);
        }
    }

    private async Task<DiscRipInfo?> ScanDvdIsoDirectAsync(
        string isoPath, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report("Windows không mount được ISO; đang nhận diện các title DVD trực tiếp bằng FFmpeg...");
        var file = new FileInfo(isoPath);
        var disc = new DiscRipInfo
        {
            SourcePath = isoPath,
            SourceType = DiscSourceType.IsoFile,
            DiscType = DiscType.DVD,
            DiscLabel = Path.GetFileNameWithoutExtension(isoPath),
            DiscRootPath = isoPath,
            TotalSizeFormatted = FormatHelpers.FormatFileSize(file.Length)
        };
        int missesAfterMatch = 0;
        for (int dvdTitleNumber = 1; dvdTitleNumber <= 99; dvdTitleNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeTimeout.CancelAfter(TimeSpan.FromSeconds(2));
            MediaProbeResult? probe;
            try
            {
                probe = await FfprobeService.ProbeDvdIsoAsync(isoPath, dvdTitleNumber, allowFfmpegFallback: true, probeTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                probe = null;
            }

            if (probe is null || !probe.HasVideo)
            {
                if (disc.Titles.Count > 0 && ++missesAfterMatch >= 4) break;
                if (disc.Titles.Count == 0 && dvdTitleNumber >= 12) break;
                continue;
            }
            missesAfterMatch = 0;
            var title = new DiscTitleItem
            {
                TitleIndex = dvdTitleNumber,
                Name = $"DVD Title {dvdTitleNumber} — đọc ISO trực tiếp",
                Duration = probe.Duration,
                DurationFormatted = FormatHelpers.FormatDuration(probe.Duration),
                Resolution = probe.Width > 0 && probe.Height > 0 ? $"{probe.Width}x{probe.Height}" : "DVD Video",
                VideoCodec = string.IsNullOrWhiteSpace(probe.VideoCodec) ? "MPEG-2 Video" : probe.VideoCodec,
                FileSizeBytes = file.Length,
                FileSizeFormatted = FormatHelpers.FormatFileSize(file.Length),
                StreamFiles = new List<string> { isoPath },
                FfmpegInputPath = isoPath,
                IsDirectDvdVideoInput = true,
                DvdVideoTitleNumber = dvdTitleNumber
            };
            AddChapters(title, probe.Chapters);
            PopulateAudioTracks(title, probe, "DVD");
            PopulateSubtitleTracks(title, probe, "DVD");
            disc.Titles.Add(title);
        }

        if (disc.Titles.Count == 0)
        {
            var automaticProbe = await FfprobeService.ProbeDvdIsoAsync(isoPath, cancellationToken);
            if (automaticProbe is null || !automaticProbe.HasVideo) return null;
            var title = new DiscTitleItem
            {
                TitleIndex = 1,
                Name = "DVD — tự nhận diện (đọc ISO trực tiếp)",
                IsMainFeature = true,
                IsSelected = true,
                Duration = automaticProbe.Duration,
                DurationFormatted = FormatHelpers.FormatDuration(automaticProbe.Duration),
                Resolution = automaticProbe.Width > 0 && automaticProbe.Height > 0 ? $"{automaticProbe.Width}x{automaticProbe.Height}" : "DVD Video",
                VideoCodec = string.IsNullOrWhiteSpace(automaticProbe.VideoCodec) ? "MPEG-2 Video" : automaticProbe.VideoCodec,
                FileSizeBytes = file.Length,
                FileSizeFormatted = FormatHelpers.FormatFileSize(file.Length),
                StreamFiles = new List<string> { isoPath },
                FfmpegInputPath = isoPath,
                IsDirectDvdVideoInput = true,
                DvdVideoTitleNumber = 0
            };
            AddChapters(title, automaticProbe.Chapters);
            PopulateAudioTracks(title, automaticProbe, "DVD");
            PopulateSubtitleTracks(title, automaticProbe, "DVD");
            disc.Titles.Add(title);
        }

        var main = disc.Titles.OrderByDescending(title => title.Duration).First();
        main.IsMainFeature = true;
        main.IsSelected = true;
        progress?.Report($"Đã nhận diện {disc.Titles.Count} title DVD trực tiếp trong ISO.");
        _lastError = null;
        return disc;
    }

    private async Task ScanDvdTitlesAsync(
        DiscRipInfo discInfo, 
        string videoTsDir, 
        IProgress<string>? progress, 
        CancellationToken cancellationToken)
    {
        progress?.Report("Đang đọc DVD title/PGC bằng dvdvideo; không dùng VTS/VOB làm title giả...");
        string dvdInput = Path.GetFileName(videoTsDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Equals("VIDEO_TS", StringComparison.OrdinalIgnoreCase)
                ? Directory.GetParent(videoTsDir)?.FullName ?? videoTsDir
                : videoTsDir;
        var vobFiles = Directory.GetFiles(videoTsDir, "VTS_*_*.VOB", SearchOption.TopDirectoryOnly)
            .Where(path => !Path.GetFileName(path).EndsWith("_0.VOB", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        int missCount = 0;
        for (int titleNumber = 1; titleNumber <= 99; titleNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            MediaProbeResult? probe;
            try
            {
                probe = await FfprobeService.ProbeDvdIsoAsync(dvdInput, titleNumber, allowFfmpegFallback: true, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                probe = null;
            }

            if (probe is null || !probe.HasVideo)
            {
                if (discInfo.Titles.Count > 0 && ++missCount >= 4) break;
                if (discInfo.Titles.Count == 0 && titleNumber >= 12) break;
                continue;
            }

            missCount = 0;
            var title = new DiscTitleItem
            {
                TitleIndex = titleNumber,
                Name = $"DVD Title {titleNumber} (PGC)",
                Duration = probe.Duration,
                DurationFormatted = FormatHelpers.FormatDuration(probe.Duration),
                Resolution = probe.Width > 0 && probe.Height > 0 ? $"{probe.Width}x{probe.Height}" : "DVD Video",
                VideoCodec = string.IsNullOrWhiteSpace(probe.VideoCodec) ? "MPEG-2 Video" : probe.VideoCodec,
                FileSizeFormatted = "DVD title",
                StreamFiles = vobFiles.ToList(),
                FfmpegInputPath = dvdInput,
                IsDirectDvdVideoInput = true,
                DvdVideoTitleNumber = titleNumber
            };
            AddChapters(title, probe.Chapters);
            PopulateAudioTracks(title, probe, "DVD");
            PopulateSubtitleTracks(title, probe, "DVD");
            discInfo.Titles.Add(title);
        }

        var main = discInfo.Titles.OrderByDescending(title => title.Duration).FirstOrDefault();
        if (main is not null)
        {
            main.IsMainFeature = true;
            main.IsSelected = true;
            main.Name = $"Phim chính — DVD Title {main.TitleIndex} ({main.DurationFormatted})";
        }
        else
        {
            progress?.Report("Không thể đọc danh sách DVD title/PGC từ nguồn này; VOB chỉ là phân đoạn nên không hiển thị như title.");
        }
    }

    private async Task ScanBlurayTitlesAsync(
        DiscRipInfo discInfo, 
        string bdmvDir, 
        IProgress<string>? progress, 
        CancellationToken cancellationToken)
    {
        progress?.Report("Đang nhận diện playlist phim Blu-ray (MPLS)...");
        await Task.Yield();

        string streamDir = Path.Combine(bdmvDir, "STREAM");
        if (!Directory.Exists(streamDir))
            streamDir = bdmvDir;

        string playlistDir = Path.Combine(bdmvDir, "PLAYLIST");
        var playlists = Directory.Exists(playlistDir)
            ? Directory.GetFiles(playlistDir, "*.mpls", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => TryReadBlurayPlaylist(path, streamDir))
                .Where(playlist => playlist is not null && playlist.Clips.Count > 0 && playlist.Duration > TimeSpan.Zero)
                .Cast<BlurayPlaylist>()
                .GroupBy(playlist => string.Join("|", playlist.Clips.Select(clip => $"{clip.ClipId}:{clip.InTime}:{clip.OutTime}")), StringComparer.Ordinal)
                .Select(group => group.OrderByDescending(playlist => playlist.Duration).First())
                .OrderByDescending(playlist => playlist.Duration)
                .ToList()
            : new List<BlurayPlaylist>();

        if (playlists.Count > 0)
        {
            int playlistTitleIndex = 1;
            foreach (var playlist in playlists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long size = playlist.Clips.Sum(clip => new FileInfo(clip.Path).Length);
                string? concatPath = WriteBlurayConcatListFile(playlist.Clips);
                if (concatPath is null) continue;

                var item = new DiscTitleItem
                {
                    TitleIndex = playlistTitleIndex++,
                    Name = $"Playlist {playlist.PlaylistId} — {FormatHelpers.FormatDuration(playlist.Duration)}",
                    BlurayPlaylistId = playlist.PlaylistId,
                    Duration = playlist.Duration,
                    DurationFormatted = FormatHelpers.FormatDuration(playlist.Duration),
                    FileSizeBytes = size,
                    FileSizeFormatted = FormatHelpers.FormatFileSize(size),
                    StreamFiles = playlist.Clips.Select(clip => clip.Path).ToList(),
                    FfmpegInputPath = concatPath,
                    Resolution = "Blu-ray",
                    VideoCodec = "Đang nhận diện"
                };
                foreach (var chapter in playlist.Chapters)
                    item.Chapters.Add(new DiscChapterItem { ChapterIndex = chapter.ChapterIndex, Name = $"Chapter {chapter.ChapterIndex:00}", Start = chapter.Start, End = chapter.End });
                await ProbeFilePropertiesAsync(item.StreamFiles[0], item);
                var playlistProbe = await FfprobeService.ProbeConcatAsync(concatPath, cancellationToken);
                if (playlistProbe is not null)
                {
                    if (!string.IsNullOrWhiteSpace(playlistProbe.VideoCodec)) item.VideoCodec = playlistProbe.VideoCodec;
                    if (playlistProbe.Width > 0 && playlistProbe.Height > 0) item.Resolution = $"{playlistProbe.Width}x{playlistProbe.Height}";
                    PopulateAudioTracks(item, playlistProbe, "Blu-ray");
                    PopulateSubtitleTracks(item, playlistProbe, "Blu-ray");
                }
                item.Duration = playlist.Duration;
                item.DurationFormatted = FormatHelpers.FormatDuration(playlist.Duration);
                if (item.AudioTracks.Count == 0)
                    progress?.Report($"Playlist {playlist.PlaylistId}: không tìm thấy audio stream có thể đọc được.");
                discInfo.Titles.Add(item);
            }

            var main = discInfo.Titles.OrderByDescending(title => title.Duration).FirstOrDefault();
            if (main is not null)
            {
                main.IsMainFeature = true;
                main.Name = $"Phim chính — Playlist {main.BlurayPlaylistId} ({main.DurationFormatted})";
                main.IsSelected = true;
            }
            progress?.Report($"Đã nhận diện {discInfo.Titles.Count} playlist Blu-ray có thể phát.");
            return;
        }

        progress?.Report("Không tìm thấy playlist Blu-ray MPLS hợp lệ; không coi từng tệp M2TS là track phim.");
    }

    internal static void PopulateAudioTracks(DiscTitleItem title, MediaProbeResult probe, string fallbackLanguage)
    {
        title.AudioTracks.Clear();
        foreach (var track in probe.AudioTracks)
        {
            title.AudioTracks.Add(new DiscAudioTrack
            {
                StreamIndex = track.StreamIndex,
                Language = string.IsNullOrWhiteSpace(track.Language) ? fallbackLanguage : track.Language,
                Format = string.IsNullOrWhiteSpace(track.Codec) ? "Audio" : track.Codec,
                Title = track.Title,
                Channels = track.Channels,
                ChannelLayout = track.ChannelLayout,
                SampleRate = track.SampleRate,
                Bitrate = track.Bitrate,
                IsDefault = track.IsDefault
            });
        }

        if (title.AudioTracks.Count == 0 && probe.HasAudio)
        {
            title.AudioTracks.Add(new DiscAudioTrack
            {
                StreamIndex = 0,
                Language = fallbackLanguage,
                Format = string.IsNullOrWhiteSpace(probe.AudioCodec) ? "Audio" : probe.AudioCodec,
                Title = "Audio stream"
            });
        }

        title.SelectedAudioTrack = title.AudioTracks.FirstOrDefault(track => track.IsDefault) ?? title.AudioTracks.FirstOrDefault();
    }

    internal static void PopulateSubtitleTracks(DiscTitleItem title, MediaProbeResult probe, string fallbackLanguage)
    {
        title.SubtitleTracks.Clear();
        foreach (var track in probe.SubtitleTracks)
        {
            title.SubtitleTracks.Add(new DiscSubtitleTrack
            {
                StreamIndex = track.StreamIndex,
                Language = string.IsNullOrWhiteSpace(track.Language) ? fallbackLanguage : track.Language,
                Format = string.IsNullOrWhiteSpace(track.Codec) ? "Subtitle" : track.Codec,
                Title = track.Title,
                IsDefault = track.IsDefault,
                IsForced = track.IsForced
            });
        }

        title.SelectedSubtitleTrack = title.SubtitleTracks.FirstOrDefault(track => track.IsDefault) ?? title.SubtitleTracks.FirstOrDefault();
    }

    internal sealed record BlurayClip(string ClipId, string Path, uint InTime, uint OutTime);
    internal sealed record BlurayChapter(int ChapterIndex, TimeSpan Start, TimeSpan End);
    internal sealed record BlurayPlaylist(string PlaylistId, List<BlurayClip> Clips, TimeSpan Duration, List<BlurayChapter> Chapters);

    internal static BlurayPlaylist? TryReadBlurayPlaylist(string playlistPath, string streamDirectory)
    {
        try
        {
            byte[] data = File.ReadAllBytes(playlistPath);
            if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("MPLS"u8)) return null;
            uint playlistOffset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4));
            if (playlistOffset > data.Length - 10) return null;
            int offset = checked((int)playlistOffset);
            uint sectionLength = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            long sectionEndLong = (long)offset + 4 + sectionLength;
            if (sectionEndLong > data.Length || sectionLength < 6) return null;
            int sectionEnd = (int)sectionEndLong;
            int itemCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 6, 2));
            int itemOffset = offset + 10;
            var clips = new List<BlurayClip>(Math.Min(itemCount, 256));
            double durationSeconds = 0;

            for (int i = 0; i < itemCount; i++)
            {
                if (itemOffset + 2 > sectionEnd) return null;
                int itemLength = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(itemOffset, 2));
                int payload = itemOffset + 2;
                int itemEnd = payload + itemLength;
                if (itemLength < 32 || itemEnd > sectionEnd) return null;
                string clipId = Encoding.ASCII.GetString(data, payload, 5);
                uint inTime = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 12, 4));
                uint outTime = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 16, 4));
                if (clipId.All(char.IsAsciiDigit) && outTime > inTime)
                {
                    string clipPath = Path.Combine(streamDirectory, clipId + ".m2ts");
                    if (!File.Exists(clipPath)) return null;
                    clips.Add(new BlurayClip(clipId, clipPath, inTime, outTime));
                    durationSeconds += (outTime - inTime) / 45_000d;
                }
                itemOffset = itemEnd;
            }

            var chapters = new List<BlurayChapter>();
            uint markOffset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12, 4));
            if (markOffset > 0 && markOffset <= data.Length - 6)
            {
                int marksStart = checked((int)markOffset);
                uint marksLength = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(marksStart, 4));
                long marksEndLong = (long)marksStart + 4 + marksLength;
                if (marksEndLong <= data.Length && marksLength >= 2)
                {
                    int marksEnd = (int)marksEndLong;
                    int markCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(marksStart + 4, 2));
                    int recordOffset = marksStart + 6;
                    var chapterStarts = new List<TimeSpan>();
                    for (int i = 0; i < markCount && recordOffset + 14 <= marksEnd; i++, recordOffset += 14)
                    {
                        if (data[recordOffset + 1] != 1) continue; // Entry mark = chapter; link marks are not chapters.
                        int playItem = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(recordOffset + 2, 2));
                        uint markTime = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(recordOffset + 4, 4));
                        if (playItem >= clips.Count) continue;
                        var clip = clips[playItem];
                        if (markTime < clip.InTime || markTime >= clip.OutTime) continue;
                        double startSeconds = clips.Take(playItem).Sum(c => (c.OutTime - c.InTime) / 45_000d)
                            + (markTime - clip.InTime) / 45_000d;
                        chapterStarts.Add(TimeSpan.FromSeconds(startSeconds));
                    }

                    foreach (var start in chapterStarts.Distinct().OrderBy(value => value).ToList())
                    {
                        var end = chapterStarts.Where(value => value > start).DefaultIfEmpty(TimeSpan.FromSeconds(durationSeconds)).Min();
                        if (end > start) chapters.Add(new BlurayChapter(chapters.Count + 1, start, end));
                    }
                }
            }

            return clips.Count == 0 ? null : new BlurayPlaylist(Path.GetFileNameWithoutExtension(playlistPath), clips, TimeSpan.FromSeconds(durationSeconds), chapters);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static string? WriteBlurayConcatListFile(IEnumerable<BlurayClip> clips)
    {
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "VTMediaConvert", "concat");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"bluray_{Guid.NewGuid():N}.txt");
            var lines = new List<string>();
            foreach (var clip in clips)
            {
                lines.Add($"file '{clip.Path.Replace("'", "'\\''", StringComparison.Ordinal)}'");
                lines.Add($"inpoint {(clip.InTime / 45_000d).ToString(CultureInfo.InvariantCulture)}");
                lines.Add($"outpoint {(clip.OutTime / 45_000d).ToString(CultureInfo.InvariantCulture)}");
            }
            File.WriteAllLines(path, lines);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static void AddChapters(DiscTitleItem title, IEnumerable<(TimeSpan Start, TimeSpan End)> chapters)
    {
        int index = 1;
        foreach (var chapter in chapters.Where(chapter => chapter.End > chapter.Start).OrderBy(chapter => chapter.Start))
            title.Chapters.Add(new DiscChapterItem { ChapterIndex = index, Name = $"Chapter {index++:00}", Start = chapter.Start, End = chapter.End });
    }

    private Task ScanDvdFilesFallbackAsync(DiscRipInfo discInfo, List<string> vobFiles, IProgress<string>? progress)
    {
        progress?.Report("Chỉ tìm thấy VOB rời, thiếu cấu trúc VIDEO_TS/IFO để nhận diện DVD title chính xác.");
        return Task.CompletedTask;
    }

    private Task ScanBlurayFilesFallbackAsync(DiscRipInfo discInfo, List<string> m2tsFiles, IProgress<string>? progress)
    {
        progress?.Report("Chỉ tìm thấy M2TS rời, thiếu cấu trúc BDMV/PLAYLIST để nhận diện Blu-ray title chính xác.");
        return Task.CompletedTask;
    }

    private async Task ProbeFilePropertiesAsync(string filePath, DiscTitleItem item)
    {
        try
        {
            using var tagFile = TagLib.File.Create(filePath);
            if (tagFile?.Properties != null)
            {
                if (tagFile.Properties.Duration > TimeSpan.Zero)
                {
                    item.Duration = tagFile.Properties.Duration;
                    item.DurationFormatted = FormatHelpers.FormatDuration(item.Duration);
                }

                if (tagFile.Properties.VideoWidth > 0 && tagFile.Properties.VideoHeight > 0)
                {
                    int w = tagFile.Properties.VideoWidth;
                    int h = tagFile.Properties.VideoHeight;

                    if (w >= 3800 || h >= 2100) item.Resolution = "3840x2160 (4K UHD)";
                    else if (w >= 2500 || h >= 1400) item.Resolution = "2560x1440 (2K QHD)";
                    else if (w >= 1900 || h >= 1000) item.Resolution = "1920x1080 (Full HD)";
                    else if (w >= 1200 || h >= 700) item.Resolution = "1280x720 (HD)";
                    else item.Resolution = $"{w}x{h}";
                }
            }
        }
        catch
        {
            // Ignored, defaults are preserved
        }

        // ffprobe fallback: accurate for VOB concat parts, M2TS, VFR (TagLib often wrong/empty).
        try
        {
            if (item.Duration == TimeSpan.Zero || item.Resolution.Contains("Standard") || item.Resolution.Contains("Full HD"))
            {
                var probe = await FfprobeService.ProbeAsync(filePath).ConfigureAwait(false);
                if (probe != null)
                {
                    if (item.Duration == TimeSpan.Zero && probe.Duration > TimeSpan.Zero)
                    {
                        item.Duration = probe.Duration;
                        item.DurationFormatted = FormatHelpers.FormatDuration(item.Duration);
                    }
                    if (probe.Width > 0 && probe.Height > 0)
                    {
                        int w = probe.Width, h = probe.Height;
                        if (w >= 3800 || h >= 2100) item.Resolution = "3840x2160 (4K UHD)";
                        else if (w >= 2500 || h >= 1400) item.Resolution = "2560x1440 (2K QHD)";
                        else if (w >= 1900 || h >= 1000) item.Resolution = "1920x1080 (Full HD)";
                        else if (w >= 1200 || h >= 700) item.Resolution = "1280x720 (HD)";
                        else item.Resolution = $"{w}x{h}";
                        if (!string.IsNullOrWhiteSpace(probe.VideoCodec))
                            item.VideoCodec = probe.VideoCodec;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogService.Write("DiscRip", $"ffprobe bổ sung thông tin thất bại: {filePath}", ex);
        }
    }

    internal static string? FindDirectory(string root, string dirName)
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            var pending = new Queue<(string Path, int Depth)>();
            pending.Enqueue((root, 0));
            int visited = 0;
            const int maximumDirectories = 10_000;
            const int maximumDepth = 8;
            while (pending.Count > 0 && visited++ < maximumDirectories)
            {
                var (current, depth) = pending.Dequeue();
                if (Path.GetFileName(current).Equals(dirName, StringComparison.OrdinalIgnoreCase))
                    return current;
                if (depth >= maximumDepth) continue;

                try
                {
                    foreach (string child in Directory.EnumerateDirectories(current))
                    {
                        try
                        {
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                                pending.Enqueue((child, depth + 1));
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException ex) { AppLogService.Write("DiscRip", $"Không thể dò thư mục {dirName} trong nguồn đĩa.", ex); }
        catch (UnauthorizedAccessException ex) { AppLogService.Write("DiscRip", $"Không có quyền đọc cấu trúc đĩa khi dò {dirName}.", ex); }
        return null;
    }

    public async Task<string?> MountIsoAsync(string isoPath)
    {
        _lastError = null;
        if (string.IsNullOrWhiteSpace(isoPath) || !File.Exists(isoPath))
        {
            _lastError = "Không tìm thấy tệp ảnh đĩa đã chọn.";
            return null;
        }

        try
        {
            string fullPath = Path.GetFullPath(isoPath);
            string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(BuildMountIsoScript(fullPath)));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(encodedScript);

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                _lastError = "Không thể khởi chạy Windows PowerShell.";
                return null;
            }

            Task<string> outputTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = proc.StandardError.ReadToEndAsync();
            try
            {
                await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
            }
            catch (TimeoutException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                _lastError = "Windows quá thời gian 45 giây khi mount ISO.";
                AppLogService.Write("DiscRip", $"Mount ISO timeout: '{Path.GetFileName(isoPath)}'.");
                return null;
            }

            string output = await outputTask;
            string error = await errorTask;
            if (proc.ExitCode != 0)
            {
                _lastError = ExtractPowerShellError(output, error, proc.ExitCode);
                AppLogService.Write("DiscRip", $"Mount ISO thất bại cho '{Path.GetFileName(isoPath)}': {_lastError}");
                return null;
            }

            string? driveLetter = ParseMountedDriveLetter(output);
            if (driveLetter is null)
            {
                _lastError = ExtractPowerShellError(output, error, proc.ExitCode,
                    "Mount thành công nhưng Windows không trả về ký tự ổ đĩa.");
                AppLogService.Write("DiscRip", $"Không lấy được ổ đĩa từ ISO '{Path.GetFileName(isoPath)}'. Output: {output.Trim()} Error: {error.Trim()}");
                return null;
            }

            bool mountedByThisCall = WasMountedByThisCall(output);
            if (mountedByThisCall)
                lock (_mountedIsos) { _mountedIsos.Add(fullPath); }

            string driveRoot = $"{driveLetter}:\\";
            for (int attempt = 0; attempt < 20 && !Directory.Exists(driveRoot); attempt++)
                await Task.Delay(250);
            if (!Directory.Exists(driveRoot))
            {
                _lastError = $"Windows đã mount ISO nhưng ổ {driveRoot} chưa sẵn sàng hoặc không đọc được.";
                AppLogService.Write("DiscRip", _lastError);
                if (mountedByThisCall)
                    await DismountIsoAsync(fullPath);
                return null;
            }

            return driveRoot;
        }
        catch (Exception ex)
        {
            _lastError = ex.GetBaseException().Message;
            AppLogService.Write("DiscRip", $"Lỗi mount ISO '{Path.GetFileName(isoPath)}'.", ex);
        }

        return null;
    }

    internal static string BuildMountIsoScript(string isoPath) =>
        "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; $imagePath = '" + EscapePowerShellLiteral(isoPath) + "'; $mountedHere = $false; $image = $null; try { " +
        "Import-Module Storage -ErrorAction Stop; " +
        "$image = Get-DiskImage -ImagePath $imagePath -ErrorAction SilentlyContinue; " +
        "$mountedHere = -not $image -or -not $image.Attached; " +
        "if ($mountedHere) { Mount-DiskImage -ImagePath $imagePath -StorageType ISO -ErrorAction Stop | Out-Null }; " +
        "$image = Get-DiskImage -ImagePath $imagePath -ErrorAction Stop; " +
        "$letters = @($image | Get-Volume -ErrorAction Stop | Where-Object { $_.DriveLetter } | Select-Object -ExpandProperty DriveLetter -Unique); " +
        "if ($letters.Count -lt 1) { throw 'No volume with a drive letter was found in the image.' }; " +
        "[Console]::Out.Write(($letters[0] + '|' + $mountedHere)); exit 0 " +
        "} catch { if ($mountedHere) { try { Dismount-DiskImage -ImagePath $imagePath -ErrorAction Stop | Out-Null } catch { } }; [Console]::Out.Write('__VTMC_ERROR__' + $_.Exception.Message); exit 1 }";

    internal static string ExtractPowerShellError(string? stdout, string? stderr, int exitCode, string fallback = "")
    {
        const string errorPrefix = "__VTMC_ERROR__";
        string output = stdout ?? string.Empty;
        int markerIndex = output.IndexOf(errorPrefix, StringComparison.Ordinal);
        if (markerIndex >= 0)
        {
            string message = output[(markerIndex + errorPrefix.Length)..].Trim();
            if (!string.IsNullOrWhiteSpace(message)) return LimitErrorMessage(message);
        }

        string error = (stderr ?? string.Empty).Trim();
        int clixmlIndex = error.IndexOf("#< CLIXML", StringComparison.OrdinalIgnoreCase);
        if (clixmlIndex >= 0)
        {
            int xmlStart = error.IndexOf("<Objs", clixmlIndex, StringComparison.OrdinalIgnoreCase);
            string before = error[..clixmlIndex].Trim();
            string between = xmlStart > clixmlIndex
                ? error[(clixmlIndex + "#< CLIXML".Length)..xmlStart].Trim()
                : string.Empty;
            error = !string.IsNullOrWhiteSpace(before) ? before : between;
        }
        if (!string.IsNullOrWhiteSpace(error)) return LimitErrorMessage(error);
        if (!string.IsNullOrWhiteSpace(fallback)) return fallback;
        return $"Windows không mount được ISO (mã lỗi {exitCode}).";
    }

    private static string LimitErrorMessage(string message)
    {
        string normalized = Regex.Replace(message, @"\s+", " ").Trim();
        const int maximumLength = 600;
        return normalized.Length <= maximumLength ? normalized : normalized[..maximumLength] + "…";
    }

    internal static string? ParseMountedDriveLetter(string output)
    {
        foreach (string line in (output ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            string candidate = line.Trim().Split('|', 2)[0].Trim().TrimEnd(':');
            if (candidate.Length == 1 && char.IsAsciiLetter(candidate[0]))
                return candidate.ToUpperInvariant();
        }
        return null;
    }

    private static bool WasMountedByThisCall(string output)
    {
        string? result = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .LastOrDefault(line => line.Contains("|", StringComparison.Ordinal));
        return result?.EndsWith("|True", StringComparison.OrdinalIgnoreCase) == true;
    }

    public async Task DismountIsoAsync(string isoPath)
    {
        if (string.IsNullOrWhiteSpace(isoPath)) return;

        string fullPath;
        try { fullPath = Path.GetFullPath(isoPath); }
        catch { return; }
        lock (_mountedIsos)
        {
            if (!_mountedIsos.Contains(fullPath)) return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add($"Dismount-DiskImage -ImagePath '{EscapePowerShellLiteral(fullPath)}' -ErrorAction Stop");

            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync();
                if (proc.ExitCode == 0)
                    lock (_mountedIsos) { _mountedIsos.Remove(fullPath); }
            }
        }
        catch { }
    }

    internal static string EscapePowerShellLiteral(string value)
    {
        if (value == null) return string.Empty;
        // PowerShell single-quoted strings: only ' needs doubling ($ and ` are literal).
        // Strip CR/LF to prevent command injection via newlines.
        return value.Replace("'", "''", StringComparison.Ordinal)
                    .Replace("\r", string.Empty, StringComparison.Ordinal)
                    .Replace("\n", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Dismount every ISO mounted during this session (call on app exit).</summary>
    public async Task DismountAllAsync()
    {
        string[] mounted;
        lock (_mountedIsos) { mounted = _mountedIsos.ToArray(); }
        foreach (var iso in mounted)
        {
            try { await DismountIsoAsync(iso); } catch { }
        }
    }

    /// <summary>
    /// Write a ffmpeg concat-demuxer list file. Caller keeps StreamFiles; temp file is best-effort cleaned on exit.
    /// </summary>
    internal static string? WriteConcatListFile(IEnumerable<string> files)
    {
        try
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "VTMediaConvert", "concat");
            Directory.CreateDirectory(tempDir);
            string listPath = Path.Combine(tempDir, $"dvd_{Guid.NewGuid():N}.txt");
            File.WriteAllLines(listPath, files.Select(f => $"file '{f.Replace("'", "'\\''", StringComparison.Ordinal)}'"));
            return listPath;
        }
        catch { return null; }
    }

    internal static bool IsConcatListPath(string? path) =>
        !string.IsNullOrEmpty(path) && path.Contains("VTMediaConvert") && path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateFilesSafe(string root, string pattern)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            string[] files;
            try { files = Directory.GetFiles(directory, pattern, SearchOption.TopDirectoryOnly); }
            catch (UnauthorizedAccessException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            foreach (var file in files)
                yield return file;

            string[] subdirectories;
            try { subdirectories = Directory.GetDirectories(directory); }
            catch (UnauthorizedAccessException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            foreach (var subdirectory in subdirectories)
                pending.Push(subdirectory);
        }
    }

    public List<string> BuildRipFfmpegArguments(
        DiscRipInfo disc,
        DiscTitleItem title,
        ConversionPreset preset,
        string outputFilePath,
        DiscRipMode ripMode,
        bool gpuAvailable = false) =>
        BuildRipFfmpegArguments(disc, title, preset, outputFilePath, ripMode, gpuAvailable ? new GpuHardwareCapabilities { HasHardwareEncoder = true, Brand = GpuBrand.Nvidia, H264Encoder = "h264_nvenc", HevcEncoder = "hevc_nvenc", Av1Encoder = "av1_nvenc" } : null);

    public List<string> BuildRipFfmpegArguments(
        DiscRipInfo disc,
        DiscTitleItem title,
        ConversionPreset preset,
        string outputFilePath,
        DiscRipMode ripMode,
        GpuHardwareCapabilities? caps)
    {
        bool useConcatDemuxer = title.StreamFiles.Count > 1 && IsConcatListPath(title.FfmpegInputPath);
        var args = new List<string> { "-y", "-hide_banner" };
        // Probe options are input options: they must precede -i to take effect.
        if (ripMode == DiscRipMode.RemuxLossless && title.StreamFiles.Count > 1)
            args.AddRange(new[] { "-analyzeduration", "100M", "-probesize", "100M" });
        if (useConcatDemuxer)
            args.AddRange(new[] { "-f", "concat", "-safe", "0" });
        else if (title.IsDirectDvdVideoInput)
            args.AddRange(new[] { "-f", "dvdvideo", "-title", title.DvdVideoTitleNumber.ToString(CultureInfo.InvariantCulture) });
        args.AddRange(new[] { "-i", title.FfmpegInputPath });

        int audioIdx = title.SelectedAudioTrack?.StreamIndex ?? 0;

        if (ripMode == DiscRipMode.RemuxLossless)
        {
            // Preserve only the subtitle explicitly selected by the user.
            args.AddRange(new[] { "-map", "0:v:0?", "-map", $"0:a:{audioIdx}?", "-c:v", "copy", "-c:a", "copy" });
            if (title.SelectedSubtitleTrack is { } selectedSubtitle)
                args.AddRange(new[] { "-map", $"0:s:{selectedSubtitle.StreamIndex}?", "-c:s", GetSubtitleCodecForOutput(selectedSubtitle, outputFilePath) });
            FfmpegAudioConverterService.AddMp4Arguments(args, outputFilePath, title.VideoCodec);
            args.Add(outputFilePath);
            return args;
        }

        if (ripMode == DiscRipMode.AudioExtraction)
        {
            args.AddRange(new[] { "-map", $"0:a:{audioIdx}?", "-vn" });
            if (preset.Format == OutputAudioFormat.FLAC)
            {
                args.AddRange(new[] { "-c:a", "flac", "-compression_level", "8" });
            }
            else if (preset.Format == OutputAudioFormat.WAV)
            {
                args.AddRange(new[] { "-c:a", "pcm_s16le" });
                args.AddRange(PcmAudioEncoding.GetLargeWavArguments(title.Duration, 0, 0));
            }
            else
            {
                args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", "320k" });
            }
            args.Add(outputFilePath);
            return args;
        }

        // Transcode Mode — honor detected GPU caps per vendor (was: hardcoded nvenc only).
        string vCodec;
        string qualityArgs;
        if (preset.VideoCodec == OutputVideoCodec.Copy)
        {
            vCodec = "copy";
            qualityArgs = string.Empty;
        }
        else if (preset.UseGpuAcceleration && caps?.HasHardwareEncoder == true)
        {
            switch (caps.Brand)
            {
                case GpuBrand.Nvidia:
                    vCodec = preset.VideoCodec == OutputVideoCodec.HEVC_H265 ? caps.HevcEncoder : preset.VideoCodec == OutputVideoCodec.AV1 ? caps.Av1Encoder : caps.H264Encoder;
                    qualityArgs = "cq";
                    break;
                case GpuBrand.Amd:
                    vCodec = preset.VideoCodec == OutputVideoCodec.HEVC_H265 ? caps.HevcEncoder : preset.VideoCodec == OutputVideoCodec.AV1 ? caps.Av1Encoder : caps.H264Encoder;
                    qualityArgs = "amf-cqp";
                    break;
                default:
                    vCodec = preset.VideoCodec == OutputVideoCodec.HEVC_H265 ? caps.HevcEncoder : preset.VideoCodec == OutputVideoCodec.AV1 ? caps.Av1Encoder : caps.H264Encoder;
                    qualityArgs = "qsv-quality";
                    break;
            }
        }
        else
        {
            vCodec = preset.VideoCodec switch
            {
                OutputVideoCodec.HEVC_H265 => "libx265",
                OutputVideoCodec.AV1 => "libsvtav1",
                OutputVideoCodec.VP9 => "libvpx-vp9",
                _ => "libx264"
            };
            qualityArgs = "crf";
        }

        args.AddRange(new[] { "-map", "0:v:0?", "-map", $"0:a:{audioIdx}?", "-c:v", vCodec });
        FfmpegAudioConverterService.AddPixelFormatArguments(args, vCodec);
        if (title.SelectedSubtitleTrack is { } selectedTextSubtitle)
        {
            args.AddRange(new[] { "-map", $"0:s:{selectedTextSubtitle.StreamIndex}?", "-c:s", GetSubtitleCodecForOutput(selectedTextSubtitle, outputFilePath) });
        }

        // DVD video is interlaced: same deinterlace/scale chain as the main converter.
        if (vCodec != "copy")
        {
            var videoFilters = FfmpegAudioConverterService.BuildVideoFilters(preset, cropFilter: null);
            if (videoFilters.Count > 0)
                args.AddRange(new[] { "-vf", string.Join(",", videoFilters) });
        }

        // AMF converts colour itself unless the output tags are explicit. Discs rarely tag their video:
        // DVD is SD (BT.601), Blu-ray is HD (BT.709).
        if (vCodec.Contains("amf", StringComparison.OrdinalIgnoreCase))
            args.AddRange(FfmpegAudioConverterService.BuildAmfColorArguments(null, disc.DiscType == DiscType.DVD ? 480 : 1080));

        // Bitrate / quality
        string effectiveBitrate = preset.GetEffectiveVideoBitrate();
        if (vCodec == "copy")
        {
            // no quality flags
        }
        else if (!string.IsNullOrWhiteSpace(effectiveBitrate) && !effectiveBitrate.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            args.AddRange(new[] { "-b:v", effectiveBitrate, "-maxrate", effectiveBitrate, "-bufsize", FfmpegAudioConverterService.CalculateBufSizePublic(effectiveBitrate) });
        }
        else if (qualityArgs == "cq")
        {
            // -b:v 0 lifts NVENC's default ~2 Mbps target so constant quality really applies.
            args.AddRange(new[] { "-rc", "vbr", "-cq", preset.VideoCrf.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-preset", "p4" });
        }
        else if (qualityArgs == "amf-cqp")
        {
            string qp = FfmpegAudioConverterService.MapCrfToAmfQp(vCodec, preset.VideoCrf).ToString(CultureInfo.InvariantCulture);
            args.AddRange(new[] { "-rc", "cqp", "-qp_p", qp, "-qp_i", qp });
        }
        else if (qualityArgs == "qsv-quality")
        {
            args.AddRange(new[] { "-global_quality", preset.VideoCrf.ToString(CultureInfo.InvariantCulture), "-preset", "medium" });
        }
        else
        {
            FfmpegAudioConverterService.AddSoftwareVideoQualityArguments(args, vCodec, preset.VideoCrf);
        }

        // Audio track quality selected in the shared video preset.
        var (aCodec, audioUsesBitrate) = ConversionPreset.GetVideoAudioEncoder(preset.VideoAudioCodec);
        args.AddRange(new[] { "-c:a", aCodec });
        args.AddRange(ConversionPreset.GetVideoAudioExtraArgs(preset.VideoAudioCodec));
        if (audioUsesBitrate)
            args.AddRange(new[] { "-b:a", preset.VideoAudioBitrate });

        FfmpegAudioConverterService.AddMp4Arguments(args, outputFilePath, vCodec == "copy" ? title.VideoCodec : vCodec);
        args.Add(outputFilePath);
        return args;
    }

    private static string GetSubtitleCodecForOutput(DiscSubtitleTrack subtitle, string outputFilePath)
    {
        string extension = Path.GetExtension(outputFilePath);
        bool requiresTextSubtitle = extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".mov", StringComparison.OrdinalIgnoreCase);
        if (!requiresTextSubtitle)
            return "copy";

        bool isBitmap = subtitle.Format.Contains("pgs", StringComparison.OrdinalIgnoreCase) ||
            subtitle.Format.Contains("vobsub", StringComparison.OrdinalIgnoreCase) ||
            subtitle.Format.Contains("dvd_subtitle", StringComparison.OrdinalIgnoreCase) ||
            subtitle.Format.Contains("hdmv", StringComparison.OrdinalIgnoreCase);
        if (isBitmap)
            throw new InvalidOperationException("Phụ đề dạng ảnh (PGS/VobSub/DVD) không thể nhúng vào MP4/MOV. Hãy chọn MKV để giữ nguyên phụ đề hoặc bỏ chọn phụ đề.");

        return "mov_text";
    }

    public AudioFileItem CreateQueueItemFromDiscTitle(DiscRipInfo disc, DiscTitleItem title)
    {
        string discPrefix = disc.IsBluray ? "[Blu-ray]" : "[DVD]";
        string baseName = $"{discPrefix} {disc.DiscLabel} — {title.Name}";

        var queueItem = new AudioFileItem
        {
            FilePath = title.FfmpegInputPath,
            SourceFilePath = title.FfmpegInputPath,
            IsDirectDvdVideoInput = title.IsDirectDvdVideoInput,
            DiscSourcePath = disc.SourcePath,
            DiscTitleIndex = title.TitleIndex,
            DvdVideoTitleNumber = title.DvdVideoTitleNumber,
            SuggestedOutputBaseName = baseName,
            Title = baseName,
            Artist = disc.DiscLabel,
            Album = disc.DiscLabel,
            Duration = title.Duration,
            FileSizeBytes = title.FileSizeBytes,
            FileSizeFormatted = title.FileSizeFormatted,
            MediaType = MediaType.Video,
            VideoResolutionFormatted = title.Resolution,
            SelectedAudioStreamIndex = title.SelectedAudioTrack?.StreamIndex,
            SelectedSubtitleStreamIndex = title.SelectedSubtitleTrack?.StreamIndex,
            SelectedSubtitleFormat = title.SelectedSubtitleTrack?.Format,
            Status = ConversionStatus.Ready
        };
        queueItem.ChapterMarkers = title.Chapters
            .Where(chapter => chapter.End > chapter.Start)
            .Select(chapter => new MediaChapterMarker(chapter.Start, chapter.End, chapter.Name))
            .ToList();
        return queueItem;
    }

    public AudioFileItem CreateQueueItemFromDiscChapter(DiscRipInfo disc, DiscTitleItem title, DiscChapterItem chapter)
    {
        var item = CreateQueueItemFromDiscTitle(disc, title);
        string chapterName = $"Chapter {chapter.ChapterIndex:00}";
        item.SuggestedOutputBaseName = $"{item.SuggestedOutputBaseName} — {chapterName}";
        item.Title = item.SuggestedOutputBaseName;
        item.DiscChapterIndex = chapter.ChapterIndex;
        item.Duration = chapter.Duration;
        item.DurationFormatted = FormatHelpers.FormatDuration(chapter.Duration);
        item.ChapterMarkers = new List<MediaChapterMarker>
        {
            new(TimeSpan.Zero, chapter.Duration, chapterName)
        };
        if (title.IsDirectDvdVideoInput)
        {
            item.DvdVideoChapterStart = chapter.ChapterIndex;
            item.DvdVideoChapterEnd = chapter.ChapterIndex;
        }
        else
        {
            item.SegmentStart = chapter.Start;
            item.SegmentEnd = chapter.End;
        }
        return item;
    }
}
