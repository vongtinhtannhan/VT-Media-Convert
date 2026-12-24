using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VTMediaConvert.Controls;
using VTMediaConvert.Models;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;
using Wpf.Ui.Controls;

namespace VTMediaConvert;

public partial class MainWindow : FluentWindow
{
    public MainViewModel ViewModel { get; }
    // LibVLC loads ~100 native plugins: build it in the background after the first frame
    // instead of blocking startup, and only wait for it when a video preview is opened.
    private Task<(LibVLC Lib, LibVLCSharp.Shared.MediaPlayer Player)>? _vlcInit;
    private LibVLC? _libVlc;
    private LibVLCSharp.Shared.MediaPlayer? _previewPlayer;
    private LibVLCSharp.WPF.VideoView? _videoView;
    private Media? _previewMedia;
    private readonly DispatcherTimer _previewTimer;
    private bool _updatingPreviewSeek;

    public MainWindow() : this(null)
    {
    }

    public MainWindow(ConversionQueueStore? queueStore, StartupSplash? splash = null)
    {
        splash?.Step("Dựng giao diện chính", 22, "Nạp bố cục, thẻ chuyển đổi, ảnh, AI, CD và biên tập âm thanh");
        InitializeComponent();
        RemoveAiSelectionButton.CommandParameter = AiWorkspace.Selection;

        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _previewTimer.Tick += (_, _) => UpdateVideoPreviewPosition();

        splash?.Step("Khởi tạo dịch vụ chuyển đổi", 62, "FFmpeg, siêu dữ liệu âm thanh, rip CD");
        var metadataService = new AudioMetadataService();
        var converterService = new FfmpegAudioConverterService();
        var discRipService = new DiscRipService();

        splash?.Step("Tải cài đặt, preset và hàng đợi", 72, "Đọc settings.json, user_presets.json, khôi phục hàng đợi đã lưu");
        ViewModel = new MainViewModel(metadataService, converterService, discRipService, queueStore: queueStore);

        splash?.Step("Liên kết dữ liệu giao diện", 84, $"{ViewModel.AudioFiles.Count} tệp trong hàng đợi • {ViewModel.Presets.Count} preset");
        DataContext = ViewModel;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.NotificationRequested += OnNotificationRequested;
        StateChanged += OnWindowStateChanged;

        PreviewKeyDown += Window_PreviewKeyDown;
        Activated += (_, _) => ViewModel.HasUnseenFailure = false;
        Loaded += OnLoaded;
    }

    // --- Tray icon & Windows notifications ---
    private TrayIconService? _tray;
    private bool _inTray;
    private DispatcherTimer? _trayHideTimer;

