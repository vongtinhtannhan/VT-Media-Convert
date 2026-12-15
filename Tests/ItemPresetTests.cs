using System.IO;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class ItemPresetTests
{
    [TestMethod]
    public async Task SelectedItemsUseTheirOwnPresetAndTheRestUseTheCommonOne()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(async () =>
        {
            var converter = new TestHost.RecordingConverter();
            var vm = TestHost.CreateViewModel(temp.Path, converter);
            try
            {
                var items = AddItems(vm, temp.Path, 3);
                var flac = vm.Presets.First(p => p.Format == OutputAudioFormat.FLAC && !p.IsAudioExtraction);
                items[0].IsSelected = items[1].IsSelected = true;

                vm.ApplyPresetToSelected(flac);
                await vm.StartConversion();

                var used = converter.Calls.ToDictionary(c => c.Item, c => c.Preset.Format);
                Assert.AreEqual(OutputAudioFormat.FLAC, used[items[0]]);
                Assert.AreEqual(OutputAudioFormat.FLAC, used[items[1]]);
                Assert.AreEqual(vm.CurrentSettings.Format, used[items[2]]);
                Assert.AreNotEqual(OutputAudioFormat.FLAC, used[items[2]]);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task ItemKeepsACopyThatLaterPresetEditsDoNotChange()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var item = AddItems(vm, temp.Path, 1)[0];
                var preset = vm.Presets[0].Clone("Riêng");

                vm.ApplyPresetToSelected(preset, item);
                preset.Bitrate = "96k";

                Assert.AreEqual("320k", item.PresetOverride!.Bitrate);
                Assert.AreEqual("Riêng", item.PresetLabel);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task ClickingAnUnselectedRowChangesOnlyThatRow()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var items = AddItems(vm, temp.Path, 2);
                items[0].IsSelected = true;

                vm.ApplyPresetToSelected(vm.Presets[0], items[1]);

                Assert.IsNull(items[0].PresetOverride);
                Assert.IsNotNull(items[1].PresetOverride);

                vm.ApplyPresetToSelected(null, items[1]);
                Assert.IsNull(items[1].PresetOverride);
                Assert.AreEqual(string.Empty, items[1].PresetLabel);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task RunningItemIsLeftAloneAndFinishedItemIsQueuedAgain()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var items = AddItems(vm, temp.Path, 2);
                items[0].Status = ConversionStatus.Converting;
                items[1].Status = ConversionStatus.Completed;
                items[0].IsSelected = items[1].IsSelected = true;

                vm.ApplyPresetToSelected(vm.Presets[0]);

                Assert.IsNull(items[0].PresetOverride);
                Assert.IsNotNull(items[1].PresetOverride);
                Assert.AreEqual(ConversionStatus.Ready, items[1].Status);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task OffersVideoPresetsForVideoAndAudioPresetsForAudio()
    {
        using var temp = new TestHost.TempDirectory();
        await TestHost.WithDispatcherAsync(() =>
        {
            var vm = TestHost.CreateViewModel(temp.Path);
            try
            {
                var audio = vm.GetPresetsFor(new AudioFileItem { MediaType = MediaType.Audio });
                var video = vm.GetPresetsFor(new AudioFileItem { MediaType = MediaType.Video });

                Assert.IsTrue(audio.All(p => p.TargetMediaType == MediaType.Audio && !p.IsAudioExtraction));
                Assert.IsTrue(video.All(p => p.TargetMediaType == MediaType.Video || p.IsAudioExtraction));
                Assert.IsNotEmpty(audio);
                Assert.IsNotEmpty(video);
            }
            finally { vm.Dispose(); }
            return Task.CompletedTask;
        });
    }

    private static List<AudioFileItem> AddItems(MainViewModel vm, string root, int count)
    {
        var items = Enumerable.Range(1, count).Select(i => new AudioFileItem
        {
            FilePath = Path.Combine(root, $"bai{i}.wav"),
            FileName = $"bai{i}.wav",
            Duration = TimeSpan.FromSeconds(1)
        }).ToList();
        foreach (var item in items)
        {
            File.WriteAllBytes(item.FilePath, new byte[64]);
            vm.AudioFiles.Add(item);
        }
        return items;
    }
}
