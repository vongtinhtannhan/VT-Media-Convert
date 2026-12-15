using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class VideoAdjustTests
{
    private static async Task<AudioFileItem> ConvertAsync(AudioFileItem item, ConversionPreset preset, string directory)
    {
        bool ok = await new FfmpegAudioConverterService().ConvertAsync(item, preset, directory, CancellationToken.None);
        Assert.IsTrue(ok, item.ErrorMessage);
        return item;
    }

    private static async Task<double> PeakDbAsync(string path)
    {
        var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string a in new[] { "-hide_banner", "-nostats", "-i", path, "-vn", "-af", "volumedetect", "-f", "null", "-" })
            start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        string output = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return double.Parse(Regex.Match(output, @"max_volume: (-?[\d.]+) dB").Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task DoubleSpeedHalvesTheLengthAndPassesVerification()
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 8));
        var preset = VideoTestFiles.Preset();
        preset.PlaybackSpeed = 2;

        await ConvertAsync(item, preset, Path.Combine(temp.Path, "out"));

        Assert.AreEqual(4, (await VideoTestFiles.ProbeAsync(item.OutputFilePath!)).Duration.TotalSeconds, 0.2);
        await MainViewModel.VerifyConvertedOutputAsync(item, preset, CancellationToken.None, false);
        Assert.AreEqual(ConversionStatus.Completed, item.Status, item.ErrorMessage);
    }

    [TestMethod]
    [DataRow(4.0, "atempo=2,atempo=2")]
    [DataRow(0.25, "atempo=0.5,atempo=0.5")]
    [DataRow(1.5, "atempo=1.5")]
    [DataRow(3.0, "atempo=2,atempo=1.5")]
    public void LargeSpeedChangesAreSplitIntoSteps(double speed, string expected) =>
        Assert.AreEqual(expected, string.Join(",", FfmpegAudioConverterService.BuildTempoFilters(speed)));

    [TestMethod]
    public async Task SixDecibelsOfGainRaisesThePeakBySix()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 2);
        var plain = await ConvertAsync(await VideoTestFiles.ItemAsync(source), VideoTestFiles.Preset(), Path.Combine(temp.Path, "1"));
        var preset = VideoTestFiles.Preset();
        preset.VolumeGainDb = 6;

        var louder = await ConvertAsync(await VideoTestFiles.ItemAsync(source), preset, Path.Combine(temp.Path, "2"));

        Assert.AreEqual(6, await PeakDbAsync(louder.OutputFilePath!) - await PeakDbAsync(plain.OutputFilePath!), 0.8);
    }

    [TestMethod]
    public async Task LogoStaysInItsCornerForTheWholeVideo()
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 3));
        var preset = VideoTestFiles.Preset();
        preset.LogoPath = await ImageTestFiles.CreateAsync(temp.Path, "logo 'đỏ' [1].png", 100, 50, "red");
        preset.LogoPosition = OverlayPosition.TopRight;

        await ConvertAsync(item, preset, Path.Combine(temp.Path, "out"));

        string late = await VideoTestFiles.FrameAsync(item.OutputFilePath!, 2.5, temp.Path);
        var corner = ImageTestFiles.Pixel(late, 148, 8);
        var elsewhere = ImageTestFiles.Pixel(late, 20, 80);
        Assert.IsTrue(corner.R > 180 && corner.B < 90, $"logo: {corner}");
        Assert.IsTrue(elsewhere.B > 180 && elsewhere.R < 90, $"nền: {elsewhere}");
        Assert.IsTrue((await VideoTestFiles.ProbeAsync(item.OutputFilePath!)).HasAudio);
    }

    [TestMethod]
    public void SizeEstimateFollowsTheNewLength()
    {
        var item = new AudioFileItem { Duration = TimeSpan.FromSeconds(10), MediaType = MediaType.Video };
        var preset = VideoTestFiles.Preset();
        preset.VideoBitrate = "8 Mbps";
        preset.VideoAudioBitrate = "192k";
        long normal = OutputSizeEstimator.Estimate(item, preset)!.Value;

        preset.PlaybackSpeed = 2;

        Assert.AreEqual(normal / 2, OutputSizeEstimator.Estimate(item, preset)!.Value);
    }

    [TestMethod]
    public void ProgressIsMeasuredAgainstTheNewLength()
    {
        var item = new AudioFileItem { Duration = TimeSpan.FromSeconds(10) };
        var preset = VideoTestFiles.Preset();
        preset.PlaybackSpeed = 2;

        Assert.AreEqual(5, FfmpegAudioConverterService.GetOutputDuration(item, preset).TotalSeconds);
    }

    [TestMethod]
    public void ChosenSubtitleTrackCannotFollowASpeedChange()
    {
        var item = new AudioFileItem { ExternalSubtitlePath = "a.srt" };
        var preset = VideoTestFiles.Preset();
        preset.PlaybackSpeed = 2;

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => FfmpegAudioConverterService.ValidateSubtitleCompatibility(item, preset));

        StringAssert.Contains(error.Message, "Chèn cứng");
    }

    [TestMethod]
    public async Task SourcesWithChangedVolumeAreKept()
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 2));
        var preset = VideoTestFiles.Preset();
        preset.VolumeGainDb = 20;

        await ConvertAsync(item, preset, Path.Combine(temp.Path, "out"));
        item.Status = ConversionStatus.Completed;

        Assert.IsEmpty(SourceFileCleanupService.SelectDeletableSources([item], [item]));
    }

    [TestMethod]
    public async Task SpedUpOrBrandedSourcesAreKept()
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 4));
        var preset = VideoTestFiles.Preset();
        preset.PlaybackSpeed = 2;

        await ConvertAsync(item, preset, Path.Combine(temp.Path, "out"));
        item.Status = ConversionStatus.Completed;

        Assert.IsEmpty(SourceFileCleanupService.SelectDeletableSources([item], [item]));
    }
}
