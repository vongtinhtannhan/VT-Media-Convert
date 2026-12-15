using System.IO;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class VideoMergeTests
{
    private static async Task<string> MergeAsync(string directory, params string[] inputs) =>
        await new VideoEditService().MergeAsync(inputs, VideoTestFiles.Preset(), Path.Combine(directory, "out"), null, CancellationToken.None);

    [TestMethod]
    public async Task MatchingVideosAreJoinedWithoutEncodingAgain()
    {
        using var temp = new TestHost.TempDirectory();
        string first = await VideoTestFiles.CreateAsync(temp.Path, "phần 1 'đầu'.mp4", 2);
        string second = await VideoTestFiles.CreateAsync(temp.Path, "phần 2.mp4", 3, colour: "red");
        var probes = new[] { await VideoTestFiles.ProbeAsync(first), await VideoTestFiles.ProbeAsync(second) };

        Assert.IsTrue(VideoEditService.CanConcatWithoutEncoding(probes));
        string output = await MergeAsync(temp.Path, first, second);

        Assert.AreEqual(5, (await VideoTestFiles.ProbeAsync(output)).Duration.TotalSeconds, 0.3);
    }

    [TestMethod]
    public async Task DifferentSizesTakeTheSizeOfTheFirstVideo()
    {
        using var temp = new TestHost.TempDirectory();
        string first = await VideoTestFiles.CreateAsync(temp.Path, "1.mp4", 2, 160, 96);
        string second = await VideoTestFiles.CreateAsync(temp.Path, "2.mp4", 2, 320, 240);

        Assert.IsFalse(VideoEditService.CanConcatWithoutEncoding(
            [await VideoTestFiles.ProbeAsync(first), await VideoTestFiles.ProbeAsync(second)]));
        string output = await MergeAsync(temp.Path, first, second);

        var probe = await VideoTestFiles.ProbeAsync(output);
        Assert.AreEqual((160, 96), (probe.Width, probe.Height));
        Assert.AreEqual(4, probe.Duration.TotalSeconds, 0.3);
    }

    [TestMethod]
    public async Task AVideoWithoutSoundGetsSilenceSoTheRestStaysInStep()
    {
        using var temp = new TestHost.TempDirectory();
        string silent = await VideoTestFiles.CreateAsync(temp.Path, "câm.mp4", 2, audio: false);
        string loud = await VideoTestFiles.CreateAsync(temp.Path, "tiếng.mp4", 2);

        string output = await MergeAsync(temp.Path, silent, loud);

        var probe = await VideoTestFiles.ProbeAsync(output);
        Assert.IsTrue(probe.HasAudio);
        Assert.AreEqual(4, probe.Duration.TotalSeconds, 0.3);
    }

    [TestMethod]
    public async Task NeedsAtLeastTwoVideos()
    {
        using var temp = new TestHost.TempDirectory();
        string only = await VideoTestFiles.CreateAsync(temp.Path, "1.mp4", 1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => MergeAsync(temp.Path, only));
    }
}
