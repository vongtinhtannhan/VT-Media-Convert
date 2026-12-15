using System.Diagnostics;
using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using TargetSizePlan = VTMediaConvert.Services.FfmpegAudioConverterService.TargetSizePlan;

namespace VTMediaConvert.Tests;

/// <summary>Target file size, split by silence / denoise, command line.</summary>
[TestClass]
public sealed class WorkflowFeatureTests
{
    private static string Option(List<string> args, string name)
    {
        int index = args.IndexOf(name);
        Assert.IsGreaterThanOrEqualTo(0, index, $"Missing FFmpeg option {name}");
        return args[index + 1];
    }

    private static async Task RunFfmpeg(params string[] arguments)
    {
        var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, error);
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"VTMC_Workflow_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    // ---------- Target file size ----------

    [TestMethod]
    public void TargetBitrate_SubtractsAudioAndOverhead()
    {
        // 25 MB over 5 minutes with 128 kbps audio: 25e6*8*0.96/300/1000 = 640 kbps total -> 512 video.
        Assert.AreEqual(512, FfmpegAudioConverterService.CalculateTargetVideoKbps(25, TimeSpan.FromMinutes(5), "128k"));
        Assert.IsLessThan(512, FfmpegAudioConverterService.CalculateTargetVideoKbps(25, TimeSpan.FromMinutes(5), "128k",
            FfmpegAudioConverterService.GetTargetSizeOverhead("libvpx-vp9")));
    }

