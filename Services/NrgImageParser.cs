using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace VTMediaConvert.Services;

/// <summary>One track described by the Nero chunk table.</summary>
public sealed record NrgTrack(int Number, long Offset, long Length, int SectorSize, bool IsAudio);

/// <summary>
/// Minimal reader for Nero Burning ROM images (.nrg).
/// Layout: track data first, then a chunk table (CUEX/DAOX/ETN2/SINF/END! ...),
/// then a footer: v1 = "NERO" + uint32 BE offset (last 8 bytes),
/// v2 = "NER5" + uint64 BE offset (last 12 bytes). All integers are big-endian.
/// </summary>
public static class NrgImageParser
{
    private const int DaoHeaderSize = 22;   // chunk size(4) + UPC(13) + pad(1) + TOC type(2) + first/last track(2)
    private const int DaoiEntrySize = 30;   // ISRC(12) + sector size(2) + mode(2) + unknown(2) + 3 x uint32
    private const int DaoxEntrySize = 42;   // ISRC(12) + sector size(2) + mode(2) + unknown(2) + 3 x uint64
    private const int EtnfEntrySize = 20;   // offset(4) + length(4) + mode(4) + start LBA(4) + unknown(4)
    private const int Etn2EntrySize = 32;   // offset(8) + length(8) + mode(4) + start LBA(4) + unknown(8)

    private static readonly byte[] DataSync = { 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00 };

    /// <summary>Returns the tracks of the image, or null when the file has no valid Nero footer.</summary>
    public static IReadOnlyList<NrgTrack>? ReadTracks(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long tableOffset = ReadChunkTableOffset(stream);
        if (tableOffset < 0) return null;

        var tracks = new List<NrgTrack>();
        stream.Position = tableOffset;
        Span<byte> header = stackalloc byte[8];
        while (stream.Position + 8 <= stream.Length)
        {
            stream.ReadExactly(header);
            string id = Encoding.ASCII.GetString(header[..4]);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            if (id == "END!") break;

            long bodyStart = stream.Position;
            long next = bodyStart + size;
            if (next > stream.Length) break;

            if (size > 0 && size <= 16 * 1024 * 1024 && id is "DAOX" or "DAOI" or "ETN2" or "ETNF")
            {
                var body = new byte[size];
                stream.ReadExactly(body);
                switch (id)
                {
                    case "DAOX": ParseDao(body, DaoxEntrySize, wide: true, tracks); break;
                    case "DAOI": ParseDao(body, DaoiEntrySize, wide: false, tracks); break;
                    case "ETN2": ParseEtn(body, Etn2EntrySize, wide: true, tracks); break;
                    case "ETNF": ParseEtn(body, EtnfEntrySize, wide: false, tracks); break;
                }
            }
            stream.Position = next;
        }

        // Keep tracks that really fit inside the data area, then mark raw data tracks
        // (they start with the CD-ROM sync pattern) so they are not decoded as noise.
        var valid = new List<NrgTrack>();
        foreach (var t in tracks)
        {
            if (t.Offset < 0 || t.Length < t.SectorSize || t.Offset + t.Length > tableOffset)
                continue;
            bool isAudio = t.IsAudio && !StartsWithDataSync(stream, t.Offset);
            valid.Add(t with { Number = valid.Count + 1, IsAudio = isAudio });
        }
        return valid;
    }

    private static long ReadChunkTableOffset(Stream stream)
    {
        if (stream.Length < 12) return -1;
        Span<byte> footer = stackalloc byte[12];
        stream.Position = stream.Length - 12;
        stream.ReadExactly(footer);

        // v2: "NER5" + uint64 in the last 12 bytes.
        if (Encoding.ASCII.GetString(footer[..4]) == "NER5")
        {
            ulong offset = BinaryPrimitives.ReadUInt64BigEndian(footer[4..]);
            return offset < (ulong)stream.Length ? (long)offset : -1;
        }
        // v1: "NERO" + uint32 in the last 8 bytes.
        if (Encoding.ASCII.GetString(footer[4..8]) == "NERO")
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(footer[8..]);
            return offset < stream.Length ? offset : -1;
        }
        return -1;
    }

    private static void ParseDao(byte[] body, int entrySize, bool wide, List<NrgTrack> tracks)
    {
        for (int pos = DaoHeaderSize; pos + entrySize <= body.Length; pos += entrySize)
        {
            var entry = body.AsSpan(pos, entrySize);
            int sectorSize = BinaryPrimitives.ReadUInt16BigEndian(entry[12..14]);
            long index1, end;
            if (wide)
            {
                index1 = (long)BinaryPrimitives.ReadUInt64BigEndian(entry[26..34]);
                end = (long)BinaryPrimitives.ReadUInt64BigEndian(entry[34..42]);
            }
            else
            {
                index1 = BinaryPrimitives.ReadUInt32BigEndian(entry[22..26]);
                end = BinaryPrimitives.ReadUInt32BigEndian(entry[26..30]);
            }
            AddTrack(tracks, index1, end - index1, sectorSize, sectorSize is 2352 or 2448);
        }
    }

    private static void ParseEtn(byte[] body, int entrySize, bool wide, List<NrgTrack> tracks)
    {
        for (int pos = 0; pos + entrySize <= body.Length; pos += entrySize)
        {
            var entry = body.AsSpan(pos, entrySize);
            long offset, length;
            uint mode;
            if (wide)
            {
                offset = (long)BinaryPrimitives.ReadUInt64BigEndian(entry[0..8]);
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(entry[8..16]);
                mode = BinaryPrimitives.ReadUInt32BigEndian(entry[16..20]);
            }
            else
            {
                offset = BinaryPrimitives.ReadUInt32BigEndian(entry[0..4]);
                length = BinaryPrimitives.ReadUInt32BigEndian(entry[4..8]);
                mode = BinaryPrimitives.ReadUInt32BigEndian(entry[8..12]);
            }
            // TAO modes: 0 = Mode1/2048, 3 = Mode2/2336, 6 = raw data/2352, 7 = audio/2352.
            int sectorSize = mode switch { 0 => 2048, 3 => 2336, 6 or 7 => 2352, _ => 2352 };
            AddTrack(tracks, offset, length, sectorSize, mode == 7);
        }
    }

    private static void AddTrack(List<NrgTrack> tracks, long offset, long length, int sectorSize, bool isAudio)
    {
        if (sectorSize <= 0 || length <= 0) return;
        length -= length % sectorSize;
        tracks.Add(new NrgTrack(tracks.Count + 1, offset, length, sectorSize, isAudio));
    }

    private static bool StartsWithDataSync(Stream stream, long offset)
    {
        if (offset + DataSync.Length > stream.Length) return false;
        Span<byte> buffer = stackalloc byte[12];
        stream.Position = offset;
        stream.ReadExactly(buffer);
        return buffer.SequenceEqual(DataSync);
    }
}
