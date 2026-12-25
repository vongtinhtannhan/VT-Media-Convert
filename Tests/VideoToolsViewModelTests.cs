using System.IO;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class VideoToolsViewModelTests
{
    [TestMethod]
    public async Task OpeningAVideoSelectsItsWholeLengthAndTheMarksStayInOrder()
    {
        using var temp = new TestHost.TempDirectory();
        string video = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 4);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                await vm.VideoTools.OpenVideoToolFileAsync(video);
                Assert.AreEqual(0, vm.VideoTools.VideoMarkInSeconds);
                Assert.AreEqual(4, vm.VideoTools.VideoMarkOutSeconds, 0.2);

                vm.VideoTools.VideoMarkInSeconds = 3;
                vm.VideoTools.VideoMarkOutSeconds = 1;
                Assert.IsLessThanOrEqualTo(vm.VideoTools.VideoMarkOutSeconds, vm.VideoTools.VideoMarkInSeconds);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task TrimUsesTheMarksAndLeavesTheAppIdleAfterwards()
    {
        using var temp = new TestHost.TempDirectory();
        string video = await VideoTestFiles.CreateAsync(temp.Path, "a.mp4", 4);

        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.OutputDirectory = Path.Combine(temp.Path, "out");
                await vm.VideoTools.OpenVideoToolFileAsync(video);
                vm.VideoTools.VideoMarkInSeconds = 1;
                vm.VideoTools.VideoMarkOutSeconds = 3;

                await vm.VideoTools.TrimVideoPreciseCommand.ExecuteAsync(null);

                Assert.IsFalse(vm.VideoTools.IsVideoToolBusy);
                Assert.IsFalse(vm.IsAnyTaskRunning);
                string output = Directory.GetFiles(vm.OutputDirectory).Single();
                Assert.AreEqual(2, (await VideoTestFiles.ProbeAsync(output)).Duration.TotalSeconds, 0.15);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task WindowAndSettingsPanelLoad()
    {
        using var temp = new TestHost.TempDirectory();

        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var window = TestHost.LoadXaml(() => new VTMediaConvert.Controls.VideoToolsWindow(vm.VideoTools,
                    () => Task.FromException<LibVLCSharp.Shared.LibVLC>(new InvalidOperationException("không dùng trong test"))));
                var panel = TestHost.LoadXaml(() => new VTMediaConvert.Controls.VideoAdjustPanel { DataContext = vm });
                Assert.IsNotNull(window.Content);
                Assert.IsNotNull(panel.Content);
                window.Close();
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task MergeListKeepsTheChosenOrder()
    {
        using var temp = new TestHost.TempDirectory();

        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.VideoTools.AddMergeVideos(["1.mp4", "2.mp4", "ghi chú.txt"]);
                CollectionAssert.AreEqual(new[] { "1.mp4", "2.mp4" }, vm.VideoTools.MergeVideos.Select(v => v.Path).ToList());

                vm.VideoTools.MoveMergeVideo(vm.VideoTools.MergeVideos[1], -1);
                Assert.AreEqual("2.mp4", vm.VideoTools.MergeVideos[0].Path);

                vm.VideoTools.RemoveMergeVideoCommand.Execute(vm.VideoTools.MergeVideos[0]);
                Assert.HasCount(1, vm.VideoTools.MergeVideos);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