    [TestMethod]
    public void TargetBitrate_TooSmall_ExplainsMinimumSize()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            FfmpegAudioConverterService.CalculateTargetVideoKbps(1, TimeSpan.FromHours(1), "192k"));
        StringAssert.Contains(error.Message, "quá nhỏ");
        StringAssert.Contains(error.Message, "Cần ít nhất");
    }

    private static ConversionPreset VideoPreset(OutputVideoCodec codec) => new()
    {
        TargetMediaType = MediaType.Video, VideoCodec = codec, UseGpuAcceleration = false,
        Deinterlace = DeinterlaceMode.Off, UseTargetFileSize = true, TargetFileSizeMb = 10,
        VideoContainer = codec == OutputVideoCodec.VP9 ? VideoContainer.WebM : VideoContainer.MP4,
        VideoAudioCodec = codec == OutputVideoCodec.VP9 ? VideoAudioCodec.Opus : VideoAudioCodec.AAC
    };

    [TestMethod]
    public void TwoPass_FirstPassAnalysesVideoOnly()
    {
        var item = new AudioFileItem { FilePath = "in.mkv", Duration = TimeSpan.FromMinutes(1) };
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, VideoPreset(OutputVideoCodec.H264), "out.mp4", null,
            targetSize: new TargetSizePlan(900, 1, "vtmc2pass_x"));

        Assert.AreEqual("1", Option(args, "-pass"));
        Assert.AreEqual("vtmc2pass_x", Option(args, "-passlogfile"));
        Assert.AreEqual("900k", Option(args, "-b:v"));
        CollectionAssert.Contains(args, "-an");
        CollectionAssert.DoesNotContain(args, "-c:a");
        Assert.IsFalse(args.Any(a => a.StartsWith("0:a:", StringComparison.Ordinal)), "Pass 1 must not map audio");
        Assert.AreEqual("NUL", args[^1]);
    }

    [TestMethod]
    public void TwoPass_SecondPassWritesAudioAndOutput()
    {
        var item = new AudioFileItem { FilePath = "in.mkv", Duration = TimeSpan.FromMinutes(1) };
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, VideoPreset(OutputVideoCodec.H264), "out.mp4", null,
            targetSize: new TargetSizePlan(900, 2, "vtmc2pass_x"));

        Assert.AreEqual("2", Option(args, "-pass"));
        Assert.AreEqual("aac", Option(args, "-c:a"));
        Assert.AreEqual("out.mp4", args[^1]);
        CollectionAssert.DoesNotContain(args, "-crf");
    }

    [TestMethod]
    public void TwoPass_X265AndVp9UseTheirOwnPassOptions()
    {
        var item = new AudioFileItem { FilePath = "in.mkv", Duration = TimeSpan.FromMinutes(1) };
        var hevc = FfmpegAudioConverterService.BuildFfmpegArguments(item, VideoPreset(OutputVideoCodec.HEVC_H265), "out.mp4", null,
            targetSize: new TargetSizePlan(900, 2, "vtmc2pass_x"));
        Assert.AreEqual("pass=2:stats=vtmc2pass_x.log", Option(hevc, "-x265-params"));

        var vp9 = FfmpegAudioConverterService.BuildFfmpegArguments(item, VideoPreset(OutputVideoCodec.VP9), "out.webm", null,
            targetSize: new TargetSizePlan(900, 1, "vtmc2pass_x"));
        Assert.AreEqual("good", Option(vp9, "-deadline"));
        CollectionAssert.DoesNotContain(vp9, "-preset");
    }

    [TestMethod]
    public void SinglePassTarget_CapsPeaksForHardwareAndAv1()
    {
        Assert.IsFalse(FfmpegAudioConverterService.SupportsTwoPass("libsvtav1"));
        Assert.IsFalse(FfmpegAudioConverterService.SupportsTwoPass("h264_nvenc"));
        var item = new AudioFileItem { FilePath = "in.mkv", Duration = TimeSpan.FromMinutes(1) };
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, VideoPreset(OutputVideoCodec.AV1), "out.mp4", null,
            targetSize: new TargetSizePlan(900, 0, "vtmc2pass_x"));
        Assert.AreEqual("900k", Option(args, "-maxrate"));
        Assert.AreEqual("1800k", Option(args, "-bufsize"));
        CollectionAssert.DoesNotContain(args, "-pass");
    }

    [TestMethod]
    public async Task TwoPass_RealEncodeStaysUnderTargetSize()
    {
        string dir = NewTempDirectory();
        try
        {
            string source = Path.Combine(dir, "source.mp4");
            await RunFfmpeg("-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=20",
                "-f", "lavfi", "-i", "sine=f=300:d=20", "-c:v", "libx264", "-crf", "10", "-preset", "ultrafast", "-c:a", "aac", source);
            var item = new AudioFileItem { FilePath = source, FileName = "source.mp4", MediaType = MediaType.Video, Duration = TimeSpan.FromSeconds(20), SuggestedOutputBaseName = "Small" };
            var preset = VideoPreset(OutputVideoCodec.H264);
            preset.TargetFileSizeMb = 1;
            preset.VideoAudioBitrate = "64k";
            var reports = new List<double>();

            bool ok = await new FfmpegAudioConverterService().ConvertAsync(item, preset, dir, CancellationToken.None,
                new Progress<ConversionProgressInfo>(p => reports.Add(p.Percentage)));

            Assert.IsTrue(ok, item.ErrorMessage);
            long size = new FileInfo(item.OutputFilePath!).Length;
            Assert.IsLessThanOrEqualTo(1_000_000L, size, $"Output is {size} bytes");
            Assert.IsGreaterThan(600_000L, size, "Bitrate should use most of the budget");
            Assert.IsFalse(Directory.Exists(FfmpegAudioConverterService.TwoPassDirectory) &&
                Directory.EnumerateFiles(FfmpegAudioConverterService.TwoPassDirectory, "vtmc2pass_*").Any(f => File.GetLastWriteTimeUtc(f) > DateTime.UtcNow.AddMinutes(-2)),
                "Pass log files must be cleaned up");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---------- Split by silence / denoise ----------

    [TestMethod]
    public void Silences_ParseIncludingSilenceRunningToTheEnd()
    {
        string stderr = "[silencedetect @ 1] silence_start: 0\n[silencedetect @ 1] silence_end: 1.5 | silence_duration: 1.5\n" +
                        "[silencedetect @ 1] silence_start: 180.2\n[silencedetect @ 1] silence_end: 183.9 | silence_duration: 3.7\n" +
                        "[silencedetect @ 1] silence_start: 400\n";
        var silences = AudioEditService.ParseSilences(stderr, 405);
        CollectionAssert.AreEqual(new[] { (0d, 1.5d), (180.2d, 183.9d), (400d, 405d) }, silences.ToArray());
    }

    [TestMethod]
    public void Tracks_DropLeadingTrailingSilenceAndMergeShortParts()
    {
        var silences = new List<(double, double)> { (0, 1.5), (180, 183), (190, 193), (400, 405) };
        var tracks = AudioEditService.BuildTracksFromSilences(silences, 405, minTrackSeconds: 30);
        // 183-190 (7 s) is shorter than 30 s: merged into the first song.
        CollectionAssert.AreEqual(new[] { (1.5d, 190d), (193d, 400d) }, tracks.ToArray());
    }

    [TestMethod]
    public void NoiseReduction_MapsLevelsToAfftdn()
    {
        Assert.IsNull(AudioEditService.GetNoiseReductionFilter(NoiseReductionLevel.Off));
        StringAssert.StartsWith(AudioEditService.GetNoiseReductionFilter(NoiseReductionLevel.Light), "afftdn=");
        StringAssert.Contains(AudioEditService.GetNoiseReductionFilter(NoiseReductionLevel.Strong), "tn=1");
    }

    [TestMethod]
    public async Task SplitBySilence_RealFileProducesOneFilePerSong()
    {
        string dir = NewTempDirectory();
        try
        {
            string tape = Path.Combine(dir, "tape.wav");
            await RunFfmpeg("-y", "-hide_banner", "-loglevel", "error",
                "-f", "lavfi", "-i", "sine=f=440:d=12", "-f", "lavfi", "-i", "anullsrc=r=44100:cl=mono:d=3", "-f", "lavfi", "-i", "sine=f=660:d=10",
                "-filter_complex", "[0][1][2]concat=n=3:v=0:a=1", "-ar", "44100", tape);

            var outputs = await new AudioEditService().SplitBySilenceAsync(tape, 25,
                new AudioEditService.SilenceSplitOptions(-40, 2, 5), OutputAudioFormat.FLAC, "320k", dir,
                NoiseReductionLevel.Light, CancellationToken.None);

            Assert.HasCount(2, outputs);
            StringAssert.EndsWith(outputs[0], "tape - 01.flac");
            var first = await FfprobeService.ProbeAsync(outputs[0]);
            var second = await FfprobeService.ProbeAsync(outputs[1]);
            Assert.AreEqual(12, first!.Duration.TotalSeconds, 0.3);
            Assert.AreEqual(10, second!.Duration.TotalSeconds, 0.3);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---------- Command line ----------

    [TestMethod]
    public void CommandLine_ParsesPathsFlagsAndMissingFiles()
    {
        string dir = NewTempDirectory();
        try
        {
            string song = Path.Combine(dir, "song.flac");
            File.WriteAllBytes(song, [1]);
            var options = CommandLineOptions.Parse(["--start", "song.flac", "\"" + dir + "\"", "missing.mp3", "--unknown", "song.flac"], dir);

            Assert.IsTrue(options.StartConversion);
            CollectionAssert.AreEqual(new[] { song, dir }, options.Paths.ToArray());
            CollectionAssert.AreEqual(new[] { "missing.mp3" }, options.MissingPaths.ToArray());
            Assert.IsTrue(options.HasWork);
            Assert.IsTrue(CommandLineOptions.Parse(["/?"]).ShowHelp);
            Assert.IsFalse(CommandLineOptions.Parse([]).HasWork);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void CommandLine_SerializeRoundTripKeepsWorkingDirectoryForRelativePaths()
    {
        string dir = NewTempDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "a b.mp3"), [1]);
            string payload = CommandLineOptions.Serialize(["a b.mp3", "--start"], dir);
            var options = CommandLineOptions.Deserialize(payload);
            CollectionAssert.AreEqual(new[] { Path.Combine(dir, "a b.mp3") }, options.Paths.ToArray());
            Assert.IsTrue(options.StartConversion);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
