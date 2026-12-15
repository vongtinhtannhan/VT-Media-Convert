using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace VTMediaConvert.Services.AudioCd;

public sealed class AudioCdRipOptions
{
    public int ReadOffsetSamples { get; init; }
    public bool Verify { get; init; } = true;
    public bool UseOnlineServices { get; init; } = true;
    public int FlacCompressionLevel { get; init; } = 8;
}

public sealed record AudioCdRipProgress(int TrackIndex, int TrackCount, double Fraction, string Message);

public sealed class AudioCdRipTrackOutcome
{
    public required TrackReadResult Read { get; init; }
    public required string OutputPath { get; init; }
    public AccurateRipVerdict AccurateRip { get; set; } = new(AccurateRipStatus.NotChecked, 0, "");
}

public sealed class AudioCdRipResult
{
    public required string OutputDirectory { get; init; }
    public required string CuePath { get; init; }
    public required string LogPath { get; init; }
    public List<AudioCdRipTrackOutcome> Tracks { get; } = new();
    public bool AllAccurate => Tracks.Count > 0 && Tracks.All(t => t.AccurateRip.Status == AccurateRipStatus.Accurate);
    public int SuspiciousTrackCount => Tracks.Count(t => t.Read.SuspiciousPositions.Count > 0);
}

/// <summary>Reads disc info (TOC, CD-Text, MusicBrainz) and rips audio tracks to FLAC + CUE + log.</summary>
public sealed class AudioCdRipService
{
    private readonly MusicBrainzService _musicBrainz;
    private readonly AccurateRipService _accurateRip;

    public AudioCdRipService(MusicBrainzService? musicBrainz = null, AccurateRipService? accurateRip = null)
    {
        _musicBrainz = musicBrainz ?? new MusicBrainzService();
        _accurateRip = accurateRip ?? new AccurateRipService();
    }

