using System.Buffers.Binary;
using System.IO;
using System.Text;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class NrgImageTests
{
    private const int Raw = DiscImageAudioService.BytesPerSector;

    private static byte[] Sectors(int count, byte fill, int sectorSize = Raw)
    {
        var data = new byte[count * sectorSize];
        for (int s = 0; s < count; s++)
        {
            Array.Fill(data, fill, s * sectorSize, Raw);
            if (sectorSize > Raw)
                Array.Fill(data, (byte)0xEE, s * sectorSize + Raw, sectorSize - Raw); // fake subchannel
        }
        return data;
    }

    private static byte[] Chunk(string id, byte[] body)
    {
        var chunk = new byte[8 + body.Length];
        Encoding.ASCII.GetBytes(id).CopyTo(chunk, 0);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4), (uint)body.Length);
        body.CopyTo(chunk, 8);
        return chunk;
    }

    /// <summary>DAOX chunk: 22-byte header + 42 bytes per track (index0/index1/end as uint64).</summary>
    private static byte[] Daox(params (int SectorSize, long Start, long End)[] tracks)
    {
        var body = new byte[22 + 42 * tracks.Length];
        BinaryPrimitives.WriteUInt32BigEndian(body, (uint)body.Length);
        body[20] = 1;
        body[21] = (byte)tracks.Length;
        for (int i = 0; i < tracks.Length; i++)
        {
            var e = body.AsSpan(22 + 42 * i, 42);
            BinaryPrimitives.WriteUInt16BigEndian(e[12..], (ushort)tracks[i].SectorSize);
            BinaryPrimitives.WriteUInt16BigEndian(e[14..], 0x0700);
            BinaryPrimitives.WriteUInt64BigEndian(e[18..], (ulong)tracks[i].Start);
            BinaryPrimitives.WriteUInt64BigEndian(e[26..], (ulong)tracks[i].Start);
            BinaryPrimitives.WriteUInt64BigEndian(e[34..], (ulong)tracks[i].End);
        }
        return Chunk("DAOX", body);
    }

    private static void WriteNrgV2(string path, byte[] data, params byte[][] chunks)
    {
        using var fs = File.Create(path);
        fs.Write(data);
        long table = fs.Position;
        foreach (var c in chunks) fs.Write(c);
        fs.Write(Chunk("END!", Array.Empty<byte>()));
        var footer = new byte[12];
        Encoding.ASCII.GetBytes("NER5").CopyTo(footer, 0);
        BinaryPrimitives.WriteUInt64BigEndian(footer.AsSpan(4), (ulong)table);
        fs.Write(footer);
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"VTMediaConvert_NrgTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void NrgV2Dao_MultipleTracks_AreDetectedAndExtracted()
    {
        string dir = NewTempDir();
        try
        {
            string image = Path.Combine(dir, "album.nrg");
            byte[] data = Sectors(3, 0x11).Concat(Sectors(2, 0x22)).ToArray();
            WriteNrgV2(image, data, Daox((Raw, 0, 3 * Raw), (Raw, 3 * Raw, 5 * Raw)));

            var service = new DiscImageAudioService();
            var tracks = service.GetTracks(image);
            Assert.HasCount(2, tracks);
            Assert.AreEqual(2, tracks[1].TrackNumber);

            string wav = service.ExtractTrackToWav(image, tracks[1], CancellationToken.None);
            try
            {
                byte[] bytes = File.ReadAllBytes(wav);
                Assert.AreEqual(44 + 2 * Raw, bytes.Length);
                Assert.IsTrue(bytes.Skip(44).All(b => b == 0x22), "Track 2 must contain only its own samples.");
            }
            finally { DiscImageAudioService.TryDelete(wav); }
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void NrgV2Dao_SubchannelSectors_AreStrippedTo2352()
    {
        string dir = NewTempDir();
        try
        {
            string image = Path.Combine(dir, "sub.nrg");
            WriteNrgV2(image, Sectors(2, 0x33, 2448), Daox((2448, 0, 2 * 2448)));

            var service = new DiscImageAudioService();
            var tracks = service.GetTracks(image);
            Assert.HasCount(1, tracks);

            string wav = service.ExtractTrackToWav(image, tracks[0], CancellationToken.None);
            try
            {
                byte[] bytes = File.ReadAllBytes(wav);
                Assert.AreEqual(44 + 2 * Raw, bytes.Length);
                Assert.IsTrue(bytes.Skip(44).All(b => b == 0x33), "Subchannel bytes must not leak into PCM.");
            }
            finally { DiscImageAudioService.TryDelete(wav); }
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void NrgV1Tao_EtnfAudioTrack_IsDetected()
    {
        string dir = NewTempDir();
        try
        {
            string image = Path.Combine(dir, "tao.nrg");
            var entry = new byte[20];
            BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(0), 0);
            BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(4), (uint)(2 * Raw));
            BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(8), 7); // audio

            using (var fs = File.Create(image))
            {
                fs.Write(Sectors(2, 0x44));
                uint table = (uint)fs.Position;
                fs.Write(Chunk("ETNF", entry));
                fs.Write(Chunk("END!", Array.Empty<byte>()));
                var footer = new byte[8];
                Encoding.ASCII.GetBytes("NERO").CopyTo(footer, 0);
                BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(4), table);
                fs.Write(footer);
            }

            var tracks = new DiscImageAudioService().GetTracks(image);
            Assert.HasCount(1, tracks);
            Assert.AreEqual(2 * Raw, tracks[0].ImageByteLength);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void NrgWithCue_UsesCueTitlesButNrgBoundaries()
    {
        string dir = NewTempDir();
        try
        {
            string image = Path.Combine(dir, "album.nrg");
            WriteNrgV2(image, Sectors(1, 0x55).Concat(Sectors(1, 0x66)).ToArray(),
                Daox((Raw, 0, Raw), (Raw, Raw, 2 * Raw)));
            File.WriteAllText(Path.Combine(dir, "album.cue"),
                "FILE \"album.nrg\" BINARY\n  TRACK 01 AUDIO\n    TITLE \"First\"\n    INDEX 01 00:00:00\n" +
                "  TRACK 02 AUDIO\n    TITLE \"Second\"\n    INDEX 01 00:00:01\n");

            var tracks = new DiscImageAudioService().GetTracks(image);
            Assert.HasCount(2, tracks);
            Assert.AreEqual("Second", tracks[1].Title);
            Assert.AreEqual((long)Raw, tracks[1].ImageByteOffset);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void NrgWithoutFooter_ThrowsReadableError()
    {
        string dir = NewTempDir();
        try
        {
            string image = Path.Combine(dir, "broken.nrg");
            File.WriteAllBytes(image, Sectors(2, 0x01));
            Assert.ThrowsExactly<InvalidDataException>(() => new DiscImageAudioService().GetTracks(image));
        }
        finally { Directory.Delete(dir, true); }
    }
}
