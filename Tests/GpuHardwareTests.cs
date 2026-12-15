using System.Diagnostics;
using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

/// <summary>Regression tests for hardware (AMF/NVENC/QSV) encoding: colour handling, quality scale and CPU fallback.</summary>
[TestClass]
public sealed class GpuHardwareTests
{
    private static readonly GpuHardwareCapabilities AmdCaps = new()
    {
        HasHardwareEncoder = true, Brand = GpuBrand.Amd,
        H264Encoder = "h264_amf", HevcEncoder = "hevc_amf", Av1Encoder = "av1_amf"
    };

    private static string Option(List<string> args, string name)
    {
        int index = args.IndexOf(name);
        Assert.IsGreaterThanOrEqualTo(0, index, $"Missing FFmpeg option {name}");
        return args[index + 1];
    }

    private static List<string> AmdArguments(OutputVideoCodec codec, MediaProbeResult? probe = null, int height = 1080,
        bool toneMapHdr = false)
    {
        var item = new AudioFileItem { FilePath = "in.mkv", VideoHeight = height };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoCodec = codec, UseGpuAcceleration = true, VideoCrf = 23 };
        return FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.mp4", null, AmdCaps,
            toneMapHdr: toneMapHdr, colorSource: probe);
    }

    [TestMethod]
    public void Amf_UntaggedHdSource_GetsExplicitBt709Tags()
    {
        var args = AmdArguments(OutputVideoCodec.H264);

        Assert.AreEqual("bt709", Option(args, "-colorspace"));
        Assert.AreEqual("bt709", Option(args, "-color_primaries"));
        Assert.AreEqual("bt709", Option(args, "-color_trc"));
        Assert.AreEqual("tv", Option(args, "-color_range"));
    }

    [TestMethod]
    public void Amf_UntaggedSdSource_GetsBt601Tags()
    {
        var args = AmdArguments(OutputVideoCodec.H264, height: 480);

        Assert.AreEqual("smpte170m", Option(args, "-colorspace"));
        Assert.AreEqual("smpte170m", Option(args, "-color_primaries"));
        Assert.AreEqual("smpte170m", Option(args, "-color_trc"));
    }

    [TestMethod]
    public void Amf_TaggedSource_TagsAreMirroredNotOverridden()
    {
        var probe = new MediaProbeResult
        {
            Height = 1080, ColorSpace = "bt2020nc", ColorPrimaries = "bt2020", ColorTransfer = "smpte2084", ColorRange = "pc"
        };

        string[] tags = FfmpegAudioConverterService.BuildAmfColorArguments(probe, 1080);

        CollectionAssert.AreEqual(new[]
        {
            "-colorspace", "bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-color_range", "pc"
        }, tags);
    }

    [TestMethod]
    public void Amf_PartlyTaggedSource_FillsGapsAndRejectsUnknownNames()
    {
        // Matrix missing: derived from the primaries. Transfer is garbage: falls back to the resolution default.
        var probe = new MediaProbeResult { Height = 576, ColorPrimaries = "bt470bg", ColorTransfer = "not-a-transfer", ColorSpace = "unknown" };

        string[] tags = FfmpegAudioConverterService.BuildAmfColorArguments(probe, 0);

        CollectionAssert.AreEqual(new[]
        {
            "-colorspace", "bt470bg", "-color_primaries", "bt470bg", "-color_trc", "smpte170m", "-color_range", "tv"
        }, tags);
    }

    [TestMethod]
    public void Amf_ToneMappedHdr_DoesNotDuplicateColourTags()
    {
        var args = AmdArguments(OutputVideoCodec.H264, toneMapHdr: true);

        Assert.AreEqual(1, args.Count(a => a == "-colorspace"));
        Assert.AreEqual("bt709", Option(args, "-colorspace"));
    }

    [TestMethod]
    public void SoftwareAndNvencEncoders_GetNoAmfColourTags()
    {
        var item = new AudioFileItem { FilePath = "in.mkv" };
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoCodec = OutputVideoCodec.H264, UseGpuAcceleration = false };

        var args = FfmpegAudioConverterService.BuildFfmpegArguments(item, preset, "out.mp4", null);

        CollectionAssert.DoesNotContain(args, "-colorspace");
    }

    [TestMethod]
    [DataRow("h264_amf", 23, 30)]
    [DataRow("hevc_amf", 23, 28)]
    [DataRow("h264_amf", 50, 51)]
    [DataRow("h264_amf", 0, 7)]
    [DataRow("av1_amf", 23, 23)]
    public void MapCrfToAmfQp_UsesMeasuredOffsets(string encoder, int crf, int expectedQp) =>
        Assert.AreEqual(expectedQp, FfmpegAudioConverterService.MapCrfToAmfQp(encoder, crf));

    [TestMethod]
    public void Amf_ConstantQuality_UsesMappedQpNotRawCrf()
    {
        var h264 = AmdArguments(OutputVideoCodec.H264);
        var hevc = AmdArguments(OutputVideoCodec.HEVC_H265);

        Assert.AreEqual("30", Option(h264, "-qp_p"));
        Assert.AreEqual("30", Option(h264, "-qp_i"));
        Assert.AreEqual("28", Option(hevc, "-qp_p"));
    }

    [TestMethod]
    public void DiscRip_Amf_UsesTagsForDiscTypeAndMappedQp()
    {
        var preset = new ConversionPreset { TargetMediaType = MediaType.Video, VideoCodec = OutputVideoCodec.H264, UseGpuAcceleration = true, VideoCrf = 23 };
        var title = new DiscTitleItem { TitleIndex = 1, FfmpegInputPath = @"D:\VIDEO_TS\VTS_01_1.VOB", StreamFiles = [@"D:\VIDEO_TS\VTS_01_1.VOB"] };

        var dvd = new DiscRipService().BuildRipFfmpegArguments(new DiscRipInfo { DiscType = DiscType.DVD }, title, preset, @"C:\Out\t.mkv", DiscRipMode.Transcode, AmdCaps);
        var bluray = new DiscRipService().BuildRipFfmpegArguments(new DiscRipInfo { DiscType = DiscType.Bluray }, title, preset, @"C:\Out\t.mkv", DiscRipMode.Transcode, AmdCaps);

        Assert.AreEqual("smpte170m", Option(dvd, "-colorspace"));
        Assert.AreEqual("bt709", Option(bluray, "-colorspace"));
        Assert.AreEqual("30", Option(dvd, "-qp_p"));
    }

    [TestMethod]
    [DataRow("h264_amf", true)]
    [DataRow("hevc_nvenc", true)]
    [DataRow("h264_qsv", true)]
    [DataRow("libx264", false)]
    [DataRow("copy", false)]
    [DataRow("", false)]
    public void IsHardwareEncoder_RecognisesGpuEncoders(string encoder, bool expected) =>
        Assert.AreEqual(expected, FfmpegAudioConverterService.IsHardwareEncoder(encoder));

    [TestMethod]
    [DataRow("No such file or directory", true)]
    [DataRow("Permission denied", true)]
    [DataRow("No space left on device", true)]
    [DataRow("Cannot load nvcuda.dll", false)]
    [DataRow("Error while opening encoder", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void IsNonEncoderFailure_DoesNotBlameTheGpuForFileErrors(string? error, bool expected) =>
        Assert.AreEqual(expected, FfmpegAudioConverterService.IsNonEncoderFailure(error));

    // ---- Real conversions -------------------------------------------------------------------------------------

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"VTMC_Gpu_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task RunFfmpeg(params string[] args)
    {
        var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-y", "-hide_banner", "-loglevel", "error" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, error);
    }

    private static async Task<string> CreateVideoAsync(string directory)
    {
        string source = Path.Combine(directory, "source.mkv");
        await RunFfmpeg("-f", "lavfi", "-i", "testsrc2=size=128x96:duration=1:rate=10", "-f", "lavfi", "-i", "sine=duration=1",
            "-c:v", "mpeg4", "-c:a", "aac", "-shortest", source);
        return source;
    }

    private static ConversionPreset GpuPreset() => new()
    {
        TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV, VideoCodec = OutputVideoCodec.H264, UseGpuAcceleration = true
    };

    // "nvenc" in the name makes it a hardware encoder for the app, but FFmpeg rejects it on every machine:
    // a deterministic stand-in for a driver reset / unavailable GPU.
    private static GpuHardwareCapabilities BrokenGpu() => new()
    {
        HasHardwareEncoder = true, Brand = GpuBrand.Nvidia, H264Encoder = "h264_nvenc_unavailable",
        HevcEncoder = "libx265", Av1Encoder = "libsvtav1"
    };

    [TestMethod]
    public async Task Convert_WhenHardwareEncoderFails_RetriesOnCpuAndDisablesGpu()
    {
        string temp = NewTempDirectory();
        try
        {
            string source = await CreateVideoAsync(temp);
            var item = new AudioFileItem { FilePath = source, FileName = "source.mkv", MediaType = MediaType.Video, Duration = TimeSpan.FromSeconds(1), SuggestedOutputBaseName = "Out" };
            var converter = new FfmpegAudioConverterService { GpuCapabilities = BrokenGpu() };
            var notifications = new List<string>();
            converter.HardwareEncodingDisabled += notifications.Add;

            bool success = await converter.ConvertAsync(item, GpuPreset(), temp, CancellationToken.None);

            Assert.IsTrue(success, item.ErrorMessage);
            Assert.AreEqual(ConversionStatus.Completed, item.Status);
            var probe = await FfprobeService.ProbeAsync(item.OutputFilePath!);
            Assert.AreEqual("h264", probe?.VideoCodec);
            Assert.IsFalse(converter.GpuCapabilities!.HasHardwareEncoder, "GPU must be switched off for later files");
            Assert.HasCount(1, notifications);
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    [TestMethod]
    public async Task Convert_AfterGpuWasDisabled_GoesStraightToCpuWithoutFailingFirst()
    {
        string temp = NewTempDirectory();
        try
        {
            string source = await CreateVideoAsync(temp);
            var converter = new FfmpegAudioConverterService { GpuCapabilities = BrokenGpu() };
            var first = new AudioFileItem { FilePath = source, FileName = "source.mkv", MediaType = MediaType.Video, Duration = TimeSpan.FromSeconds(1), SuggestedOutputBaseName = "A" };
            Assert.IsTrue(await converter.ConvertAsync(first, GpuPreset(), temp, CancellationToken.None), first.ErrorMessage);
            int disabledEvents = 0;
            converter.HardwareEncodingDisabled += _ => disabledEvents++;

            var second = new AudioFileItem { FilePath = source, FileName = "source.mkv", MediaType = MediaType.Video, Duration = TimeSpan.FromSeconds(1), SuggestedOutputBaseName = "B" };
            Assert.IsTrue(await converter.ConvertAsync(second, GpuPreset(), temp, CancellationToken.None), second.ErrorMessage);

            Assert.AreEqual(0, disabledEvents, "no second fallback: the GPU is already off");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    [TestMethod]
    public async Task Convert_MissingSource_DoesNotBlameOrDisableTheGpu()
    {
        string temp = NewTempDirectory();
        try
        {
            var item = new AudioFileItem { FilePath = Path.Combine(temp, "missing.mkv"), FileName = "missing.mkv", MediaType = MediaType.Video, Duration = TimeSpan.FromSeconds(1), SuggestedOutputBaseName = "Out" };
            var converter = new FfmpegAudioConverterService { GpuCapabilities = BrokenGpu() };

            bool success = await converter.ConvertAsync(item, GpuPreset(), temp, CancellationToken.None);

            Assert.IsFalse(success);
            Assert.AreEqual(ConversionStatus.Failed, item.Status);
            Assert.IsTrue(converter.GpuCapabilities!.HasHardwareEncoder, "a file error says nothing about the GPU");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    [TestMethod]
    public async Task Probe_ReportsColourMatrixAndRangeOfTaggedVideo()
    {
        string temp = NewTempDirectory();
        try
        {
            string plain = await CreateVideoAsync(temp);
            string tagged = Path.Combine(temp, "tagged.mkv");
            await RunFfmpeg("-i", plain, "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv", tagged);

            var probe = await FfprobeService.ProbeAsync(tagged);

            Assert.IsNotNull(probe);
            Assert.AreEqual("bt709", probe.ColorSpace);
            Assert.AreEqual("tv", probe.ColorRange);
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }
}
