using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>Regressions from docs/PHAN_TICH_TOAN_BO_UNG_DUNG_2026-12-23.md, group 1.</summary>
[TestClass]
[DoNotParallelize]
public class ReviewDecember23RegressionTests
{
    // --- B1: custom audio settings must not turn into a video or extraction preset ---

    [TestMethod]
    [DataRow(OutputAudioFormat.MP3, ".mp3")]
    [DataRow(OutputAudioFormat.AAC, ".m4a")]
    public Task CustomAudioSettingsAtOriginalQualityStayAPlainAudioPreset(OutputAudioFormat format, string extension) =>
        WithViewModelAsync(vm =>
        {
            vm.SelectedPreset = vm.Presets.First(p => p.TargetMediaType == MediaType.Audio);
            vm.ToggleCustomSettings();
            vm.CurrentSettings.Format = format;
            vm.CurrentSettings.Bitrate = "320k";
            vm.CurrentSettings.Resampling = ResampleQuality.None;
            vm.CurrentSettings.BitDepth = BitDepthOption.Original;

            vm.ApplyCustomSettings();

            Assert.AreEqual(MediaType.Audio, vm.CurrentSettings.TargetMediaType);
            Assert.AreEqual(format, vm.CurrentSettings.Format);
            Assert.AreEqual(extension, vm.CurrentSettings.Extension);
            Assert.IsFalse(vm.CurrentSettings.IsAudioExtraction);
            Assert.IsFalse(vm.CurrentSettings.IsStreamCopy);
            return Task.CompletedTask;
        });

    [TestMethod]
    public Task CustomSettingsEqualToABuiltInAudioPresetStillSelectIt() => WithViewModelAsync(vm =>
    {
        var flac = vm.Presets.First(p => p.Format == OutputAudioFormat.FLAC && p.Resampling == ResampleQuality.None && !p.IsAudioExtraction);
        vm.SelectedPreset = vm.Presets.First(p => p.TargetMediaType == MediaType.Audio);
        vm.ToggleCustomSettings();
        vm.CurrentSettings.Format = OutputAudioFormat.FLAC;
        vm.CurrentSettings.Resampling = ResampleQuality.None;
        vm.CurrentSettings.BitDepth = BitDepthOption.Original;

        vm.ApplyCustomSettings();

        Assert.AreSame(flac, vm.SelectedPreset);
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task ApplyingTheDialogOnAVideoPresetKeepsItsVideoSettings() => WithViewModelAsync(vm =>
    {
        vm.SelectVideoTab();
        vm.SelectedPreset = vm.Presets.First(p => p.VideoCodec == OutputVideoCodec.HEVC_H265);

        vm.ToggleCustomSettings();
        vm.ApplyCustomSettings();
        Assert.AreEqual(OutputVideoCodec.HEVC_H265, vm.CurrentSettings.VideoCodec);

        vm.ToggleCustomSettings();
        vm.CurrentSettings.NormalizeLoudness = true;
        vm.ApplyCustomSettings();

        Assert.AreEqual(MediaType.Video, vm.CurrentSettings.TargetMediaType);
        Assert.AreEqual(OutputVideoCodec.HEVC_H265, vm.CurrentSettings.VideoCodec);
        Assert.IsTrue(vm.CurrentSettings.NormalizeLoudness);
        CollectionAssert.Contains(vm.FilteredPresets, vm.SelectedPreset);
        return Task.CompletedTask;
    });

    // --- B2: automatic crop on a video stored sideways (phones) ---

    [TestMethod]
    [DataRow(false, 96, 160)]
    [DataRow(true, 96, 120)]
    public async Task AutoCropKeepsTheWholePictureOfARotatedVideo(bool blackBars, int width, int height)
    {
        using var folder = new TestHost.TempDirectory();
        string stored = Path.Combine(folder.Path, "stored.mp4"), phone = Path.Combine(folder.Path, "phone.mp4");
        // The bars sit left and right in the stored picture: top and bottom once it is turned.
        string source = blackBars ? "color=white:s=120x96:r=25:d=2,pad=160:96:20:0:black" : "color=white:s=160x96:r=25:d=2";
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", source, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-y", stored]);
        await TestHost.RunFfmpegAsync(["-display_rotation", "90", "-i", stored, "-c", "copy", "-y", phone]);
        var item = (await new AudioMetadataService().ReadMetadataAsync(phone))!;
        var preset = VideoTestFiles.Preset();
        preset.AutoCropBlackBars = true;

        bool converted = await new FfmpegAudioConverterService().ConvertAsync(item, preset, folder.Path, default);

        Assert.IsTrue(converted, item.ErrorMessage);
        var output = await VideoTestFiles.ProbeAsync(item.OutputFilePath!);
        Assert.AreEqual((width, height), (output.DisplayWidth, output.DisplayHeight));
    }

    // --- B3: "remove EXIF" must also remove what FFmpeg carries as frame side data ---

