using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

/// <summary>"Delete the source afterwards" must keep a source whose output lost part of it.</summary>
[TestClass]
public sealed class ReviewFixCleanupTests
{
    private static async Task<IReadOnlyList<string>> ConvertAndSelectAsync(
        string source, ConversionPreset preset, string directory)
    {
        var item = await VideoTestFiles.ItemAsync(source);
        bool ok = await new FfmpegAudioConverterService().ConvertAsync(
            item, preset, Path.Combine(directory, "out"), CancellationToken.None);
        Assert.IsTrue(ok, item.ErrorMessage);
        return SourceFileCleanupService.SelectDeletableSources([item], [item]);
    }

    [TestMethod]
    public async Task ExtractingTheSoundKeepsTheVideo()
    {
        using var temp = new TestHost.TempDirectory();
        string video = await VideoTestFiles.CreateAsync(temp.Path, "phim.mp4", 1);
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Audio, Format = OutputAudioFormat.MP3, IsAudioExtraction = true
        };

        Assert.IsEmpty(await ConvertAndSelectAsync(video, preset, temp.Path));
    }

    [TestMethod]
    public async Task AVideoThatLosesASoundTrackIsKept()
    {
        using var temp = new TestHost.TempDirectory();
        string single = await VideoTestFiles.CreateAsync(temp.Path, "một.mp4", 1);
        string twoTracks = Path.Combine(temp.Path, "hai tiếng.mp4");
        await TestHost.RunFfmpegAsync(["-i", single, "-map", "0:v", "-map", "0:a", "-map", "0:a", "-c", "copy", "-y", twoTracks]);

        Assert.IsEmpty(await ConvertAndSelectAsync(twoTracks, VideoTestFiles.Preset(), temp.Path));
    }

    [TestMethod]
    public async Task AVideoConvertedWithEveryTrackCanBeDeleted()
    {
        using var temp = new TestHost.TempDirectory();
        string video = await VideoTestFiles.CreateAsync(temp.Path, "đủ.mp4", 1);

        Assert.HasCount(1, await ConvertAndSelectAsync(video, VideoTestFiles.Preset(), temp.Path));
    }
}
