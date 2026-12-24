using VTMediaConvert.Services;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class KeepAwakeTests
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

    [TestMethod]
    public void AsksWindowsOnlyWhenTheStateChanges()
    {
        var calls = new List<uint>();
        var service = new KeepAwakeService(flags => { calls.Add(flags); return 0; });

        service.Set(false);
        service.Set(true);
        service.Set(true);
        service.Set(false);

        CollectionAssert.AreEqual(new[] { Continuous | SystemRequired, Continuous }, calls);
    }

    [TestMethod]
    public async Task EveryKindOfTaskKeepsTheComputerAwakeUntilItEnds()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            var calls = new List<uint>();
            vm.KeepAwake = new KeepAwakeService(flags => { calls.Add(flags); return 0; });
            try
            {
                Action<bool>[] tasks =
                [
                    value => vm.IsConverting = value,
                    value => vm.IsImageConverting = value,
                    value => vm.IsAiBusy = value,
                    value => vm.IsAudioEditing = value,
                    value => vm.IsAudioCdBusy = value,
                    value => vm.VideoTools.IsVideoToolBusy = value
                ];
                foreach (var set in tasks)
                {
                    calls.Clear();
                    set(true);
                    Assert.IsTrue(vm.IsAnyTaskRunning);
                    set(false);
                    Assert.IsFalse(vm.IsAnyTaskRunning);
                    CollectionAssert.AreEqual(new[] { Continuous | SystemRequired, Continuous }, calls);
                }
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task PausedQueueLetsTheComputerSleep()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            var calls = new List<uint>();
            vm.KeepAwake = new KeepAwakeService(flags => { calls.Add(flags); return 0; });
            try
            {
                vm.IsConverting = true;
                vm.IsQueuePaused = true;
                Assert.AreEqual(Continuous, calls[^1]);
                vm.IsQueuePaused = false;
                Assert.AreEqual(Continuous | SystemRequired, calls[^1]);
                vm.IsConverting = false;
                Assert.AreEqual(Continuous, calls[^1]);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