    [TestMethod]
    [DataRow(ImageOutputFormat.PNG, false)]
    [DataRow(ImageOutputFormat.PNG, true)]
    [DataRow(ImageOutputFormat.JPEG, false)]
    [DataRow(ImageOutputFormat.WebP, false)]
    [DataRow(ImageOutputFormat.TIFF, false)]
    [DataRow(ImageOutputFormat.AVIF, false)]
    public async Task StripExifLeavesNoCameraData(ImageOutputFormat format, bool withWatermark)
    {
        using var folder = new TestHost.TempDirectory();
        string photo = await CreatePhotoWithExifAsync(folder.Path);
        var edits = withWatermark
            ? ImageEditOptions.None with { WatermarkPath = await ImageTestFiles.CreateAsync(folder.Path, "mark.png", 16, 16, "red") }
            : null;
        var item = new ImageFileItem { FilePath = photo, FileName = "photo.jpg" };

        bool converted = await new ImageConversionService().ConvertAsync(item, format, ImageQuality.High,
            ImageResizePreset.Original, Path.Combine(folder.Path, "out"), default, stripExif: true, edits: edits);

        Assert.IsTrue(converted, item.ErrorMessage);
        string bytes = Encoding.Latin1.GetString(File.ReadAllBytes(item.OutputFilePath!));
        Assert.IsFalse(bytes.Contains(CameraName), "The camera name is still in the output.");
    }

    [TestMethod]
    public async Task PngKeepsExifWhenItIsNotStripped()
    {
        using var folder = new TestHost.TempDirectory();
        var item = new ImageFileItem { FilePath = await CreatePhotoWithExifAsync(folder.Path), FileName = "photo.jpg" };

        Assert.IsTrue(await new ImageConversionService().ConvertAsync(item, ImageOutputFormat.PNG, ImageQuality.High,
            ImageResizePreset.Original, Path.Combine(folder.Path, "out"), default, stripExif: false), item.ErrorMessage);

        StringAssert.Contains(Encoding.Latin1.GetString(File.ReadAllBytes(item.OutputFilePath!)), CameraName);
    }

    // --- B8: cancelling an import is not an error ---

