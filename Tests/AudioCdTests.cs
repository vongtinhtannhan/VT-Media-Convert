using System.Buffers.Binary;
using System.IO;
using System.IO.Hashing;
using System.Net.Http;
using System.Text;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.Services.AudioCd;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class AudioCdTests
{
    // Real disc "Dark Tranquillity - Fiction" as stored on MusicBrainz (offsets include the 150-sector pregap).
    private static readonly long[] FictionOffsets = [150, 18901, 39738, 59557, 79152, 100126, 124833, 147278, 166336, 182560];
    private const long FictionLeadOut = 206535;

    private static CdToc FictionToc() => new(
        FictionOffsets.Select((offset, i) => new CdTocTrack(i + 1, offset - CdToc.PregapSectors, true)).ToList(),
        FictionLeadOut - CdToc.PregapSectors);

    [TestMethod]
    public void MusicBrainzDiscId_MatchesRealDisc()
    {
        Assert.AreEqual("Wn8eRBtfLDfM0qjYPdxrz.Zjs_U-", FictionToc().MusicBrainzDiscId);
    }

    [TestMethod]
    public void EnhancedCd_AudioLeadOutExcludesDataSessionGap()
    {
        var toc = new CdToc([new CdTocTrack(1, 0, true), new CdTocTrack(2, 20_000, true), new CdTocTrack(3, 60_000, false)], 90_000);
        Assert.AreEqual(60_000 - CdToc.SessionGapSectors, toc.AudioLeadOutLba);
        Assert.AreEqual(60_000 - CdToc.SessionGapSectors - 20_000, toc.GetTrackLengthSectors(toc.Tracks[1]));
        Assert.HasCount(2, toc.AudioTracks);

        // AccurateRip (like whipper): sum audio tracks only, but use the real disc lead-out.
        var (id1, id2) = toc.AccurateRipIds;
        Assert.AreEqual((uint)(0 + 20_000 + 90_000), id1);
        Assert.AreEqual((uint)(1 * 1 + 20_000 * 2 + 90_000 * 3), id2);
        StringAssert.Contains(toc.AccurateRipUrl, "/dBAR-002-");
    }

    [TestMethod]
    public void AccurateRipUrl_HasExpectedShape()
    {
        var toc = FictionToc();
        var (id1, id2) = toc.AccurateRipIds;
        long expectedId1 = FictionOffsets.Sum(o => o - 150) + (FictionLeadOut - 150);
        Assert.AreEqual((uint)expectedId1, id1);
        Assert.AreNotEqual(0u, id2);
        StringAssert.Matches(toc.AccurateRipUrl, new System.Text.RegularExpressions.Regex(
            @"^http://www\.accuraterip\.com/accuraterip/[0-9a-f]/[0-9a-f]/[0-9a-f]/dBAR-010-[0-9a-f]{8}-[0-9a-f]{8}-[0-9a-f]{8}\.bin$"));
        Assert.AreEqual(10u, toc.CddbDiscId & 0xFF, "CDDB id ends with the track count");
    }

    private static TrackReadResult Checksums(uint[] samples, bool first, bool last)
    {
        var bytes = new byte[samples.Length * 4];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), samples[i]);
        var result = new TrackReadResult { TrackNumber = 1, SampleCount = samples.Length };
        SecureTrackReader.ComputeChecksums(new MemoryStream(bytes), bytes.Length, first, last, result);
        return result;
    }

    [TestMethod]
    public void AccurateRipChecksums_MiddleTrack_UseOneBasedMultiplierAndHighWord()
    {
        var small = Checksums([1, 2, 3], first: false, last: false);
        Assert.AreEqual(14u, small.AccurateRipV1);
        Assert.AreEqual(14u, small.AccurateRipV2);

        var large = Checksums([0, 0xFFFFFFFF], first: false, last: false);
        Assert.AreEqual(0xFFFFFFFEu, large.AccurateRipV1);              // low word of 2 * 0xFFFFFFFF
        Assert.AreEqual(0xFFFFFFFEu + 1u, large.AccurateRipV2);         // low word + high word
    }

    [TestMethod]
    public void AccurateRipChecksums_FirstTrackSkipsFirst2939Samples_LastTrackSkipsTail()
    {
        var samples = new uint[10_000];
        samples[2938] = 7; // multiplier 2939: skipped on the first track
        samples[2939] = 1; // multiplier 2940: first counted sample
        Assert.AreEqual(2940u, Checksums(samples, first: true, last: false).AccurateRipV1);

        var tail = new uint[10_000];
        tail[10_000 - 2940 - 1] = 1; // multiplier 7060 = total - 2940: last counted sample
        tail[10_000 - 2940] = 5;     // multiplier 7061: skipped on the last track
        Assert.AreEqual(7060u, Checksums(tail, first: false, last: true).AccurateRipV1);
    }

    [TestMethod]
    public void AccurateRipDatabase_ParsesPressingsAndVerifies()
    {
        var data = new List<byte>();
        void Pressing(params (byte Confidence, uint Crc)[] tracks)
        {
            data.Add((byte)tracks.Length);
            data.AddRange(new byte[12]);
            foreach (var (confidence, crc) in tracks)
            {
                data.Add(confidence);
                data.AddRange(BitConverter.GetBytes(crc));
                data.AddRange(BitConverter.GetBytes(0u));
            }
        }
        Pressing((12, 0xAAAA0001), (12, 0xBBBB0002));
        Pressing((3, 0xCCCC0001), (3, 0xBBBB0002));
        var database = AccurateRipService.Parse(data.ToArray(), 2);

        Assert.HasCount(2, database[0]);
        var second = AccurateRipService.Verify(database, 1, v1: 0x1234, v2: 0xBBBB0002);
        Assert.AreEqual(AccurateRipStatus.Accurate, second.Status);
        Assert.AreEqual(15, second.Confidence);
        Assert.AreEqual("v2", second.Version);
        Assert.AreEqual(AccurateRipStatus.Accurate, AccurateRipService.Verify(database, 0, v1: 0xCCCC0001, v2: 0x9).Status);
        Assert.AreEqual(AccurateRipStatus.Mismatch, AccurateRipService.Verify(database, 0, v1: 1, v2: 2).Status);
        Assert.AreEqual(AccurateRipStatus.NotInDatabase, AccurateRipService.Verify([], 0, 1, 2).Status);
    }

    private static byte[] CdTextPacks(byte type, string payload)
    {
        // Packs of 12 text bytes; the track number field is the track of the first character in the pack.
        var bytes = Encoding.Latin1.GetBytes(payload);
        var packs = new List<byte>();
        int track = 0;
        for (int pos = 0; pos < bytes.Length; pos += 12)
        {
            var pack = new byte[18];
            pack[0] = type;
            pack[1] = (byte)track;
            for (int i = 0; i < 12 && pos + i < bytes.Length; i++) pack[4 + i] = bytes[pos + i];
            track += bytes.Skip(pos).Take(12).Count(b => b == 0);
            packs.AddRange(pack);
        }
        return packs.ToArray();
    }

    [TestMethod]
    public void CdText_ParsesAlbumAndTrackTitlesAcrossPacks()
    {
        byte[] packs = CdTextPacks(0x80, "Greatest Hits\0Opening Theme\0Second Song\0\t\0")
            .Concat(CdTextPacks(0x81, "The Band\0\0\0\0")).ToArray();
        var info = CdTextParser.Parse(packs);

        Assert.AreEqual("Greatest Hits", info.AlbumTitle);
        Assert.AreEqual("The Band", info.AlbumPerformer);
        Assert.AreEqual("Opening Theme", info.TrackTitles[1]);
        Assert.AreEqual("Second Song", info.TrackTitles[2]);
        Assert.AreEqual("Second Song", info.TrackTitles[3], "TAB repeats the previous track");
    }

    [TestMethod]
    public void MusicBrainz_ParsesRealResponseForMatchingMedium()
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "musicbrainz-discid-Wn8e.json"));
        var metadata = MusicBrainzService.Parse(json, "Wn8eRBtfLDfM0qjYPdxrz.Zjs_U-");

        Assert.IsNotNull(metadata);
        Assert.AreEqual("Fiction", metadata.Album);
        Assert.AreEqual("Dark Tranquillity", metadata.AlbumArtist);
        Assert.AreEqual(2007, metadata.Year);
        Assert.HasCount(10, metadata.Tracks);
        Assert.AreEqual("Nothing to No One", metadata.Track(1)!.Title);
        Assert.AreEqual("Dark Tranquillity", metadata.Track(1)!.Artist);
    }

    [TestMethod]
    public void MusicBrainz_UserAgentIdentifiesAppOnly()
    {
        StringAssert.StartsWith(MusicBrainzService.UserAgent, "VTMediaConvert/");
    }

    /// <summary>In-memory CD: sample index n of the disc holds the value n (left = n, right = ~n).</summary>
    private sealed class FakeCd(long leadOut, Func<long, int, bool>? corrupt = null) : ICdSectorSource
    {
        public int Reads;
        public string Description => "Fake";
        public CdToc ReadToc() => new([new CdTocTrack(1, 0, true), new CdTocTrack(2, 100, true)], leadOut);
        public byte[]? ReadCdTextPacks() => null;
        public void ReadSectors(long lba, int count, Span<byte> destination)
        {
            Reads++;
            for (int s = 0; s < count; s++)
                for (int i = 0; i < CdToc.SamplesPerSector; i++)
                {
                    long sample = (lba + s) * CdToc.SamplesPerSector + i;
                    var target = destination.Slice(s * CdToc.SectorBytes + i * 4, 4);
                    BinaryPrimitives.WriteUInt16LittleEndian(target, (ushort)sample);
                    BinaryPrimitives.WriteUInt16LittleEndian(target[2..], (ushort)~sample);
                }
            if (corrupt?.Invoke(lba, Reads) == true) destination[100] ^= 0xFF;
        }
        public void Dispose() { }
    }

    private static ushort LeftSample(byte[] pcm, long index) => BinaryPrimitives.ReadUInt16LittleEndian(pcm.AsSpan((int)(index * 4)));

    [TestMethod]
    public void SecureReader_AppliesReadOffsetAndPadsBeyondDiscWithSilence()
    {
        var cd = new FakeCd(200);
        var toc = cd.ReadToc();
        var output = new MemoryStream();
        var reader = new SecureTrackReader(cd, toc) { ReadOffsetSamples = 30, Verify = false };

        var result = reader.ReadTrack(toc.Tracks[1], output, null, CancellationToken.None);
        byte[] pcm = output.ToArray();

        Assert.AreEqual(100L * CdToc.SectorBytes, pcm.Length);
        Assert.AreEqual((ushort)(100 * 588 + 30), LeftSample(pcm, 0), "offset +30 shifts the start by 30 samples");
        Assert.AreEqual(0, LeftSample(pcm, pcm.Length / 4 - 1), "samples past the lead-out are silence");
        Assert.AreEqual(Crc32.HashToUInt32(pcm), result.CopyCrc);
    }

    [TestMethod]
    public void SecureReader_RereadsChunkWhenPassesDisagree()
    {
        // Every read of LBA 40 in pass 2 (reads 6..) is corrupted once, then becomes stable.
        int corruptedReads = 0;
        var cd = new FakeCd(100, (lba, read) => lba == 40 && read > 5 && corruptedReads++ == 0);
        var toc = cd.ReadToc();
        var output = new MemoryStream();
        var reader = new SecureTrackReader(cd, toc) { Verify = true };

        var result = reader.ReadTrack(toc.Tracks[0], output, null, CancellationToken.None);

        Assert.AreEqual(1, result.RereadChunks);
        Assert.IsEmpty(result.SuspiciousPositions);
        Assert.AreEqual(result.CopyCrc, result.TestCrc);
        Assert.AreEqual((ushort)(40 * 588 + 25), LeftSample(output.ToArray(), 40 * 588 + 25));
    }

    [TestMethod]
    public void SecureReader_MarksUnstableChunkAsSuspicious()
    {
        var random = new Random(7);
        var cd = new FakeCd(100);
        var noisy = new FakeCd(100, (lba, read) => lba == 60 && random.Next(2) == 0);
        var toc = cd.ReadToc();
        var reader = new SecureTrackReader(new RandomNoise(noisy), toc) { Verify = true };

        var result = reader.ReadTrack(toc.Tracks[0], new MemoryStream(), null, CancellationToken.None);

        Assert.AreEqual(1, result.RereadChunks);
        Assert.HasCount(1, result.SuspiciousPositions);
        Assert.AreEqual(TimeSpan.FromSeconds(60 / 75.0), result.SuspiciousPositions[0]);
    }

    /// <summary>Wraps a source so every read of the noisy sector returns different data.</summary>
    private sealed class RandomNoise(FakeCd inner) : ICdSectorSource
    {
        private int _counter;
        public string Description => inner.Description;
        public CdToc ReadToc() => inner.ReadToc();
        public byte[]? ReadCdTextPacks() => null;
        public void ReadSectors(long lba, int count, Span<byte> destination)
        {
            inner.ReadSectors(lba, count, destination);
            if (lba <= 60 && lba + count > 60 && ++_counter > 1)
                BinaryPrimitives.WriteInt32LittleEndian(destination.Slice((int)(60 - lba) * CdToc.SectorBytes), _counter);
        }
        public void Dispose() { }
    }

    [TestMethod]
    public async Task Rip_ProducesTaggedFlacCueAndLog()
    {
        string root = Path.Combine(Path.GetTempPath(), $"VTMC_CdRip_{Guid.NewGuid():N}");
        try
        {
            var cd = new FakeCd(250);
            var toc = cd.ReadToc();
            var service = new AudioCdRipService();
            var metadata = new DiscMetadata { Source = "Test", Album = "Test Album", AlbumArtist = "Test Artist", Year = 2001 };
            metadata.Tracks.Add(new DiscMetadataTrack { Number = 1, Title = "First: Song?", Artist = "Test Artist" });
            AudioCdRipService.FillMissingTracks(metadata, toc);

            var result = await service.RipAsync(cd, toc, metadata, [1, 2], root,
                new AudioCdRipOptions { Verify = true, UseOnlineServices = false }, null, CancellationToken.None);

            Assert.HasCount(2, result.Tracks);
            Assert.AreEqual(Path.Combine(root, "Test Artist - Test Album"), result.OutputDirectory);
            Assert.IsTrue(File.Exists(Path.Combine(result.OutputDirectory, "01 - First_ Song_.flac")));
            Assert.IsTrue(File.Exists(Path.Combine(result.OutputDirectory, "02 - Track 02.flac")));
            using (var tag = TagLib.File.Create(result.Tracks[0].OutputPath))
            {
                Assert.AreEqual("First: Song?", tag.Tag.Title);
                Assert.AreEqual("Test Album", tag.Tag.Album);
                Assert.AreEqual(1u, tag.Tag.Track);
                Assert.AreEqual(2u, tag.Tag.TrackCount);
                Assert.AreEqual(2001u, tag.Tag.Year);
                Assert.AreEqual(44100, tag.Properties.AudioSampleRate);
                Assert.AreEqual(16, tag.Properties.BitsPerSample);
            }
            string cue = File.ReadAllText(result.CuePath);
            StringAssert.Contains(cue, "FILE \"01 - First_ Song_.flac\" WAVE");
            StringAssert.Contains(cue, "TITLE \"Test Album\"");
            string log = File.ReadAllText(result.LogPath);
            StringAssert.Contains(log, $"CRC sao chép  {result.Tracks[0].Read.CopyCrc:X8}");
            StringAssert.Contains(log, "Không có track nào nghi lỗi đọc.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Simulates an HttpClient timeout, which surfaces as TaskCanceledException.</summary>
    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new TaskCanceledException("The request timed out.");
    }

    [TestMethod]
    public async Task ReadMetadata_MusicBrainzTimeout_FallsBackInsteadOfBeingTreatedAsCancel()
    {
        var cd = new FakeCd(250);
        var service = new AudioCdRipService(new MusicBrainzService(new HttpClient(new TimeoutHandler())));

        var metadata = await service.ReadMetadataAsync(cd, cd.ReadToc(), useOnline: true, CancellationToken.None);

        Assert.AreEqual("Không có", metadata.Source);
        Assert.AreEqual("Track 01", metadata.Track(1)!.Title);
    }

    [TestMethod]
    public async Task ReadMetadata_UserCancel_StillPropagates()
    {
        var cd = new FakeCd(250);
        var service = new AudioCdRipService(new MusicBrainzService(new HttpClient(new TimeoutHandler())));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.ReadMetadataAsync(cd, cd.ReadToc(), useOnline: true, cts.Token));
    }

    [TestMethod]
    public async Task Rip_AccurateRipTimeout_StillWritesCueAndLog()
    {
        string root = Path.Combine(Path.GetTempPath(), $"VTMC_CdRipTimeout_{Guid.NewGuid():N}");
        try
        {
            var cd = new FakeCd(250);
            var toc = cd.ReadToc();
            var service = new AudioCdRipService(accurateRip: new AccurateRipService(new HttpClient(new TimeoutHandler())));
            var metadata = new DiscMetadata { Source = "Test", Album = "Album", AlbumArtist = "Artist" };
            AudioCdRipService.FillMissingTracks(metadata, toc);

            var result = await service.RipAsync(cd, toc, metadata, [1, 2], root,
                new AudioCdRipOptions { Verify = false, UseOnlineServices = true }, null, CancellationToken.None);

            Assert.HasCount(2, result.Tracks);
            Assert.IsTrue(File.Exists(result.CuePath));
            Assert.IsTrue(File.Exists(result.LogPath));
            Assert.AreEqual(AccurateRipStatus.NotChecked, result.Tracks[0].AccurateRip.Status);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void AlbumFolder_MultiDisc_IncludesDiscNumberSoDiscsDoNotOverwrite()
    {
        var disc1 = new DiscMetadata { Album = "Album", AlbumArtist = "Artist", DiscNumber = 1, DiscCount = 2 };
        var disc2 = new DiscMetadata { Album = "Album", AlbumArtist = "Artist", DiscNumber = 2, DiscCount = 2 };
        var single = new DiscMetadata { Album = "Album", AlbumArtist = "Artist" };

        Assert.AreEqual("Artist - Album (Disc 1)", AudioCdRipService.BuildAlbumFolderName(disc1));
        Assert.AreEqual("Artist - Album (Disc 2)", AudioCdRipService.BuildAlbumFolderName(disc2));
        Assert.AreEqual("Artist - Album", AudioCdRipService.BuildAlbumFolderName(single));
    }

    [TestMethod]
    public async Task Rip_FailedEncode_LeavesNoTruncatedFlac()
    {
        string root = Path.Combine(Path.GetTempPath(), $"VTMC_CdRipFail_{Guid.NewGuid():N}");
        try
        {
            var cd = new FakeCd(250);
            var toc = cd.ReadToc();
            var metadata = new DiscMetadata { Source = "Test", Album = "Album", AlbumArtist = "Artist", CoverArt = [1, 2, 3, 4] };
            AudioCdRipService.FillMissingTracks(metadata, toc);

            await Assert.ThrowsAsync<InvalidOperationException>(() => new AudioCdRipService().RipAsync(cd, toc, metadata, [1], root,
                new AudioCdRipOptions { Verify = false, UseOnlineServices = false }, null, CancellationToken.None));

            string folder = Path.Combine(root, "Artist - Album");
            Assert.IsEmpty(Directory.GetFiles(folder, "*.flac"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void DiscImageToc_FromNrgTracks_IsRelativeToFirstTrack()
    {
        var tracks = new List<CueTrackInfo>
        {
            new() { TrackNumber = 1, AudioFilePath = "a.nrg", ImageByteOffset = 352_800, ImageByteLength = 1000L * 2352, ImageSectorSize = 2352 },
            new() { TrackNumber = 2, AudioFilePath = "a.nrg", ImageByteOffset = 352_800 + 1000L * 2352, ImageByteLength = 500L * 2352, ImageSectorSize = 2352 }
        };
        var toc = DiscImageAudioService.BuildTocFromTracks(tracks)!;
        Assert.AreEqual(0, toc.Tracks[0].StartLba);
        Assert.AreEqual(1000, toc.Tracks[1].StartLba);
        Assert.AreEqual(1500, toc.LeadOutLba);
    }

    [TestMethod]
    public void PlaceholderTitles_AreRecognised()
    {
        Assert.IsTrue(MainViewModel.IsPlaceholderTrackTitle(""));
        Assert.IsTrue(MainViewModel.IsPlaceholderTrackTitle("Track 03"));
        Assert.IsTrue(MainViewModel.IsPlaceholderTrackTitle("My Album - Track 12"));
        Assert.IsFalse(MainViewModel.IsPlaceholderTrackTitle("Back on Track"));
        Assert.IsFalse(MainViewModel.IsPlaceholderTrackTitle("Song Title"));
    }

    [TestMethod]
    public void HdrSource_AddsToneMappingAfterScaleAndBt709Tags()
    {
        Assert.IsTrue(MediaProbeResult.IsHdrTransfer("smpte2084"));
        Assert.IsTrue(MediaProbeResult.IsHdrTransfer("arib-std-b67"));
        Assert.IsFalse(MediaProbeResult.IsHdrTransfer("bt709"));

        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video, VideoCodec = OutputVideoCodec.H264, UseGpuAcceleration = false,
            Deinterlace = DeinterlaceMode.Off, VideoResolution = VideoResolution.Res_1080p
        };
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "hdr.mkv" }, preset, "out.mp4", null, toneMapHdr: true);
        string filters = args[args.IndexOf("-vf") + 1];
        Assert.AreEqual("scale=w='if(gte(iw,ih),-2,trunc(min(1080,min(iw,ih))/2)*2)':h='if(gte(iw,ih),trunc(min(1080,min(iw,ih))/2)*2,-2)'," + FfmpegAudioConverterService.HdrToSdrFilter, filters);
        Assert.AreEqual("bt709", args[args.IndexOf("-color_trc") + 1]);

        var sdr = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "sdr.mkv" }, preset, "out.mp4", null);
        CollectionAssert.DoesNotContain(sdr, "-color_trc");
    }
}
