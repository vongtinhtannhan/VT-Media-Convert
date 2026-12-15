using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>Regression tests for the December 2026 audit.</summary>
[TestClass]
public sealed class DecemberAuditRegressionTests
{
    [TestMethod]
    [DataRow("anim.png", new[] { "-plays", "0", "-f", "apng" })]
    [DataRow("anim.webp", new[] { "-c:v", "libwebp_anim", "-loop", "0" })]
    public async Task AnimatedImageSourceIsNeverSelectedForDeletion(string name, string[] encoderArguments)
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, name);
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=size=40x32:rate=4:duration=1", .. encoderArguments, source]);

        Assert.IsEmpty(SelectForDeletion(fixture.Path, source));
    }

    [TestMethod]
    public void MultiPageTiffSourceIsNeverSelectedForDeletion()
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "pages.tif");
        // Little-endian TIFF with two empty image directories (offsets 8 and 14).
        File.WriteAllBytes(source, [0x49, 0x49, 42, 0, 8, 0, 0, 0, 0, 0, 14, 0, 0, 0, 0, 0, 0, 0, 0, 0]);

        Assert.IsEmpty(SelectForDeletion(fixture.Path, source));
    }

    [TestMethod]
    [DataRow("still.png")]
    [DataRow("still.webp")]
    [DataRow("still.tiff")]
    [DataRow("still.jpg")]
    public async Task StillImageSourceCanStillBeDeleted(string name)
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, name);
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=size=40x32", "-frames:v", "1", source]);

        Assert.HasCount(1, SelectForDeletion(fixture.Path, source));
    }

    private static IReadOnlyList<string> SelectForDeletion(string root, string source)
    {
        string output = Path.Combine(root, "output.bmp");
        File.WriteAllText(output, "x");
        var item = new ImageFileItem { FilePath = source, OutputFilePath = output, Status = ImageConversionStatus.Completed };
        return SourceFileCleanupService.SelectDeletableImageSources([item], [item]);
    }

    [TestMethod]
    public async Task WatchFolderDetectsEveryImportableMediaExtension()
    {
        using var fixture = new FixtureDirectory();
        string[] extensions = [".mp3", ".aac", ".aif", ".tta", ".m4v", ".wmv", ".flv", ".m2ts", ".mpg", ".mpeg", ".vob"];
        var seen = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using var watcher = new WatchFolderService();
        watcher.FileDetectedAsync += (path, _) =>
        {
            seen[Path.GetExtension(path)] = true;
            return Task.CompletedTask;
        };
        watcher.Start(fixture.Path);

        foreach (string extension in extensions)
            await File.WriteAllBytesAsync(Path.Combine(fixture.Path, "file" + extension), new byte[64]);
        var timeout = Stopwatch.StartNew();
        while (seen.Count < extensions.Length && timeout.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(100);

        CollectionAssert.AreEquivalent(extensions, seen.Keys.ToArray());
    }

    [TestMethod]
    public async Task CommandLineStartConvertsOnlyThePassedFiles()
    {
        using var fixture = new FixtureDirectory();
        string old = Path.Combine(fixture.Path, "old.wav");
        string waiting = Path.Combine(fixture.Path, "waiting.png");
        string passed = Path.Combine(fixture.Path, "passed.wav");
        string picture = Path.Combine(fixture.Path, "photo.png");
        await CreateWavAsync(old);
        await CreateWavAsync(passed);
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=size=40x32", "-frames:v", "1", picture]);
        File.Copy(picture, waiting);

        await WithDispatcherAsync(async () =>
        {
            var converter = new RecordingConverter();
            var vm = CreateViewModel(fixture.Path, converter);
            try
            {
                await vm.ProcessImportedPathsAsync([old]);
                await vm.AddImagePathsAsync([waiting]);

                await vm.HandleCommandLineAsync([passed, picture], startConversion: true);

                CollectionAssert.AreEqual(new[] { passed }, converter.Converted);
                Assert.AreEqual(ImageConversionStatus.Completed, vm.ImageFiles.Single(i => i.FilePath == picture).Status);
                Assert.AreEqual(ImageConversionStatus.Ready, vm.ImageFiles.Single(i => i.FilePath == waiting).Status);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task CommandLineStartConvertsAPassedFileThatWasAlreadyQueued()
    {
        using var fixture = new FixtureDirectory();
        string other = Path.Combine(fixture.Path, "other.wav");
        string passed = Path.Combine(fixture.Path, "passed.wav");
        await CreateWavAsync(other);
        await CreateWavAsync(passed);

        await WithDispatcherAsync(async () =>
        {
            var converter = new RecordingConverter();
            var vm = CreateViewModel(fixture.Path, converter);
            try
            {
                await vm.ProcessImportedPathsAsync([other, passed]);

                await vm.HandleCommandLineAsync([passed], startConversion: true);

                CollectionAssert.AreEqual(new[] { passed }, converter.Converted);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task CommandLineStartConvertsImagesWhenOnlyImagesArePassed()
    {
        using var fixture = new FixtureDirectory();
        string picture = Path.Combine(fixture.Path, "photo.png");
        await RunFfmpegAsync(["-f", "lavfi", "-i", "testsrc=size=40x32", "-frames:v", "1", picture]);

        await WithDispatcherAsync(async () =>
        {
            var vm = CreateViewModel(fixture.Path, new RecordingConverter());
            try
            {
                await vm.HandleCommandLineAsync([picture], startConversion: true);

                Assert.AreEqual(ImageConversionStatus.Completed, vm.ImageFiles.Single().Status);
            }
            finally { vm.Dispose(); }
        });
    }

    [TestMethod]
    public async Task ChangedFileNamePatternAppliesToAnItemThatAlreadyRan()
    {
        using var fixture = new FixtureDirectory();
        string source = Path.Combine(fixture.Path, "song.wav");
        await CreateWavAsync(source);

        await WithDispatcherAsync(async () =>
        {
            var vm = CreateViewModel(fixture.Path, new RecordingConverter());
            try
            {
                vm.OutputFilePattern = "{OriginalName}";
                await vm.ProcessImportedPathsAsync([source]);
                await vm.StartConversion();

                vm.OutputFilePattern = "NEW_{OriginalName}";
                await vm.StartConversion();

                Assert.AreEqual("NEW_song", vm.AudioFiles.Single().SuggestedOutputBaseName);
            }
            finally { vm.Dispose(); }
        });
    }

    private static MainViewModel CreateViewModel(string root, IAudioConverterService converter)
    {
        var vm = new MainViewModel(new AudioMetadataService(), converter, dialogService: new SilentDialogs(),
            queueStore: new ConversionQueueStore(Path.Combine(root, "queue.json")));
        vm.OutputDirectory = root;
        vm.SaveInSourceFolder = false;
        vm.PreserveFolderStructure = false;
        vm.SelectedPostAction = PostConversionAction.None;
        vm.SelectedImageFormat = ImageOutputFormat.JPEG;
        vm.DeleteSourceAfterConversion = false;
        vm.DeleteImageSourceAfterConversion = false;
        vm.IsFfmpegAvailable = true;
        vm.SelectAudioTab();
        return vm;
    }

    private static Task CreateWavAsync(string path) =>
        RunFfmpegAsync(["-f", "lavfi", "-i", "sine=frequency=523.25", "-t", "1", "-c:a", "pcm_s16le", path]);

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

    /// <summary>Records which sources the queue sends to the converter, without encoding.</summary>
    private sealed class RecordingConverter : IAudioConverterService
    {
        public List<string> Converted { get; } = [];

        public bool CheckFfmpegAvailable(out string versionInfo)
        {
            versionInfo = "";
            return true;
        }

        public Task<bool> ConvertAsync(AudioFileItem item, ConversionPreset preset, string outputDirectory,
            CancellationToken cancellationToken, IProgress<ConversionProgressInfo>? progress = null)
        {
            Converted.Add(item.FilePath);
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = "invalid data found"; // not retried automatically
            return Task.FromResult(false);
        }
    }

    private sealed class SilentDialogs : IDialogService
    {
        public void Info(string message, string title = "") { }
        public void Warning(string message, string title = "") { }
        public void Error(string message, string title = "") { }
        public bool Confirm(string message, string title = "") => false;
    }

    private sealed class FixtureDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vt-december-audit-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
