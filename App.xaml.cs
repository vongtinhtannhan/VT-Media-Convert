using System.Windows;
using System.Threading;
using System.IO;
using Wpf.Ui.Appearance;
using VTMediaConvert.Controls;
using VTMediaConvert.Services;

namespace VTMediaConvert;

public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsSingleInstanceMutex;
    private SplashScreen? _nativeSplash;
    private StartupSplash? _splash;

    public App()
    {
        // Only the real executable claims the instance and shows a splash; tests that
        // construct App inside the test host must not.
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(App).Assembly)
            return;

        // Claimed here, before App.xaml resources (WPF-UI themes) load, so the first
        // instance can show its logo at once while forwarded launches never flash a splash.
        bool createdNew = EnsureSingleInstanceMutex();
        if (createdNew && !IsHelpRequest(Environment.GetCommandLineArgs()))
        {
            try
            {
                // Native layered-window splash: drawn before the WPF theme and main window load.
                _nativeSplash = new SplashScreen("Assets/vt-media-convert-256.png");
                _nativeSplash.Show(autoClose: false, topMost: true);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _nativeSplash = null;
            }
        }
    }

    /// <summary>
    /// Keep one interactive instance per Windows session. A named mutex is
    /// released automatically if the process terminates unexpectedly.
    /// </summary>
    private static bool EnsureSingleInstanceMutex()
    {
        if (_singleInstanceMutex is null)
        {
            _singleInstanceMutex = new Mutex(
                initiallyOwned: true,
                name: "Local\\VTMediaConvert.SingleInstance",
                createdNew: out bool createdNew);
            _ownsSingleInstanceMutex = createdNew;
        }
        return _ownsSingleInstanceMutex;
    }

    private static bool IsHelpRequest(string[] args) =>
        args.Skip(1).Any(a => a.Trim().Trim('"').ToLowerInvariant() is "--help" or "-h" or "/?" or "/help");

    private void CloseNativeSplash()
    {
        try { _nativeSplash?.Close(TimeSpan.Zero); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _nativeSplash = null;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Tests that construct App also get this call once their dispatcher runs: start nothing there.
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(App).Assembly)
            return;

        bool createdNew = EnsureSingleInstanceMutex();
        var commandLine = CommandLineOptions.Parse(e.Args);

        if (commandLine.ShowHelp)
        {
            CloseNativeSplash();
            MessageBox.Show(CommandLineOptions.HelpText, "VT Media Convert — dòng lệnh", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        if (!createdNew)
        {
            // Explorer launches one process per selected file: hand everything to the running window.
            if (commandLine.HasWork &&
                SingleInstanceChannel.TrySend(e.Args, Environment.CurrentDirectory, TimeSpan.FromSeconds(5)))
            {
                Shutdown();
                return;
            }
            MessageBox.Show(
                "VT Media Convert đang chạy. Hãy sử dụng cửa sổ hiện có.",
                "VT Media Convert",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Detailed loading screen on its own UI thread, so it keeps animating while this
        // thread builds the (large) main window. It replaces the native logo splash.
        _splash = StartupSplash.Show();
        CloseNativeSplash();
        _splash.Step("Chuẩn bị môi trường", 8, "Đăng ký xử lý lỗi, dọn tệp tạm của phiên trước");

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            AppLogService.Write("Fatal", "Lỗi không xử lý được trong AppDomain.", args.ExceptionObject as Exception);
            MessageBox.Show(
                $"Lỗi không mong muốn: {(args.ExceptionObject as Exception)?.GetBaseException().Message}\nChi tiết trong app.log.",
                "VT Media Convert Error", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        DispatcherUnhandledException += (s, args) =>
        {
            AppLogService.Write("Dispatcher", "Lỗi dispatcher không được xử lý.", args.Exception);
            var choice = MessageBox.Show(
                $"Đã xảy ra lỗi không mong muốn:\n{args.Exception.GetBaseException().Message}\n\nTiếp tục sử dụng? Chọn 'Không' để thoát (chi tiết trong app.log).",
                "VT Media Convert", MessageBoxButton.YesNo, MessageBoxImage.Error);
            args.Handled = choice == MessageBoxResult.Yes;
        };

        // Remove CD-image WAVs left behind by a previous session (crash or old version).
        // Pure file IO that nothing at startup depends on: run it off the UI thread.
        _ = Task.Run(() =>
        {
            int staleTracks = DiscImageAudioService.CleanupTemporaryTracks();
            if (staleTracks > 0)
                AppLogService.Write("Startup", $"Đã dọn {staleTracks} file WAV tạm từ ảnh đĩa của phiên trước.");
        });

        // Cold System.Text.Json setup (~150 ms) overlaps with building the main window.
        _ = UserSettingsStore.WarmUpAsync();

        _splash.Step("Áp dụng giao diện tối", 14, "Nạp theme WPF-UI");
        ApplicationThemeManager.Apply(ApplicationTheme.Dark);

        try
        {
            var mainWindow = new MainWindow(queueStore: null, splash: _splash);
            MainWindow = mainWindow;

            _splash.Step("Hiển thị cửa sổ chính", 92, "Dựng bố cục và vẽ khung hình đầu tiên");
            var splash = _splash;
            mainWindow.ContentRendered += OnFirstRender;
            void OnFirstRender(object? sender, EventArgs args)
            {
                mainWindow.ContentRendered -= OnFirstRender;
                splash.Complete();
                mainWindow.Activate();
                mainWindow.OnStartupCompleted();
            }
            mainWindow.Show();

            _instanceChannel = new SingleInstanceChannel();
            _instanceChannel.CommandReceived += options => Dispatcher.InvokeAsync(() => QueueExternalCommand(mainWindow, options, activate: true));
            _instanceChannel.StartListening();
            if (commandLine.HasWork)
                QueueExternalCommand(mainWindow, commandLine, activate: false);
            foreach (string missing in commandLine.MissingPaths)
                AppLogService.Write("CommandLine", $"Bỏ qua đường dẫn không tồn tại: {missing}");
        }
        catch (Exception ex)
        {
            _splash.Abort();
            AppLogService.Write("Startup", "Không thể khởi tạo cửa sổ chính.", ex);
            MessageBox.Show(
                $"Không thể khởi động giao diện. Lỗi đã được ghi vào app.log trong thư mục dữ liệu VTMediaConvert.\n\n{ex.Message}",
                "VT Media Convert Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private SingleInstanceChannel? _instanceChannel;
    private readonly List<string> _pendingPaths = new();
    private bool _pendingStart;
    private string? _pendingPreset;
    private string? _pendingOutput;
    private System.Windows.Threading.DispatcherTimer? _commandDebounce;

    /// <summary>
    /// Multi-selecting files in Explorer starts one process per file; collect what arrives
    /// within a short window and import it as one batch.
    /// </summary>
    private void QueueExternalCommand(MainWindow window, CommandLineOptions options, bool activate)
    {
        foreach (string path in options.Paths)
            if (!_pendingPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                _pendingPaths.Add(path);
        _pendingStart |= options.StartConversion;
        _pendingPreset = options.PresetName ?? _pendingPreset;
        _pendingOutput = options.OutputDirectory ?? _pendingOutput;
        if (activate) window.BringToForeground();

        _commandDebounce ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _commandDebounce.Stop();
        _commandDebounce.Tick -= OnCommandDebounceTick;
        _commandDebounce.Tick += OnCommandDebounceTick;
        _commandDebounce.Tag = window;
        _commandDebounce.Start();
    }

    private async void OnCommandDebounceTick(object? sender, EventArgs e)
    {
        _commandDebounce!.Stop();
        if (_commandDebounce.Tag is not MainWindow window) return;
        var paths = _pendingPaths.ToArray();
        bool start = _pendingStart;
        string? preset = _pendingPreset, output = _pendingOutput;
        _pendingPaths.Clear();
        _pendingStart = false;
        _pendingPreset = _pendingOutput = null;
        try
        {
            await window.ViewModel.HandleCommandLineAsync(paths, start, preset, output);
        }
        catch (Exception ex)
        {
            AppLogService.Write("CommandLine", "Không xử lý được tệp mở từ Explorer/dòng lệnh.", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instanceChannel?.Dispose();
        if (_ownsSingleInstanceMutex)
            _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        _ownsSingleInstanceMutex = false;
        base.OnExit(e);
    }
}
