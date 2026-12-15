using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VTMediaConvert.Helpers;

namespace VTMediaConvert.Controls;

/// <summary>
/// Lớp phủ tương tác trên ảnh dạng sóng: vùng chọn, tay kéo IN/OUT, kim phát, thước thời gian.
/// - Kéo tay xanh/đỏ để chỉnh điểm đầu/cuối.
/// - Kéo trên vùng trống để tạo vùng chọn mới.
/// - Nhấp một lần để tua tới vị trí đó.
/// </summary>
public sealed class TrimWaveformView : FrameworkElement
{
    private const double HandleHitPx = 9;
    private const double DragThresholdPx = 4;
    private const double MinSelectionSeconds = 0.1;

    private static readonly Brush DimBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0x06, 0x0B, 0x13)));
    private static readonly Brush InBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)));
    private static readonly Brush OutBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));
    private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x1C, 0x2D, 0xD4, 0xBF)));
    private static readonly Brush PlayheadBrush = Freeze(new SolidColorBrush(Colors.White));
    private static readonly Brush TickBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush HitBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)));
    private static readonly Pen TickPen = FreezePen(new Pen(TickBrush, 1));
    private static readonly Pen PlayheadPen = FreezePen(new Pen(PlayheadBrush, 1.5));
    private static readonly Pen InPen = FreezePen(new Pen(InBrush, 2));
    private static readonly Pen OutPen = FreezePen(new Pen(OutBrush, 2));
    private static readonly Typeface UiFont = new("Segoe UI");

    public static readonly DependencyProperty DurationProperty = Register(nameof(Duration), 0d, false);
    public static readonly DependencyProperty StartSecondsProperty = Register(nameof(StartSeconds), 0d, true);
    public static readonly DependencyProperty EndSecondsProperty = Register(nameof(EndSeconds), 0d, true);
    public static readonly DependencyProperty PlayheadSecondsProperty = Register(nameof(PlayheadSeconds), 0d, false);

    public double Duration { get => (double)GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public double StartSeconds { get => (double)GetValue(StartSecondsProperty); set => SetValue(StartSecondsProperty, value); }
    public double EndSeconds { get => (double)GetValue(EndSecondsProperty); set => SetValue(EndSecondsProperty, value); }
    public double PlayheadSeconds { get => (double)GetValue(PlayheadSecondsProperty); set => SetValue(PlayheadSecondsProperty, value); }

    /// <summary>Người dùng nhấp vào waveform để tua tới thời điểm (giây).</summary>
    public event EventHandler<double>? SeekRequested;

    private enum DragMode { None, Start, End, Pending, NewSelection }
    private DragMode _drag;
    private double _anchorSeconds;
    private double _pressX;

    public TrimWaveformView()
    {
        Cursor = Cursors.Arrow;
        Focusable = false;
    }

    private static DependencyProperty Register(string name, double def, bool twoWay) =>
        DependencyProperty.Register(name, typeof(double), typeof(TrimWaveformView),
            new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender |
                (twoWay ? FrameworkPropertyMetadataOptions.BindsTwoWayByDefault : FrameworkPropertyMetadataOptions.None)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }
    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }

    private double TimeToX(double seconds) =>
        Duration <= 0 ? 0 : Math.Clamp(seconds / Duration, 0, 1) * ActualWidth;

    private double XToTime(double x) =>
        ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1) * Duration;

    private static double Snap(double seconds) => Math.Round(seconds, 2);

    // ---------------------------------------------------------------- Mouse
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Duration <= 0) return;

        double x = e.GetPosition(this).X;
        double dStart = Math.Abs(x - TimeToX(StartSeconds));
        double dEnd = Math.Abs(x - TimeToX(EndSeconds));

        if (dStart <= HandleHitPx && dStart <= dEnd) _drag = DragMode.Start;
        else if (dEnd <= HandleHitPx) _drag = DragMode.End;
        else
        {
            _drag = DragMode.Pending;
            _anchorSeconds = XToTime(x);
            _pressX = x;
        }
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Duration <= 0) return;
        double x = e.GetPosition(this).X;

        if (!IsMouseCaptured)
        {
            bool nearHandle = Math.Abs(x - TimeToX(StartSeconds)) <= HandleHitPx ||
                              Math.Abs(x - TimeToX(EndSeconds)) <= HandleHitPx;
            Cursor = nearHandle ? Cursors.SizeWE : Cursors.IBeam;
            return;
        }

        double t = Snap(XToTime(x));
        switch (_drag)
        {
            case DragMode.Start:
                StartSeconds = Math.Clamp(t, 0, Math.Max(0, EndSeconds - MinSelectionSeconds));
                break;
            case DragMode.End:
                EndSeconds = Math.Clamp(t, Math.Min(Duration, StartSeconds + MinSelectionSeconds), Duration);
                break;
            case DragMode.Pending:
                if (Math.Abs(x - _pressX) >= DragThresholdPx) _drag = DragMode.NewSelection;
                else break;
                goto case DragMode.NewSelection;
            case DragMode.NewSelection:
                double a = Math.Min(_anchorSeconds, t), b = Math.Max(_anchorSeconds, t);
                if (b - a < MinSelectionSeconds)
                {
                    if (t >= _anchorSeconds) b = Math.Min(Duration, a + MinSelectionSeconds);
                    else a = Math.Max(0, b - MinSelectionSeconds);
                }
                StartSeconds = Snap(a);
                EndSeconds = Snap(b);
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == DragMode.Pending)
            SeekRequested?.Invoke(this, XToTime(e.GetPosition(this).X));
        _drag = DragMode.None;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = DragMode.None;
    }

    // --------------------------------------------------------------- Render
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(HitBrush, null, new Rect(0, 0, w, h)); // để nhận chuột
        if (Duration <= 0 || w <= 0 || h <= 0) return;

        double pip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double sx = TimeToX(StartSeconds), ex = TimeToX(EndSeconds);

        DrawRuler(dc, w, h, pip);

        // Vùng ngoài lựa chọn bị làm tối, vùng chọn được tô nhẹ
        if (sx > 0) dc.DrawRectangle(DimBrush, null, new Rect(0, 0, sx, h));
        if (ex < w) dc.DrawRectangle(DimBrush, null, new Rect(ex, 0, w - ex, h));
        if (ex > sx) dc.DrawRectangle(SelectionBrush, null, new Rect(sx, 0, ex - sx, h));

        // Tay kéo IN / OUT
        DrawHandle(dc, sx, h, InPen, InBrush, "IN", true, pip);
        DrawHandle(dc, ex, h, OutPen, OutBrush, "OUT", false, pip);

        // Kim phát
        double px = TimeToX(PlayheadSeconds);
        dc.DrawLine(PlayheadPen, new Point(px, 0), new Point(px, h));
        dc.DrawGeometry(PlayheadBrush, null, new PathGeometry(new[]
        {
            new PathFigure(new Point(px - 5, 0), new PathSegment[]
            {
                new LineSegment(new Point(px + 5, 0), true),
                new LineSegment(new Point(px, 7), true)
            }, true)
        }));
    }

    private void DrawHandle(DrawingContext dc, double x, double h, Pen pen, Brush brush, string label, bool isStart, double pip)
    {
        x = Math.Clamp(x, 1, Math.Max(1, ActualWidth - 1));
        dc.DrawLine(pen, new Point(x, 0), new Point(x, h));

        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiFont, 10, Brushes.Black, pip);
        text.SetFontWeight(FontWeights.Bold);
        double tabW = text.Width + 10, tabH = 16;
        double tabX = isStart ? x : x - tabW;
        dc.DrawRoundedRectangle(brush, null, new Rect(tabX, h - tabH, tabW, tabH), 3, 3);
        dc.DrawText(text, new Point(tabX + 5, h - tabH + (tabH - text.Height) / 2));
    }

    private void DrawRuler(DrawingContext dc, double w, double h, double pip)
    {
        double[] steps = { 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 };
        double step = steps[^1];
        foreach (double s in steps)
        {
            if (s / Duration * w >= 70) { step = s; break; }
        }

        for (double t = step; t < Duration; t += step)
        {
            double x = TimeToX(t);
            dc.DrawLine(TickPen, new Point(x, 0), new Point(x, 6));
            string label = TrimTimeHelper.Format(t);
            label = label.EndsWith(".000", StringComparison.Ordinal) ? label[..^4] : label;
            var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiFont, 10, TickBrush, pip);
            if (x + 3 + text.Width < w) dc.DrawText(text, new Point(x + 3, 2));
        }
    }
}
