using System.Windows.Shell;
using VTMediaConvert.Helpers;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class TaskbarProgressTests
{
    [TestMethod]
    [DataRow(false, false, false, 70d, TaskbarItemProgressState.None, 0d)]
    [DataRow(true, false, false, 50d, TaskbarItemProgressState.Normal, 0.5d)]
    [DataRow(true, true, false, 25d, TaskbarItemProgressState.Paused, 0.25d)]
    [DataRow(false, false, true, 100d, TaskbarItemProgressState.Error, 1d)]
    [DataRow(true, false, false, 250d, TaskbarItemProgressState.Normal, 1d)]
    public void MapsTaskStateToTheTaskbar(bool running, bool paused, bool failed, double percent,
        TaskbarItemProgressState state, double value)
    {
        var result = TaskbarProgress.From(running, paused, failed, percent);

        Assert.AreEqual(state, result.State);
        Assert.AreEqual(value, result.Value, 0.0001);
    }

    [TestMethod]
    public async Task ProgressFollowsTheRunningTaskEvenOnAnotherTab()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                vm.IsImageConverting = true;
                vm.ImageOverallProgress = 40;
                vm.SelectAudioTab();

                Assert.AreEqual(40, vm.RunningTaskPercent, 0.0001);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