    /// <summary>Metadata from MusicBrainz when online lookup is allowed, otherwise CD-Text, otherwise placeholders.</summary>
    public async Task<DiscMetadata> ReadMetadataAsync(ICdSectorSource source, CdToc toc, bool useOnline, CancellationToken cancellationToken)
    {
        DiscMetadata? metadata = null;
        if (useOnline)
        {
            try { metadata = await _musicBrainz.LookupAsync(toc, downloadCover: true, cancellationToken); }
            // HttpClient timeouts surface as TaskCanceledException (an OperationCanceledException),
            // so only a cancelled token means the user cancelled.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                AppLogService.Write("MusicBrainz", "Tra cứu MusicBrainz thất bại; dùng CD-Text nếu có.", ex);
            }
        }
        if (metadata is null && source.ReadCdTextPacks() is { } packs)
        {
            var text = CdTextParser.Parse(packs);
            if (!text.IsEmpty) metadata = DiscMetadata.FromCdText(text);
        }
        metadata ??= new DiscMetadata { Source = "Không có", Album = "Audio CD", AlbumArtist = "Unknown Artist" };
        FillMissingTracks(metadata, toc);
        return metadata;
    }

    internal static void FillMissingTracks(DiscMetadata metadata, CdToc toc)
    {
        if (string.IsNullOrWhiteSpace(metadata.Album)) metadata.Album = "Audio CD";
        if (string.IsNullOrWhiteSpace(metadata.AlbumArtist)) metadata.AlbumArtist = "Unknown Artist";
        foreach (var track in toc.AudioTracks)
        {
            var entry = metadata.Track(track.Number);
            if (entry is null)
                metadata.Tracks.Add(entry = new DiscMetadataTrack { Number = track.Number });
            if (string.IsNullOrWhiteSpace(entry.Title)) entry.Title = $"Track {track.Number:00}";
            if (string.IsNullOrWhiteSpace(entry.Artist)) entry.Artist = metadata.AlbumArtist;
        }
        metadata.Tracks.Sort((a, b) => a.Number.CompareTo(b.Number));
    }

    public async Task<AudioCdRipResult> RipAsync(ICdSectorSource source, CdToc toc, DiscMetadata metadata,
        IReadOnlyCollection<int> trackNumbers, string outputRoot, AudioCdRipOptions options,
        IProgress<AudioCdRipProgress>? progress, CancellationToken cancellationToken)
    {
        string ffmpeg = FfmpegLocator.ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpeg))
            throw new FileNotFoundException("Không tìm thấy FFmpeg để mã hóa FLAC.");

        string albumFolder = BuildAlbumFolderName(metadata);
        string outputDirectory = Path.Combine(outputRoot, albumFolder);
        Directory.CreateDirectory(outputDirectory);
        string tempDirectory = DiscImageAudioService.TemporaryTrackDirectory;
        Directory.CreateDirectory(tempDirectory);
        string? coverPath = null;
        if (metadata.CoverArt is { Length: > 0 })
        {
            coverPath = Path.Combine(outputDirectory, "cover.jpg");
            await File.WriteAllBytesAsync(coverPath, metadata.CoverArt, cancellationToken);
        }

        var reader = new SecureTrackReader(source, toc) { ReadOffsetSamples = options.ReadOffsetSamples, Verify = options.Verify };
        var tracks = toc.AudioTracks.Where(t => trackNumbers.Contains(t.Number)).ToList();
        if (tracks.Count == 0) throw new InvalidOperationException("Chưa chọn track nào để rip.");
        var result = new AudioCdRipResult
        {
            OutputDirectory = outputDirectory,
            CuePath = Path.Combine(outputDirectory, albumFolder + ".cue"),
            LogPath = Path.Combine(outputDirectory, albumFolder + ".log")
        };

        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            var info = metadata.Track(track.Number)!;
            string pcmPath = Path.Combine(tempDirectory, $"cd-{Guid.NewGuid():N}.pcm");
            string flacPath = Path.Combine(outputDirectory, MakeSafeName($"{track.Number:00} - {info.Title}") + ".flac");
            try
            {
                int index = i;
                var trackProgress = new Progress<double>(f => progress?.Report(new AudioCdRipProgress(index, tracks.Count, f,
                    $"Đang đọc track {track.Number:00}/{tracks.Count} — {info.Title}")));
                TrackReadResult read;
                await using (var pcm = new FileStream(pcmPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
                    read = await Task.Run(() => reader.ReadTrack(track, pcm, trackProgress, cancellationToken), cancellationToken);

                progress?.Report(new AudioCdRipProgress(i, tracks.Count, 1, $"Đang mã hóa FLAC track {track.Number:00}..."));
                await EncodeFlacAsync(ffmpeg, pcmPath, flacPath, coverPath, metadata, info, toc, options, cancellationToken);
                result.Tracks.Add(new AudioCdRipTrackOutcome { Read = read, OutputPath = flacPath });
            }
            catch
            {
                // Never leave a truncated FLAC that looks like a finished track.
                DiscImageAudioService.TryDelete(flacPath);
                throw;
            }
            finally
            {
                DiscImageAudioService.TryDelete(pcmPath);
            }
        }

        if (options.UseOnlineServices)
        {
            try
            {
                var database = await _accurateRip.LookupAsync(toc, cancellationToken);
                foreach (var outcome in result.Tracks)
                {
                    int trackIndex = toc.AudioTracks.ToList().FindIndex(t => t.Number == outcome.Read.TrackNumber);
                    outcome.AccurateRip = AccurateRipService.Verify(database, trackIndex, outcome.Read.AccurateRipV1, outcome.Read.AccurateRipV2);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                AppLogService.Write("AccurateRip", "Không tra được AccurateRip.", ex);
            }
        }

        await File.WriteAllTextAsync(result.CuePath, BuildCue(toc, metadata, result), new UTF8Encoding(true), cancellationToken);
        await File.WriteAllTextAsync(result.LogPath, BuildLog(source, toc, metadata, options, result), new UTF8Encoding(true), cancellationToken);
        return result;
    }

    private static async Task EncodeFlacAsync(string ffmpeg, string pcmPath, string flacPath, string? coverPath,
        DiscMetadata metadata, DiscMetadataTrack info, CdToc toc, AudioCdRipOptions options, CancellationToken cancellationToken)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-f", "s16le", "-ar", "44100", "-ac", "2", "-i", pcmPath };
        if (coverPath is not null) args.AddRange(["-i", coverPath]);
        args.AddRange(["-map", "0:a"]);
        if (coverPath is not null) args.AddRange(["-map", "1:v", "-c:v", "copy", "-disposition:v", "attached_pic"]);
        args.AddRange(["-c:a", "flac", "-compression_level", options.FlacCompressionLevel.ToString(CultureInfo.InvariantCulture)]);
        void Tag(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) args.AddRange(["-metadata", $"{key}={value}"]); }
        Tag("title", info.Title);
        Tag("artist", info.Artist);
        Tag("album", metadata.Album);
        Tag("album_artist", metadata.AlbumArtist);
        Tag("track", $"{info.Number}/{toc.AudioTracks.Count}");
        Tag("disc", $"{metadata.DiscNumber}/{metadata.DiscCount}");
        if (metadata.Year > 0) Tag("date", metadata.Year.ToString(CultureInfo.InvariantCulture));
        if (metadata.ReleaseId.Length > 0) Tag("MUSICBRAINZ_ALBUMID", metadata.ReleaseId);
        Tag("MUSICBRAINZ_DISCID", toc.MusicBrainzDiscId);
        args.Add(flacPath);

        var startInfo = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in args) startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Không chạy được FFmpeg.");
        using var registration = cancellationToken.Register(() => { try { process.Kill(true); } catch { } });
        string stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0 || !File.Exists(flacPath))
            throw new InvalidOperationException($"FFmpeg không mã hóa được FLAC: {stderr.Trim()}");
    }

    internal static string BuildCue(CdToc toc, DiscMetadata metadata, AudioCdRipResult result)
    {
        static string Q(string value) => value.Replace("\"", "'", StringComparison.Ordinal);
        var cue = new StringBuilder();
        if (metadata.Year > 0) cue.AppendLine($"REM DATE {metadata.Year}");
        cue.AppendLine($"REM DISCID {toc.CddbDiscId:X8}");
        cue.AppendLine($"REM MUSICBRAINZ_DISCID {toc.MusicBrainzDiscId}");
        cue.AppendLine($"REM COMMENT \"VT Media Convert\"");
        cue.AppendLine($"PERFORMER \"{Q(metadata.AlbumArtist)}\"");
        cue.AppendLine($"TITLE \"{Q(metadata.Album)}\"");
        foreach (var outcome in result.Tracks)
        {
            var info = metadata.Track(outcome.Read.TrackNumber)!;
            cue.AppendLine($"FILE \"{Q(Path.GetFileName(outcome.OutputPath))}\" WAVE");
            cue.AppendLine($"  TRACK {outcome.Read.TrackNumber:00} AUDIO");
            cue.AppendLine($"    TITLE \"{Q(info.Title)}\"");
            cue.AppendLine($"    PERFORMER \"{Q(info.Artist)}\"");
            cue.AppendLine("    INDEX 01 00:00:00");
        }
        return cue.ToString();
    }

    internal static string BuildLog(ICdSectorSource source, CdToc toc, DiscMetadata metadata, AudioCdRipOptions options, AudioCdRipResult result)
    {
        var log = new StringBuilder();
        log.AppendLine($"VT Media Convert {typeof(AudioCdRipService).Assembly.GetName().Version?.ToString(3)} — nhật ký rip Audio CD");
        log.AppendLine($"Thời gian: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        log.AppendLine($"Ổ đĩa: {source.Description}");
        log.AppendLine($"Độ lệch đọc (read offset): {options.ReadOffsetSamples:+0;-0;0} mẫu");
        log.AppendLine($"Chế độ: {(options.Verify ? "Đọc kiểm tra 2 lượt (test & copy)" : "Đọc 1 lượt")}");
        log.AppendLine($"Album: {metadata.AlbumArtist} - {metadata.Album}" + (metadata.Year > 0 ? $" ({metadata.Year})" : ""));
        log.AppendLine($"Nguồn thông tin: {metadata.Source}");
        log.AppendLine($"MusicBrainz DiscID: {toc.MusicBrainzDiscId}");
        log.AppendLine();
        log.AppendLine("Mục lục (TOC):");
        log.AppendLine("  Track |  Bắt đầu  |  Độ dài   | Sector đầu | Sector cuối");
        foreach (var track in toc.Tracks)
        {
            long length = toc.GetTrackLengthSectors(track);
            log.AppendLine($"  {track.Number,5} | {Msf(track.StartLba),9} | {Msf(length),9} | {track.StartLba,10} | {track.StartLba + length - 1,11}" +
                (track.IsAudio ? "" : "  (dữ liệu)"));
        }
        log.AppendLine();
        foreach (var outcome in result.Tracks)
        {
            var read = outcome.Read;
            log.AppendLine($"Track {read.TrackNumber:00}  {Path.GetFileName(outcome.OutputPath)}");
            if (read.TestCrc is { } test) log.AppendLine($"  CRC kiểm tra  {test:X8}");
            log.AppendLine($"  CRC sao chép  {read.CopyCrc:X8}");
            log.AppendLine($"  AccurateRip v1 {read.AccurateRipV1:X8}  v2 {read.AccurateRipV2:X8}  → {outcome.AccurateRip.Describe()}");
            if (read.RereadChunks > 0) log.AppendLine($"  Đã đọc lại {read.RereadChunks} đoạn do hai lượt đọc khác nhau");
            log.AppendLine(read.SuspiciousPositions.Count == 0
                ? "  Không phát hiện lỗi đọc"
                : $"  CẢNH BÁO: vị trí nghi lỗi: {string.Join(", ", read.SuspiciousPositions.Select(p => p.ToString(@"m\:ss")))}");
            log.AppendLine();
        }
        log.AppendLine(result.SuspiciousTrackCount == 0
            ? "Không có track nào nghi lỗi đọc."
            : $"{result.SuspiciousTrackCount} track có vị trí nghi lỗi đọc.");
        log.AppendLine(result.AllAccurate ? "Tất cả track khớp AccurateRip." : "Không phải mọi track đều được AccurateRip xác nhận.");
        log.AppendLine("Lưu ý: chưa dò khoảng lặng giữa các track (pregap/HTOA); mỗi track bắt đầu tại INDEX 01.");
        return log.ToString();
    }

    private static string Msf(long sectors) => $"{sectors / 4500:00}:{sectors / 75 % 60:00}.{sectors % 75:00}";

    /// <summary>"Artist - Album", plus " (Disc N)" for multi-disc releases so discs never overwrite each other.</summary>
    internal static string BuildAlbumFolderName(DiscMetadata metadata)
    {
        string name = $"{metadata.AlbumArtist} - {metadata.Album}";
        if (metadata.DiscCount > 1)
            name += $" (Disc {metadata.DiscNumber})";
        return MakeSafeName(name);
    }

    internal static string MakeSafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Audio CD" : safe.Length > 120 ? safe[..120] : safe;
    }
}
