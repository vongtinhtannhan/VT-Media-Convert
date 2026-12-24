using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VTMediaConvert.Services;
using VTMediaConvert.ViewModels;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace VTMediaConvert.Controls;

/// <summary>Cut/GIF and join videos. The work lives in the view model; this window only previews.</summary>
public partial class VideoToolsWindow : Window
{
    private readonly VideoToolsViewModel _viewModel;
    private readonly Func<Task<LibVLC>> _libVlc;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private MediaPlayer? _player;
    private LibVLCSharp.WPF.VideoView? _view;
    private bool _updatingPosition;
    private bool _closed;
    private CancellationTokenSource? _filmstripCts;

    internal VideoToolsWindow(VideoToolsViewModel viewModel, Func<Task<LibVLC>> libVlc)
    {
        _viewModel = viewModel;
        _libVlc = libVlc;
        DataContext = viewModel;
        InitializeComponent();
        GifWidthBox.ItemsSource = new[] { 320, 480, 640, 800 };
        GifFpsBox.ItemsSource = new[] { 8, 10, 12, 15, 20 };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _timer.Tick += (_, _) => ShowPlayerPosition();
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += async (_, _) => await LoadPreviewAsync();
        Closed += OnClosed;
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(VideoToolsViewModel.VideoToolFile):
                _ = LoadFilmstripAsync();
                await LoadPreviewAsync();
                break;
            // Show the frame under a mark while it is being dragged.
            case nameof(VideoToolsViewModel.VideoMarkInSeconds) when Mouse.LeftButton == MouseButtonState.Pressed:
                Seek(_viewModel.VideoMarkInSeconds);
                break;
            case nameof(VideoToolsViewModel.VideoMarkOutSeconds) when Mouse.LeftButton == MouseButtonState.Pressed:
                Seek(_viewModel.VideoMarkOutSeconds);
                break;
        }
    }

    private async Task LoadPreviewAsync()
    {
        if (_viewModel.VideoToolFile is not { } file || !File.Exists(file)) return;
        try
        {
            var lib = await _libVlc();
            if (_closed || _viewModel.VideoToolFile != file) return;
            if (_player is null)
            {
                _player = new MediaPlayer(lib);
                _view = new LibVLCSharp.WPF.VideoView { MediaPlayer = _player };
                PreviewHost.Child = _view;
                // The view attaches its window handle once it has been laid out.
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            }
            using var media = new Media(lib, new Uri(file));
            media.AddOption(":start-paused");
            _player.Play(media);
            _timer.Start();
        }
        catch (Exception ex)
        {
            // Cutting still works without a preview.
            AppLogService.Write("VideoTools", "Không xem trước được video.", ex);
        }
    }

    /// <summary>Frames spread over the cut bar; the bar still works while (or if) this fails.</summary>
    private async Task LoadFilmstripAsync()
    {
        _filmstripCts?.Cancel();
        var cts = _filmstripCts = new CancellationTokenSource();
        Filmstrip.Source = null;
        if (_viewModel.VideoToolFile is not { } file || _viewModel.VideoToolDurationSeconds <= 0) return;
        string? strip = null;
        try
        {
            int tiles = Math.Clamp((int)(Math.Max(300, CutBar.ActualWidth > 0 ? CutBar.ActualWidth : 800) / 90), 6, VideoFilmstripService.MaxTiles);
            strip = await Task.Run(() => VideoFilmstripService.GenerateAsync(file,
                TimeSpan.FromSeconds(_viewModel.VideoToolDurationSeconds), tiles, 64, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _closed) return;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read fully so the temp file can go
            image.UriSource = new Uri(strip);
            image.EndInit();
            image.Freeze();
            Filmstrip.Source = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogService.Write("VideoTools", "Không dựng được dải khung hình.", ex);
        }
        finally
        {
            if (strip is not null) { try { File.Delete(strip); } catch (IOException) { } }
        }
    }

    private void CutBar_SeekRequested(object? sender, double seconds) => Seek(seconds);

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.VideoMarkInSeconds = 0;
        _viewModel.VideoMarkOutSeconds = _viewModel.VideoToolDurationSeconds;
    }

    private void ShowPlayerPosition()
    {
        if (_player is null || PositionSlider.IsMouseCaptureWithin || _player.Time < 0) return;
        _updatingPosition = true;
        PositionSlider.Value = _player.Time / 1000d;
        CutBar.PlayheadSeconds = PositionSlider.Value;
        _updatingPosition = false;
    }

    private void Position_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        PositionText.Text = TimeSpan.FromSeconds(e.NewValue).ToString(@"hh\:mm\:ss\.f");
        if (!_updatingPosition) Seek(e.NewValue);
    }

    private void Seek(double seconds)
    {
        if (_player is { IsSeekable: true }) _player.Time = (long)(seconds * 1000);
        _updatingPosition = true;
        PositionSlider.Value = seconds;
        CutBar.PlayheadSeconds = seconds;
        _updatingPosition = false;
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private async void TogglePlay()
    {
        if (_player is null) return;
        if (_player.State is VLCState.Ended or VLCState.Stopped)
            await LoadPreviewAsync();
        else
            _player.SetPause(_player.IsPlaying);
    }

    private void MarkIn_Click(object sender, RoutedEventArgs e) => _viewModel.VideoMarkInSeconds = PositionSlider.Value;
    private void MarkOut_Click(object sender, RoutedEventArgs e) => _viewModel.VideoMarkOutSeconds = PositionSlider.Value;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Tabs.SelectedIndex != 0 || !_viewModel.HasVideoToolFile || Keyboard.Modifiers != ModifierKeys.None) return;
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox) return;
        if (e.Key == Key.Space && Keyboard.FocusedElement is ButtonBase) return;
        switch (e.Key)
        {
            case Key.I: _viewModel.VideoMarkInSeconds = PositionSlider.Value; break;
            case Key.O: _viewModel.VideoMarkOutSeconds = PositionSlider.Value; break;
            case Key.Space: TogglePlay(); break;
            default: return;
        }
        e.Handled = true;
    }

    // The row under the pointer when the button went down, and where that was.
    private (MergeVideo Video, Point At)? _mergePress;

    private void MergeList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _mergePress = (e.OriginalSource as FrameworkElement)?.DataContext is MergeVideo video
            ? (video, e.GetPosition(MergeList))
            : null;

    private void MergeList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _mergePress is not { } press) return;
        if (!Helpers.DragGesture.IsDrag(press.At, e.GetPosition(MergeList))) return;
        _mergePress = null;
        DragDrop.DoDragDrop(MergeList, press.Video, DragDropEffects.Move);
    }

    private void MergeList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
            : e.Data.GetDataPresent(typeof(MergeVideo)) ? DragDropEffects.Move : DragDropEffects.None;
        ShowDropTarget(e.Data.GetDataPresent(typeof(MergeVideo)) ? MergeVideoAt(e.OriginalSource) : null);
        e.Handled = true;
    }

    private void MergeList_DragLeave(object sender, DragEventArgs e) => ShowDropTarget(null);

    private void ShowDropTarget(MergeVideo? target)
    {
        foreach (var video in _viewModel.MergeVideos) video.IsDropTarget = ReferenceEquals(video, target);
    }

    /// <summary>The merge row under a drag/drop source element, or null over empty space.</summary>
    private static MergeVideo? MergeVideoAt(object? source)
    {
        for (var node = source as DependencyObject; node is not null; node = node is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ListBoxItem { DataContext: MergeVideo video }) return video;
        return null;
    }

    private void MergeList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || MergeList.SelectedItem is not MergeVideo video) return;
        _viewModel.RemoveMergeVideo(video);
        e.Handled = true;
    }

    private void MergeList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _viewModel.AddMergeVideos(files);
        }
        else if (e.Data.GetData(typeof(MergeVideo)) is MergeVideo moved)
        {
            _viewModel.MoveMergeVideoTo(moved, MergeVideoAt(e.OriginalSource));
        }
        ShowDropTarget(null);
        e.Handled = true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _filmstripCts?.Cancel();
        _timer.Stop();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        var player = _player;
        _player = null;
        if (player is null) return;
        if (_view is not null) _view.MediaPlayer = null;
        _view?.Dispose();
        // Stopping can wait on the video output, so keep it off the UI thread.
        Task.Run(() => { player.Stop(); player.Dispose(); });
    }
}
