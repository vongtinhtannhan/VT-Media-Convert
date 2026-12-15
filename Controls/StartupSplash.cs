using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using VTMediaConvert.Services;

namespace VTMediaConvert.Controls;

/// <summary>
/// Màn hình chờ khởi động chạy trên luồng UI riêng, để logo và thanh tiến trình vẫn chuyển động
/// trong khi luồng chính bận dựng cửa sổ chính (InitializeComponent, ViewModel...).
/// Giao diện dựng bằng code với Style = null và brush cục bộ: không đụng tới tài nguyên của
/// Application (thuộc luồng chính).
/// </summary>
public sealed class StartupSplash
{
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly Stopwatch _step = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly List<string> _timings = new();
    private string? _currentStep;
    private Dispatcher? _dispatcher;
    private SplashView? _view;
    private bool _closed;

    private StartupSplash() { }

    /// <summary>Hiện splash trên luồng riêng; trả về khi cửa sổ đã sẵn sàng nhận cập nhật.</summary>
    public static StartupSplash Show()
    {
        var splash = new StartupSplash();
        var thread = new Thread(splash.Run) { IsBackground = true, Name = "VTMC Splash" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        splash._ready.Wait(TimeSpan.FromSeconds(3));
        return splash;
    }

    private void Run()
    {
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _view = new SplashView(GetVersion());
            _view.Show();
        }
        catch (Exception ex)
        {
            AppLogService.Write("Startup", "Không hiển thị được màn hình chờ.", ex);
            _view = null;
        }
        finally
        {
            _ready.Set();
        }
        if (_view is not null) Dispatcher.Run();
    }

