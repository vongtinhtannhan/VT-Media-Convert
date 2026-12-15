using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

[TestClass]
public sealed class NovemberAuditRegressionTests
{
    [TestMethod]
    [DataRow(OutputVideoCodec.AV1, VideoContainer.MKV, VideoAudioCodec.AAC, "av1")]
    [DataRow(OutputVideoCodec.VP9, VideoContainer.WebM, VideoAudioCodec.Opus, "vp9")]
    public async Task CpuVideoQualityModeProducesValidOutput(
        OutputVideoCodec codec, VideoContainer container, VideoAudioCodec audio, string expectedCodec)
    {
        using var fixture = new FixtureDirectory();
        var item = await CreateVideoAsync(fixture.Path);
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video,
            VideoCodec = codec,
            VideoContainer = container,
            VideoAudioCodec = audio,
            UseGpuAcceleration = false
        };

        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, preset, fixture.Path, default), item.ErrorMessage);
        var probe = await FfprobeService.ProbeAsync(item.OutputFilePath!);
        Assert.IsNotNull(probe);
        Assert.AreEqual(expectedCodec, probe.VideoCodec);
        Assert.IsTrue(probe.HasAudio);
    }

    [TestMethod]
    [DataRow(OutputVideoCodec.H264, VideoAudioCodec.Opus)]
    [DataRow(OutputVideoCodec.VP9, VideoAudioCodec.AAC)]
    public async Task IncompatibleWebMSettingsFailBeforeCreatingOutput(OutputVideoCodec codec, VideoAudioCodec audio)
    {
        using var fixture = new FixtureDirectory();
        var item = new AudioFileItem { FilePath = "source.mkv" };
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.WebM,
            VideoCodec = codec, VideoAudioCodec = audio
        };

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await new FfmpegAudioConverterService().ConvertAsync(item, preset, fixture.Path, default));
        StringAssert.Contains(error.Message, "WebM");
        Assert.IsNull(item.OutputFilePath);
    }

    [TestMethod]
    [DataRow(MediaType.Video)]
    [DataRow(MediaType.Audio)]
    public async Task OutputVerificationAllowsMediaThatShouldHaveNoSubtitles(MediaType outputType)
    {
        using var fixture = new FixtureDirectory();
        var item = await CreateVideoAsync(fixture.Path);
        var preset = new ConversionPreset
        {
            TargetMediaType = outputType,
            VideoContainer = VideoContainer.MKV,
            SubtitleHandling = SubtitleHandling.AllCompatible,
            IsStreamCopy = outputType == MediaType.Video,
            Format = OutputAudioFormat.FLAC
        };
        if (outputType == MediaType.Audio)
        {
            item.SelectedSubtitleStreamIndex = 0;
            item.ExternalSubtitlePath = Path.Combine(fixture.Path, "old.srt");
        }

        Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, preset, fixture.Path, default), item.ErrorMessage);
        await MainViewModel.VerifyConvertedOutputAsync(item, preset, default, deepOutputVerification: false);
        Assert.AreEqual(ConversionStatus.Completed, item.Status, item.ErrorMessage);
    }

    [TestMethod]
    public async Task MissingExplicitSubtitleIsReportedByEncoder()
    {
        using var fixture = new FixtureDirectory();
        var item = await CreateVideoAsync(fixture.Path);
        var preset = new ConversionPreset
        {
            TargetMediaType = MediaType.Video, VideoContainer = VideoContainer.MKV, IsStreamCopy = true,
            SubtitleHandling = SubtitleHandling.Selected, SubtitleStreamIndex = 0
        };

        Assert.IsFalse(await new FfmpegAudioConverterService().ConvertAsync(item, preset, fixture.Path, default));
        Assert.AreEqual(ConversionStatus.Failed, item.Status);
        Assert.IsFalse(File.Exists(item.OutputFilePath));
    }

    [TestMethod]
    public async Task WatchFolderStopCancelsWaitingFile()
    {
        using var fixture = new FixtureDirectory();
        using var watcher = new WatchFolderService();
        var imported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.FileDetectedAsync += (_, _) => { imported.TrySetResult(); return Task.CompletedTask; };
        watcher.Start(fixture.Path);
        using (var writer = File.Open(Path.Combine(fixture.Path, "locked.wav"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            writer.WriteByte(1);
            await Task.Delay(1000);
            watcher.Stop();
        }

        await Assert.ThrowsExactlyAsync<TimeoutException>(async () => await imported.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsFalse(watcher.IsWatching);
    }

    [TestMethod]
    public async Task WatchFolderNotifiesForAnOverwrite()
    {
        using var fixture = new FixtureDirectory();
        using var watcher = new WatchFolderService();
        string input = Path.Combine(fixture.Path, "source.wav");
        await File.WriteAllBytesAsync(input, [1]);
        var imported = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.FileDetectedAsync += (path, _) => { imported.TrySetResult(path); return Task.CompletedTask; };

        watcher.Start(fixture.Path);
        await File.WriteAllBytesAsync(input, [1, 2, 3]);

        Assert.AreEqual(input, await imported.Task.WaitAsync(TimeSpan.FromSeconds(6)));
    }

    [TestMethod]
    public async Task WatchFolderConvertsOnlyTheNewVersionAndPreservesPreviousOutput()
    {
        using var fixture = new FixtureDirectory();
        string input = Path.Combine(fixture.Path, "watched.wav");
        string manual = Path.Combine(fixture.Path, "manual.wav");
        string previousOutput = Path.Combine(fixture.Path, "previous.wav");
        await CreateWavAsync(input);
        File.Copy(input, manual);
        File.Copy(input, previousOutput);
        var converter = new RecordingConverter();
        await WithDispatcherAsync(async () =>
        {
            using var vm = CreateViewModel(fixture.Path, converter);
            vm.AudioFiles.Add(new AudioFileItem { FilePath = manual });
            var original = await vm.ImportWatchFolderFileAsync(input, default);
            Assert.IsNotNull(original);
            original.Status = ConversionStatus.Completed;
            original.OutputFilePath = previousOutput;
            string replacement = Path.Combine(fixture.Path, "replacement.wav");
            await CreateWavAsync(replacement, "0.5");
            File.Copy(replacement, input, overwrite: true);

            await vm.ProcessWatchFolderFileAsync(input, default);
            await vm.ProcessWatchFolderFileAsync(input, default);
            var converted = converter.Calls.Single();
            Assert.AreEqual(input, converted.Item.FilePath);
            Assert.AreNotSame(original, converted.Item);
            Assert.HasCount(3, vm.AudioFiles);
            Assert.AreEqual(ConversionStatus.Ready, vm.AudioFiles[0].Status);
            Assert.AreEqual(ConversionStatus.Completed, original.Status);
            Assert.IsTrue(File.Exists(previousOutput));
        });
    }

    [TestMethod]
    public async Task RipSelectionRunsOnlyTheSelectedChapterAndRestoresDvdDirectory()
    {
        using var fixture = new FixtureDirectory();
        string dvd = Directory.CreateDirectory(Path.Combine(fixture.Path, "VIDEO_TS")).FullName;
        var disc = new DiscRipInfo { SourcePath = dvd, DiscType = DiscType.DVD, DiscLabel = "DVD" };
        var title = new DiscTitleItem
        {
            TitleIndex = 1, IsSelected = true, FfmpegInputPath = dvd, IsDirectDvdVideoInput = true,
            Duration = TimeSpan.FromMinutes(2)
        };
        var chapter = new DiscChapterItem { ChapterIndex = 1, IsSelected = true, End = TimeSpan.FromSeconds(5) };
        title.Chapters.Add(chapter);
        disc.Titles.Add(title);
        var converter = new RecordingConverter();

        await WithDispatcherAsync(async () =>
        {
            using (var vm = CreateViewModel(fixture.Path, converter))
            {
                vm.CurrentDiscInfo = disc;
                vm.SelectDiscRipTab();
                vm.SelectedDiscRipMode = DiscRipMode.AudioExtraction;
                vm.AddDiscTitleToQueue(title);
                vm.AudioFiles.Add(new AudioFileItem { FilePath = "unrelated.wav" });
                await vm.StartSelectedDiscRipAsync();

                var converted = converter.Calls.Single();
                Assert.AreEqual(1, converted.Item.DiscChapterIndex);
                Assert.AreEqual(chapter.Duration, converted.Item.Duration);
                Assert.AreEqual(MediaType.Audio, converted.Preset.TargetMediaType);
                Assert.AreEqual(OutputAudioFormat.FLAC, converted.Preset.Format);
                Assert.AreEqual(ConversionStatus.Ready, vm.AudioFiles[0].Status);
                Assert.AreEqual(ConversionStatus.Ready, vm.AudioFiles[1].Status);
            }

            var store = GetQueueStore(fixture.Path);
            var snapshot = store.Load();
            Assert.IsNotNull(snapshot);
            var oldChapter = snapshot.Items.Single(item => item.DiscChapterIndex == 1);
            oldChapter.Duration = title.Duration;
            oldChapter.Status = ConversionStatus.Failed;
            oldChapter.ErrorMessage = "Không tìm thấy file nguồn khi khôi phục hàng đợi. Hãy kết nối lại ổ đĩa rồi thử lại.";
            var legacy = oldChapter.ToAudioFileItem();
            Assert.AreEqual(chapter.Duration, legacy.Duration);
            store.Save([legacy], new ConversionPreset(), fixture.Path, "{OriginalName}", false, false);
            using var restored = CreateViewModel(fixture.Path, converter);
            Assert.AreEqual(ConversionStatus.Ready, restored.AudioFiles.Single().Status);
        });
    }

    [TestMethod]
    public async Task FolderImportFindsCueAndKeepsBothRelativeBranchesAfterRestore()
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "source");
        string first = Directory.CreateDirectory(Path.Combine(source, "A", "Album")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(source, "B", "Album")).FullName;
        await CreateWavAsync(Path.Combine(first, "source.wav"));
        await CreateWavAsync(Path.Combine(second, "source.wav"));
        await File.WriteAllTextAsync(Path.Combine(first, "source.cue"), """
            FILE "source.wav" WAVE
              TRACK 01 AUDIO
                TITLE "First"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Second"
                INDEX 01 00:00:37
            """);

        await WithDispatcherAsync(async () =>
        {
            using (var vm = CreateViewModel(fixture.Path))
            {
                await vm.ProcessImportedPathsAsync([source, first]);
                Assert.HasCount(3, vm.AudioFiles);
                Assert.AreEqual(2, vm.AudioFiles.Count(item => item.IsCueTrack));
            }

            using var restored = CreateViewModel(fixture.Path);
            var output = Path.Combine(fixture.Path, "output");
            var resolved = restored.AudioFiles.Select(item =>
                MainViewModel.ResolveOutputDirectory(item, output, saveInSourceFolder: false, preserveFolderStructure: true)).ToArray();
            CollectionAssert.AreEquivalent(new[] { Path.Combine(output, "A", "Album"), Path.Combine(output, "B", "Album") },
                resolved.Distinct().ToArray());
        });
    }

    [TestMethod]
    [DataRow(OutputAudioFormat.FLAC)]
    [DataRow(OutputAudioFormat.MP3)]
    [DataRow(OutputAudioFormat.AAC)]
    [DataRow(OutputAudioFormat.ALAC)]
    public async Task AppliedCoverIsSharedInTheSnapshotAndEmbeddedInOutput(OutputAudioFormat format)
    {
        using var fixture = new FixtureDirectory();
        string first = Path.Combine(fixture.Path, "first.wav");
        string second = Path.Combine(fixture.Path, "second.wav");
        string cover = Path.Combine(fixture.Path, "cover.png");
        await CreateWavAsync(first);
        File.Copy(first, second);
        await RunFfmpegAsync(["-f", "lavfi", "-i", "color=red:s=32x32", "-frames:v", "1", cover]);
        var bytes = await File.ReadAllBytesAsync(cover);

        await WithDispatcherAsync(async () =>
        {
            using (var vm = CreateViewModel(fixture.Path))
            {
                vm.SelectAudioTab();
                await vm.ProcessImportedPathsAsync([first, second]);
                vm.OpenTagEditor();
                vm.TagEditorCoverArtBytes = bytes;
                vm.TagEditorCoverArt = FormatHelpers.BytesToBitmapImage(bytes, 200);
                vm.ApplyTagEditor();
            }

            var queue = GetQueueStore(fixture.Path).Load();
            Assert.IsNotNull(queue);
            Assert.HasCount(1, queue.CoverArtOverrides);
            Assert.AreEqual(queue.Items[0].CoverArtId, queue.Items[1].CoverArtId);
            using var restored = CreateViewModel(fixture.Path);
            var item = restored.AudioFiles[0];
            Assert.IsTrue(item.HasCoverArt);
            var preset = new ConversionPreset { Format = format, PreserveCoverArt = true };
            Assert.IsTrue(await new FfmpegAudioConverterService().ConvertAsync(item, preset, fixture.Path, default), item.ErrorMessage);
            var probe = await FfprobeService.ProbeAsync(item.OutputFilePath!);
            Assert.IsNotNull(probe);
            Assert.IsTrue(probe.HasAudio);
            Assert.IsTrue(probe.HasVideo);
            Assert.AreEqual("png", probe.VideoCodec);
        });
    }

    [TestMethod]
    [DataRow("pcm_f32le", "flt", 32)]
    [DataRow("pcm_f64le", "dbl", 64)]
    public void FallbackProbeRecognizesFloatPcmPrecision(string codec, string sampleFormat, int bits)
    {
        var probe = FfprobeService.ParseFfmpegInputInfo($"Stream #0:0: Audio: {codec}, 44100 Hz, mono, {sampleFormat}, 1411 kb/s");
        Assert.IsNotNull(probe);
        Assert.AreEqual(bits, probe.BitsPerSample);
        Assert.AreEqual(bits, probe.AudioTracks.Single().BitsPerSample);
    }

    private static ConversionQueueStore GetQueueStore(string root) => new(Path.Combine(root, "queue.json"));

    [TestMethod]
    public async Task MixedDropRoutesFilesAndKeepsQueueActionsInTheActiveTab()
    {
        using var fixture = new FixtureDirectory();
        var video = await CreateVideoAsync(fixture.Path);
        string folder = Directory.CreateDirectory(Path.Combine(fixture.Path, "album")).FullName;
        string audio = Path.Combine(folder, "track.wav");
        string image = Path.Combine(folder, "cover.png");
        string unsupported = Path.Combine(fixture.Path, "readme.txt");
        await CreateWavAsync(audio);
        await RunFfmpegAsync(["-f", "lavfi", "-i", "color=red:s=32x32", "-frames:v", "1", image]);
        await File.WriteAllTextAsync(unsupported, "plain text");

        await WithDispatcherAsync(async () =>
        {
            var converter = new RecordingConverter();
            using var vm = CreateViewModel(fixture.Path, converter);
            vm.SelectImageTab();

            await vm.ImportCategorizedPathsAsync([unsupported, video.FilePath, folder, image]);

            Assert.IsTrue(vm.IsVideoTab);
            Assert.AreEqual(video.FilePath, vm.VisibleAudioFiles.Cast<AudioFileItem>().Single().FilePath);
            Assert.AreEqual(image, vm.ImageFiles.Single().FilePath);
            Assert.HasCount(2, vm.AudioFiles);
            Assert.AreEqual(folder, vm.AudioFiles.Single(item => !item.IsVideo).ImportRootDirectory);

            await vm.StartConversion();
            Assert.AreEqual(video.FilePath, converter.Calls.Single().Item.FilePath);

            await vm.HandleCommandLineAsync([image], startConversion: false);
            Assert.IsTrue(vm.IsImageTab);
            Assert.HasCount(1, vm.ImageFiles);

            await vm.ImportCategorizedPathsAsync([audio]);
            Assert.IsTrue(vm.IsAudioTab);
            Assert.AreEqual(audio, vm.VisibleAudioFiles.Cast<AudioFileItem>().Single().FilePath);
            vm.ClearAll();
            Assert.IsFalse(vm.HasFiles);
            Assert.AreEqual(video.FilePath, vm.AudioFiles.Single().FilePath);
        });
    }

    [TestMethod]
    public async Task TrimButtonsKeepValidBoundsForAudioShorterThanOneStep()
    {
        using var fixture = new FixtureDirectory();
        string input = Path.Combine(fixture.Path, "short.wav");
        await CreateWavAsync(input, "0.05");

        await WithDispatcherAsync(async () =>
        {
            var vm = CreateViewModel(fixture.Path);
            try
            {
                var metadata = await new AudioMetadataService().ReadMetadataAsync(input);
                Assert.IsNotNull(metadata);
                Assert.AreEqual(TimeSpan.FromMilliseconds(50), metadata.Duration);
                vm.TrimSegment = new AudioEditSegment { FilePath = input, SourceDuration = metadata.Duration };
                vm.TrimEndSeconds = metadata.Duration.TotalSeconds;

                vm.AdjustTrimStartCommand.Execute("0.1");
                vm.AdjustTrimEndCommand.Execute("-0.1");

                Assert.AreEqual(0d, vm.TrimStartSeconds);
                Assert.AreEqual(0.05d, vm.TrimEndSeconds);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    [DataRow("pcm_f32le")]
    [DataRow("pcm_f64le")]
    public async Task MergeWavPreservesFloatSamplesAboveFullScale(string codec)
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "source.wav");
        await RunFfmpegAsync(["-f", "lavfi", "-i", "aevalsrc=1.25*sin(2*PI*1000*t):s=48000:d=1", "-c:a", codec, source]);
        var segments = new[]
        {
            new AudioEditSegment { FilePath = source, FileName = "source.wav", StartSeconds = 0, EndSeconds = 0.5 },
            new AudioEditSegment { FilePath = source, FileName = "source.wav", StartSeconds = 0.5, EndSeconds = 1 }
        };

        string output = await new AudioEditService().RenderAsync(segments, OutputAudioFormat.WAV, "192k", fixture.Path, default);
        var probe = await FfprobeService.ProbeAsync(output);
        Assert.IsNotNull(probe);
        Assert.AreEqual(codec, probe.AudioCodec);

        string expected = Path.Combine(fixture.Path, "source.pcm");
        string actual = Path.Combine(fixture.Path, "merged.pcm");
        await RunFfmpegAsync(["-i", source, "-f", "f64le", expected]);
        await RunFfmpegAsync(["-i", output, "-f", "f64le", actual]);
        CollectionAssert.AreEqual(await File.ReadAllBytesAsync(expected), await File.ReadAllBytesAsync(actual));
    }

    [TestMethod]
    public async Task FadeAtOrBeyondSegmentLengthIsAppliedInTrimAndMerge()
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "source.wav");
        await CreateWavAsync(source);
        var edit = new AudioEditService();
        string control = await edit.TrimAsync(source, 0, 1, 0, 0, OutputAudioFormat.WAV, "192k", fixture.Path, default);
        string faded = await edit.TrimAsync(source, 0, 1, 1, 0, OutputAudioFormat.WAV, "192k", fixture.Path, default);
        var segment = new AudioEditSegment { FilePath = source, FileName = "source.wav", EndSeconds = 1 };
        string direct = await edit.RenderAsync([segment], OutputAudioFormat.WAV, "192k", fixture.Path, default);
        segment.FadeOutSeconds = 2;
        string merged = await edit.RenderAsync([segment], OutputAudioFormat.WAV, "192k", fixture.Path, default);

        byte[] controlBytes = await File.ReadAllBytesAsync(control);
        byte[] fadedBytes = await File.ReadAllBytesAsync(faded);
        byte[] directBytes = await File.ReadAllBytesAsync(direct);
        byte[] mergedBytes = await File.ReadAllBytesAsync(merged);
        Assert.IsFalse(controlBytes.SequenceEqual(fadedBytes));
        Assert.IsFalse(directBytes.SequenceEqual(mergedBytes));
    }

    [TestMethod]
    public async Task ImageConversionSkipsDirectoriesAtOutputNames()
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "picture.gif");
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=size=40x32:rate=4:duration=1", source]);
        string output = Directory.CreateDirectory(Path.Combine(fixture.Path, "out")).FullName;
        Directory.CreateDirectory(Path.Combine(output, "picture.png"));
        Directory.CreateDirectory(Path.Combine(output, "picture (2).png"));
        var item = new ImageFileItem { FilePath = source, FileName = "picture.gif" };

        Assert.IsTrue(await new ImageConversionService().ConvertAsync(item, ImageOutputFormat.PNG, ImageQuality.High,
            ImageResizePreset.Original, output, default), item.ErrorMessage);
        Assert.AreEqual(Path.Combine(output, "picture (3).png"), item.OutputFilePath);
        Assert.IsTrue(File.Exists(item.OutputFilePath));
    }

    [TestMethod]
    public async Task ImageBatchUsesSettingsCapturedWhenStarted()
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "first.gif");
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=size=40x32:rate=4:duration=1", source]);
        string secondSource = Path.Combine(fixture.Path, "second.gif");
        File.Copy(source, secondSource);

        await WithDispatcherAsync(async () =>
        {
            var vm = CreateViewModel(fixture.Path);
            try
            {
                vm.UseAutomaticPerformanceTuning = false;
                vm.MaxParallelThreads = 1;
                vm.SelectedImageFormat = ImageOutputFormat.PNG;
                await vm.AddImagePathsAsync([source, secondSource]);
                var first = vm.ImageFiles[0];
                first.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(ImageFileItem.Status) && first.Status == ImageConversionStatus.Completed)
                        vm.SelectedImageFormat = ImageOutputFormat.JPEG;
                };

                await vm.StartImageConversion();

                Assert.AreEqual(ImageOutputFormat.JPEG, vm.SelectedImageFormat);
                Assert.IsTrue(vm.ImageFiles.All(item => item.Status == ImageConversionStatus.Completed));
                Assert.IsTrue(vm.ImageFiles.All(item => Path.GetExtension(item.OutputFilePath) == ".png"));
                Assert.IsTrue(File.Exists(source));
                Assert.IsTrue(File.Exists(secondSource));
            }
            finally { vm.Dispose(); }
        });
    }

    private static MainViewModel CreateViewModel(string root, IAudioConverterService? converter = null)
    {
        var vm = new MainViewModel(new AudioMetadataService(), converter ?? new FfmpegAudioConverterService(),
            dialogService: new TestDialogs(), queueStore: GetQueueStore(root));
        vm.OutputDirectory = root;
        vm.SelectedPostAction = PostConversionAction.None;
        vm.IsFfmpegAvailable = true;
        return vm;
    }

    private static async Task<AudioFileItem> CreateVideoAsync(string root)
    {
        string path = Path.Combine(root, "input.mkv");
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc2=size=160x96:rate=10",
            "-f", "lavfi", "-i", "sine=frequency=523.25", "-t", "1", "-c:v", "mpeg4", "-c:a", "pcm_s16le", path]);
        return new AudioFileItem { FilePath = path, Duration = TimeSpan.FromSeconds(1), Channels = 1, MediaType = MediaType.Video };
    }

    private static Task CreateWavAsync(string path, string length = "1") =>
        RunFfmpegAsync(["-f", "lavfi", "-i", "sine=frequency=523.25", "-t", length, "-c:a", "pcm_s16le", path]);

    private static async Task RunFfmpegAsync(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-v");
        start.ArgumentList.Add("error");
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, await errors);
    }

    private static Task WithDispatcherAsync(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try { await action(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class RecordingConverter : IAudioConverterService
    {
        public List<(AudioFileItem Item, ConversionPreset Preset)> Calls { get; } = [];

        public bool CheckFfmpegAvailable(out string versionInfo)
        {
            versionInfo = "";
            return true;
        }

        public Task<bool> ConvertAsync(AudioFileItem item, ConversionPreset preset, string outputDirectory,
            CancellationToken cancellationToken, IProgress<ConversionProgressInfo>? progress = null)
        {
            Calls.Add((item, preset));
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = "invalid data found";
            return Task.FromResult(false);
        }
    }

    private sealed class TestDialogs : IDialogService
    {
        public void Info(string message, string title = "") { }
        public void Warning(string message, string title = "") => Assert.Fail(message);
        public void Error(string message, string title = "") => Assert.Fail(message);
        public bool Confirm(string message, string title = "") => false;
    }

    private sealed class FixtureDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vt-audit-regression-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
