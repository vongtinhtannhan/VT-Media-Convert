using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>Group 3 of the 23 December review: unattended shutdown, smart resolution, ticked rows, bulk edits.</summary>
[TestClass]
public class ReviewDecember23WorkflowTests
{
    private sealed class Session : IDisposable
    {
        private readonly TestHost.TempDirectory _temp = new();
        public MainViewModel Vm { get; }
        public TestHost.SilentDialogs Dialogs { get; }
        public BlockingConverter Converter { get; } = new();
        public List<ProcessStartInfo> Launched { get; } = [];
        public string Root => _temp.Path;

        public Session(bool confirm = true)
        {
            Dialogs = new TestHost.SilentDialogs(confirm);
            Vm = TestHost.CreateViewModel(_temp.Path, Converter, Dialogs);
            Vm.LaunchProcess = Launched.Add;
        }

        public AudioFileItem[] Add(int count)
        {
            var items = Enumerable.Range(Vm.AudioFiles.Count + 1, count).Select(number =>
            {
                string path = Path.Combine(Root, $"{number}.wav");
                File.WriteAllBytes(path, new byte[64]);
                return new AudioFileItem { FilePath = path, FileName = $"{number}.wav", FileSizeBytes = 64 };
            }).ToArray();
            foreach (var item in items) Vm.AudioFiles.Add(item);
            return items;
        }

        public void Tick(int seconds)
        {
            for (int second = 0; second < seconds; second++) Vm.TickShutdownCountdown();
        }

        public bool HasShutDown => Launched.Any(info => info.FileName.Contains("shutdown", StringComparison.OrdinalIgnoreCase));

        public void Dispose()
        {
            Vm.Dispose();
            _temp.Dispose();
        }
    }

    /// <summary>Fails each file at once, or when <see cref="Hold"/> is released.</summary>
    private sealed class BlockingConverter : IAudioConverterService
    {
        public List<AudioFileItem> Calls { get; } = [];
        public TaskCompletionSource? Hold { get; set; }
        public Action? OnConvert { get; set; }

        public bool CheckFfmpegAvailable(out string versionInfo) { versionInfo = ""; return true; }

        public async Task<bool> ConvertAsync(AudioFileItem item, ConversionPreset preset, string outputDirectory,
            CancellationToken cancellationToken, IProgress<ConversionProgressInfo>? progress = null)
        {
            Calls.Add(item);
            OnConvert?.Invoke();
            if (Hold is not null) await Hold.Task.WaitAsync(cancellationToken);
            item.Status = ConversionStatus.Failed;
            item.ErrorMessage = "invalid data found";
            return false;
        }
    }

    private static Task Run(Func<Session, Task> test, bool confirm = true) => TestHost.WithDispatcherAsync(async () =>
    {
        using var session = new Session(confirm);
        await test(session);
    });

    // --- N1 / B9: shutdown without anybody at the PC ---

    [TestMethod]
    public Task Shutdown_IsConfirmedBeforeTheBatchAndNeverAfterIt() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        int askedBeforeConverting = -1;
        s.Converter.OnConvert = () => askedBeforeConverting = s.Dialogs.Questions.Count;

        await s.Vm.StartConversion();

