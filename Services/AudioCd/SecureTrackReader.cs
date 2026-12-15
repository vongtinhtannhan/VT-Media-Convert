using System.Buffers.Binary;
using System.IO;
using System.IO.Hashing;

namespace VTMediaConvert.Services.AudioCd;

public sealed class TrackReadResult
{
    public int TrackNumber { get; init; }
    public long SampleCount { get; init; }
    /// <summary>CRC32 of the final PCM (as written to disk).</summary>
    public uint CopyCrc { get; set; }
    /// <summary>CRC32 of the independent verification pass, null when verification was off.</summary>
    public uint? TestCrc { get; set; }
    public uint AccurateRipV1 { get; set; }
    public uint AccurateRipV2 { get; set; }
    public int RereadChunks { get; set; }
    /// <summary>Positions (in the track) where no two reads agreed: possible audible errors.</summary>
    public List<TimeSpan> SuspiciousPositions { get; } = new();
}

/// <summary>
/// Reads one track with read-offset correction and "test &amp; copy" verification:
/// pass 1 copies, pass 2 re-reads and compares per-chunk CRCs, mismatching chunks are
/// re-read (defeating the drive cache) until two reads agree.
/// </summary>
public sealed class SecureTrackReader
{
    private const int ChunkSectors = 20;
    private const int MaxRereads = 16;
    private const int ReadErrorRetries = 3;
    private readonly ICdSectorSource _source;
    private readonly CdToc _toc;

    public SecureTrackReader(ICdSectorSource source, CdToc toc)
    {
        _source = source;
        _toc = toc;
    }

    /// <summary>Read offset correction in samples, as listed by AccurateRip/EAC (e.g. +6, +667, -472).</summary>
    public int ReadOffsetSamples { get; init; }
    public bool Verify { get; init; } = true;

    /// <summary>Writes the track as 16-bit/44.1 kHz stereo PCM to <paramref name="pcmOutput"/> (no header).</summary>
    public TrackReadResult ReadTrack(CdTocTrack track, Stream pcmOutput, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        long sectors = _toc.GetTrackLengthSectors(track);
        long totalBytes = sectors * CdToc.SectorBytes;
        long startByte = track.StartLba * CdToc.SectorBytes + ReadOffsetSamples * 4L;
        int chunkBytes = ChunkSectors * CdToc.SectorBytes;
        int chunkCount = (int)((totalBytes + chunkBytes - 1) / chunkBytes);
        var chunkCrcs = new uint[chunkCount];
        var buffer = new byte[chunkBytes];
        var result = new TrackReadResult { TrackNumber = track.Number, SampleCount = totalBytes / 4 };
        long pcmStart = pcmOutput.Position;
        double passes = Verify ? 2 : 1;

        // Pass 1: copy.
        for (int chunk = 0; chunk < chunkCount; chunk++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int length = (int)Math.Min(chunkBytes, totalBytes - (long)chunk * chunkBytes);
            var span = buffer.AsSpan(0, length);
            ReadBytes(startByte + (long)chunk * chunkBytes, span);
            chunkCrcs[chunk] = Crc32.HashToUInt32(span);
            pcmOutput.Write(span);
            progress?.Report((chunk + 1) / (double)chunkCount / passes);
        }

        if (Verify)
        {
            // Pass 2: test. The track is far larger than any drive cache, so this is a real re-read.
            var testCrc = new Crc32();
            for (int chunk = 0; chunk < chunkCount; chunk++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int length = (int)Math.Min(chunkBytes, totalBytes - (long)chunk * chunkBytes);
                var span = buffer.AsSpan(0, length);
                long chunkStart = startByte + (long)chunk * chunkBytes;
                ReadBytes(chunkStart, span);
                if (Crc32.HashToUInt32(span) != chunkCrcs[chunk])
                {
                    result.RereadChunks++;
                    bool agreed = ResolveMismatch(chunkStart, span, cancellationToken);
                    if (!agreed)
                        result.SuspiciousPositions.Add(TimeSpan.FromSeconds(chunk * (double)ChunkSectors / 75));
                    pcmOutput.Position = pcmStart + (long)chunk * chunkBytes;
                    pcmOutput.Write(span);
                    pcmOutput.Seek(0, SeekOrigin.End);
                }
                testCrc.Append(span);
                progress?.Report(0.5 + (chunk + 1) / (double)chunkCount / 2);
            }
            result.TestCrc = testCrc.GetCurrentHashAsUInt32();
        }

        // Final checksums over what is actually on disk.
        pcmOutput.Flush();
        pcmOutput.Position = pcmStart;
        ComputeChecksums(pcmOutput, totalBytes, IsFirstAudioTrack(track), IsLastAudioTrack(track), result);
        pcmOutput.Seek(0, SeekOrigin.End);
        return result;
    }

    private bool IsFirstAudioTrack(CdTocTrack track) => _toc.AudioTracks[0].Number == track.Number;
    private bool IsLastAudioTrack(CdTocTrack track) => _toc.AudioTracks[^1].Number == track.Number;

