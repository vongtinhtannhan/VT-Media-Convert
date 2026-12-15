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
                await vm.OpenVideoToolFileAsync(video);
                Assert.AreEqual(0, vm.VideoMarkInSeconds);
                Assert.AreEqual(4, vm.VideoMarkOutSeconds, 0.2);

                vm.VideoMarkInSeconds = 3;
                vm.VideoMarkOutSeconds = 1;
                Assert.IsLessThanOrEqualTo(vm.VideoMarkOutSeconds, vm.VideoMarkInSeconds);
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
                await vm.OpenVideoToolFileAsync(video);
                vm.VideoMarkInSeconds = 1;
                vm.VideoMarkOutSeconds = 3;

                await vm.TrimVideoPreciseCommand.ExecuteAsync(null);

                Assert.IsFalse(vm.IsVideoToolBusy);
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
                var window = new VTMediaConvert.Controls.VideoToolsWindow(vm,
                    () => Task.FromException<LibVLCSharp.Shared.LibVLC>(new InvalidOperationException("không dùng trong test")));
                var panel = new VTMediaConvert.Controls.VideoAdjustPanel { DataContext = vm };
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
                vm.AddMergeVideos(["1.mp4", "2.mp4", "ghi chú.txt"]);
                CollectionAssert.AreEqual(new[] { "1.mp4", "2.mp4" }, vm.MergeVideos.Select(v => v.Path).ToList());

                vm.MoveMergeVideo(vm.MergeVideos[1], -1);
                Assert.AreEqual("2.mp4", vm.MergeVideos[0].Path);

                vm.RemoveMergeVideoCommand.Execute(vm.MergeVideos[0]);
                Assert.HasCount(1, vm.MergeVideos);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
