using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class HardSubtitleTests
{
    private static string WriteSubtitle(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "1\n00:00:01,000 --> 00:00:03,000\nXIN CHÀO VIỆT NAM\n");
        return path;
    }

    /// <summary>Counts bright pixels: the clip is plain blue, so only drawn text is bright.</summary>
    private static async Task<int> BrightPixelsAsync(string video, double at, string directory)
    {
        string frame = await VideoTestFiles.FrameAsync(video, at, directory);
        var size = ImageTestFiles.Size(frame);
        int bright = 0;
        for (int y = size.Height / 2; y < size.Height; y += 2)
            for (int x = 0; x < size.Width; x += 2)
            {
                var pixel = ImageTestFiles.Pixel(frame, x, y);
                if (pixel.R > 180 && pixel.G > 180) bright++;
            }
        return bright;
    }

    [TestMethod]
    public async Task TextIsDrawnIntoThePictureEvenWithAwkwardFileNames()
    {
        using var temp = new TestHost.TempDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Phim [bộ], của tôi's")).FullName;
        string video = await VideoTestFiles.CreateAsync(folder, "Phim [tập 1], bản 'đẹp'.mkv", 4, 320, 180);
        var item = await VideoTestFiles.ItemAsync(video);
        item.ExternalSubtitlePath = WriteSubtitle(folder, "Phụ đề [1], 'đẹp'.srt");
        var preset = VideoTestFiles.Preset();
        preset.BurnInSubtitle = true;

        bool ok = await new FfmpegAudioConverterService().ConvertAsync(item, preset, Path.Combine(temp.Path, "out"), CancellationToken.None);

        Assert.IsTrue(ok, item.ErrorMessage);
        Assert.AreEqual(0, await BrightPixelsAsync(item.OutputFilePath!, 0.4, temp.Path));
        Assert.IsGreaterThan(10, await BrightPixelsAsync(item.OutputFilePath!, 2.0, temp.Path));
        var probe = await VideoTestFiles.ProbeAsync(item.OutputFilePath!);
        Assert.IsFalse(probe.HasSubtitles, "đã chèn cứng thì không còn track phụ đề rời");

        await MainViewModel.VerifyConvertedOutputAsync(item, preset, CancellationToken.None, false);
        Assert.AreEqual(ConversionStatus.Completed, item.Status, item.ErrorMessage);
    }

    [TestMethod]
    public async Task TrimmedVideoKeepsTheSubtitleAtTheRightMoment()
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 5, 320, 180));
        item.ExternalSubtitlePath = WriteSubtitle(temp.Path, "a.srt"); // shown from 1s to 3s of the source
        item.SegmentStart = TimeSpan.FromSeconds(2);
        item.SegmentEnd = TimeSpan.FromSeconds(5);
        item.Duration = TimeSpan.FromSeconds(3);
        var preset = VideoTestFiles.Preset();
        preset.BurnInSubtitle = true;

        bool ok = await new FfmpegAudioConverterService().ConvertAsync(item, preset, Path.Combine(temp.Path, "out"), CancellationToken.None);

        Assert.IsTrue(ok, item.ErrorMessage);
        Assert.IsGreaterThan(10, await BrightPixelsAsync(item.OutputFilePath!, 0.5, temp.Path));
        Assert.AreEqual(0, await BrightPixelsAsync(item.OutputFilePath!, 1.8, temp.Path));
    }

    [TestMethod]
    public async Task ChoosingNoSubtitleIsAnError()
    {
        using var temp = new TestHost.TempDirectory();
        var item = await VideoTestFiles.ItemAsync(await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 1));
        var preset = VideoTestFiles.Preset();
        preset.BurnInSubtitle = true;

        bool ok = await new FfmpegAudioConverterService().ConvertAsync(item, preset, Path.Combine(temp.Path, "out"), CancellationToken.None);

        Assert.IsFalse(ok);
        StringAssert.Contains(item.ErrorMessage, "phụ đề");
    }
}
