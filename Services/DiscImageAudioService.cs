using System.Buffers.Binary;
using System.IO;

namespace VTMediaConvert.Services;

/// <summary>
/// Extracts Red Book CDDA sectors from BIN/ISO/NRG images into temporary WAV files.
/// A CUE file is preferred because it contains the exact track boundaries.
/// </summary>
public sealed class DiscImageAudioService
{
    public const int SamplesPerSecond = 44_100;
    public const int SectorsPerSecond = 75;
    public const int BytesPerSector = 2_352;

    public bool IsDiscImage(string path) =>
        path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".nrg", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);

    public string? FindCueForImage(string imagePath)
    {
        string candidate = Path.ChangeExtension(imagePath, ".cue");
        return File.Exists(candidate) ? candidate : null;
    }

    public IReadOnlyList<CueTrackInfo> GetTracks(string imagePath)
    {
        string? cuePath = FindCueForImage(imagePath);
        var cue = string.IsNullOrEmpty(cuePath) ? null : CueSheetParser.Parse(cuePath);
        var cueTracks = cue?.Tracks
            .Where(t => string.Equals(Path.GetFullPath(t.AudioFilePath), Path.GetFullPath(imagePath), StringComparison.OrdinalIgnoreCase))
            .ToList() ?? new List<CueTrackInfo>();

        if (IsNrg(imagePath))
            return GetNrgTracks(imagePath, cueTracks);

        if (cueTracks.Count > 0)
        {
            // The last CUE track runs to the end of the image file.
            var last = cueTracks.OrderBy(t => t.TrackNumber).Last();
            long imageSectors = new FileInfo(imagePath).Length / BytesPerSector;
            if (last.EndTime is null && imageSectors > 0)
                last.EndTime = TimeSpan.FromSeconds(imageSectors / (double)SectorsPerSecond);
            return cueTracks;
        }

        // A raw CDDA image without a CUE is still useful as a single-track image.
        // Do not guess for images that are not sector-aligned; those are normally data ISO files.
        long dataLength = new FileInfo(imagePath).Length;
        if (dataLength < BytesPerSector || dataLength % BytesPerSector != 0)
            return Array.Empty<CueTrackInfo>();

        return new[]
        {
            new CueTrackInfo
            {
                TrackNumber = 1,
                Title = Path.GetFileNameWithoutExtension(imagePath),
                AudioFilePath = imagePath,
                StartTime = TimeSpan.Zero,
                EndTime = TimeSpan.FromSeconds(dataLength / (double)BytesPerSector / SectorsPerSecond)
            }
        };
    }

    /// <summary>
    /// NRG track boundaries come from the Nero chunk table (DAOX/DAOI/ETN2/ETNF).
    /// A sibling CUE only contributes titles/performers, matched by audio track order.
    /// </summary>
    private static IReadOnlyList<CueTrackInfo> GetNrgTracks(string imagePath, List<CueTrackInfo> cueTracks)
    {
        var nrgTracks = NrgImageParser.ReadTracks(imagePath);
        if (nrgTracks is null)
            throw new InvalidDataException("Không tìm thấy footer Nero (NERO/NER5) – file .nrg bị hỏng hoặc không phải ảnh Nero.");

        var audio = nrgTracks.Where(t => t.IsAudio).ToList();
        if (audio.Count == 0)
            throw new InvalidDataException("Ảnh .nrg không chứa track âm thanh (chỉ có track dữ liệu).");

        string album = Path.GetFileNameWithoutExtension(imagePath);
        var result = new List<CueTrackInfo>(audio.Count);
        TimeSpan position = TimeSpan.Zero;
        for (int i = 0; i < audio.Count; i++)
        {
            var t = audio[i];
            var cueTrack = i < cueTracks.Count ? cueTracks[i] : null;
            var duration = TimeSpan.FromSeconds(t.Length / (double)t.SectorSize / SectorsPerSecond);
            result.Add(new CueTrackInfo
            {
                TrackNumber = cueTrack?.TrackNumber ?? i + 1,
                Title = string.IsNullOrWhiteSpace(cueTrack?.Title) ? $"{album} - Track {i + 1:00}" : cueTrack!.Title,
                Performer = cueTrack?.Performer ?? string.Empty,
                AudioFilePath = imagePath,
                StartTime = position,
                EndTime = position + duration,
                ImageByteOffset = t.Offset,
                ImageByteLength = t.Length,
                ImageSectorSize = t.SectorSize
            });
            position += duration;
        }
        return result;
    }

    private static bool IsNrg(string path) => path.EndsWith(".nrg", StringComparison.OrdinalIgnoreCase);

    public string ExtractTrackToWav(string imagePath, CueTrackInfo track, CancellationToken cancellationToken)
    {
        if (!File.Exists(imagePath))
            throw new FileNotFoundException("Không tìm thấy image CD Audio.", imagePath);

        long imageLength = new FileInfo(imagePath).Length;
        long startOffset;
        long sourceBytes;
        int sectorSize = track.ImageSectorSize > 0 ? track.ImageSectorSize : BytesPerSector;

        if (track.ImageByteOffset.HasValue && track.ImageByteLength.HasValue)
        {
            startOffset = track.ImageByteOffset.Value;
            sourceBytes = track.ImageByteLength.Value;
        }
        else
        {
            sectorSize = BytesPerSector;
            long startSector = Math.Max(0, (long)Math.Round(track.StartTime.TotalSeconds * SectorsPerSecond));
            long endSector = track.EndTime.HasValue
                ? (long)Math.Round(track.EndTime.Value.TotalSeconds * SectorsPerSecond)
                : imageLength / BytesPerSector;
            if (endSector <= startSector)
                throw new InvalidDataException($"Track {track.TrackNumber:00} có khoảng thời gian không hợp lệ.");
            startOffset = startSector * BytesPerSector;
            sourceBytes = (endSector - startSector) * BytesPerSector;
        }

        if (sectorSize < BytesPerSector)
            throw new InvalidDataException($"Track {track.TrackNumber:00} không phải track âm thanh (sector {sectorSize} byte).");
        if (startOffset < 0 || sourceBytes < sectorSize || startOffset + sourceBytes > imageLength)
            throw new InvalidDataException($"Track {track.TrackNumber:00} vượt quá kích thước image.");

        long sectorCount = sourceBytes / sectorSize;
        long byteCount = sectorCount * BytesPerSector;

        string tempRoot = TemporaryTrackDirectory;
        Directory.CreateDirectory(tempRoot);
        string wavPath = Path.Combine(tempRoot, $"{Guid.NewGuid():N}.wav");

        try
        {
            using var input = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
            using var output = new FileStream(wavPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024);
            WriteWaveHeader(output, byteCount);

            input.Position = startOffset;
            // Read whole sectors; for 2448-byte sectors drop the trailing 96 subchannel bytes.
            int sectorsPerChunk = Math.Max(1, (1024 * 1024) / sectorSize);
            var buffer = new byte[sectorsPerChunk * sectorSize];
            long sectorsLeft = sectorCount;
            while (sectorsLeft > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int sectors = (int)Math.Min(sectorsPerChunk, sectorsLeft);
                int requested = sectors * sectorSize;
                int filled = 0;
                while (filled < requested)
                {
                    int read = input.Read(buffer, filled, requested - filled);
                    if (read == 0)
                        throw new EndOfStreamException("Image CD Audio bị thiếu dữ liệu.");
                    filled += read;
                }

                if (sectorSize == BytesPerSector)
                {
                    output.Write(buffer, 0, requested);
                }
                else
                {
                    for (int i = 0; i < sectors; i++)
                        output.Write(buffer, i * sectorSize, BytesPerSector);
                }
                sectorsLeft -= sectors;
            }

            return wavPath;
        }
        catch
        {
            TryDelete(wavPath);
            throw;
        }
    }

    /// <summary>
    /// Rebuilds a CD table of contents from the tracks of one image so the disc can be
    /// identified online (MusicBrainz DiscID). LBA 0 = start of the first track.
    /// </summary>
    public static AudioCd.CdToc? BuildTocFromTracks(IReadOnlyList<CueTrackInfo> tracks)
    {
        if (tracks.Count == 0 || tracks.Select(t => t.AudioFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            return null;
        var ordered = tracks.OrderBy(t => t.TrackNumber).ToList();
        long firstOffset = ordered[0].ImageByteOffset ?? 0;
        var tocTracks = new List<AudioCd.CdTocTrack>();
        long leadOut = 0;
        foreach (var track in ordered)
        {
            long start, length;
            if (track.ImageByteOffset is { } offset && track.ImageByteLength is { } bytes && track.ImageSectorSize > 0)
            {
                start = (offset - firstOffset) / track.ImageSectorSize;
                length = bytes / track.ImageSectorSize;
            }
            else
            {
                if (track.EndTime is not { } end) return null; // Last track of a CUE without known length.
                start = (long)Math.Round(track.StartTime.TotalSeconds * SectorsPerSecond);
                length = (long)Math.Round(end.TotalSeconds * SectorsPerSecond) - start;
            }
            if (start < 0 || length <= 0) return null;
            tocTracks.Add(new AudioCd.CdTocTrack(track.TrackNumber, start, true));
            leadOut = Math.Max(leadOut, start + length);
        }
        return new AudioCd.CdToc(tocTracks, leadOut);
    }

    public static string TemporaryTrackDirectory =>
        Path.Combine(Path.GetTempPath(), "VTMediaConvert", "disc-tracks");

    /// <summary>
    /// Deletes WAV files extracted by an earlier session. Queue snapshots never persist
    /// these items and the app runs as a single instance, so nothing can still use them.
    /// </summary>
    public static int CleanupTemporaryTracks()
    {
        int deleted = 0;
        try
        {
            if (!Directory.Exists(TemporaryTrackDirectory)) return 0;
            foreach (string file in Directory.EnumerateFiles(TemporaryTrackDirectory).Where(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pcm", StringComparison.OrdinalIgnoreCase)))
            {
                try { File.Delete(file); deleted++; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return deleted;
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void WriteWaveHeader(Stream output, long dataLength)
    {
        int byteRate = SamplesPerSecond * 2 * 2;
        int blockAlign = 4;
        Span<byte> header = stackalloc byte[44];
        header.Clear();
        System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(header[0..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], checked((uint)(36 + dataLength)));
        System.Text.Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(header[8..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..22], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..24], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..28], SamplesPerSecond);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..32], (uint)byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..34], (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..36], 16);
        System.Text.Encoding.ASCII.GetBytes("data").CopyTo(header[36..40]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..44], checked((uint)dataLength));
        output.Write(header);
    }
}
