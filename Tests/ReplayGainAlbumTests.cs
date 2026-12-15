using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ReplayGainAlbumTests
{
    private static async Task<string> CreateToneAsync(string directory, string name, int volumeDb, int sampleRate = 44100)
    {
        string path = Path.Combine(directory, name);
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", $"sine=frequency=1000:duration=3:sample_rate={sampleRate}",
            "-af", $"volume={volumeDb}dB", "-metadata", "title=tone", "-y", path]);
        return path;
    }

    [TestMethod]
    public async Task AlbumGainSitsBetweenTheGainsOfItsTracks()
    {
        using var temp = new TestHost.TempDirectory();
        string loud = await CreateToneAsync(temp.Path, "to.flac", 0);
        string quiet = await CreateToneAsync(temp.Path, "nhỏ.flac", -12, 48000); // different rate must not matter

        var album = await new ReplayGainService().ScanAlbumAsync([loud, quiet], null, CancellationToken.None);

        Assert.IsNotNull(album);
        double loudGain = album.Tracks[loud].TrackGainDb;
        double quietGain = album.Tracks[quiet].TrackGainDb;
        Assert.AreEqual(12, quietGain - loudGain, 0.3);
        Assert.IsTrue(album.AlbumGainDb > loudGain + 1 && album.AlbumGainDb < quietGain - 1,
            $"album {album.AlbumGainDb}, tracks {loudGain} / {quietGain}");
        Assert.AreEqual(album.Tracks[loud].TrackPeakRatio, album.AlbumPeakRatio, 0.000001);
    }

    [TestMethod]
    public async Task CancellingStopsTheScan()
    {
        using var temp = new TestHost.TempDirectory();
        string tone = await CreateToneAsync(temp.Path, "a.flac", 0);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => new ReplayGainService().ScanAlbumAsync([tone], null, cancelled.Token));
    }

    [TestMethod]
    [DataRow("a.flac")]
    [DataRow("a.mp3")]
    public async Task WritesTrackAndAlbumTags(string fileName)
    {
        using var temp = new TestHost.TempDirectory();
        string path = await CreateToneAsync(temp.Path, fileName, 0);
        var track = new ReplayGainResult { TrackGainDb = -3.5, TrackPeakRatio = 0.5 };
        var album = new AlbumReplayGainResult(-2.25, 0.75, new Dictionary<string, ReplayGainResult> { [path] = track });

        Assert.IsTrue(new ReplayGainService().ApplyTagsToFile(path, track, album));

        Assert.AreEqual("-3.50 dB", ReadTag(path, "REPLAYGAIN_TRACK_GAIN"));
        Assert.AreEqual("0.500000", ReadTag(path, "REPLAYGAIN_TRACK_PEAK"));
        Assert.AreEqual("-2.25 dB", ReadTag(path, "REPLAYGAIN_ALBUM_GAIN"));
        Assert.AreEqual("0.750000", ReadTag(path, "REPLAYGAIN_ALBUM_PEAK"));
    }

    [TestMethod]
    public async Task NothingIsWrittenWhenTheUserSaysNo()
    {
        using var temp = new TestHost.TempDirectory();
        string path = await CreateToneAsync(temp.Path, "a.flac", 0);
        byte[] before = File.ReadAllBytes(path);
        var dialogs = new TestHost.SilentDialogs(confirm: false);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path, dialogs: dialogs);
            try
            {
                vm.AudioFiles.Add(new AudioFileItem { FilePath = path, FileName = "a.flac" });
                await vm.ScanReplayGain(null);
            }
            finally { vm.Dispose(); }
        });

        Assert.HasCount(1, dialogs.Questions);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task TickedTracksOfOneAlbumShareAnAlbumGain()
    {
        using var temp = new TestHost.TempDirectory();
        string first = await CreateToneAsync(temp.Path, "1.flac", 0);
        string second = await CreateToneAsync(temp.Path, "2.flac", -12);
        string single = await CreateToneAsync(temp.Path, "3.flac", -6);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path, dialogs: new TestHost.SilentDialogs(confirm: true));
            try
            {
                vm.AudioFiles.Add(new AudioFileItem { FilePath = first, Album = "Đĩa Một", IsSelected = true });
                vm.AudioFiles.Add(new AudioFileItem { FilePath = second, Album = "Đĩa Một", IsSelected = true });
                vm.AudioFiles.Add(new AudioFileItem { FilePath = single, IsSelected = true }); // no album tag

                await vm.ScanReplayGain(null);

                Assert.IsFalse(vm.IsReplayGainScanning);
            }
            finally { vm.Dispose(); }
        });

        string? albumGain = ReadTag(first, "REPLAYGAIN_ALBUM_GAIN");
        Assert.IsNotNull(albumGain);
        Assert.AreEqual(albumGain, ReadTag(second, "REPLAYGAIN_ALBUM_GAIN"));
        Assert.AreNotEqual(ReadTag(first, "REPLAYGAIN_TRACK_GAIN"), ReadTag(second, "REPLAYGAIN_TRACK_GAIN"));
        Assert.IsNotNull(ReadTag(single, "REPLAYGAIN_TRACK_GAIN"));
        Assert.IsNull(ReadTag(single, "REPLAYGAIN_ALBUM_GAIN"));
    }

    private static string? ReadTag(string path, string name)
    {
        using var file = TagLib.File.Create(path);
        if (file.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            return xiph.GetFirstField(name);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
        return TagLib.Id3v2.UserTextInformationFrame.Get(id3, name, false)?.Text.FirstOrDefault();
    }
}
