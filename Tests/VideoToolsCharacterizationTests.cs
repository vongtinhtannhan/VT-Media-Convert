using System.IO;
using System.Windows.Threading;
using VTMediaConvert.Controls;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>How the video tools and the rest of the app affect each other.</summary>
[TestClass]
public sealed class VideoToolsCharacterizationTests
{
    private static VideoToolsWindow NewWindow(MainViewModel vm) => TestHost.LoadXaml(() => new VideoToolsWindow(vm.VideoTools,
        () => Task.FromException<LibVLCSharp.Shared.LibVLC>(new InvalidOperationException("không dùng trong test"))));

    [TestMethod]
    public async Task BusyAndProgressReachTheAppStatus()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var raised = new List<string?>();
                vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

                vm.VideoTools.IsVideoToolBusy = true;
                vm.VideoTools.VideoToolProgress = 40;

                Assert.IsTrue(vm.IsAnyTaskRunning);
                Assert.AreEqual(40, vm.RunningTaskPercent, 0.0001);
                CollectionAssert.Contains(raised, nameof(MainViewModel.IsAnyTaskRunning));
                // Once for starting, once for the progress itself.
                Assert.IsGreaterThanOrEqualTo(2, raised.Count(name => name == nameof(MainViewModel.RunningTaskPercent)));

                vm.VideoTools.IsVideoToolBusy = false;
                Assert.IsFalse(vm.IsAnyTaskRunning);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task AFailedCutIsReportedAsAnUnseenFailure()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.VideoTools.VideoToolFile = Path.Combine(temp.Path, "mất.mp4");
                vm.VideoTools.VideoMarkOutSeconds = 2;

                await vm.VideoTools.TrimVideoPreciseCommand.ExecuteAsync(null);

                Assert.IsTrue(vm.HasUnseenFailure);
                Assert.AreEqual("Không hoàn tất được.", vm.VideoTools.VideoToolStatus);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task OutputFolderIsReadWhenTheCutStarts()
    {
        using var temp = new TestHost.TempDirectory();
        string source = Path.Combine(temp.Path, "nguồn");
        Directory.CreateDirectory(source);
        string video = await VideoTestFiles.CreateAsync(source, "a.mp4", 3);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                await vm.VideoTools.OpenVideoToolFileAsync(video);
                vm.VideoTools.VideoMarkOutSeconds = 1;
                vm.SaveInSourceFolder = true;

                await vm.VideoTools.TrimVideoPreciseCommand.ExecuteAsync(null);

                Assert.HasCount(2, Directory.GetFiles(source));
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task ClosingTheAppStopsARunningCut()
    {
        using var temp = new TestHost.TempDirectory();
        string video = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 120);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            await vm.VideoTools.OpenVideoToolFileAsync(video);

            var run = vm.VideoTools.TrimVideoPreciseCommand.ExecuteAsync(null);
            vm.Dispose();
            await run;

            Assert.AreEqual("Đã dừng.", vm.VideoTools.VideoToolStatus);
        });
    }

    [TestMethod]
    public async Task WindowBindingsFollowTheViewModel()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var window = NewWindow(vm);
                vm.VideoTools.VideoToolDurationSeconds = 42;
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.AreEqual(42, window.PositionSlider.Maximum, 0.0001);
                Assert.AreSame(vm.VideoTools.MergeVideos, window.MergeList.ItemsSource);
                window.Close();
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task ReopeningTheWindowKeepsItsState()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.VideoTools.AddMergeVideos(["a.mp4", "b.mp4"]);
                NewWindow(vm).Close();

                var second = NewWindow(vm);
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.AreEqual(2, second.MergeList.Items.Count);
                second.Close();
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task HostHandsOutACopyOfTheSettings()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var copy = ((IVideoToolsHost)vm).CloneCurrentSettings();
                Assert.AreNotSame(vm.CurrentSettings, copy);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
