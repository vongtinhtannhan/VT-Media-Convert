using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class VideoRotateTests
{
    [TestMethod]
    [DataRow(VideoRotation.Clockwise90, 96, 160)]
    [DataRow(VideoRotation.CounterClockwise90, 96, 160)]
    [DataRow(VideoRotation.Rotate180, 160, 96)]
    public async Task RotationTurnsTheVideo(VideoRotation rotation, int width, int height)
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 1));
        var preset = VideoTestFiles.Preset();
        preset.Rotation = rotation;

        bool ok = await new FfmpegAudioConverterService().ConvertAsync(item, preset, Path.Combine(temp.Path, "out"), CancellationToken.None);

        Assert.IsTrue(ok, item.ErrorMessage);
        var probe = await VideoTestFiles.ProbeAsync(item.OutputFilePath!);
        Assert.AreEqual((width, height), (probe.Width, probe.Height));
    }

    [TestMethod]
    public void RotationHappensAfterCroppingAndBeforeScaling()
    {
        var preset = VideoTestFiles.Preset();
        preset.Rotation = VideoRotation.Clockwise90;
        preset.FlipHorizontal = true;
        preset.VideoResolution = VideoResolution.Res_720p;

        var filters = FfmpegAudioConverterService.BuildVideoFilters(preset, "crop=100:80:0:0");

        int crop = filters.IndexOf("crop=100:80:0:0");
        int rotate = filters.IndexOf("transpose=clock");
        int flip = filters.IndexOf("hflip");
        int scale = filters.FindIndex(f => f.StartsWith("scale="));
        Assert.IsTrue(crop < rotate && rotate < flip && flip < scale, string.Join(",", filters));
    }

    [TestMethod]
    public void CloneKeepsTheNewSettings()
    {
        var preset = VideoTestFiles.Preset();
        preset.Rotation = VideoRotation.Rotate180;
        preset.FlipHorizontal = true;
        preset.BurnInSubtitle = true;
        preset.PlaybackSpeed = 1.5;
        preset.VolumeGainDb = -4;
        preset.LogoPath = "logo.png";
        preset.LogoPosition = OverlayPosition.Center;

        var copy = preset.Clone();

        Assert.IsTrue(copy.Matches(preset));
        Assert.AreEqual(VideoRotation.Rotate180, copy.Rotation);
        Assert.IsTrue(copy.FlipHorizontal && copy.BurnInSubtitle);
        Assert.AreEqual(1.5, copy.PlaybackSpeed);
        Assert.AreEqual(-4, copy.VolumeGainDb);
        Assert.AreEqual("logo.png", copy.LogoPath);
        Assert.AreEqual(OverlayPosition.Center, copy.LogoPosition);
    }

    [TestMethod]
    public void CopyingTheVideoCannotRotateItAndSaysSo()
    {
        var preset = VideoTestFiles.Preset();
        preset.IsStreamCopy = true;
        preset.Rotation = VideoRotation.Clockwise90;

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => FfmpegAudioConverterService.ValidateVideoCompatibility(preset));

        StringAssert.Contains(error.Message, "mã hoá lại");
    }
}