        Assert.AreEqual(1, askedBeforeConverting);
        Assert.HasCount(1, s.Dialogs.Questions);
        Assert.IsTrue(s.Vm.IsShutdownPending);
        Assert.IsFalse(s.HasShutDown, "The countdown comes first.");
    });

    [TestMethod]
    public Task Shutdown_HappensWhenTheCountdownEnds() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        await s.Vm.StartConversion();

        s.Tick(MainViewModel.ShutdownCountdownSeconds - 1);
        Assert.IsFalse(s.HasShutDown);
        StringAssert.Contains(s.Vm.ShutdownCountdownText, "1 giây");

        s.Tick(5);
        Assert.HasCount(1, s.Launched);
        Assert.IsTrue(s.HasShutDown);
        // Any time-out above zero, or /f, would close other programs without saving their documents.
        Assert.AreEqual("/s /t 0", s.Launched[0].Arguments);
        Assert.IsFalse(s.Vm.IsShutdownPending);
    });

    [TestMethod]
    public Task Shutdown_CanBeCancelledDuringTheCountdown() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        await s.Vm.StartConversion();
        Assert.IsTrue(s.Vm.IsShutdownPending);

        s.Vm.CancelShutdown();
        s.Tick(MainViewModel.ShutdownCountdownSeconds + 5);

        Assert.IsFalse(s.Vm.IsShutdownPending);
        Assert.IsFalse(s.HasShutDown);
    });

    [TestMethod]
    public Task Shutdown_NowSkipsTheRestOfTheCountdown() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        await s.Vm.StartConversion();

        s.Vm.ShutdownNow();

        Assert.IsTrue(s.HasShutDown);
        Assert.IsFalse(s.Vm.IsShutdownPending);
    });

    [TestMethod]
    public Task Shutdown_DeclinedAtTheStart_StillConverts() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;

        await s.Vm.StartConversion();

        Assert.HasCount(1, s.Converter.Calls);
        Assert.HasCount(1, s.Dialogs.Questions);
        Assert.IsFalse(s.Vm.IsShutdownPending);
    }, confirm: false);

    [TestMethod]
    public Task Shutdown_ChosenWhileConverting_NeedsNoQuestion() => Run(async s =>
    {
        s.Add(1);
        s.Converter.OnConvert = () => s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;

        await s.Vm.StartConversion();

        Assert.IsEmpty(s.Dialogs.Questions);
        Assert.IsTrue(s.Vm.IsShutdownPending);
    }, confirm: false);

    [TestMethod]
    public Task Shutdown_IsDroppedWhenAnotherActionIsChosen() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        await s.Vm.StartConversion();
        Assert.IsTrue(s.Vm.IsShutdownPending);

        s.Vm.SelectedPostAction = PostConversionAction.None;

        Assert.IsFalse(s.Vm.IsShutdownPending);
    });

    [TestMethod]
    public Task Shutdown_DoesNotFollowACancelledBatch() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        s.Converter.Hold = new TaskCompletionSource();
        s.Converter.OnConvert = () => s.Vm.CancelConversion();

        await s.Vm.StartConversion();

        Assert.HasCount(1, s.Converter.Calls);
        Assert.IsFalse(s.Vm.IsShutdownPending);
    });

    [TestMethod]
    public Task Shutdown_WaitsForOtherWork() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        await s.Vm.StartConversion();
        s.Tick(30);

        s.Vm.IsImageConverting = true;
        s.Tick(MainViewModel.ShutdownCountdownSeconds * 2);
        Assert.IsTrue(s.Vm.IsShutdownPending);
        Assert.IsFalse(s.HasShutDown);

        s.Vm.IsImageConverting = false;
        s.Tick(MainViewModel.ShutdownCountdownSeconds - 1);
        Assert.IsFalse(s.HasShutDown, "The full countdown starts again.");
        s.Tick(1);
        Assert.IsTrue(s.HasShutDown);
    });

    [TestMethod]
    public Task Shutdown_CountdownKeepsThePcAwake() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        uint state = 0;
        s.Vm.KeepAwake = new KeepAwakeService(flags => { state = flags; return 0; });
        const uint systemRequired = 0x00000001;

        await s.Vm.StartConversion();
        Assert.AreEqual(systemRequired, state & systemRequired, "Asleep, the PC would not shut down.");

        s.Vm.CancelShutdown();
        Assert.AreEqual(0u, state & systemRequired);
    });

    [TestMethod]
    public Task WatchedFiles_NeverTriggerTheAction() => Run(async s =>
    {
        s.Vm.WatchFolderPath = s.Root;
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;
        string path = Path.Combine(s.Root, "watched.wav");
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", "sine=d=0.2", path]);

        await s.Vm.ProcessWatchFolderFileAsync(path, CancellationToken.None);

        Assert.HasCount(1, s.Converter.Calls);
        Assert.IsEmpty(s.Dialogs.Questions);
        Assert.IsFalse(s.Vm.IsShutdownPending);
    });

    [TestMethod]
    public Task StartFromTheCommandLine_IsNotHeldUpByAQuestion() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.ShutdownPc;

        await s.Vm.HandleCommandLineAsync([], startConversion: true);

        Assert.IsEmpty(s.Dialogs.Questions);
        Assert.IsTrue(s.Vm.IsShutdownPending);
    });

    [TestMethod]
    public Task CustomCommand_IsConfirmedBeforeTheBatchAndRunsAfterIt() => Run(async s =>
    {
        s.Add(1);
        string program = Path.Combine(s.Root, "tool.exe");
        File.WriteAllBytes(program, [0]);
        s.Vm.SelectedPostAction = PostConversionAction.CustomCommand;
        s.Vm.CustomPostCommandPath = program;
        int askedBeforeConverting = -1, launchedBeforeConverting = -1;
        s.Converter.OnConvert = () => (askedBeforeConverting, launchedBeforeConverting) = (s.Dialogs.Questions.Count, s.Launched.Count);

        await s.Vm.StartConversion();

        Assert.AreEqual(1, askedBeforeConverting);
        Assert.AreEqual(0, launchedBeforeConverting);
        Assert.HasCount(1, s.Dialogs.Questions);
        Assert.HasCount(1, s.Launched);
        Assert.AreEqual(program, s.Launched[0].FileName);
    });

    [TestMethod]
    public Task CustomCommand_ChangedWhileConverting_IsAskedAgain() => Run(async s =>
    {
        s.Add(1);
        string program = Path.Combine(s.Root, "tool.exe"), other = Path.Combine(s.Root, "other.exe");
        File.WriteAllBytes(program, [0]);
        File.WriteAllBytes(other, [0]);
        s.Vm.SelectedPostAction = PostConversionAction.CustomCommand;
        s.Vm.CustomPostCommandPath = program;
        s.Converter.OnConvert = () => s.Vm.CustomPostCommandPath = other;

        await s.Vm.StartConversion();

        Assert.HasCount(2, s.Dialogs.Questions);
        StringAssert.Contains(s.Dialogs.Questions[1], other);
    });

    [TestMethod]
    public Task CustomCommand_Declined_DoesNotRunAndIsNotAskedAgain() => Run(async s =>
    {
        s.Add(1);
        string program = Path.Combine(s.Root, "tool.exe");
        File.WriteAllBytes(program, [0]);
        s.Vm.SelectedPostAction = PostConversionAction.CustomCommand;
        s.Vm.CustomPostCommandPath = program;

        await s.Vm.StartConversion();

        Assert.HasCount(1, s.Converter.Calls);
        Assert.HasCount(1, s.Dialogs.Questions);
        Assert.IsEmpty(s.Launched);
    }, confirm: false);

    [TestMethod]
    public Task CustomCommand_WithoutAProgram_StopsBeforeConverting() => Run(async s =>
    {
        s.Add(1);
        s.Vm.SelectedPostAction = PostConversionAction.CustomCommand;
        s.Vm.CustomPostCommandPath = Path.Combine(s.Root, "missing.exe");

        await s.Vm.StartConversion();

        Assert.IsEmpty(s.Converter.Calls);
    });

    // --- N2 / B12: resolution ---

    [TestMethod]
    [DataRow(640, 360, false, null, 640, 360, DisplayName = "Smaller landscape is not enlarged")]
    [DataRow(360, 640, false, null, 360, 640, DisplayName = "Smaller portrait is not enlarged")]
    [DataRow(1080, 1920, false, null, 720, 1280, DisplayName = "Portrait is limited by its width")]
    [DataRow(1920, 1080, false, null, 1280, 720, DisplayName = "Landscape as before")]
    [DataRow(640, 360, true, null, 1280, 720, DisplayName = "Enlarged on request")]
    [DataRow(360, 640, true, null, 720, 1280, DisplayName = "Portrait enlarged on request")]
    [DataRow(1920, 1080, false, "crop=1920:800:0:140", 1280, 534, DisplayName = "Cropped wide picture fits the box")]
    [DataRow(1080, 1920, false, "crop=800:1920:140:0", 534, 1280, DisplayName = "Cropped portrait fits the box")]
    [DataRow(640, 360, false, "crop=640:268:0:46", 640, 268, DisplayName = "Cropped small picture is not enlarged")]
    public async Task ResolutionFollowsTheShorterSide(int width, int height, bool allowUpscale, string? crop, int outWidth, int outHeight)
    {
        using var temp = new TestHost.TempDirectory();
        var preset = VideoTestFiles.Preset();
        preset.Deinterlace = DeinterlaceMode.Off;
        preset.VideoResolution = VideoResolution.Res_720p;
        preset.AllowUpscale = allowUpscale;
        string output = Path.Combine(temp.Path, "out.png");

        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", $"color=s={width}x{height}:d=0.1", "-vf",
            string.Join(",", FfmpegAudioConverterService.BuildVideoFilters(preset, crop)), "-frames:v", "1", output]);

        var probe = await FfprobeService.ProbeAsync(output);
        // Rounding the long side to an even number may go either way.
        Assert.AreEqual(outWidth, probe!.Width, 2);
        Assert.AreEqual(outHeight, probe.Height, 2);
    }

    [TestMethod]
    public void AllowUpscale_IsPartOfThePreset()
    {
        var preset = new ConversionPreset { AllowUpscale = true };
        var copy = preset.Clone();
        Assert.IsTrue(copy.AllowUpscale);
        copy.AllowUpscale = false;
        Assert.IsFalse(preset.Matches(copy));
    }

    // --- N5: only the ticked rows ---

    [TestMethod]
    public Task StartSelected_ConvertsOnlyTickedRows() => Run(async s =>
    {
        var items = s.Add(3);
        items[0].IsSelected = items[2].IsSelected = true;

        await s.Vm.StartSelectedConversion();

        CollectionAssert.AreEquivalent(new[] { items[0], items[2] }, s.Converter.Calls);
        Assert.AreEqual(ConversionStatus.Ready, items[1].Status);
    });

    [TestMethod]
    public Task StartSelected_WithoutTickedRows_ConvertsNothing() => Run(async s =>
    {
        s.Add(2);
        await s.Vm.StartSelectedConversion();
        Assert.IsEmpty(s.Converter.Calls);
        Assert.IsFalse(s.Vm.IsConversionModalOpen);
    });

    [TestMethod]
    public void StartSelected_HasAShortcut() =>
        Assert.AreEqual(QueueShortcut.StartSelected, QueueShortcuts.Match(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift));

    // --- P3: bulk edits ---

    [TestMethod]
    public Task RemoveSelected_UpdatesTheSummaryOnce() => Run(s =>
    {
        var items = s.Add(60);
        foreach (var item in items.Take(50)) item.IsSelected = true;
        var updates = CountUpdates(s.Vm);

        s.Vm.RemoveSelected();

        CollectionAssert.AreEqual(items.Skip(50).ToArray(), s.Vm.AudioFiles);
        Assert.AreEqual(1, s.Vm.AudioFiles[0].Index);
        StringAssert.StartsWith(s.Vm.StatusSummaryText, "10 tệp");
        Assert.IsLessThanOrEqualTo(2, updates());
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task AddOutputVariant_UpdatesTheSummaryOnce() => Run(s =>
    {
        foreach (var item in s.Add(40)) item.IsSelected = true;
        var updates = CountUpdates(s.Vm);

        s.Vm.AddOutputVariant(s.Vm.Presets.First(preset => preset.Format == OutputAudioFormat.FLAC));

        Assert.HasCount(80, s.Vm.AudioFiles);
        Assert.AreEqual(80, s.Vm.AudioFiles[^1].Index);
        Assert.IsLessThanOrEqualTo(2, updates());
        return Task.CompletedTask;
    });

    /// <summary>HasFiles is announced once per recalculation of the queue summary.</summary>
    private static Func<int> CountUpdates(MainViewModel vm)
    {
        int count = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.HasFiles)) count++; };
        return () => count;
    }
}
