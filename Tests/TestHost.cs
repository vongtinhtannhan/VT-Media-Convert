using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;

namespace VTMediaConvert.Tests;

/// <summary>Shared plumbing for tests that drive the real view model.</summary>
internal static class TestHost
{
    /// <summary>
    /// WPF cannot load XAML from one assembly on several threads at once (PackagePart is not thread-safe),
    /// so tests that build windows or panels in parallel take turns through here.
    /// </summary>
    public static T LoadXaml<T>(Func<T> create)
    {
        lock (XamlLoadGate) return create();
    }

    private static readonly object XamlLoadGate = new();

    public static MainViewModel CreateViewModel(string root, IAudioConverterService? converter = null, IDialogService? dialogs = null)
    {
        var vm = new MainViewModel(new AudioMetadataService(), converter ?? new RecordingConverter(),
            dialogService: dialogs ?? new SilentDialogs(),
            queueStore: new ConversionQueueStore(Path.Combine(root, "queue.json")));
        vm.OutputDirectory = root;
        vm.SaveInSourceFolder = false;
        vm.PreserveFolderStructure = false;
        vm.SelectedPostAction = PostConversionAction.None;
        vm.LaunchProcess = _ => { };
        vm.HasFfprobe = () => true; // never offer the real download during tests
        vm.DeleteSourceAfterConversion = false;
        vm.DeleteImageSourceAfterConversion = false;
        vm.IsFfmpegAvailable = true;
        vm.SelectAudioTab();
        return vm;
    }

    public static async Task RunFfmpegAsync(IReadOnlyList<string> arguments)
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

    public static Task WithDispatcherAsync(Func<Task> action)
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
        return done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    /// <summary>Records what the queue sends to the converter, without encoding.</summary>
    internal sealed class RecordingConverter : IAudioConverterService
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
            item.ErrorMessage = "invalid data found"; // not retried automatically
            return Task.FromResult(false);
        }
    }

    internal sealed class SilentDialogs(bool confirm = false) : IDialogService
    {
        public List<string> Questions { get; } = [];
        public void Info(string message, string title = "") { }
        public void Warning(string message, string title = "") { }
        public void Error(string message, string title = "") { }
        public bool Confirm(string message, string title = "")
        {
            Questions.Add(message);
            return confirm;
        }
    }

    internal sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vt-phase1-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
