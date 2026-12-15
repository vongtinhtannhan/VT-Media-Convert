using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class QueueToolsViewModelTests
{
    private static List<AudioFileItem> AddItems(MainViewModel vm, string root, int count)
    {
        var items = Enumerable.Range(1, count).Select(i => new AudioFileItem
        {
            FilePath = Path.Combine(root, $"Nghe si - Bai {i}.wav"),
            FileName = $"Nghe si - Bai {i}.wav",
            Duration = TimeSpan.FromSeconds(1)
        }).ToList();
        foreach (var item in items)
        {
            File.WriteAllBytes(item.FilePath, new byte[64]);
            vm.AudioFiles.Add(item);
        }
        return items;
    }

    [TestMethod]
    public async Task OutputVariant_AddsIndependentCopyWithOwnPreset()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var item = AddItems(vm, temp.Path, 1)[0];
                var flac = vm.Presets.First(p => p.Format == OutputAudioFormat.FLAC && !p.IsAudioExtraction);

                vm.AddOutputVariant(flac, item);

                Assert.HasCount(2, vm.AudioFiles);
                var copy = vm.AudioFiles[1];
                Assert.AreNotEqual(item.Id, copy.Id);
                Assert.AreEqual(item.FilePath, copy.FilePath);
                Assert.AreEqual(OutputAudioFormat.FLAC, copy.PresetOverride!.Format);
                Assert.IsNull(item.PresetOverride);
                Assert.AreEqual(ConversionStatus.Ready, copy.Status);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task FillTagsAndNumbering_OnlyTouchTargets()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var items = AddItems(vm, temp.Path, 3);
                items[0].IsSelected = items[2].IsSelected = true;
                items[2].Artist = "Giữ nguyên";

                vm.FillTagsFromFileNames(null);
                vm.NumberTracksInOrder(null);

                Assert.AreEqual("Nghe si", items[0].Artist);
                Assert.AreEqual("Bai 1", items[0].Title);
                Assert.AreEqual("Giữ nguyên", items[2].Artist);
                Assert.AreEqual(1u, items[0].Track);
                Assert.AreEqual(2u, items[2].Track);
                Assert.AreEqual("Unknown Artist", items[1].Artist);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task SelectDuplicates_TicksCopiesButKeepsFirst()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(async () =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var items = AddItems(vm, temp.Path, 3);
                File.WriteAllBytes(items[1].FilePath, new byte[] { 9, 9, 9 });
                File.WriteAllBytes(items[2].FilePath, new byte[64]); // same as items[0]

                await vm.SelectDuplicatesAsync();

                Assert.IsFalse(items[0].IsSelected);
                Assert.IsFalse(items[1].IsSelected);
                Assert.IsTrue(items[2].IsSelected);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task CommandLineSettings_PickPresetAndOutput_OrRefuse()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                string name = vm.Presets.First(p => p.Format == OutputAudioFormat.FLAC && !p.IsAudioExtraction).Name;
                string output = Path.Combine(temp.Path, "ra");

                Assert.IsTrue(vm.ApplyCommandLineSettings(name.ToUpperInvariant(), output));
                Assert.AreEqual(OutputAudioFormat.FLAC, vm.CurrentSettings.Format);
                Assert.AreEqual(output, vm.OutputDirectory);
                Assert.IsTrue(Directory.Exists(output));

                Assert.IsFalse(vm.ApplyCommandLineSettings("không có preset này", null));
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }
}
