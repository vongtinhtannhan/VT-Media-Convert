using System.IO;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class VideoTrimTests
{
    [TestMethod]
    public async Task PreciseTrimHasExactlyTheChosenLength()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(temp.Path, "Video của tôi.mp4", 5);

        string output = await new VideoEditService().TrimAsync(source, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3),
            VideoTrimMode.Precise, Path.Combine(temp.Path, "out"), CancellationToken.None);

        Assert.AreEqual(2, (await VideoTestFiles.ProbeAsync(output)).Duration.TotalSeconds, 0.1);
    }

    [TestMethod]
    public async Task FastTrimKeepsTheCodecAndContainer()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(temp.Path, "a.mkv", 5);

        string output = await new VideoEditService().TrimAsync(source, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3),
            VideoTrimMode.FastCopy, Path.Combine(temp.Path, "out"), CancellationToken.None);

        StringAssert.EndsWith(output, ".mkv");
        var probe = await VideoTestFiles.ProbeAsync(output);
        Assert.AreEqual("h264", probe.VideoCodec);
        Assert.AreEqual("aac", probe.AudioCodec);
        // A copy can only start at a keyframe (one a second here), so it may run a little long.
        Assert.IsTrue(probe.Duration.TotalSeconds is > 1.8 and < 3.5, probe.Duration.ToString());
    }

    [TestMethod]
    public async Task EndMustComeAfterStart()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new VideoEditService().TrimAsync(source,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), VideoTrimMode.Precise, temp.Path, CancellationToken.None));
    }

    [TestMethod]
    public async Task CancellingLeavesNoOutput()
    {
        using var temp = new TestHost.TempDirectory();
        string source = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 3);
        string folder = Path.Combine(temp.Path, "out");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => new VideoEditService().TrimAsync(source,
            TimeSpan.Zero, TimeSpan.FromSeconds(2), VideoTrimMode.Precise, folder, cancelled.Token));

        Assert.IsTrue(!Directory.Exists(folder) || Directory.GetFiles(folder).Length == 0);
    }
}
