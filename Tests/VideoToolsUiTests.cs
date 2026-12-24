using System.IO;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public class FilmstripTests
{
    [TestMethod]
    public void Arguments_TileOneRowOfFrames_SpreadOverTheWholeVideo()
    {
        var args = VideoFilmstripService.BuildArguments(@"C:\v\phim [1].mkv", TimeSpan.FromSeconds(90), 12, 48);

        Assert.AreEqual(@"C:\v\phim [1].mkv", args[args.IndexOf("-i") + 1]);
        string filter = args[args.IndexOf("-vf") + 1];
        StringAssert.Contains(filter, "fps=12/90");
        StringAssert.Contains(filter, "scale=-2:48");
        StringAssert.EndsWith(filter, "tile=12x1");
        Assert.AreEqual("1", args[args.IndexOf("-frames:v") + 1]);
        CollectionAssert.Contains(args, "-an");
    }

    [TestMethod]
    public void Arguments_ClampTileCount_AndRejectUnknownDuration()
    {
        var clamped = VideoFilmstripService.BuildArguments("a.mp4", TimeSpan.FromSeconds(10), 500, 48);
        StringAssert.EndsWith(clamped[clamped.IndexOf("-vf") + 1], "tile=40x1");
        Assert.Throws<InvalidOperationException>(() => VideoFilmstripService.BuildArguments("a.mp4", TimeSpan.Zero, 12, 48));
    }
}

[TestClass]
public class MergeSummaryTests
{
    private static Services.MediaProbeResult Probe(int seconds, int width = 1920, string codec = "h264") => new()
    {
        Duration = TimeSpan.FromSeconds(seconds), Width = width, Height = 1080, VideoCodec = codec, PixelFormat = "yuv420p", Fps = 30,
        HasVideo = true, HasAudio = true, AudioCodec = "aac", SampleRate = 48000, Channels = 2
    };

    [TestMethod]
    public void SameSpecs_AreJoinedAsIs_WithTotalLength()
    {
        var summary = MergeSummary.Describe([Probe(60), Probe(90)]);
        Assert.AreEqual(TimeSpan.FromSeconds(150), summary.Total);
        Assert.IsFalse(summary.NeedsReencode);
        StringAssert.Contains(summary.Text, "00:02:30");
        StringAssert.Contains(summary.Text, "nguyên bản");
    }

    [TestMethod]
    public void DifferentSpecs_AreReencoded()
    {
        var summary = MergeSummary.Describe([Probe(60), Probe(90, width: 1280)]);
        Assert.IsTrue(summary.NeedsReencode);
        StringAssert.Contains(summary.Text, "mã hóa lại");
    }

    [TestMethod]
    public void FewerThanTwoVideos_AsksForMore() =>
        StringAssert.Contains(MergeSummary.Describe([Probe(5)]).Text, "ít nhất hai");
}

[TestClass]
public sealed class MergeListMoveTests
{
    [TestMethod]
    public async Task DropOnTargetOrAtEnd_ReordersExactly()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.VideoTools.AddMergeVideos(["a.mp4", "b.mp4", "c.mp4", "d.mp4"]);
                var a = vm.VideoTools.MergeVideos[0];

                vm.VideoTools.MoveMergeVideoTo(a, vm.VideoTools.MergeVideos[2]);      // a lands where c was
                CollectionAssert.AreEqual(new[] { "b.mp4", "c.mp4", "a.mp4", "d.mp4" }, vm.VideoTools.MergeVideos.Select(v => v.Path).ToArray());

                vm.VideoTools.MoveMergeVideoTo(vm.VideoTools.MergeVideos[0], null);   // empty area: to the end
                CollectionAssert.AreEqual(new[] { "c.mp4", "a.mp4", "d.mp4", "b.mp4" }, vm.VideoTools.MergeVideos.Select(v => v.Path).ToArray());
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}

[TestClass]
public class FilmstripRealFfmpegTests
{
    [TestMethod]
    public async Task Generate_WritesOneWideJpegOfTheRequestedTiles()
    {
        using var temp = new TestHost.TempDirectory();
        string video = await VideoTestFiles.CreateAsync(temp.Path, "clip [1].mp4", seconds: 4);

        string strip = await VideoFilmstripService.GenerateAsync(video, TimeSpan.FromSeconds(4), 8, 48, CancellationToken.None);
        try
        {
            Assert.IsTrue(File.Exists(strip));
            var probe = await FfprobeService.ProbeAsync(strip);
            Assert.IsNotNull(probe);
            Assert.AreEqual(48, probe.Height);
            // 160x96 scaled to height 48 is 80 wide, eight tiles side by side.
            Assert.AreEqual(8 * 80, probe.Width);
        }
        finally { File.Delete(strip); }
    }
}