    [TestMethod]
    public Task CancellingAnImportStartedFromAButtonRaisesNoError() => WithViewModelAsync(async vm =>
    {
        string folder = Path.Combine(vm.OutputDirectory, "in");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 300; i++) File.WriteAllText(Path.Combine(folder, $"{i}.mp3"), "x");
        Exception? unhandled = null;
        Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => { unhandled = e.Exception; e.Handled = true; };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.OverallProgressText) && vm.OverallProgressText.StartsWith("Đang nạp thông tin"))
                vm.CancelImport();
        };

        var command = new AsyncRelayCommand(() => vm.ImportCategorizedPathsAsync([folder])); // what "Thêm thư mục" does
        command.Execute(null);
        while (command.IsRunning) await Task.Delay(10);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Assert.IsNull(unhandled);
        Assert.IsFalse(vm.IsImporting);
        Assert.AreEqual("Đã hủy nhập tệp.", vm.OverallProgressText);
    });

    [TestMethod]
    public async Task CancellingACommandLineImportDoesNotStartTheConversion()
    {
        var converter = new TestHost.RecordingConverter();
        await WithViewModelAsync(async vm =>
        {
            string file = Path.Combine(vm.OutputDirectory, "song.mp3");
            File.WriteAllText(file, "x");
            vm.AudioFiles.Add(new AudioFileItem { FilePath = file, FileName = "song.mp3" });
            string other = Path.Combine(vm.OutputDirectory, "other.mp3");
            File.WriteAllText(other, "x");
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.OverallProgressText) && vm.OverallProgressText.StartsWith("Đang nạp thông tin"))
                    vm.CancelImport();
            };

            try { await vm.HandleCommandLineAsync([file, other], startConversion: true); }
            catch (OperationCanceledException) { }
        }, converter);

        Assert.IsEmpty(converter.Calls);
    }

    // --- P1: the GPU limit is for video jobs only ---

    [TestMethod]
    public async Task AudioJobsAreNotLimitedByTheGpuSetting()
    {
        var converter = new ParallelConverter();
        await WithViewModelAsync(async vm =>
        {
            vm.UseAutomaticPerformanceTuning = true;
            vm.SelectedPreset = vm.Presets.First(p => p.TargetMediaType == MediaType.Audio);
            Assert.IsTrue(vm.CurrentSettings.UseGpuAcceleration);
            for (int i = 0; i < 12; i++)
            {
                string file = Path.Combine(vm.OutputDirectory, $"{i}.mp3");
                File.WriteAllText(file, "x");
                vm.AudioFiles.Add(new AudioFileItem { FilePath = file, FileName = $"{i}.mp3", Duration = TimeSpan.FromSeconds(5) });
            }
            await vm.StartConversion();
        }, converter);

        Assert.AreEqual(Math.Min(12, PerformanceProfile.GetRecommendedWorkerCount(gpuAcceleration: false)), converter.Highest);
    }

    // --- P2: conversion history stays small ---

    [TestMethod]
    public async Task HistoryFileIsTrimmedToTheNewestEntries()
    {
        using var folder = new TestHost.TempDirectory();
        string? previousRoot = AppPaths.RootOverride;
        AppPaths.RootOverride = folder.Path;
        try
        {
            Directory.CreateDirectory(AppPaths.RoamingDirectory);
            string history = Path.Combine(AppPaths.RoamingDirectory, "history.jsonl");
            string filler = new('x', 400);
            File.WriteAllLines(history, Enumerable.Range(0, 6000).Select(i => JsonSerializer.Serialize(new { Number = i, Error = filler })));
            string source = Path.Combine(folder.Path, "tone.wav");
            await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "sine=d=1", "-y", source]);
            var item = (await new AudioMetadataService().ReadMetadataAsync(source))!;

            Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, new ConversionPreset(), folder.Path, default), item.ErrorMessage);

            string[] lines = File.ReadAllLines(history);
            Assert.HasCount(2000, lines);
            StringAssert.Contains(lines[^1], "\"Completed\"");
            StringAssert.Contains(lines[^2], "\"Number\":5999");
        }
        finally { AppPaths.RootOverride = previousRoot; }
    }

    [TestMethod]
    public void EstimateUsesTheMedianOfMatchingEntriesAndSkipsDamagedLines()
    {
        using var folder = new TestHost.TempDirectory();
        string? previousRoot = AppPaths.RootOverride;
        AppPaths.RootOverride = folder.Path;
        try
        {
            var preset = new ConversionPreset();
            Assert.IsNull(ConversionEstimateService.LoadRecent().Estimate(preset, 100, gpuUsed: false));
            string Entry(double seconds, bool gpu = false, string status = "Completed") => JsonSerializer.Serialize(new
            {
                Status = status, ProfileKey = ConversionEstimateService.GetProfileKey(preset),
                SourceDurationSeconds = 100.0, ProcessingDurationSeconds = seconds, GpuUsed = gpu
            });
            foreach (string line in new[] { Entry(10), Entry(20), Entry(90), Entry(50, gpu: true), Entry(1, status: "Failed"), "{damaged" })
                ConversionEstimateService.Append(line);

            var history = ConversionEstimateService.LoadRecent();

            Assert.AreEqual(TimeSpan.FromSeconds(40), history.Estimate(preset, 200, gpuUsed: false));
            Assert.AreEqual(TimeSpan.FromSeconds(100), history.Estimate(preset, 200, gpuUsed: true));
            Assert.IsNull(history.Estimate(new ConversionPreset { Format = OutputAudioFormat.FLAC }, 200, gpuUsed: false));
        }
        finally { AppPaths.RootOverride = previousRoot; }
    }

    private const string CameraName = "VTTestCamera";

    /// <summary>A JPEG whose EXIF block holds only a camera make.</summary>
    private static async Task<string> CreatePhotoWithExifAsync(string directory)
    {
        string path = Path.Combine(directory, "photo.jpg");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "color=blue:s=64x48:d=1", "-frames:v", "1", "-update", "1", "-y", path]);
        byte[] make = Encoding.ASCII.GetBytes(CameraName + "\0");
        byte[] exif =
        [
            .. "Exif\0\0"u8, .. "II"u8, 42, 0, 8, 0, 0, 0, // little-endian TIFF, first directory at 8
            1, 0,                                          // one entry
            0x0F, 0x01, 2, 0, (byte)make.Length, 0, 0, 0, 26, 0, 0, 0, // Make, ASCII, stored at 26
            0, 0, 0, 0, .. make
        ];
        byte[] jpeg = File.ReadAllBytes(path);
        int length = exif.Length + 2;
        File.WriteAllBytes(path, [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. exif, .. jpeg[2..]]);
        return path;
    }

    private static Task WithViewModelAsync(Func<MainViewModel, Task> test, IAudioConverterService? converter = null) =>
        TestHost.WithDispatcherAsync(async () =>
        {
            using var folder = new TestHost.TempDirectory();
            var vm = TestHost.CreateViewModel(folder.Path, converter);
            try { await test(vm); }
            finally { vm.Dispose(); }
        });

    private sealed class ParallelConverter : IAudioConverterService
    {
        private int _running;
        public int Highest { get; private set; }

        public bool CheckFfmpegAvailable(out string versionInfo)
        {
            versionInfo = "";
            return true;
        }

        public async Task<bool> ConvertAsync(AudioFileItem item, ConversionPreset preset, string outputDirectory,
            CancellationToken cancellationToken, IProgress<ConversionProgressInfo>? progress = null)
        {
            int running = Interlocked.Increment(ref _running);
            lock (this) Highest = Math.Max(Highest, running);
            await Task.Delay(100, cancellationToken);
            Interlocked.Decrement(ref _running);
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = "invalid data found"; // not retried automatically
            return false;
        }
    }
}
