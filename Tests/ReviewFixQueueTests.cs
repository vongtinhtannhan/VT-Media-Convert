using System.IO;
using VTMediaConvert.Models;

namespace VTMediaConvert.Tests;

/// <summary>The queue must not read files while ReplayGain is writing tags into them.</summary>
[TestClass]
public sealed class ReviewFixQueueTests
{
    [TestMethod]
    public async Task StartingIsRefusedWhileReplayGainIsWritingTags()
    {
        using var temp = new TestHost.TempDirectory();
        string source = Path.Combine(temp.Path, "a.wav");
        File.WriteAllText(source, "x");
        var converter = new TestHost.RecordingConverter();

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path, converter);
            try
            {
                vm.AudioFiles.Add(new AudioFileItem { FilePath = source, FileName = "a.wav" });
                vm.IsReplayGainScanning = true;

                await vm.StartConversion();
                Assert.IsEmpty(converter.Calls);

                vm.IsReplayGainScanning = false;
                await vm.StartConversion();
                Assert.HasCount(1, converter.Calls);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task AWatchedFileWaitsForReplayGainToFinish()
    {
        using var temp = new TestHost.TempDirectory();
        using var watched = new TestHost.TempDirectory();
        string source = Path.Combine(watched.Path, "a.wav");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "sine=duration=1", "-y", source]);
        var converter = new TestHost.RecordingConverter();

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path, converter);
            try
            {
                vm.IsReplayGainScanning = true;
                Task processing = vm.ProcessWatchFolderFileAsync(source, CancellationToken.None);

                await Task.Delay(1500);
                Assert.IsEmpty(converter.Calls);
                Assert.IsFalse(processing.IsCompleted, "The file must stay waiting, not be dropped.");

                vm.IsReplayGainScanning = false;
                await processing;
                Assert.HasCount(1, converter.Calls);
            }
            finally { vm.Dispose(); }
        });
    }
}