    /// <summary>Re-reads a chunk until two reads produce the same data; leaves the most frequent read in <paramref name="span"/>.</summary>
    private bool ResolveMismatch(long chunkStart, Span<byte> span, CancellationToken cancellationToken)
    {
        var seen = new Dictionary<uint, (int Count, byte[] Data)>();
        var scratch = new byte[CdToc.SectorBytes];
        for (int attempt = 0; attempt < MaxRereads; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Read a distant sector first so the drive cannot answer from its cache.
            long far = (chunkStart / CdToc.SectorBytes + 20_000) % Math.Max(1, _toc.LeadOutLba);
            try { _source.ReadSectors(far, 1, scratch); } catch (IOException) { }

            ReadBytes(chunkStart, span);
            uint crc = Crc32.HashToUInt32(span);
            var entry = seen.TryGetValue(crc, out var existing) ? (existing.Count + 1, existing.Data) : (1, span.ToArray());
            seen[crc] = entry;
            if (entry.Item1 >= 2)
            {
                entry.Item2.CopyTo(span);
                return true;
            }
        }
        seen.Values.OrderByDescending(v => v.Count).First().Data.CopyTo(span);
        return false;
    }

    /// <summary>
    /// Reads an arbitrary byte range of the disc's audio stream. Bytes before LBA 0 or after
    /// the lead-out (reachable because of the read offset) are returned as silence.
    /// </summary>
    internal void ReadBytes(long byteStart, Span<byte> destination)
    {
        destination.Clear();
        long discBytes = _toc.LeadOutLba * CdToc.SectorBytes;
        long readStart = Math.Max(0, byteStart);
        long readEnd = Math.Min(discBytes, byteStart + destination.Length);
        if (readEnd <= readStart) return;

        long firstSector = readStart / CdToc.SectorBytes;
        long lastSector = (readEnd - 1) / CdToc.SectorBytes;
        int sectorCount = (int)(lastSector - firstSector + 1);
        var raw = new byte[sectorCount * CdToc.SectorBytes];
        for (int done = 0; done < sectorCount;)
        {
            int count = Math.Min(CdDriveReader.MaxSectorsPerRead, sectorCount - done);
            ReadWithRetry(firstSector + done, count, raw.AsSpan(done * CdToc.SectorBytes, count * CdToc.SectorBytes));
            done += count;
        }
        int sourceOffset = (int)(readStart - firstSector * CdToc.SectorBytes);
        int destinationOffset = (int)(readStart - byteStart);
        raw.AsSpan(sourceOffset, (int)(readEnd - readStart)).CopyTo(destination[destinationOffset..]);
    }

    private void ReadWithRetry(long lba, int count, Span<byte> destination)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _source.ReadSectors(lba, count, destination);
                return;
            }
            catch (IOException) when (attempt < ReadErrorRetries)
            {
            }
            catch (IOException) when (count > 1)
            {
                // Isolate the unreadable sector(s): read one by one, silence what still fails.
                for (int i = 0; i < count; i++)
                {
                    var one = destination.Slice(i * CdToc.SectorBytes, CdToc.SectorBytes);
                    try { _source.ReadSectors(lba + i, 1, one); }
                    catch (IOException) { one.Clear(); }
                }
                return;
            }
            catch (IOException)
            {
                destination.Clear();
                return;
            }
        }
    }

    /// <summary>CRC32 plus AccurateRip v1/v2 (multiplier is 1-based; first/last track skip 5 sectors).</summary>
    internal static void ComputeChecksums(Stream pcm, long byteCount, bool isFirstTrack, bool isLastTrack, TrackReadResult result)
    {
        uint totalSamples = (uint)(byteCount / 4);
        uint checkFrom = isFirstTrack ? (uint)(CdToc.SectorBytes * 5 / 4) : 0;
        uint checkTo = isLastTrack ? totalSamples - (uint)(CdToc.SectorBytes * 5 / 4) : totalSamples;
        uint v1 = 0, v2 = 0, multiplier = 1;
        var crc = new Crc32();
        var buffer = new byte[CdToc.SectorBytes * 64];
        long remaining = byteCount;
        while (remaining > 0)
        {
            int read = pcm.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0) throw new EndOfStreamException("Dữ liệu PCM của track bị thiếu.");
            crc.Append(buffer.AsSpan(0, read));
            for (int i = 0; i + 4 <= read; i += 4)
            {
                if (multiplier >= checkFrom && multiplier <= checkTo)
                {
                    uint sample = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i, 4));
                    v1 += multiplier * sample;
                    ulong product = (ulong)sample * multiplier;
                    v2 += (uint)(product >> 32);
                    v2 += (uint)product;
                }
                multiplier++;
            }
            remaining -= read;
        }
        result.CopyCrc = crc.GetCurrentHashAsUInt32();
        result.AccurateRipV1 = v1;
        result.AccurateRipV2 = v2;
    }
}