    private static string GetVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(StartupSplash).Assembly;
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info)) return "Phiên bản " + info.Split('+')[0];
        return "Phiên bản " + (asm.GetName().Version?.ToString(3) ?? "");
    }

    /// <summary>Kết thúc bước hiện tại (ghi thời gian) và bắt đầu bước mới.</summary>
    public void Step(string text, double percent, string? detail = null)
    {
        CompleteCurrentStep();
        _currentStep = text;
        _step.Restart();
        Post(v => v.SetStep(text, percent, detail));
    }

    /// <summary>Cập nhật dòng chi tiết của bước hiện tại mà không đổi bước.</summary>
    public void Detail(string detail) => Post(v => v.SetDetail(detail));

    private void CompleteCurrentStep()
    {
        if (_currentStep is null) return;
        long ms = _step.ElapsedMilliseconds;
        string step = _currentStep;
        _timings.Add($"{step}: {ms} ms");
        Post(v => v.AddCompleted(step, ms));
        _currentStep = null;
    }

    /// <summary>Hoàn tất: hiện 100%, mờ dần rồi đóng; ghi thời gian từng bước vào app.log.</summary>
    public void Complete()
    {
        if (_closed) return;
        CompleteCurrentStep();
        _closed = true;
        _total.Stop();
        AppLogService.Write("Startup", $"Khởi động xong trong {_total.ElapsedMilliseconds} ms — " + string.Join("; ", _timings));
        Post(v => v.FinishAndClose(_total.ElapsedMilliseconds, () => _dispatcher?.BeginInvokeShutdown(DispatcherPriority.Background)));
    }

    /// <summary>Đóng ngay (ví dụ khi khởi động lỗi).</summary>
    public void Abort()
    {
        if (_closed) return;
        _closed = true;
        Post(v => { v.Close(); _dispatcher?.BeginInvokeShutdown(DispatcherPriority.Background); });
    }

    private void Post(Action<SplashView> action)
    {
        var dispatcher = _dispatcher;
        var view = _view;
        if (dispatcher is null || view is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() =>
        {
            try { action(view); }
            catch (Exception ex) { AppLogService.Write("Startup", "Lỗi cập nhật màn hình chờ.", ex); }
        }, DispatcherPriority.Send);
    }

    // ------------------------------------------------------------------ view
    private sealed class SplashView : Window
    {
        private static readonly Color AccentColor = Color.FromRgb(0x2D, 0xD4, 0xBF);
        private readonly TextBlock _stepText;
        private readonly TextBlock _detailText;
        private readonly TextBlock _percentText;
        private readonly ScaleTransform _barScale = new(0, 1);
        private readonly StackPanel _completedList;
        private readonly Image _logo;

        public SplashView(string version)
        {
            Style = null;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = true;
            Topmost = true;
            Title = "VT Media Convert — đang khởi động";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowActivated = true;

            var card = new Border
            {
                Style = null,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(32, 30, 32, 24),
                Margin = new Thickness(18),
                BorderThickness = new Thickness(1),
                BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, AccentColor.R, AccentColor.G, AccentColor.B))),
                Background = Freeze(new LinearGradientBrush(Color.FromRgb(0x12, 0x1A, 0x2A), Color.FromRgb(0x0B, 0x0F, 0x17), 90)),
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 0, Opacity = 0.6, Color = Colors.Black }
            };

            var root = new StackPanel { Style = null };
            card.Child = root;

            // Logo + vầng sáng nhịp thở
            var logoHost = new Grid { Style = null, Width = 112, Height = 112, HorizontalAlignment = HorizontalAlignment.Center };
            var glow = new Ellipse
            {
                Style = null,
                Width = 112, Height = 112,
                Fill = Freeze(new RadialGradientBrush(Color.FromArgb(0x70, AccentColor.R, AccentColor.G, AccentColor.B), Colors.Transparent)),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1)
            };
            _logo = new Image
            {
                Style = null,
                Width = 88, Height = 88,
                Source = LoadLogo(),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(0.6, 0.6),
                Opacity = 0
            };
            RenderOptions.SetBitmapScalingMode(_logo, BitmapScalingMode.HighQuality);
            logoHost.Children.Add(glow);
            logoHost.Children.Add(_logo);
            root.Children.Add(logoHost);

            root.Children.Add(Text("VT Media Convert", 22, FontWeights.Bold, Color.FromRgb(0xF0, 0xFC, 0xFF), new Thickness(0, 12, 0, 0), HorizontalAlignment.Center));
            root.Children.Add(Text("Chuyển đổi âm thanh • video • hình ảnh", 12, FontWeights.Normal, Color.FromRgb(0x8C, 0xA0, 0xB8), new Thickness(0, 2, 0, 0), HorizontalAlignment.Center));

            // Bước hiện tại + phần trăm
            var stepRow = new Grid { Style = null, Margin = new Thickness(0, 26, 0, 6) };
            stepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stepRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _stepText = Text("Đang khởi động…", 13, FontWeights.SemiBold, Color.FromRgb(0xE5, 0xED, 0xF8), new Thickness(0), HorizontalAlignment.Left);
            _stepText.TextTrimming = TextTrimming.CharacterEllipsis;
            _percentText = Text("0%", 13, FontWeights.Bold, AccentColor, new Thickness(12, 0, 0, 0), HorizontalAlignment.Right);
            Grid.SetColumn(_percentText, 1);
            stepRow.Children.Add(_stepText);
            stepRow.Children.Add(_percentText);
            root.Children.Add(stepRow);

            // Thanh tiến trình tự vẽ + vệt sáng chạy liên tục
            var track = new Border
            {
                Style = null,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B))),
                ClipToBounds = true
            };
            var barGrid = new Grid { Style = null };
            var fill = new Border
            {
                Style = null,
                CornerRadius = new CornerRadius(3),
                Background = Freeze(new LinearGradientBrush(Color.FromRgb(0x14, 0xB8, 0xA6), Color.FromRgb(0x5E, 0xEA, 0xD4), 0)),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = _barScale
            };
            var shimmerShift = new TranslateTransform(-120, 0);
            var shimmer = new Rectangle
            {
                Style = null,
                Width = 120,
                HorizontalAlignment = HorizontalAlignment.Left,
                Fill = Freeze(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Colors.Transparent, 0),
                    new GradientStop(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF), 0.5),
                    new GradientStop(Colors.Transparent, 1)
                }, 0)),
                RenderTransform = shimmerShift
            };
            barGrid.Children.Add(fill);
            barGrid.Children.Add(shimmer);
            track.Child = barGrid;
            root.Children.Add(track);

            _detailText = Text("", 11, FontWeights.Normal, Color.FromRgb(0x8C, 0xA0, 0xB8), new Thickness(0, 7, 0, 0), HorizontalAlignment.Left);
            _detailText.TextTrimming = TextTrimming.CharacterEllipsis;
            root.Children.Add(_detailText);

            // Nhật ký các bước đã xong (kèm thời gian)
            _completedList = new StackPanel { Style = null, Margin = new Thickness(0, 12, 0, 0) };
            root.Children.Add(_completedList);

            root.Children.Add(Text(version, 10, FontWeights.Normal, Color.FromRgb(0x5B, 0x6B, 0x80), new Thickness(0, 14, 0, 0), HorizontalAlignment.Right));

            Content = card;

            Loaded += (_, _) =>
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                _logo.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
                var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
                ((ScaleTransform)_logo.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                ((ScaleTransform)_logo.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);

                var breathe = new DoubleAnimation(0.85, 1.12, TimeSpan.FromMilliseconds(1100)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
                ((ScaleTransform)glow.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
                ((ScaleTransform)glow.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, breathe);

                shimmerShift.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(-120, Math.Max(track.ActualWidth, 380) + 20, TimeSpan.FromMilliseconds(1300)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            };
        }

        public void SetStep(string text, double percent, string? detail)
        {
            _stepText.Text = text;
            _detailText.Text = detail ?? "";
            SetPercent(percent);
        }

        public void SetDetail(string detail) => _detailText.Text = detail;

        private void SetPercent(double percent)
        {
            percent = Math.Clamp(percent, 0, 100);
            _percentText.Text = $"{percent:0}%";
            var anim = new DoubleAnimation(percent / 100.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            _barScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        }

        public void AddCompleted(string step, long ms)
        {
            var row = new Grid { Style = null, Margin = new Thickness(0, 2, 0, 0), Opacity = 0 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tick = Text("✓", 11, FontWeights.Bold, AccentColor, new Thickness(0, 0, 8, 0), HorizontalAlignment.Left);
            var name = Text(step, 11, FontWeights.Normal, Color.FromRgb(0xAF, 0xC2, 0xD8), new Thickness(0), HorizontalAlignment.Left);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var time = Text($"{ms} ms", 11, FontWeights.Normal, Color.FromRgb(0x5B, 0x6B, 0x80), new Thickness(8, 0, 0, 0), HorizontalAlignment.Right);
            Grid.SetColumn(name, 1);
            Grid.SetColumn(time, 2);
            row.Children.Add(tick);
            row.Children.Add(name);
            row.Children.Add(time);
            _completedList.Children.Add(row);
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }

        public void FinishAndClose(long totalMs, Action onClosed)
        {
            _stepText.Text = "Sẵn sàng";
            _detailText.Text = $"Khởi động trong {totalMs / 1000.0:0.0} giây";
            SetPercent(100);
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { BeginTime = TimeSpan.FromMilliseconds(260) };
            fade.Completed += (_, _) => { Close(); onClosed(); };
            BeginAnimation(OpacityProperty, fade);
        }

        private static ImageSource? LoadLogo()
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri("pack://application:,,,/Assets/vt-media-convert-256.png", UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 176;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex)
            {
                AppLogService.Write("Startup", "Không tải được logo cho màn hình chờ.", ex);
                return null;
            }
        }

        private static TextBlock Text(string text, double size, FontWeight weight, Color color, Thickness margin, HorizontalAlignment align) => new()
        {
            Style = null,
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = Freeze(new SolidColorBrush(color)),
            Margin = margin,
            HorizontalAlignment = align,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
        };

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
