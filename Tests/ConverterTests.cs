using System.Diagnostics;
using System.IO;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;
using LibVlc = LibVLCSharp.Shared.LibVLC;
using LibVlcCore = LibVLCSharp.Shared.Core;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public class ConverterTests
{
    // One file per test process: a shared name lets a second run delete or half-write it.
    private static readonly string _sampleFlac = Path.Combine(Path.GetTempPath(), $"vt_test_hires_96k_{Guid.NewGuid():N}.flac");

    [TestMethod]
    public void MidiTranscription_DetectsA4FromSyntheticMonophonicTone()
    {
        const int sampleRate = 22050;
        var samples = new float[2048];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / sampleRate));

        Assert.AreEqual(69, MidiTranscriptionService.DetectPitchMidiNote(samples, sampleRate));
    }

    [TestMethod]
    public void MidiTranscription_ProducesValidStandardMidiWithNoteEvents()
    {
        var midi = MidiTranscriptionService.BuildStandardMidiFile(
            [new MidiTranscriptionService.MidiNote(69, 0.25, 0.5)]);
        string signature = Encoding.ASCII.GetString(midi, 0, 4);

        Assert.AreEqual("MThd", signature);
        Assert.AreEqual("MTrk", Encoding.ASCII.GetString(midi, 14, 4));
        CollectionAssert.Contains(midi, (byte)0x90);
        CollectionAssert.Contains(midi, (byte)0x80);
        CollectionAssert.Contains(midi, (byte)0xFF);
        CollectionAssert.Contains(midi, (byte)0x2F);
    }

    [TestMethod]
    public void MidiTranscription_IgnoresSilenceAndFiltersShortNotes()
    {
        Assert.AreEqual(-1, MidiTranscriptionService.DetectPitchMidiNote(new float[2048], 22050));

        var frames = Enumerable.Range(0, 12)
            .Select(i => new MidiTranscriptionService.PitchFrame(i * 441, i < 2 ? 69 : (i < 6 ? 72 : -1)))
            .ToArray();
        var notes = MidiTranscriptionService.BuildNotes(frames, 22050, 441);
        Assert.IsFalse(notes.Any(note => note.NoteNumber == 69));
        Assert.IsTrue(notes.Any(note => note.NoteNumber == 72));
    }

    [TestMethod]
    public async Task MidiTranscription_ConvertsAudioStreamToNonEmptyMidiFile()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "VTMC_MIDI_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string input = Path.Combine(tempRoot, "a4.wav");
        string output = Path.Combine(tempRoot, "a4.mid");
        const int sampleRate = 22050;
        const int seconds = 2;
        byte[] pcm = new byte[sampleRate * seconds * sizeof(short)];
        for (int i = 0; i < sampleRate * seconds; i++)
        {
            short sample = (short)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * short.MaxValue * 0.6);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), sample);
        }
        using (var wav = new MemoryStream())
        using (var writer = new BinaryWriter(wav))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + pcm.Length);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1);
            writer.Write((short)1); writer.Write(sampleRate); writer.Write(sampleRate * 2);
            writer.Write((short)2); writer.Write((short)16); writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(pcm.Length); writer.Write(pcm);
            File.WriteAllBytes(input, wav.ToArray());
        }

        try
        {
            var result = await new MidiTranscriptionService().ConvertAsync(input, output);
            Assert.IsTrue(result.NoteCount > 0);
            Assert.IsTrue(new FileInfo(output).Length > 14);
            Assert.AreEqual("MThd", Encoding.ASCII.GetString(await File.ReadAllBytesAsync(output), 0, 4));
        }
        finally { Directory.Delete(tempRoot, recursive: true); }
    }

    [TestMethod]
    public void IntegratedPreviewCanLoadBundledLibVlcRuntime()
    {
        LibVlcCore.Initialize();
        using var libVlc = new LibVlc("--no-video-title-show", "--quiet");
        using var player = new LibVLCSharp.Shared.MediaPlayer(libVlc);
        Assert.IsNotNull(player);
    }

    [TestMethod]
    public void BlurayPlaylistParser_RecognizesOrderedClipAndPlaylistDuration()
    {
        string root = Path.Combine(Path.GetTempPath(), "VTMC_MPLS_" + Guid.NewGuid().ToString("N"));
        string playlistDir = Path.Combine(root, "PLAYLIST");
        string streamDir = Path.Combine(root, "STREAM");
        Directory.CreateDirectory(playlistDir);
        Directory.CreateDirectory(streamDir);
        string playlistPath = Path.Combine(playlistDir, "00042.mpls");
        string clipPath = Path.Combine(streamDir, "00001.m2ts");
        try
        {
            File.WriteAllBytes(clipPath, [1, 2, 3]);
            byte[] mpls = new byte[118];
            "MPLS"u8.CopyTo(mpls);
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(8, 4), 40);
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(12, 4), 84);
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(40, 4), 40);
            BinaryPrimitives.WriteUInt16BigEndian(mpls.AsSpan(46, 2), 1);
            BinaryPrimitives.WriteUInt16BigEndian(mpls.AsSpan(50, 2), 32);
            "00001"u8.CopyTo(mpls.AsSpan(52, 5));
            "M2TS"u8.CopyTo(mpls.AsSpan(57, 4));
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(64, 4), 45_000);
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(68, 4), 135_000);
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(84, 4), 30);
            BinaryPrimitives.WriteUInt16BigEndian(mpls.AsSpan(88, 2), 2);
            mpls[91] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(94, 4), 45_000);
            mpls[105] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(mpls.AsSpan(108, 4), 90_000);
            File.WriteAllBytes(playlistPath, mpls);

            var playlist = DiscRipService.TryReadBlurayPlaylist(playlistPath, streamDir);

            Assert.IsNotNull(playlist);
            Assert.AreEqual("00042", playlist.PlaylistId);
            Assert.HasCount(1, playlist.Clips);
            Assert.AreEqual(2, playlist.Duration.TotalSeconds, 0.001);
            Assert.AreEqual(45_000u, playlist.Clips[0].InTime);
            Assert.AreEqual(135_000u, playlist.Clips[0].OutTime);
            Assert.HasCount(2, playlist.Chapters);
            Assert.AreEqual(TimeSpan.Zero, playlist.Chapters[0].Start);
            Assert.AreEqual(TimeSpan.FromSeconds(1), playlist.Chapters[0].End);
            Assert.AreEqual(TimeSpan.FromSeconds(1), playlist.Chapters[1].Start);
            Assert.AreEqual(TimeSpan.FromSeconds(2), playlist.Chapters[1].End);
            File.Delete(clipPath);
            Assert.IsNull(DiscRipService.TryReadBlurayPlaylist(playlistPath, streamDir),
                "A playlist with a missing clip must not be reported as a valid title.");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [ClassInitialize]
    public static void Setup(TestContext context)
    {
        // Generate a 3-second 96kHz 24-bit FLAC audio file using ffmpeg for reproducible testing
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = GetFfmpegExecutable(),
                ArgumentList = { "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-c:a", "flac", "-ar", "96000", "-sample_fmt", "s32", _sampleFlac },
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi)!;
            // Generous: a loaded machine can take a while, and a half-written file must not be used.
            if (!proc.WaitForExit(60_000))
            {
                proc.Kill();
                proc.WaitForExit();
                File.Delete(_sampleFlac);
                Assert.Fail("FFmpeg did not create the sample file within 60 seconds.");
            }
            Assert.AreEqual(0, proc.ExitCode, "FFmpeg could not create the sample file.");
        }
        catch (Win32Exception)
        {
            // Integration tests become Inconclusive below when FFmpeg is unavailable.
        }
    }

    [ClassCleanup]
    public static void TearDown()
    {
        try
        {
            if (File.Exists(_sampleFlac))
                File.Delete(_sampleFlac);
        }
        catch { }
    }

    [TestMethod]
    public void TestFfmpegAvailability()
    {
        var converter = new FfmpegAudioConverterService();
        bool available = converter.CheckFfmpegAvailable(out string version);
        if (!available)
            Assert.Inconclusive("FFmpeg is unavailable in this environment: " + version);
        Assert.IsFalse(string.IsNullOrEmpty(version));
        TestContext.WriteLine($"FFmpeg version detected: {version}");
    }

    [TestMethod]
    public async Task TestAudioMetadataReading()
    {
        RequireSampleFile();

        var metadataService = new AudioMetadataService();
        var item = await metadataService.ReadMetadataAsync(_sampleFlac);

        Assert.IsNotNull(item);
        Assert.AreEqual(96000, item.SampleRate);
        Assert.AreEqual(24, item.BitsPerSample);
        Assert.IsTrue(item.IsHiRes, "96kHz/24-bit must be flagged as Hi-Res");
        Assert.IsGreaterThan(2d, item.Duration.TotalSeconds, "Duration should be ~3s");
        TestContext.WriteLine($"Audio description: {item.AudioFormatDescription}");
    }

    [TestMethod]
    public async Task ConvertAsync_RepairsEmptyTrailingWavListWithoutChangingSource()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"VTMC_WAV_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string source = Path.Combine(tempRoot, "source.wav");
        byte[] pcm = new byte[44100 * sizeof(short)];
        // A LIST signature at the end of the sample data is not a chunk.
        "LIST\0\0\0\0"u8.CopyTo(pcm.AsSpan(pcm.Length - 8));
        using var wav = new MemoryStream();
        using var writer = new BinaryWriter(wav);
        writer.Write("RIFF"u8);
        writer.Write(36 + pcm.Length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(44100);
        writer.Write(88200);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(pcm.Length);
        writer.Write(pcm);
        byte[] validWav = wav.ToArray();

        string? repairedPath = null;
        try
        {
            File.WriteAllBytes(source, validWav);
            repairedPath = await WavInputRepair.CreateRepairedCopyAsync(source, CancellationToken.None);
            Assert.IsNull(repairedPath);

            writer.Write("LIST"u8);
            writer.Write(0);
            wav.Position = 4;
            writer.Write((int)(wav.Length - 8));
            byte[] malformedWav = wav.ToArray();
            File.WriteAllBytes(source, malformedWav);
            repairedPath = await WavInputRepair.CreateRepairedCopyAsync(source, CancellationToken.None);
            Assert.IsNotNull(repairedPath);
            CollectionAssert.AreEqual(validWav, File.ReadAllBytes(repairedPath));

            var item = await new AudioMetadataService().ReadMetadataAsync(source);
            Assert.IsNotNull(item);
            var preset = ConversionPreset.GetDefaultPresets().First(p => p.Format == OutputAudioFormat.FLAC);
            bool converted = await new FfmpegAudioConverterService().ConvertAsync(item, preset, tempRoot, CancellationToken.None);
            Assert.IsTrue(converted, item.ErrorMessage);
            Assert.AreEqual(ConversionStatus.Completed, item.Status);
            Assert.AreEqual(Path.Combine(tempRoot, "source.flac"), item.OutputFilePath);
            CollectionAssert.AreEqual(malformedWav, File.ReadAllBytes(source));
        }
        finally
        {
            if (repairedPath is not null)
                File.Delete(repairedPath);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task TestConversionToMp3WithSoxr()
    {
        RequireSampleFile();
        var metadataService = new AudioMetadataService();
        var item = await metadataService.ReadMetadataAsync(_sampleFlac);
        Assert.IsNotNull(item);

        var converter = new FfmpegAudioConverterService();
        var preset = ConversionPreset.GetDefaultPresets().First(p => p.Format == OutputAudioFormat.MP3);

        string tempOutDir = Path.Combine(Path.GetTempPath(), "VTMediaConvert_Test_Out");
        if (Directory.Exists(tempOutDir))
            Directory.Delete(tempOutDir, true);
        Directory.CreateDirectory(tempOutDir);

        double reportedPercentage = 0;
        var progress = new InlineProgress<ConversionProgressInfo>(p =>
        {
            reportedPercentage = p.Percentage;
        });

        bool success = await converter.ConvertAsync(item, preset, tempOutDir, CancellationToken.None, progress);

        Assert.IsTrue(success, "Conversion to MP3 should succeed.");
        Assert.AreEqual(ConversionStatus.Completed, item.Status);
        Assert.IsNotNull(item.OutputFilePath);
        Assert.IsTrue(File.Exists(item.OutputFilePath), "Output MP3 file must exist.");
        Assert.IsGreaterThan(1000L, new FileInfo(item.OutputFilePath).Length, "Output MP3 must not be empty.");
        Assert.AreEqual(100.0, reportedPercentage, 0.1);

        // Verify with metadata reader
        var convertedMeta = await metadataService.ReadMetadataAsync(item.OutputFilePath);
        Assert.IsNotNull(convertedMeta);
        Assert.AreEqual(44100, convertedMeta.SampleRate, "Sample rate should be resampled via SoXR to 44.1kHz.");

        // Cleanup
        Directory.Delete(tempOutDir, true);
    }

    [TestMethod]
    public async Task TestConversionToOpus()
    {
        RequireSampleFile();
        var metadataService = new AudioMetadataService();
        var item = await metadataService.ReadMetadataAsync(_sampleFlac);
        Assert.IsNotNull(item);

        var converter = new FfmpegAudioConverterService();
        var preset = ConversionPreset.GetDefaultPresets().First(p => p.Format == OutputAudioFormat.OPUS);

        string tempOutDir = Path.Combine(Path.GetTempPath(), "VTMediaConvert_Test_Opus");
        if (Directory.Exists(tempOutDir))
            Directory.Delete(tempOutDir, true);
        Directory.CreateDirectory(tempOutDir);

        bool success = await converter.ConvertAsync(item, preset, tempOutDir, CancellationToken.None);

        Assert.IsTrue(success, "Conversion to Opus should succeed.");
        Assert.IsNotNull(item.OutputFilePath);
        Assert.IsTrue(File.Exists(item.OutputFilePath), "Output Opus file must exist.");

        // Cleanup
        Directory.Delete(tempOutDir, true);
    }

    [TestMethod]
    public async Task TestConversionToFlacWithCompressionLevel()
    {
        RequireSampleFile();
        var metadataService = new AudioMetadataService();
        var item = await metadataService.ReadMetadataAsync(_sampleFlac);
        Assert.IsNotNull(item);

        var converter = new FfmpegAudioConverterService();
        var preset = new ConversionPreset
        {
            Format = OutputAudioFormat.FLAC,
            FlacCompressionLevel = 8,
            BitDepth = BitDepthOption.Bits_16,
            Resampling = ResampleQuality.CD_44k,
            UseSoxr = true,
            UseTpdfDither = true
        };

        string tempOutDir = Path.Combine(Path.GetTempPath(), "VTMediaConvert_Test_Flac");
        if (Directory.Exists(tempOutDir))
            Directory.Delete(tempOutDir, true);
        Directory.CreateDirectory(tempOutDir);

        bool success = await converter.ConvertAsync(item, preset, tempOutDir, CancellationToken.None);

        Assert.IsTrue(success, "Conversion to FLAC 16-bit Level 8 should succeed.");
        Assert.IsNotNull(item.OutputFilePath);
        Assert.IsTrue(File.Exists(item.OutputFilePath), "Output FLAC file must exist.");

        var convertedMeta = await metadataService.ReadMetadataAsync(item.OutputFilePath);
        Assert.IsNotNull(convertedMeta);
        Assert.AreEqual(44100, convertedMeta.SampleRate);
        Assert.AreEqual(16, convertedMeta.BitsPerSample);

        // Cleanup
        Directory.Delete(tempOutDir, true);
    }

    [TestMethod]
    public void TestCueSheetParsing()
    {
        string tempCuePath = Path.Combine(Path.GetTempPath(), "test_album.cue");
        string cueContent = @"
REM COMMENT ""Test Audiophile Album""
PERFORMER ""Audiophile Artists""
TITLE ""Master Collection""
FILE ""album.flac"" WAVE
  TRACK 01 AUDIO
    TITLE ""Track One Introduction""
    PERFORMER ""Audiophile Artists""
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE ""Track Two Allegro""
    PERFORMER ""Soloist""
    INDEX 01 02:45:30
  TRACK 03 AUDIO
    TITLE ""Track Three Finale""
    PERFORMER ""Audiophile Artists""
    INDEX 01 06:12:00
";
        File.WriteAllText(tempCuePath, cueContent);

        try
        {
            var cue = CueSheetParser.Parse(tempCuePath);
            Assert.IsNotNull(cue);
            Assert.AreEqual("Master Collection", cue.AlbumTitle);
            Assert.AreEqual("Audiophile Artists", cue.AlbumPerformer);
            Assert.HasCount(3, cue.Tracks);

            Assert.AreEqual("Track One Introduction", cue.Tracks[0].Title);
            Assert.AreEqual(TimeSpan.Zero, cue.Tracks[0].StartTime);
            Assert.AreEqual("Track Two Allegro", cue.Tracks[1].Title);
            Assert.AreEqual("Soloist", cue.Tracks[1].Performer);
            Assert.IsGreaterThan(165d, cue.Tracks[1].StartTime.TotalSeconds);
        }
        finally
        {
            if (File.Exists(tempCuePath))
                File.Delete(tempCuePath);
        }
    }

    [TestMethod]
    public void TestCueSheetDoesNotSpanAcrossReferencedFiles()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"VTMediaConvert_CueTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string firstAudio = Path.Combine(tempRoot, "disc-one.wav");
        string secondAudio = Path.Combine(tempRoot, "disc-two.wav");
        string cuePath = Path.Combine(tempRoot, "album.cue");
        File.WriteAllBytes(firstAudio, []);
        File.WriteAllBytes(secondAudio, []);
        File.WriteAllText(cuePath, """
            FILE "disc-one.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 02:00:00
            FILE "disc-two.wav" WAVE
              TRACK 03 AUDIO
                INDEX 01 00:00:00
            """);

        try
        {
            var cue = CueSheetParser.Parse(cuePath);

            Assert.IsNotNull(cue);
            Assert.HasCount(3, cue.Tracks);
            Assert.AreEqual(TimeSpan.FromMinutes(2), cue.Tracks[0].EndTime);
            Assert.IsNull(cue.Tracks[1].EndTime);
            Assert.AreEqual(secondAudio, cue.Tracks[2].AudioFilePath);
        }
        finally
        {
            Directory.Delete(tempRoot, true);
        }
    }

    [TestMethod]
    public void TestDiscImageAudioTrackExtraction()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"VTMediaConvert_DiscTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string imagePath = Path.Combine(tempRoot, "album.iso");
        string cuePath = Path.Combine(tempRoot, "album.cue");

        try
        {
            // Two Red Book sectors containing deterministic stereo 16-bit PCM.
            byte[] sector = new byte[DiscImageAudioService.BytesPerSector];
            for (int i = 0; i < sector.Length; i += 4)
            {
                sector[i] = 0x34;
                sector[i + 1] = 0x12;
                sector[i + 2] = 0xCD;
                sector[i + 3] = 0xAB;
            }
            File.WriteAllBytes(imagePath, sector.Concat(sector).ToArray());
            File.WriteAllText(cuePath, "FILE \"album.iso\" BINARY\n  TRACK 01 AUDIO\n    TITLE \"Test Track\"\n    INDEX 01 00:00:00\n");

            var service = new DiscImageAudioService();
            var tracks = service.GetTracks(imagePath);
            Assert.HasCount(1, tracks);

            string wavPath = service.ExtractTrackToWav(imagePath, tracks[0], CancellationToken.None);
            try
            {
                Assert.AreEqual(44 + DiscImageAudioService.BytesPerSector * 2, new FileInfo(wavPath).Length);
                byte[] header = File.ReadAllBytes(wavPath).Take(44).ToArray();
                Assert.AreEqual("RIFF", System.Text.Encoding.ASCII.GetString(header, 0, 4));
                Assert.AreEqual("WAVE", System.Text.Encoding.ASCII.GetString(header, 8, 4));
                Assert.AreEqual((byte)0x34, File.ReadAllBytes(wavPath)[44]);
            }
            finally
            {
                DiscImageAudioService.TryDelete(wavPath);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, true);
        }
    }

    [TestMethod]
    public void TestOutputPatternHierarchy()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Music\InputTrack.flac",
            Artist = "Diana Krall",
            Album = "The Look of Love",
            Title = "Cry Me a River",
            Track = 3,
            Year = 2001
        };

        string pattern = "{Artist}/{Album}/{Track} - {Title}";
        string result = MainViewModel.BuildOutputBaseName(pattern, item);

        string expected = Path.Combine("Diana Krall", "The Look of Love", "03 - Cry Me a River");
        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    public void TestCustomPresetSerialization()
    {
        var preset = new ConversionPreset
        {
            Name = "My DSD to 96k Studio",
            Format = OutputAudioFormat.FLAC,
            Resampling = ResampleQuality.HiRes_96k,
            BitDepth = BitDepthOption.Bits_24,
            FlacCompressionLevel = 8,
            UseSoxr = true,
            UseTpdfDither = true
        };

        string json = System.Text.Json.JsonSerializer.Serialize(preset);
        var deserialized = System.Text.Json.JsonSerializer.Deserialize<ConversionPreset>(json);

        Assert.IsNotNull(deserialized);
        Assert.AreEqual("My DSD to 96k Studio", deserialized.Name);
        Assert.AreEqual(OutputAudioFormat.FLAC, deserialized.Format);
        Assert.AreEqual(ResampleQuality.HiRes_96k, deserialized.Resampling);
        Assert.AreEqual(BitDepthOption.Bits_24, deserialized.BitDepth);
        Assert.IsTrue(deserialized.UseSoxr);
        Assert.IsTrue(deserialized.UseTpdfDither);
    }

    [TestMethod]
    public void TestTrackMetadataInjectionInFfmpegArguments()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Music\track.wav",
            Title = "Moonlight Sonata",
            Artist = "Beethoven",
            Album = "Piano Sonatas",
            Track = 1,
            Year = 1801,
            Genre = "Classical"
        };

        var preset = ConversionPreset.GetDefaultPresets().First(p => p.Format == OutputAudioFormat.FLAC);
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\track.flac", null);

        CollectionAssert.Contains(args, "title=Moonlight Sonata");
        CollectionAssert.Contains(args, "artist=Beethoven");
        CollectionAssert.Contains(args, "album=Piano Sonatas");
        CollectionAssert.Contains(args, "track=1");
        CollectionAssert.Contains(args, "date=1801");
        CollectionAssert.Contains(args, "genre=Classical");
    }

    [TestMethod]
    public async Task TestGpuCapabilitiesDetection()
    {
        var gpuService = new GpuHardwareAccelerationService();
        var caps = await gpuService.DetectCapabilitiesAsync();

        Assert.IsNotNull(caps);
        TestContext.WriteLine($"GPU Vendor: {caps.Brand}, Encoder: {caps.H264Encoder}, Status: {caps.BadgeDescription}");
    }

    [TestMethod]
    public void TestVideoMetadataProperties()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Videos\demo.mp4",
            MediaType = MediaType.Video,
            VideoWidth = 1920,
            VideoHeight = 1080,
            VideoFps = 60,
            VideoCodec = "h264"
        };

        Assert.IsTrue(item.IsVideo);
        Assert.AreEqual("1080p FHD", item.VideoResolutionFormatted);
        Assert.Contains("1080p FHD", item.AudioFormatDescription);
    }

    [TestMethod]
    public void TestVideoTranscodingArguments()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Videos\clip.mov",
            MediaType = MediaType.Video,
            VideoWidth = 3840,
            VideoHeight = 2160
        };

        var preset = new ConversionPreset
        {
            Name = "Video MP4 1080p",
            TargetMediaType = MediaType.Video,
            VideoContainer = VideoContainer.MP4,
            VideoCodec = OutputVideoCodec.H264,
            VideoResolution = VideoResolution.Res_1080p,
            Format = OutputAudioFormat.AAC,
            Bitrate = "192k"
        };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\clip.mp4", null);

        CollectionAssert.Contains(args, "-map");
        CollectionAssert.Contains(args, "0:v:0");
        CollectionAssert.Contains(args, "-c:v");
        Assert.IsTrue(args.Contains("libx264") || args.Contains("h264_amf") || args.Contains("h264_nvenc") || args.Contains("h264_qsv"), "Must contain a valid H.264 encoder");
        CollectionAssert.Contains(args, "-vf");
        // Default Auto deinterlace runs first, then the resolution scale.
        StringAssert.EndsWith(args[args.IndexOf("-vf") + 1], ",scale=w='if(gte(iw,ih),-2,trunc(min(1080,min(iw,ih))/2)*2)':h='if(gte(iw,ih),trunc(min(1080,min(iw,ih))/2)*2,-2)'");
        CollectionAssert.Contains(args, "aac");
    }

    [TestMethod]
    public void DiscVideoConversionMapsSelectedAudioAndSubtitleStreams()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Videos\disc-title.m2ts",
            MediaType = MediaType.Video,
            SelectedAudioStreamIndex = 2,
            SelectedSubtitleStreamIndex = 1
        };
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video,
            VideoContainer = VideoContainer.MKV,
            VideoCodec = OutputVideoCodec.Copy,
            VideoAudioCodec = VideoAudioCodec.AAC
        };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\disc-title.mkv", null);

        CollectionAssert.Contains(args, "0:a:2");
        CollectionAssert.Contains(args, "0:s:1");
        CollectionAssert.Contains(args, "copy");
    }

    [TestMethod]
    public void VideoPresetPersistsTrackAndSubtitlePolicyAndMapsStreams()
    {
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video,
            VideoContainer = VideoContainer.MP4,
            AudioStreamIndex = 1,
            SubtitleHandling = SubtitleHandling.Selected,
            SubtitleStreamIndex = 2
        };
        var clone = preset.Clone();
        var item = new AudioFileItem { FilePath = "input.mkv", MediaType = MediaType.Video };
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, clone, "out.mp4", null);

        Assert.AreEqual(1, clone.AudioStreamIndex);
        Assert.AreEqual(SubtitleHandling.Selected, clone.SubtitleHandling);
        CollectionAssert.Contains(args, "0:a:1");
        CollectionAssert.Contains(args, "0:s:2");
        CollectionAssert.Contains(args, "mov_text");
    }

    [TestMethod]
    public void SubtitleServiceMapsAndConvertsTextTracks()
    {
        var extract = SubtitleService.BuildExtractArguments("movie.mkv", 3, "captions.srt");
        CollectionAssert.Contains(extract, "0:s:3");
        CollectionAssert.Contains(extract, "srt");
        var convert = SubtitleService.BuildConvertArguments("captions.srt", "captions.ass");
        CollectionAssert.Contains(convert, "0:s:0");
        CollectionAssert.Contains(convert, "ass");
    }

    [TestMethod]
    public void SubtitleServiceExtractsPgsAndRejectsUnsupportedVobSubExport()
    {
        var pgs = SubtitleService.BuildExtractArguments("movie.mkv", 1, "forced.sup");
        CollectionAssert.Contains(pgs, "0:s:1");
        CollectionAssert.Contains(pgs, "copy");
        CollectionAssert.Contains(pgs, "sup");

        var error = Assert.ThrowsExactly<NotSupportedException>(() =>
            SubtitleService.BuildExtractArguments("movie.mkv", 2, "captions.idx"));
        StringAssert.Contains(error.Message, "MKV");
        Assert.IsTrue(FfmpegAudioConverterService.IsBitmapSubtitleFormat("hdmv_pgs_subtitle"));
        Assert.IsTrue(FfmpegAudioConverterService.IsBitmapSubtitleFormat("dvd_subtitle (VobSub)"));
        Assert.IsFalse(FfmpegAudioConverterService.IsBitmapSubtitleFormat("subrip"));
    }

    [TestMethod]
    public void QueuePauseCoordinatorSuspendsExistingAndNewWorkersThenResumesThem()
    {
        int suspended = 0;
        int resumed = 0;
        var coordinator = new FfmpegProcessPauseCoordinator(_ => suspended++, _ => resumed++);
        using var process = System.Diagnostics.Process.GetCurrentProcess();

        coordinator.Register(process);
        coordinator.Pause();
        Assert.IsTrue(coordinator.IsPaused);
        Assert.AreEqual(1, suspended);

        using var processAddedWhilePaused = System.Diagnostics.Process.GetCurrentProcess();
        coordinator.Register(processAddedWhilePaused);
        Assert.AreEqual(2, suspended);

        coordinator.Resume();
        Assert.IsFalse(coordinator.IsPaused);
        Assert.AreEqual(2, resumed);
        coordinator.Unregister(process);
        coordinator.Unregister(processAddedWhilePaused);
    }

    [TestMethod]
    public void ExternalSubtitleIsMappedIntoVideoAndUpdateHashIsValidated()
    {
        string subtitlePath = Path.Combine(Path.GetTempPath(), $"vt-subtitle-{Guid.NewGuid():N}.srt");
        try
        {
            File.WriteAllText(subtitlePath, "1\n00:00:00,000 --> 00:00:01,000\nTest\n");
            var item = new AudioFileItem { FilePath = "movie.mkv", MediaType = MediaType.Video, ExternalSubtitlePath = subtitlePath };
            var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV };
            var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.mkv", null);
            CollectionAssert.Contains(args, "1:s:0");
            CollectionAssert.Contains(args, "copy");
        }
        finally { if (File.Exists(subtitlePath)) File.Delete(subtitlePath); }

        Assert.IsTrue(AppUpdateService.IsValidSha256(new string('A', 64)));
        Assert.IsFalse(AppUpdateService.IsValidSha256("1234"));
        Assert.IsFalse(AppUpdateService.IsValidSha256(new string('Z', 64)));
    }

    [TestMethod]
    public void DiagnosticsArchiveContainsEnvironmentReportWithoutSettings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vt-diagnostics-{Guid.NewGuid():N}.zip");
        try
        {
            DiagnosticsExportService.CreateArchive(path, "ffmpeg.exe");
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            Assert.IsNotNull(archive.GetEntry("system-info.txt"));
            Assert.IsNull(archive.GetEntry("settings.json"));
            using var reader = new StreamReader(archive.GetEntry("system-info.txt")!.Open());
            StringAssert.Contains(reader.ReadToEnd(), "ProcessorCount:");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public void TestWaveformTrimmingArguments()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Music\song.flac",
            SegmentStart = TimeSpan.FromSeconds(15.5),
            SegmentEnd = TimeSpan.FromSeconds(45.2)
        };

        var preset = ConversionPreset.GetDefaultPresets().First(p => p.Format == OutputAudioFormat.MP3);
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\song.mp3", null);

        CollectionAssert.Contains(args, "-ss");
        CollectionAssert.Contains(args, "15.5");
        CollectionAssert.Contains(args, "-t");
        CollectionAssert.Contains(args, "29.7");
    }

    [TestMethod]
    public void TestVideoBitrateArguments()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Videos\movie.mp4",
            MediaType = MediaType.Video
        };

        var preset = new ConversionPreset
        {
            Name = "Video Bitrate Preset",
            TargetMediaType = MediaType.Video,
            VideoContainer = VideoContainer.MP4,
            VideoCodec = OutputVideoCodec.H264,
            VideoBitrate = "20 Mbps (Blu-ray / High)",
            UseGpuAcceleration = false
        };

        Assert.AreEqual("20M", preset.GetEffectiveVideoBitrate());

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\movie_20m.mp4", null);
        CollectionAssert.Contains(args, "-b:v");
        CollectionAssert.Contains(args, "20M");
        CollectionAssert.Contains(args, "-maxrate");
        CollectionAssert.Contains(args, "20M");
        CollectionAssert.Contains(args, "-bufsize");
        CollectionAssert.Contains(args, "40M");
    }

    [TestMethod]
    public void TestCustomVideoBitrateArguments()
    {
        var item = new AudioFileItem
        {
            FilePath = @"C:\Videos\raw.mkv",
            MediaType = MediaType.Video
        };

        var preset = new ConversionPreset
        {
            Name = "Custom Bitrate Preset",
            TargetMediaType = MediaType.Video,
            VideoContainer = VideoContainer.MKV,
            VideoCodec = OutputVideoCodec.HEVC_H265,
            UseCustomVideoBitrate = true,
            CustomVideoBitrateText = "12000k",
            UseGpuAcceleration = false
        };

        Assert.AreEqual("12000k", preset.GetEffectiveVideoBitrate());

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, @"C:\Out\raw_12k.mkv", null);
        CollectionAssert.Contains(args, "-b:v");
        CollectionAssert.Contains(args, "12000k");
        CollectionAssert.Contains(args, "-maxrate");
        CollectionAssert.Contains(args, "12000k");
        CollectionAssert.Contains(args, "-bufsize");
        CollectionAssert.Contains(args, "24000k");
    }

    [TestMethod]
    public void TestDiscRipLosslessRemuxArguments()
    {
        var discService = new DiscRipService();
        var disc = new DiscRipInfo
        {
            DiscLabel = "AVATAR_2009",
            DiscType = DiscType.Bluray
        };
        var title = new DiscTitleItem
        {
            TitleIndex = 1,
            Name = "Title 1 (Phim Chính)",
            FfmpegInputPath = @"D:\BDMV\STREAM\00001.m2ts"
        };
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video,
            VideoContainer = VideoContainer.MKV
        };

        var args = discService.BuildRipFfmpegArguments(disc, title, preset, @"C:\Out\avatar.mkv", DiscRipMode.RemuxLossless);
        CollectionAssert.Contains(args, "-c:v");
        CollectionAssert.Contains(args, "copy");
        CollectionAssert.Contains(args, "-c:a");
        CollectionAssert.Contains(args, "copy");
    }

    [TestMethod]
    public void DiscRipDirectDvdIso_UsesFfmpegDvdVideoDemuxerWithoutMounting()
    {
        var discService = new DiscRipService();
        var title = new DiscTitleItem
        {
            TitleIndex = 1,
            FfmpegInputPath = @"Z:\Videos\movie.iso",
            IsDirectDvdVideoInput = true
        };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV };

        var args = discService.BuildRipFfmpegArguments(
            new DiscRipInfo { SourceType = DiscSourceType.IsoFile, DiscType = DiscType.DVD },
            title,
            preset,
            @"C:\Output\movie.mkv",
            DiscRipMode.RemuxLossless);

        CollectionAssert.Contains(args, "dvdvideo");
        CollectionAssert.Contains(args, "-title");
        CollectionAssert.Contains(args, "0");
        CollectionAssert.Contains(args, @"Z:\Videos\movie.iso");
        CollectionAssert.DoesNotContain(args, "concat");
    }

    [TestMethod]
    public void DvdIsoFfmpegProbeParser_ExtractsDurationAndVideoMetadata()
    {
        const string output = "Input #0, dvdvideo, from 'disc.iso':\r\n" +
            "  Duration: 01:23:45.50, start: 0.000000, bitrate: N/A\r\n" +
            "  Stream #0:0: Video: mpeg2video, yuv420p, 720x480, 29.97 fps\r\n" +
            "  Stream #0:1: Audio: ac3, 48000 Hz, 5.1, fltp\r\n" +
            "  Stream #0:2: Subtitle: dvd_subtitle\r\n" +
            "  Chapter #0:0: start 0.000000, end 120.000000\r\n";

        var result = FfprobeService.ParseFfmpegInputInfo(output);

        Assert.IsNotNull(result);
        Assert.IsTrue(result.HasVideo);
        Assert.IsTrue(result.HasAudio);
        Assert.IsTrue(result.HasSubtitles);
        Assert.AreEqual(1, result.ChapterCount);
        Assert.AreEqual(720, result.Width);
        Assert.AreEqual(480, result.Height);
        Assert.AreEqual("mpeg2video", result.VideoCodec);
        Assert.AreEqual("ac3", result.AudioCodec);
        Assert.AreEqual(1, result.AudioTracks.Count);
        Assert.AreEqual(new TimeSpan(1, 23, 45) + TimeSpan.FromMilliseconds(500), result.Duration);
    }

    [TestMethod]
    public void DvdProbeParser_RecognizesAllAudioTracksAndTheirAudioOrdinals()
    {
        const string output = "Input #0, dvdvideo, from 'disc.iso':\r\n" +
            "  Stream #0:0: Video: mpeg2video, yuv420p, 720x480\r\n" +
            "  Stream #0:1[0x80](eng): Audio: ac3, 48000 Hz, 5.1, fltp, 448 kb/s (default)\r\n" +
            "  Stream #0:2[0x81](jpn): Audio: dts, 48000 Hz, 5.1(side), fltp, 768 kb/s\r\n" +
            "  Stream #0:3[0x82](fra): Audio: ac3, 48000 Hz, stereo, fltp, 192 kb/s\r\n";

        var result = FfprobeService.ParseFfmpegInputInfo(output);

        Assert.IsNotNull(result);
        Assert.AreEqual(3, result.AudioTracks.Count);
        Assert.AreEqual(0, result.AudioTracks[0].StreamIndex);
        Assert.AreEqual(1, result.AudioTracks[1].StreamIndex);
        Assert.AreEqual(2, result.AudioTracks[2].StreamIndex);
        Assert.AreEqual(2, result.AudioTracks[1].GlobalStreamIndex);
        Assert.AreEqual("jpn", result.AudioTracks[1].Language);
        Assert.AreEqual("dts", result.AudioTracks[1].Codec);
        Assert.AreEqual(768000, result.AudioTracks[1].Bitrate);
        Assert.IsTrue(result.AudioTracks[0].IsDefault);

        var title = new DiscTitleItem();
        DiscRipService.PopulateAudioTracks(title, result, "DVD");
        title.SelectedAudioTrack = title.AudioTracks[1];
        var args = new DiscRipService().BuildRipFfmpegArguments(
            new DiscRipInfo { DiscType = DiscType.DVD }, title,
            new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV },
            "output.mkv", DiscRipMode.RemuxLossless);
        CollectionAssert.Contains(args, "0:a:1?");
    }

    [TestMethod]
    public void ConversionQueue_DvdVobConcatList_UsesConcatDemuxer()
    {
        string input = Path.Combine(Path.GetTempPath(), "VTMediaConvert", "concat", "dvd_regression.txt");
        var item = new AudioFileItem
        {
            FilePath = input,
            Title = "[DVD] Test",
            MediaType = MediaType.Video
        };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "output.mp4", null);
        int inputIndex = args.IndexOf("-i");

        Assert.IsTrue(inputIndex >= 4, "Concat input options should precede -i.");
        CollectionAssert.AreEqual(new[] { "-f", "concat", "-safe", "0" }, args.GetRange(inputIndex - 4, 4));
        Assert.AreEqual(input, args[inputIndex + 1]);
    }

    [TestMethod]
    public void CreateDiscQueueItem_PreservesDirectDvdIsoInputFlag()
    {
        var title = new DiscTitleItem
        {
            TitleIndex = 1,
            FfmpegInputPath = @"D:\movie.iso",
            IsDirectDvdVideoInput = true,
            DvdVideoTitleNumber = 7
        };

        var item = new DiscRipService().CreateQueueItemFromDiscChapter(
            new DiscRipInfo { DiscLabel = "DVD", DiscType = DiscType.DVD }, title,
            new DiscChapterItem { ChapterIndex = 3, Start = TimeSpan.FromMinutes(2), End = TimeSpan.FromMinutes(3) });

        Assert.IsTrue(item.IsDirectDvdVideoInput);
        Assert.AreEqual(7, item.DvdVideoTitleNumber);
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(
            item, new ConversionPreset { TargetMediaType = MediaType.Video }, "output.mp4", null);
        CollectionAssert.Contains(args, "dvdvideo");
        CollectionAssert.Contains(args, "7");
        CollectionAssert.Contains(args, "-chapter_start");
        CollectionAssert.Contains(args, "-chapter_end");
        CollectionAssert.Contains(args, "3");
    }

    [TestMethod]
    public void FfmpegVideoConversion_MapsSourceAndExplicitChapterMetadata()
    {
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV };
        var sourceItem = new AudioFileItem { FilePath = @"C:\Videos\source.mkv", MediaType = MediaType.Video };
        var sourceArgs = FfmpegAudioConverterService.BuildFfmpegArguments(sourceItem, preset, @"C:\Out\source.mkv", null);
        int sourceMapIndex = sourceArgs.IndexOf("-map_chapters");
        Assert.IsGreaterThanOrEqualTo(0, sourceMapIndex);
        Assert.AreEqual("0", sourceArgs[sourceMapIndex + 1]);

        const string metadataPath = @"C:\Temp\chapters.ffmeta";
        sourceItem.ChapterMarkers.Add(new MediaChapterMarker(TimeSpan.Zero, TimeSpan.FromMinutes(2), "Chapter 01"));
        var explicitArgs = FfmpegAudioConverterService.BuildFfmpegArguments(
            sourceItem, preset, @"C:\Out\chaptered.mkv", null, chapterMetadataPath: metadataPath);
        int metadataInput = explicitArgs.IndexOf(metadataPath);
        int mapChapterIndex = explicitArgs.IndexOf("-map_chapters");
        Assert.IsGreaterThanOrEqualTo(0, metadataInput);
        Assert.IsGreaterThanOrEqualTo(0, mapChapterIndex);
        Assert.AreEqual("1", explicitArgs[mapChapterIndex + 1]);
        int metadataFormatIndex = explicitArgs.IndexOf("ffmetadata");
        Assert.IsGreaterThanOrEqualTo(1, metadataFormatIndex);
        Assert.AreEqual("-f", explicitArgs[metadataFormatIndex - 1]);
    }

    [TestMethod]
    public void TestDiscRipAudioExtractionArguments()
    {
        var discService = new DiscRipService();
        var disc = new DiscRipInfo
        {
            DiscLabel = "CONCERT_DVD",
            DiscType = DiscType.DVD
        };
        var title = new DiscTitleItem
        {
            TitleIndex = 1,
            Name = "Title 1",
            FfmpegInputPath = @"D:\VIDEO_TS\VTS_01_1.VOB"
        };
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Audio,
            Format = OutputAudioFormat.FLAC
        };

        var args = discService.BuildRipFfmpegArguments(disc, title, preset, @"C:\Out\concert.flac", DiscRipMode.AudioExtraction);
        CollectionAssert.Contains(args, "-vn");
        CollectionAssert.Contains(args, "-c:a");
        CollectionAssert.Contains(args, "flac");
    }

    [TestMethod]
    public void TestDiscRipEscapesPowerShellLiteralPaths()
    {
        Assert.AreEqual("D:\\Music\\O''Connor\\Album.iso", DiscRipService.EscapePowerShellLiteral("D:\\Music\\O'Connor\\Album.iso"));
    }

    [TestMethod]
    public void DiscIsoMountScript_HandlesAlreadyMountedImagesAndEscapedPaths()
    {
        string script = DiscRipService.BuildMountIsoScript("C:\\Media\\O'Connor\\movie.iso");

        StringAssert.Contains(script, "C:\\Media\\O''Connor\\movie.iso");
        StringAssert.Contains(script, "Get-DiskImage");
        StringAssert.Contains(script, "Mount-DiskImage");
        StringAssert.Contains(script, "$mountedHere");
        StringAssert.Contains(script, "$ProgressPreference = 'SilentlyContinue'");
        StringAssert.Contains(script, "Import-Module Storage");
    }

    [TestMethod]
    public void DiscIsoDriveParser_ExtractsLetterFromTaggedPowerShellOutput()
    {
        Assert.AreEqual("E", DiscRipService.ParseMountedDriveLetter("E|True\r\n"));
        Assert.AreEqual("Z", DiscRipService.ParseMountedDriveLetter("diagnostic\r\nz:|False"));
        Assert.IsNull(DiscRipService.ParseMountedDriveLetter("\r\nMount failed\r\n"));
    }

    [TestMethod]
    public void DiscIsoErrorParser_RemovesClixmlProgressAndKeepsReadableMessage()
    {
        const string clixml = "#< CLIXML\r\nThe parameter is incorrect. <Objs Version=\"1.1.0.1\"><Obj S=\"progress\"><AV>Preparing modules for first use.</AV></Obj></Objs>";

        string message = DiscRipService.ExtractPowerShellError(string.Empty, clixml, 1);

        Assert.AreEqual("The parameter is incorrect.", message);
        Assert.IsFalse(message.Contains("CLIXML", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(message.Contains("Preparing modules", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("Mount-DiskImage failed", DiscRipService.ExtractPowerShellError("__VTMC_ERROR__Mount-DiskImage failed", string.Empty, 1));
    }

    [TestMethod]
    public void DiscStructureFinder_FindsVideoTsWithinWrappedIsoFolder()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"VTMediaConvert_IsoLayout_{Guid.NewGuid():N}");
        string videoTs = Path.Combine(tempRoot, "DVD", "Disc 1", "VIDEO_TS");
        Directory.CreateDirectory(videoTs);
        try
        {
            string? found = DiscRipService.FindDirectory(tempRoot, "VIDEO_TS");
            Assert.AreEqual(videoTs, found);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void WatchFolderAcceptsReplacementAtSamePathAndExpiresOldFingerprint()
    {
        var cache = new WatchFolderService.ProcessingCache(TimeSpan.FromMinutes(30), 4);
        var first = new WatchFolderService.WatchedFileFingerprint(@"C:\Inbox\song.flac", 100, 10);
        var replacement = new WatchFolderService.WatchedFileFingerprint(@"C:\Inbox\song.flac", 200, 20);

        Assert.IsTrue(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch));
        Assert.IsFalse(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch.AddMinutes(1)));
        Assert.IsTrue(cache.TryMarkForProcessing(replacement, DateTimeOffset.UnixEpoch.AddMinutes(1)));
        Assert.IsTrue(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch.AddMinutes(31)));
    }

    [TestMethod]
    public void WatchFolderCacheRemainsBounded()
    {
        var cache = new WatchFolderService.ProcessingCache(TimeSpan.FromHours(1), 2);
        Assert.IsTrue(cache.TryMarkForProcessing(new(@"C:\Inbox\a.flac", 1, 1), DateTimeOffset.UnixEpoch));
        Assert.IsTrue(cache.TryMarkForProcessing(new(@"C:\Inbox\b.flac", 1, 1), DateTimeOffset.UnixEpoch));
        Assert.IsTrue(cache.TryMarkForProcessing(new(@"C:\Inbox\c.flac", 1, 1), DateTimeOffset.UnixEpoch));
        Assert.AreEqual(2, cache.Count);
    }

    [TestMethod]
    public async Task WatchFolderCoordinatorSerializesBurst()
    {
        int active = 0;
        int maxActive = 0;
        var calls = new List<string>();
        var sync = new object();
        var coordinator = new WatchFolderImportCoordinator(
            async (path, token) =>
            {
                int current = Interlocked.Increment(ref active);
                lock (sync)
                {
                    if (current > maxActive) maxActive = current;
                }
                await Task.Delay(15, token);
                lock (sync) calls.Add($"import:{path}");
                await Task.Delay(1, token);
                lock (sync) calls.Add("convert");
                Interlocked.Decrement(ref active);
            });

        await Task.WhenAll(coordinator.EnqueueAsync("a"), coordinator.EnqueueAsync("b"));

        Assert.AreEqual(1, maxActive);
        Assert.HasCount(4, calls);
        Assert.AreEqual(2, calls.Count(call => call == "convert"));
    }

    [TestMethod]
    public void PerformanceProfileProtectsLowMemoryAndGpuHosts()
    {
        Assert.AreEqual(1, PerformanceProfile.GetRecommendedWorkerCount(1, 32L * 1024 * 1024 * 1024));
        Assert.AreEqual(2, PerformanceProfile.GetRecommendedWorkerCount(8, 4L * 1024 * 1024 * 1024));
        Assert.AreEqual(2, PerformanceProfile.GetRecommendedWorkerCount(16, 32L * 1024 * 1024 * 1024, gpuAcceleration: true));
        Assert.AreEqual(4, PerformanceProfile.GetRecommendedWorkerCount(16, 32L * 1024 * 1024 * 1024));
    }

    [TestMethod]
    public void DiscRipFallsBackToCpuWhenGpuWasNotVerified()
    {
        var discService = new DiscRipService();
        var disc = new DiscRipInfo { DiscLabel = "Test" };
        var title = new DiscTitleItem { Name = "Title", FfmpegInputPath = "input.m2ts" };
        var preset = new ConversionPreset { UseGpuAcceleration = true, VideoCodec = OutputVideoCodec.HEVC_H265 };

        var args = discService.BuildRipFfmpegArguments(disc, title, preset, "output.mkv", DiscRipMode.Transcode, gpuAvailable: false);

        CollectionAssert.DoesNotContain(args, "hevc_nvenc");
        CollectionAssert.Contains(args, "libx265");
    }

    [TestMethod]
    public void VideoAndDiscRipUseSelectedVideoAudioQuality()
    {
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video,
            VideoBitrate = "8 Mbps (Web 1080p)",
            VideoAudioCodec = VideoAudioCodec.AC3,
            VideoAudioBitrate = "384k"
        };
        var discService = new DiscRipService();
        var title = new DiscTitleItem { Name = "Title", FfmpegInputPath = "input.m2ts" };
        var disc = new DiscRipInfo { DiscLabel = "Test" };

        var args = discService.BuildRipFfmpegArguments(disc, title, preset, "output.mkv", DiscRipMode.Transcode);

        CollectionAssert.Contains(args, "-b:v");
        CollectionAssert.Contains(args, "8M");
        CollectionAssert.Contains(args, "ac3");
        CollectionAssert.Contains(args, "384k");
    }

    [TestMethod]
    public void ImageConversionBuildsExpectedWebpQualityAndResizeArguments()
    {
        var args = ImageConversionService.BuildArguments(
            "input.png", "output.webp", ImageOutputFormat.WebP, ImageQuality.High, ImageResizePreset.Max1080);

        CollectionAssert.Contains(args, "-frames:v");
        CollectionAssert.Contains(args, "libwebp");
        CollectionAssert.Contains(args, "-q:v");
        CollectionAssert.Contains(args, "-vf");
        CollectionAssert.Contains(args, "output.webp");
    }

    [TestMethod]
    public void TestDiscRipCreateQueueItem()
    {
        var discService = new DiscRipService();
        var disc = new DiscRipInfo
        {
            DiscLabel = "TOP_GUN",
            DiscType = DiscType.Bluray
        };
        var title = new DiscTitleItem
        {
            TitleIndex = 1,
            Name = "Phim Chính",
            FfmpegInputPath = @"E:\BDMV\STREAM\00000.m2ts",
            Duration = TimeSpan.FromHours(2),
            Resolution = "1920x1080"
        };

        var queueItem = discService.CreateQueueItemFromDiscTitle(disc, title);
        Assert.AreEqual(MediaType.Video, queueItem.MediaType);
        Assert.IsNotNull(queueItem.SuggestedOutputBaseName);
        StringAssert.Contains(queueItem.SuggestedOutputBaseName, "TOP_GUN");
        Assert.AreEqual("1920x1080", queueItem.VideoResolutionFormatted);
        Assert.AreEqual(ConversionStatus.Ready, queueItem.Status);
    }

    [TestMethod]
    public void TestImageBuildArguments_LosslessAndStripExif()
    {
        var args = ImageConversionService.BuildArguments(
            "input.jpg", "output.webp", ImageOutputFormat.WebP, ImageQuality.Maximum, ImageResizePreset.Original,
            stripExif: true, isLossless: true);

        CollectionAssert.Contains(args, "-map_metadata");
        CollectionAssert.Contains(args, "-1");
        CollectionAssert.Contains(args, "-lossless");
        CollectionAssert.Contains(args, "1");
    }

    [TestMethod]
    public void TestAudioEditSegment_Calculations()
    {
        var seg = new AudioEditSegment
        {
            DisplayIndex = 1,
            FilePath = "track01.flac",
            FileName = "track01.flac",
            StartSeconds = 10,
            EndSeconds = 70,
            SourceDuration = TimeSpan.FromSeconds(120),
            FadeInSeconds = 2,
            FadeOutSeconds = 3
        };

        Assert.AreEqual(60, seg.DurationSeconds);
        Assert.AreEqual("01:00.000", seg.DurationFormatted);
        Assert.AreEqual("00:10.000", seg.StartFormatted);
        Assert.AreEqual("01:10.000", seg.EndFormatted);
    }

    private static void RequireSampleFile()
    {
        if (!File.Exists(_sampleFlac))
            Assert.Inconclusive("FFmpeg is required for this integration test but is unavailable.");
    }

    private static string GetFfmpegExecutable()
    {
        string bundledFfmpeg = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe");
        return File.Exists(bundledFfmpeg) ? bundledFfmpeg : "ffmpeg";
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public TestContext TestContext { get; set; } = null!;
}
