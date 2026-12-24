using VTMediaConvert.Models;
using VTMediaConvert.Services;
using CropRect = VTMediaConvert.Services.FfmpegAudioConverterService.CropRect;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class DeinterlaceCropTests
{
    private static string Option(List<string> args, string name)
    {
        int index = args.IndexOf(name);
        Assert.IsGreaterThanOrEqualTo(0, index, $"Missing FFmpeg option {name}");
        return args[index + 1];
    }

    private static ConversionPreset VideoPreset(DeinterlaceMode mode, VideoResolution resolution = VideoResolution.Original) => new()
    {
        TargetMediaType = MediaType.Video, VideoCodec = OutputVideoCodec.H264, UseGpuAcceleration = false,
        Deinterlace = mode, VideoResolution = resolution
    };

    [TestMethod]
    public void DefaultPreset_UsesAutoDeinterlaceThatOnlyTouchesInterlacedFrames()
    {
        Assert.AreEqual(DeinterlaceMode.Auto, new ConversionPreset().Deinterlace);
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "in.vob" }, VideoPreset(DeinterlaceMode.Auto), "out.mp4", null);
        StringAssert.Contains(Option(args, "-vf"), "bwdif=mode=send_frame:parity=auto:deint=interlaced");
    }

    [TestMethod]
    public void AlwaysAndOff_MapToExpectedFilters()
    {
        var always = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "in.ts" }, VideoPreset(DeinterlaceMode.Always), "out.mp4", null);
        StringAssert.Contains(Option(always, "-vf"), "deint=all");

        var off = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "in.ts" }, VideoPreset(DeinterlaceMode.Off), "out.mp4", null);
        CollectionAssert.DoesNotContain(off, "-vf");
    }

    [TestMethod]
    public void StreamCopy_NeverAddsVideoFilters()
    {
        var preset = VideoPreset(DeinterlaceMode.Always);
        preset.IsStreamCopy = true;
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "in.ts" }, preset, "out.mkv", null, cropFilter: "crop=1920:800:0:140");
        CollectionAssert.DoesNotContain(args, "-vf");
    }

    [TestMethod]
    public void FilterOrder_IsDeinterlaceThenCropThenScaleIntoBox()
    {
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "in.mkv" },
            VideoPreset(DeinterlaceMode.Auto, VideoResolution.Res_720p), "out.mp4", null, cropFilter: "crop=1920:800:0:140");
        Assert.AreEqual(
            "bwdif=mode=send_frame:parity=auto:deint=interlaced,crop=1920:800:0:140,scale=w='min(iw,if(gte(iw,ih),1280,720))':h='min(ih,if(gte(iw,ih),720,1280))':force_original_aspect_ratio=decrease:force_divisible_by=2",
            Option(args, "-vf"));
    }

    [TestMethod]
    public void NoCrop_LimitsTheShorterSide()
    {
        var args = FfmpegAudioConverterService.BuildFfmpegArguments(new AudioFileItem { FilePath = "in.mkv" },
            VideoPreset(DeinterlaceMode.Off, VideoResolution.Res_1080p), "out.mp4", null);
        Assert.AreEqual("scale=w='if(gte(iw,ih),-2,trunc(min(1080,min(iw,ih))/2)*2)':h='if(gte(iw,ih),trunc(min(1080,min(iw,ih))/2)*2,-2)'", Option(args, "-vf"));
    }

    [TestMethod]
    public void ParseCropDetect_TakesLastValidSuggestion()
    {
        string stderr = "[Parsed_cropdetect_0 @ 1] x1:0 x2:1919 y1:0 y2:1079 w:1920 h:1080 x:0 y:0 pts:1 t:0.04 crop=1920:1080:0:0\n" +
                        "[Parsed_cropdetect_0 @ 1] x1:0 x2:1919 y1:140 y2:939 w:1920 h:800 x:0 y:140 pts:2 t:0.08 crop=1920:800:0:140\n" +
                        "[Parsed_cropdetect_0 @ 1] crop=-1904:-1072:1912:1076\n";
        Assert.AreEqual(new CropRect(1920, 800, 0, 140), FfmpegAudioConverterService.ParseCropDetect(stderr));
    }

    [TestMethod]
    public void CombineCropSamples_UsesUnionSoDarkScenesDoNotOverCrop()
    {
        var samples = new[] { new CropRect(1920, 800, 0, 140), new CropRect(1920, 600, 0, 240), new CropRect(1912, 800, 4, 140) };
        Assert.AreEqual(new CropRect(1920, 800, 0, 140), FfmpegAudioConverterService.CombineCropSamples(samples, 1920, 1080));
    }

    [TestMethod]
    public void CombineCropSamples_IgnoresTinyOrUntrustworthyBars()
    {
        // 2px total: overscan noise, not letterboxing.
        Assert.IsNull(FfmpegAudioConverterService.CombineCropSamples([new CropRect(1920, 1078, 0, 0)], 1920, 1080));
        // Almost entirely black samples.
        Assert.IsNull(FfmpegAudioConverterService.CombineCropSamples([new CropRect(64, 64, 900, 500)], 1920, 1080));
        Assert.IsNull(FfmpegAudioConverterService.CombineCropSamples([], 1920, 1080));
    }

    [TestMethod]
    public void CropDetectArguments_SeekBeforeInputAndReuseDeinterlace()
    {
        var item = new AudioFileItem { FilePath = "in.mkv" };
        var args = FfmpegAudioConverterService.BuildCropDetectArguments(item, TimeSpan.FromSeconds(90), DeinterlaceMode.Auto);
        Assert.IsLessThan(args.IndexOf("-i"), args.IndexOf("-ss"));
        Assert.AreEqual("90", Option(args, "-ss"));
        StringAssert.StartsWith(Option(args, "-vf"), "bwdif=");
        StringAssert.EndsWith(Option(args, "-vf"), "cropdetect=limit=24:round=2:reset=0");
    }

    [TestMethod]
    public void PresetClone_CopiesNewVideoOptions()
    {
        var preset = new ConversionPreset { Deinterlace = DeinterlaceMode.Always, AutoCropBlackBars = true };
        var clone = preset.Clone();
        Assert.AreEqual(DeinterlaceMode.Always, clone.Deinterlace);
        Assert.IsTrue(clone.AutoCropBlackBars);
    }

    [TestMethod]
    public void DiscTranscode_AppliesDeinterlace()
    {
        var disc = new DiscRipInfo { DiscLabel = "DVD", DiscType = DiscType.DVD };
        var title = new DiscTitleItem { TitleIndex = 1, FfmpegInputPath = @"D:\VIDEO_TS\VTS_01_1.VOB" };
        var args = new DiscRipService().BuildRipFfmpegArguments(disc, title, VideoPreset(DeinterlaceMode.Auto), @"C:\Out\t.mkv", DiscRipMode.Transcode);
        StringAssert.Contains(Option(args, "-vf"), "bwdif=");
    }
}