    private TrayIconService GetTray()
    {
        if (_tray is not null) return _tray;
        _tray = new TrayIconService("VT Media Convert");
        _tray.OpenRequested += () => Dispatcher.Invoke(RestoreFromTray);
        _tray.ExitRequested += () => Dispatcher.Invoke(Close);
        return _tray;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized || !ViewModel.IsWatchFolderActive || !ViewModel.MinimizeToTrayWhenWatching)
            return;
        try
        {
            var tray = GetTray();
            tray.Tooltip = $"VT Media Convert — đang giám sát {ViewModel.WatchFolderPath}";
            tray.Show();
            _inTray = true;
            Hide();
        }
        catch (Exception ex)
        {
            AppLogService.Write("Tray", "Không thu nhỏ xuống khay hệ thống được.", ex);
        }
    }

    private void RestoreFromTray()
    {
        _inTray = false;
        _tray?.Hide();
        BringToForeground();
    }

    private void OnNotificationRequested(AppNotification notification)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // The user is looking at the window: the in-app summary is enough.
            if (IsVisible && IsActive && WindowState != WindowState.Minimized) return;
            try
            {
                GetTray().Notify(notification.Title, notification.Message, notification.IsWarning);
                if (!_inTray)
                {
                    // The icon was only added to carry the notification: remove it afterwards.
                    _trayHideTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                    _trayHideTimer.Stop();
                    _trayHideTimer.Tick -= OnTrayHideTimerTick;
                    _trayHideTimer.Tick += OnTrayHideTimerTick;
                    _trayHideTimer.Start();
                }
            }
            catch (Exception ex)
            {
                AppLogService.Write("Tray", "Không hiển thị được thông báo Windows.", ex);
            }
        });
    }

    private void OnTrayHideTimerTick(object? sender, EventArgs e)
    {
        _trayHideTimer?.Stop();
        if (!_inTray) _tray?.Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        // InitializeComponent can fail before the view model is constructed.
        // During startup shutdown, WPF may still raise OnClosed for this window.
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.NotificationRequested -= OnNotificationRequested;
            viewModel.Dispose();
        }
        _trayHideTimer?.Stop();
        _tray?.Dispose();
        _previewTimer.Stop();
        DisposeVideoPreview();
        base.OnClosed(e);
    }

    private void DisposeVideoPreview()
    {
        try
        {
            // A background init that already finished still owns native handles.
            if (_previewPlayer is null && _vlcInit is { IsCompletedSuccessfully: true })
                (_libVlc, _previewPlayer) = _vlcInit.Result;
            _previewPlayer?.Stop();
            if (_previewPlayer is not null) _previewPlayer.Media = null;
            _previewMedia?.Dispose();
            if (_videoView is not null) _videoView.MediaPlayer = null;
            _previewPlayer?.Dispose();
            _libVlc?.Dispose();
        }
        catch (Exception ex)
        {
            AppLogService.Write("VideoPreview", "Lỗi giải phóng trình phát xem trước.", ex);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Window loaded initializations if needed
    }

    /// <summary>Gọi sau khung hình đầu tiên: làm nóng phần nặng không cần cho lần hiển thị đầu.</summary>
    internal void OnStartupCompleted()
    {
        _ = StartVideoPreviewInit();
        _ = ViewModel.DetectNewVersionAsync();
    }

    private Task<(LibVLC Lib, LibVLCSharp.Shared.MediaPlayer Player)> StartVideoPreviewInit() =>
        _vlcInit ??= Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            Core.Initialize();
            var lib = new LibVLC("--no-video-title-show", "--quiet");
            var player = new LibVLCSharp.Shared.MediaPlayer(lib);
            AppLogService.Write("Startup", $"LibVLC (xem trước video) khởi tạo nền trong {sw.ElapsedMilliseconds} ms.");
            return (lib, player);
        });

    /// <summary>Trình phát xem trước; khởi tạo LibVLC nếu chưa có (chỉ chờ khi thật sự cần).</summary>
    private async Task<LibVLCSharp.Shared.MediaPlayer> EnsurePreviewPlayerAsync()
    {
        if (_previewPlayer is not null) return _previewPlayer;
        var (lib, player) = await StartVideoPreviewInit();
        if (_previewPlayer is not null) return _previewPlayer;
        _libVlc = lib;
        _previewPlayer = player;
        _videoView = new LibVLCSharp.WPF.VideoView { Background = Brushes.Black, MediaPlayer = player };
        VideoPreviewHost.Child = _videoView;
        player.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() =>
            System.Windows.MessageBox.Show("LibVLC không thể giải mã hoặc đọc tệp này. Kiểm tra định dạng/tệp nguồn.",
                "Không thể phát media", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning));
        return player;
    }

    /// <summary>Restores the window (also from the tray) and brings it in front of Explorer.</summary>
    public void BringToForeground()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Windows only lets a background process take focus briefly; Topmost toggling is the documented workaround.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OpenUserGuide_Click(object sender, RoutedEventArgs e)
    {
        var guidePath = Path.Combine(AppContext.BaseDirectory, "docs", "HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.html");
        if (!File.Exists(guidePath))
        {
            System.Windows.MessageBox.Show(
                "Không tìm thấy file hướng dẫn. Hãy cài đặt lại ứng dụng hoặc kiểm tra thư mục docs cạnh chương trình.",
                "Thiếu file hướng dẫn", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(guidePath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            AppLogService.Write("UserGuide", "Không thể mở file hướng dẫn.", ex);
            System.Windows.MessageBox.Show(
                $"Không thể mở file hướng dẫn: {ex.GetBaseException().Message}",
                "Không thể mở hướng dẫn", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    /// <summary>Fills the per-file preset submenu for the row that was right-clicked.</summary>
    private void ItemPresetMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { DataContext: Models.AudioFileItem item } menu ||
            e.OriginalSource != menu) return;

        menu.Items.Clear();
        var common = new System.Windows.Controls.MenuItem { Header = "Dùng preset chung", IsChecked = item.PresetOverride is null };
        common.Click += (_, _) => ViewModel.ApplyPresetToSelected(null, item);
        menu.Items.Add(common);
        menu.Items.Add(new System.Windows.Controls.Separator());
        foreach (var preset in ViewModel.GetPresetsFor(item))
        {
            var entry = new System.Windows.Controls.MenuItem
            {
                // A TextBlock shows underscores in preset names literally.
                Header = new System.Windows.Controls.TextBlock { Text = preset.Name },
                IsChecked = item.PresetOverride?.Id == preset.Id
            };
            entry.Click += (_, _) => ViewModel.ApplyPresetToSelected(preset, item);
            menu.Items.Add(entry);
        }
    }

    private void OutputVariantMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { DataContext: Models.AudioFileItem item } menu ||
            e.OriginalSource != menu) return;

        menu.Items.Clear();
        foreach (var preset in ViewModel.GetPresetsFor(item))
        {
            var entry = new System.Windows.Controls.MenuItem { Header = new System.Windows.Controls.TextBlock { Text = preset.Name } };
            entry.Click += (_, _) => ViewModel.AddOutputVariant(preset, item);
            menu.Items.Add(entry);
        }
    }

    private Controls.VideoToolsWindow? _videoTools;

    private async void OpenVideoTools_Click(object sender, RoutedEventArgs e)
    {
        if (_videoTools is not null)
        {
            _videoTools.Activate();
            return;
        }
        // Joining videos relies on frame rate and rotation, which only ffprobe reads reliably.
        await ViewModel.OfferFfprobeAsync();
        if (_videoTools is not null) return;

        _videoTools = new Controls.VideoToolsWindow(ViewModel.VideoTools, async () => (await StartVideoPreviewInit()).Lib) { Owner = this };
        _videoTools.Closed += (_, _) => _videoTools = null;
        _videoTools.Show();
        // Start with the video the user ticked in the queue, if any.
        var ticked = ViewModel.AudioFiles.FirstOrDefault(item => item.IsSelected && item.IsVideo);
        if (ticked is not null && !ViewModel.VideoTools.IsVideoToolBusy && System.IO.File.Exists(ticked.FilePath))
            await ViewModel.VideoTools.OpenVideoToolFileAsync(ticked.FilePath);
    }

    private void UpdateTaskbarProgress()
    {
        if (TaskbarItemInfo is not { } taskbar) return;
        var (state, value) = Helpers.TaskbarProgress.From(ViewModel.IsAnyTaskRunning, ViewModel.IsQueuePaused,
            ViewModel.HasUnseenFailure, ViewModel.RunningTaskPercent);
        taskbar.ProgressState = state;
        taskbar.ProgressValue = value;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsAnyTaskRunning) or nameof(MainViewModel.RunningTaskPercent)
            or nameof(MainViewModel.IsQueuePaused) or nameof(MainViewModel.HasUnseenFailure))
        {
            Dispatcher.BeginInvoke(UpdateTaskbarProgress);
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.IsShutdownPending))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!ViewModel.IsShutdownPending) return;
                // Whoever is at the PC must see the countdown, whatever they are doing.
                RestoreFromTray();
                CancelShutdownButton.Focus();
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.VideoPreviewPath))
        {
            Dispatcher.BeginInvoke(async () =>
            {
                await LoadVideoPreviewAsync(ViewModel.VideoPreviewPath);
            });
        }
        else if (e.PropertyName == nameof(MainViewModel.IsVideoPreviewOpen))
        {
            Dispatcher.BeginInvoke(async () =>
            {
                if (ViewModel.IsVideoPreviewOpen)
                {
                    _previewTimer.Start();
                    (await EnsurePreviewPlayerAsync()).Play();
                }
                else
                {
                    _previewPlayer?.Pause();
                    _previewTimer.Stop();
                }
            });
        }
    }

    private async Task LoadVideoPreviewAsync(string path)
    {
        try
        {
            bool hasFile = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
            if (_previewPlayer is null && !hasFile) return;
            var player = await EnsurePreviewPlayerAsync();
            player.Stop();
            player.Media = null;
            _previewMedia?.Dispose();
            _previewMedia = null;
            if (!hasFile) return;

            _previewMedia = new Media(_libVlc!, path, FromType.FromPath);
            player.Play(_previewMedia);
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException)
        {
            AppLogService.Write("VideoPreview", $"Không thể mở tệp xem trước video '{path}'.", ex);
            _previewPlayer?.Stop();
            if (_previewPlayer is not null) _previewPlayer.Media = null;
            _previewMedia?.Dispose();
            _previewMedia = null;
            System.Windows.MessageBox.Show(
                $"Không thể phát xem trước tệp video này.\n\n{ex.GetBaseException().Message}",
                "Preview video không khả dụng",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }
    }

    private void UpdateVideoPreviewPosition()
    {
        if (_previewPlayer is null) return;
        long length = _previewPlayer.Length;
        long time = _previewPlayer.Time;
        _updatingPreviewSeek = true;
        VideoPreviewSeek.Value = length > 0 ? Math.Clamp((double)time / length, 0, 1) : 0;
        _updatingPreviewSeek = false;
        VideoPreviewTime.Text = $"{FormatVideoTime(time)} / {FormatVideoTime(length)}";
    }

    private static string FormatVideoTime(long milliseconds) =>
        milliseconds > 0 ? TimeSpan.FromMilliseconds(milliseconds).ToString(@"hh\:mm\:ss") : "00:00";

    private void VideoPreview_SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingPreviewSeek && _previewPlayer is { Length: > 0 })
            _previewPlayer.Position = (float)Math.Clamp(e.NewValue, 0, 1);
    }

    private async void VideoPreview_Play(object sender, RoutedEventArgs e) => (await EnsurePreviewPlayerAsync()).Play();
    private void VideoPreview_Pause(object sender, RoutedEventArgs e) => _previewPlayer?.Pause();

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files is not { Length: > 0 }) return;

            if (ReferenceEquals(sender, this))
            {
                e.Handled = true;
                await ViewModel.ImportCategorizedPathsAsync(files);
            }
            else if (ReferenceEquals(sender, AiWorkspace) &&
                     files.All(path => File.Exists(path) && ImageConversionService.IsSupported(path)))
            {
                e.Handled = true;
                await ViewModel.AddAiPathsAsync(files);
            }
            else if (ReferenceEquals(sender, AudioEditorWorkspace) &&
                     (!ViewModel.IsAudioCutMode || files.Length == 1) &&
                     files.All(path => File.Exists(path) && AudioMetadataService.IsAudioExtension(Path.GetExtension(path))))
            {
                e.Handled = true;
                if (ViewModel.IsAudioCutMode) await ViewModel.LoadTrimAudioFileAsync(files[0]);
                else await ViewModel.AddMergePathsAsync(files);
            }
        }
        catch (OperationCanceledException)
        {
            // Import cancellation is an expected user action.
        }
        catch (Exception ex)
        {
            AppLogService.Write("DragDrop", "Không thể nhập các tệp được kéo vào cửa sổ.", ex);
            System.Windows.MessageBox.Show(
                $"Không thể nạp tệp: {ex.GetBaseException().Message}",
                "Lỗi nhập tệp", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
        finally
        {
            ViewModel.IsDraggingOver = false;
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            ViewModel.IsDraggingOver = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ViewModel.IsDraggingOver = false;
        }
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        ViewModel.IsDraggingOver = false;
    }

    // ----- Cắt audio: tương tác waveform & phím tắt -----
    private void TrimWaveform_SeekRequested(object? sender, double seconds) => ViewModel.SeekTrimTo(seconds);

    private void TrimTimeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not System.Windows.Controls.TextBox box) return;
        box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    /// <returns>True when the key was a queue shortcut and has been handled.</returns>
    private bool TryHandleQueueShortcut(KeyEventArgs e)
    {
        if (!ViewModel.CanUseQueueShortcuts) return false;
        // Text boxes and combo boxes keep Delete, Ctrl+A and the arrow keys for themselves.
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.ComboBox) return false;
        if (Helpers.QueueShortcuts.Match(e.Key, Keyboard.Modifiers) is not { } shortcut) return false;

        var focused = (Keyboard.FocusedElement as FrameworkElement)?.DataContext as Models.AudioFileItem;
        ViewModel.RunQueueShortcut(shortcut, focused);
        e.Handled = true;
        return true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TryHandleQueueShortcut(e)) return;
        if (!ViewModel.IsAudioEditorTab || !ViewModel.IsAudioCutMode || !ViewModel.HasTrimFile) return;
        // Không chiếm phím khi đang gõ hoặc thao tác ô chọn.
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.ComboBox) return;
        // Nút đang focus tự xử lý Space (tránh kích hoạt hai lần).
        if (e.Key == Key.Space && Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;

        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 5
            : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 1;
        switch (e.Key)
        {
            case Key.Space: ViewModel.TogglePlayPauseTrim(); break;
            case Key.I: ViewModel.SetTrimStartCurrent(); break;
            case Key.O: ViewModel.SetTrimEndCurrent(); break;
            case Key.Left: ViewModel.SeekTrimBy(-step); break;
            case Key.Right: ViewModel.SeekTrimBy(step); break;
            case Key.Home: ViewModel.SeekTrimToStart(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void AudioEditList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (FindParent<System.Windows.Controls.ListViewItem>((DependencyObject)e.OriginalSource) is System.Windows.Controls.ListViewItem item && item.DataContext is AudioEditSegment segment)
            DragDrop.DoDragDrop(item, segment, DragDropEffects.Move);
    }

    private void AudioEditList_Drop(object sender, DragEventArgs e)
    {
        if (sender is not System.Windows.Controls.ListView list || e.Data.GetData(typeof(AudioEditSegment)) is not AudioEditSegment source) return;
        if (FindParent<System.Windows.Controls.ListViewItem>((DependencyObject)e.OriginalSource)?.DataContext is AudioEditSegment target)
            ViewModel.MoveAudioEditSegment(source, target);
        e.Handled = true;
    }

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T result) return result;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }
}
