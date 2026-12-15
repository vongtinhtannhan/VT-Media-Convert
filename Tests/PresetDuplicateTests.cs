using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>Reopening the app must not add copies of the preset that was in use.</summary>
[TestClass]
[DoNotParallelize] // each test points the process-wide data folder at its own directory
public sealed class PresetDuplicateTests
{
    [TestMethod]
    public void BuiltInPresetsKeepTheSameIdBetweenLaunches()
    {
        var first = ConversionPreset.GetDefaultPresets().Select(p => p.Id).ToList();
        var second = ConversionPreset.GetDefaultPresets().Select(p => p.Id).ToList();

        CollectionAssert.AreEqual(first, second);
        CollectionAssert.AllItemsAreUnique(first);
    }

    [TestMethod]
    public async Task ReopeningWithAnUnchangedPresetAddsNoCopy()
    {
        await RunSessionsAsync(
            vm => vm.CurrentSettings.Id = Guid.NewGuid().ToString(), // files written by older versions
            vm =>
            {
                Assert.HasCount(ConversionPreset.GetDefaultPresets().Count, vm.Presets);
                Assert.AreEqual(ConversionPreset.GetDefaultPresets()[0].Name, vm.SelectedPreset!.Name);
            });
    }

    [TestMethod]
    public async Task ReopeningWithEditedSettingsKeepsThemInOneSeparatelyNamedEntry()
    {
        Action<MainViewModel> check = vm =>
        {
            Assert.AreEqual("128k", vm.CurrentSettings.Bitrate);
            Assert.HasCount(ConversionPreset.GetDefaultPresets().Count + 1, vm.Presets);
            CollectionAssert.AllItemsAreUnique(vm.Presets.Select(p => p.Name).ToList());
        };

        await RunSessionsAsync(vm => vm.CurrentSettings.Bitrate = "128k", check, check);
    }

    /// <summary>Runs each step in its own app session sharing one data folder.</summary>
    private static async Task RunSessionsAsync(params Action<MainViewModel>[] sessions)
    {
        using var temp = new TestHost.TempDirectory();
        string? previousRoot = AppPaths.RootOverride;
        AppPaths.RootOverride = temp.Path;
        try
        {
            string source = Path.Combine(temp.Path, "a.wav");
            File.WriteAllBytes(source, new byte[64]);
            foreach (var session in sessions)
            {
                await TestHost.WithDispatcherAsync(() =>
                {
                    var vm = TestHost.CreateViewModel(temp.Path);
                    try
                    {
                        // A queued file makes the queue snapshot carry the settings too.
                        if (vm.AudioFiles.Count == 0)
                            vm.AudioFiles.Add(new AudioFileItem { FilePath = source, FileName = "a.wav" });
                        session(vm);
                    }
                    finally { vm.Dispose(); }
                    return Task.CompletedTask;
                });
            }
        }
        finally { AppPaths.RootOverride = previousRoot; }
    }
}
