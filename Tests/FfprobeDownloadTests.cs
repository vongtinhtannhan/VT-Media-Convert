using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>ffprobe is not in the installer: it is downloaded when a video needs it.</summary>
[TestClass]
public class FfprobeDownloadTests
{
    private sealed class Server(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private static byte[] Zip(string entryName)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry(entryName).Open())
            entry.Write([1, 2, 3]);
        return buffer.ToArray();
    }

    private static FfprobeInstaller Installer(byte[] zip, string directory, string? hash = null) =>
        new(new HttpClient(new Server(zip)), hash ?? Convert.ToHexString(SHA256.HashData(zip)), directory);

    [TestMethod]
    public async Task Install_PutsOnlyFfprobeInPlace()
    {
        using var temp = new TestHost.TempDirectory();
        var installer = Installer(Zip("ffmpeg-x/bin/ffprobe.exe"), temp.Path);

        await installer.InstallAsync(null, CancellationToken.None);

        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(installer.InstalledPath));
        CollectionAssert.AreEqual(new[] { installer.InstalledPath }, Directory.GetFileSystemEntries(temp.Path));
    }

    [TestMethod]
    public async Task Install_RefusesAPackageWithTheWrongHash()
    {
        using var temp = new TestHost.TempDirectory();
        var installer = Installer(Zip("ffmpeg-x/bin/ffprobe.exe"), temp.Path, hash: new string('0', 64));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => installer.InstallAsync(null, CancellationToken.None));

        Assert.IsEmpty(Directory.GetFileSystemEntries(temp.Path));
    }

    [TestMethod]
    public async Task Install_RefusesAPackageWithoutFfprobe()
    {
        using var temp = new TestHost.TempDirectory();
        var installer = Installer(Zip("ffmpeg-x/bin/ffmpeg.exe"), temp.Path);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => installer.InstallAsync(null, CancellationToken.None));

        Assert.IsEmpty(Directory.GetFileSystemEntries(temp.Path));
    }

    [TestMethod]
    public void DefaultInstallLocationIsWhereTheLocatorLooks() =>
        Assert.AreEqual(FfmpegLocator.DownloadedFfprobePath, new FfprobeInstaller().InstalledPath);

    private static Task Import(bool confirm, bool video, int times, Action<int, TestHost.SilentDialogs, MainViewModel> check,
        bool startConversion = false, Exception? failure = null) => TestHost.WithDispatcherAsync(async () =>
    {
        using var temp = new TestHost.TempDirectory();
        var dialogs = new TestHost.SilentDialogs(confirm);
        var vm = TestHost.CreateViewModel(temp.Path, dialogs: dialogs);
        try
        {
            int downloads = 0;
            vm.HasFfprobe = () => false;
            vm.DownloadFfprobe = (_, _) =>
            {
                downloads++;
                return failure is null ? Task.CompletedTask : Task.FromException(failure);
            };
            for (int i = 0; i < times; i++)
            {
                string path = Path.Combine(temp.Path, $"{i}.{(video ? "mp4" : "wav")}");
                await TestHost.RunFfmpegAsync(video
                    ? ["-f", "lavfi", "-i", "color=s=64x64:d=0.2", path]
                    : ["-f", "lavfi", "-i", "sine=d=0.2", path]);
                if (startConversion) await vm.HandleCommandLineAsync([path], startConversion: true);
                else await vm.ProcessImportedPathsAsync([path]);
            }
            check(downloads, dialogs, vm);
        }
        finally { vm.Dispose(); }
    });

    [TestMethod]
    public Task ImportingVideo_OffersTheDownloadOnce() => Import(confirm: true, video: true, times: 2, (downloads, dialogs, vm) =>
    {
        Assert.HasCount(1, dialogs.Questions);
        Assert.AreEqual(1, downloads);
        Assert.HasCount(2, vm.AudioFiles);
    });

    [TestMethod]
    public Task Declining_StillImports() => Import(confirm: false, video: true, times: 1, (downloads, dialogs, vm) =>
    {
        Assert.HasCount(1, dialogs.Questions);
        Assert.AreEqual(0, downloads);
        Assert.HasCount(1, vm.AudioFiles);
    });

    [TestMethod]
    public Task ImportingAudio_DoesNotAsk() => Import(confirm: true, video: false, times: 1, (downloads, dialogs, _) =>
    {
        Assert.IsEmpty(dialogs.Questions);
        Assert.AreEqual(0, downloads);
    });

    [TestMethod]
    public Task UnattendedStart_DoesNotAsk() => Import(confirm: true, video: true, times: 1, (downloads, dialogs, _) =>
    {
        Assert.IsEmpty(dialogs.Questions);
        Assert.AreEqual(0, downloads);
    }, startConversion: true);

    [TestMethod]
    public Task FailedDownload_StillImports() => Import(confirm: true, video: true, times: 1, (downloads, _, vm) =>
    {
        Assert.AreEqual(1, downloads);
        Assert.HasCount(1, vm.AudioFiles);
    }, failure: new System.Net.Http.HttpRequestException("offline"));
}
