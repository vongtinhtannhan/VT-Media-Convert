using System.Diagnostics;
using System.Globalization;
using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ConversionBugFixTests
{
    [TestMethod]
    public void QueueRemuxCopiesVideoAndAudioWithoutEncodingOptions()
    {
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(
            new AudioFileItem { FilePath = "disc.m2ts", SelectedAudioStreamIndex = 1, SelectedSubtitleStreamIndex = 2 },
            new ConversionPreset { TargetMediaType = MediaType.Video, IsStreamCopy = true, VideoContainer = VideoContainer.MKV, VideoResolution = VideoResolution.Res_720p },
            "remux.mkv", null, chapterMetadataPath: "chapters.ffmeta");
        Assert.AreEqual("copy", Option(args, "-c:v"));
        Assert.AreEqual("copy", Option(args, "-c:a"));
        Assert.AreEqual("copy", Option(args, "-c:s"));
        CollectionAssert.Contains(args, "0:a:1");
        CollectionAssert.Contains(args, "0:s:2");
        Assert.AreEqual("1", Option(args, "-map_chapters"));
        CollectionAssert.DoesNotContain(args, "-vf");
        CollectionAssert.DoesNotContain(args, "-crf");
        CollectionAssert.DoesNotContain(args, "-b:a");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AudioExtractionUsesItemTrackBeforePresetIncludingCopy(bool copy)
    {
        var item = new AudioFileItem { FilePath = "multi.mkv", SelectedAudioStreamIndex = 2 };
        var preset = new ConversionPreset { AudioStreamIndex = 1, IsStreamCopy = copy };
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.m4a", null);
        Assert.AreEqual("0:a:2", Option(args, "-map"));
        item.SelectedAudioStreamIndex = null;
        args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.m4a", null);
        Assert.AreEqual("0:a:1", Option(args, "-map"));
    }

    [TestMethod]
    public void LoudnessParserAcceptsFfmpegStringsAndRejectsSilenceAndMissingMetrics()
    {
        const string json = """
            progress before JSON
            {"input_i":"-21.75", "input_tp":"-18.06", "input_lra":"0.00", "input_thresh":"-31.75", "target_offset":"-0.05"}
            progress after JSON
            """;
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
            var result = FfmpegAudioConverterService.ParseLoudnessMeasurement(json);
            Assert.IsNotNull(result);
            Assert.AreEqual(-21.75, result.InputI);
            Assert.AreEqual(-0.05, result.Offset);
            Assert.IsNull(FfmpegAudioConverterService.ParseLoudnessMeasurement(json.Replace("-21.75", "-inf")));
            Assert.IsNull(FfmpegAudioConverterService.ParseLoudnessMeasurement("{\"input_i\":-21.75}"));
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    [TestMethod]
    public void LoudnessPassesUseSameTrackSegmentAndPreprocessing()
    {
        var item = new AudioFileItem { FilePath = "input.dsf", SelectedAudioStreamIndex = 1, SegmentStart = TimeSpan.FromSeconds(3), SegmentEnd = TimeSpan.FromSeconds(5) };
        var preset = new ConversionPreset { NormalizeLoudness = true, UseDualPassLoudness = true, Resampling = ResampleQuality.Studio_48k };
        var first = FfmpegAudioConverterService.BuildLoudnessMeasurementArguments(item, preset);
        Assert.AreEqual("0:a:1", Option(first, "-map"));
        Assert.AreEqual("3", Option(first, "-ss"));
        Assert.AreEqual("2", Option(first, "-t"));
        // Both passes measure/normalize the same preprocessed signal; resampling happens after loudnorm.
        StringAssert.Contains(Option(first, "-af"), "volume=6dB,lowpass=f=50000,loudnorm=");
        StringAssert.Contains(Option(first, "-af"), "print_format=json");
        Assert.IsFalse(Option(first, "-af")!.Contains("aresample", StringComparison.Ordinal));
        var second = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.flac",
            new FfmpegAudioConverterService.LoudnormMeasurement { InputI = -21.75, InputTp = -18.06, InputLra = 0, InputThresh = -31.75, Offset = -0.05 });
        StringAssert.Contains(Option(second, "-af"), "volume=6dB,lowpass=f=50000,loudnorm=");
        StringAssert.Contains(Option(second, "-af"), "measured_I=-21.75");
        StringAssert.Contains(Option(second, "-af"), "print_format=summary,aresample=48000");
        Assert.AreEqual(Option(first, "-map"), Option(second, "-map"));
        Assert.AreEqual(Option(first, "-ss"), Option(second, "-ss"));
        Assert.AreEqual(Option(first, "-t"), Option(second, "-t"));
    }

    [TestMethod]
    public void NestedReservationsRetainDirectoryOnCollisionAndRejectEscapingRoot()
    {
        using var temp = new FixtureDirectory();
        string relative = Path.Combine("Artist", "Album", "song.flac");
        string first = PathExtensions.GetUniqueFilePath(temp.Path, relative);
        string? second = null;
        try
        {
            second = PathExtensions.GetUniqueFilePath(temp.Path, relative);
            Assert.AreEqual(System.IO.Path.GetDirectoryName(first), System.IO.Path.GetDirectoryName(second));
            Assert.AreNotEqual(first, second);
            Assert.Throws<ArgumentException>(() => PathExtensions.GetUniqueFilePath(temp.Path, "../outside.flac"));
            Assert.Throws<ArgumentException>(() => PathExtensions.GetUniqueFilePath(temp.Path, first));
        }
        finally
        {
            PathExtensions.ReleaseReservedFilePath(first);
            if (second is not null) PathExtensions.ReleaseReservedFilePath(second);
        }
    }

    [TestMethod]
    [DataRow("pcm_s16le", 16)]
    [DataRow("pcm_s24le", 24)]
    [DataRow("pcm_s32le", 32)]
    [DataRow("pcm_f32le", 32)]
    public async Task OriginalWavAndTrimPreserveSourcePrecision(string codec, int bits)
    {
        using var temp = new FixtureDirectory();
        string source = System.IO.Path.Combine(temp.Path, "source.wav");
        await RunFfmpeg(["-y", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=96000:duration=1", "-c:a", codec, source]);
        var converter = new FfmpegAudioConverterService();
        var item = new AudioFileItem { FilePath = source, FileName = "source.wav", Duration = TimeSpan.FromSeconds(1), BitsPerSample = bits, SampleRate = 96000, Channels = 1, SuggestedOutputBaseName = "Original" };
        Assert.IsTrue(await converter.ConvertAsync(item, new ConversionPreset { Format = OutputAudioFormat.WAV, BitDepth = BitDepthOption.Original }, temp.Path, CancellationToken.None), item.ErrorMessage);
        var converted = await FfprobeService.ProbeAsync(item.OutputFilePath!);
        Assert.IsNotNull(converted);
        Assert.AreEqual(codec, converted.AudioCodec);
        Assert.AreEqual(bits, converted.BitsPerSample);
        string trimmed = await new AudioEditService().TrimAsync(source, 0.1, 0.6, 0, 0, OutputAudioFormat.WAV, "320k", temp.Path, CancellationToken.None);
        var trimProbe = await FfprobeService.ProbeAsync(trimmed);
        Assert.IsNotNull(trimProbe);
        Assert.AreEqual(codec, trimProbe.AudioCodec);
        Assert.AreEqual(bits, trimProbe.BitsPerSample);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MetadataPreferenceAndNestedOutputWorkWithRealConversion(bool preserve)
    {
        using var temp = new FixtureDirectory();
        string source = System.IO.Path.Combine(temp.Path, "tagged.wav");
        await RunFfmpeg(["-y", "-f", "lavfi", "-i", "sine=duration=1", "-metadata", "title=FreshFixMarker", "-c:a", "pcm_s24le", source]);
        var item = new AudioFileItem { FilePath = source, FileName = "tagged.wav", Duration = TimeSpan.FromSeconds(1), SuggestedOutputBaseName = "Artist/Album/Track" };
        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item,
            new ConversionPreset { Format = OutputAudioFormat.FLAC, PreserveMetadata = preserve }, temp.Path, CancellationToken.None), item.ErrorMessage);
        Assert.AreEqual(System.IO.Path.Combine(temp.Path, "Artist", "Album"), System.IO.Path.GetDirectoryName(item.OutputFilePath));
        using var tags = TagLib.File.Create(item.OutputFilePath!);
        Assert.AreEqual(preserve ? "FreshFixMarker" : null, tags.Tag.Title);
    }

    [TestMethod]
    public async Task ActualRemuxRetainsSourceVideoAndAudioCodecs()
    {
        using var temp = new FixtureDirectory();
        string source = System.IO.Path.Combine(temp.Path, "source.mkv");
        await RunFfmpeg(["-y", "-f", "lavfi", "-i", "color=size=64x64:duration=1:rate=10", "-f", "lavfi", "-i", "sine=duration=1", "-c:v", "mpeg4", "-c:a", "pcm_s24le", source]);
        var item = new AudioFileItem { FilePath = source, FileName = "source.mkv", MediaType = MediaType.Video, Duration = TimeSpan.FromSeconds(1), SuggestedOutputBaseName = "Remux" };
        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item,
            new ConversionPreset { TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV, IsStreamCopy = true }, temp.Path, CancellationToken.None), item.ErrorMessage);
        var result = await FfprobeService.ProbeAsync(item.OutputFilePath!);
        Assert.IsNotNull(result);
        Assert.AreEqual("mpeg4", result.VideoCodec);
        Assert.AreEqual("pcm_s24le", result.AudioCodec);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RealAudioExtractionContainsTheSelectedTrack(bool copy)
    {
        using var temp = new FixtureDirectory();
        string source = System.IO.Path.Combine(temp.Path, "multi.mka");
        await RunFfmpeg(["-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-f", "lavfi", "-i", "sine=frequency=880:duration=1", "-map", "0:a", "-map", "1:a", "-c:a", "flac", source]);
        var item = new AudioFileItem { FilePath = source, FileName = "multi.mka", Duration = TimeSpan.FromSeconds(1), SelectedAudioStreamIndex = 1, SuggestedOutputBaseName = "Track2" };
        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item,
            new ConversionPreset { Format = OutputAudioFormat.FLAC, AudioStreamIndex = 0, IsStreamCopy = copy }, temp.Path, CancellationToken.None), item.ErrorMessage);
        string expected = System.IO.Path.Combine(temp.Path, "expected.sha");
        string actual = System.IO.Path.Combine(temp.Path, "actual.sha");
        await RunFfmpeg(["-y", "-i", source, "-map", "0:a:1", "-c:a", "pcm_s16le", "-f", "hash", expected]);
        await RunFfmpeg(["-y", "-i", item.OutputFilePath!, "-map", "0:a:0", "-c:a", "pcm_s16le", "-f", "hash", actual]);
        Assert.AreEqual(File.ReadAllText(expected), File.ReadAllText(actual));
    }

    [TestMethod]
    public async Task RealLoudnessMeasurementReadsSelectedTrackAndFeedsSecondPass()
    {
        using var temp = new FixtureDirectory();
        string source = System.IO.Path.Combine(temp.Path, "loudness.mka");
        await RunFfmpeg(["-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=2,volume=0.001", "-f", "lavfi", "-i", "sine=frequency=880:duration=2", "-map", "0:a", "-map", "1:a", "-c:a", "flac", source]);
        var item = new AudioFileItem { FilePath = source, SelectedAudioStreamIndex = 1, SegmentStart = TimeSpan.FromSeconds(0.5), SegmentEnd = TimeSpan.FromSeconds(1.5) };
        var preset = new ConversionPreset { Format = OutputAudioFormat.FLAC, NormalizeLoudness = true, UseDualPassLoudness = true };
        string log = await RunFfmpeg(FfmpegAudioConverterService.BuildLoudnessMeasurementArguments(item, preset));
        var measurement = FfmpegAudioConverterService.ParseLoudnessMeasurement(log);
        Assert.IsNotNull(measurement);
        Assert.IsGreaterThan(-30d, measurement.InputI, "The selected second track is loud; measuring the first would give roughly -80 LUFS.");
        var second = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, System.IO.Path.Combine(temp.Path, "normalized.flac"), measurement);
        await RunFfmpeg(second);
        StringAssert.Contains(Option(second, "-af"), "measured_I=");
    }

    private static string Option(List<string> args, string name)
    {
        int index = args.IndexOf(name);
        Assert.IsGreaterThanOrEqualTo(0, index, $"Missing FFmpeg option {name}");
        return args[index + 1];
    }

    private static async Task<string> RunFfmpeg(IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var registration = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        string error = await errorTask;
        Assert.AreEqual(0, process.ExitCode, error);
        return error;
    }

    private sealed class FixtureDirectory : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VTMC-Fixes-" + Guid.NewGuid().ToString("N"));
        internal FixtureDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
