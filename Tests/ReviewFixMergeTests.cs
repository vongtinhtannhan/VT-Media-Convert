using System.IO;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

/// <summary>Joining phone videos (stored sideways with a rotation flag) and mixed pixel formats.</summary>
[TestClass]
public sealed class ReviewFixMergeTests
{
    private static Task<string> MergeAsync(string directory, params string[] inputs) =>
        new VideoEditService().MergeAsync(inputs, VideoTestFiles.Preset(), Path.Combine(directory, "out"), null, CancellationToken.None);

    /// <summary>A 160x96 clip flagged to be shown turned a quarter, so it looks 96x160.</summary>
    private static async Task<string> CreatePortraitAsync(string directory, string name, double seconds = 1, int storedWidth = 160)
    {
        string flat = await VideoTestFiles.CreateAsync(directory, "flat-" + name, seconds, storedWidth, 96);
        string path = Path.Combine(directory, name);
        await TestHost.RunFfmpegAsync(["-display_rotation", "90", "-i", flat, "-c", "copy", "-y", path]);
        return path;
    }

    /// <summary>Width and height as a player shows them, read from a decoded frame.</summary>
    private static async Task<(int Width, int Height)> ShownSizeAsync(string video, string directory)
    {
        string frame = await VideoTestFiles.FrameAsync(video, 0, directory);
        var probe = await VideoTestFiles.ProbeAsync(frame);
        return (probe.Width, probe.Height);
    }

    [TestMethod]
    public async Task ReEncodedPortraitVideosStayPortrait()
    {
        using var temp = new TestHost.TempDirectory();
        string first = await CreatePortraitAsync(temp.Path, "1.mp4");
        string second = await CreatePortraitAsync(temp.Path, "2.mp4", storedWidth: 128); // sizes differ: re-encode

        string output = await MergeAsync(temp.Path, first, second);

        Assert.AreEqual((96, 160), await ShownSizeAsync(output, temp.Path));
    }

    [TestMethod]
    public async Task PortraitVideosJoinedWithoutEncodingStayPortrait()
    {
        using var temp = new TestHost.TempDirectory();
        string first = await CreatePortraitAsync(temp.Path, "1.mp4");
        string second = await CreatePortraitAsync(temp.Path, "2.mp4");

        string output = await MergeAsync(temp.Path, first, second);

        Assert.AreEqual((96, 160), await ShownSizeAsync(output, temp.Path));
    }

    [TestMethod]
    public async Task DifferentRotationsAreNotJoinedAsTheyAre()
    {
        using var temp = new TestHost.TempDirectory();
        string flat = await VideoTestFiles.CreateAsync(temp.Path, "ngang.mp4", 1);
        string portrait = await CreatePortraitAsync(temp.Path, "dọc.mp4");

        Assert.IsFalse(VideoEditService.CanConcatWithoutEncoding(
            [await VideoTestFiles.ProbeAsync(flat), await VideoTestFiles.ProbeAsync(portrait)]));
    }

    [TestMethod]
    public async Task DifferentPixelFormatsAreNotJoinedAsTheyAre()
    {
        using var temp = new TestHost.TempDirectory();
        string eightBit = await VideoTestFiles.CreateAsync(temp.Path, "8bit.mp4", 1);
        string tenBit = Path.Combine(temp.Path, "10bit.mp4");
        await TestHost.RunFfmpegAsync(["-i", eightBit, "-c:v", "libx264", "-pix_fmt", "yuv420p10le", "-c:a", "copy", "-y", tenBit]);

        Assert.IsFalse(VideoEditService.CanConcatWithoutEncoding(
            [await VideoTestFiles.ProbeAsync(eightBit), await VideoTestFiles.ProbeAsync(tenBit)]));
    }
}
