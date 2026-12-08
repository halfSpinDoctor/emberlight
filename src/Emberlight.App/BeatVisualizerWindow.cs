using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Emberlight.Core;

namespace Emberlight.App;

/// <summary>
/// A small floating debug window for beat sync (N in the slideshow; ported from the Mac version): the tempo score
/// curve with the candidates, the tracked tempo and the lock/release confidence thresholds, under a one-line
/// tempo/lock header. It is owned by the slideshow window (so it stays on top of it), never takes keyboard focus
/// (the slideshow keeps getting the keys; WS_EX_NOACTIVATE) and can be dragged by its background. Redrawn 30 times
/// a second from <see cref="BeatDiagnostics"/> snapshots.
/// </summary>
public sealed class BeatVisualizerWindow : Window
{
    public const double PanelWidth = 380, GraphTop = 42, GraphHeight = 120;
    /// <summary>Header, the tempo graph with its BPM labels, and a two-line footer.</summary>
    public const double PanelHeight = GraphTop + GraphHeight + 14 + 36;

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);

    private readonly Func<BeatDiagnostics?> _source;
    private readonly BeatVisualizerView _view = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };

    public BeatVisualizerWindow(Window owner, Func<BeatDiagnostics?> source)
    {
        _source = source;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Width = PanelWidth;
        Height = PanelHeight;
        Content = _view;
        WindowStartupLocation = WindowStartupLocation.Manual;

        // Top right of the slideshow, 16 px in (in device-independent units, whatever the DPI).
        var corner = owner.PointToScreen(new Point(owner.ActualWidth, 0));
        var source2 = PresentationSource.FromVisual(owner);
        if (source2?.CompositionTarget != null) corner = source2.CompositionTarget.TransformFromDevice.Transform(corner);
        Left = corner.X - PanelWidth - 16;
        Top = corner.Y + 16;

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)(GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        };
        MouseLeftButtonDown += (_, e) => { try { DragMove(); } catch (InvalidOperationException) { } e.Handled = true; };
        _timer.Tick += (_, _) => Refresh();
        Closed += (_, _) => _timer.Stop();
    }

    public void Start()
    {
        Show();
        Refresh();
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        if (IsLoaded || IsVisible) Close();
    }

    private void Refresh()
    {
        _view.Data = _source();
        _view.InvalidateVisual();
    }
}

/// <summary>The drawing for <see cref="BeatVisualizerWindow"/>: plain pens, brushes and text, laid out in code.</summary>
internal sealed class BeatVisualizerView : FrameworkElement
{
    private const double Pad = 10, GraphWidth = BeatVisualizerWindow.PanelWidth - 2 * Pad;

    public BeatDiagnostics? Data { get; set; }

    /// <summary>Top of the tempo graph's y axis, kept between frames so it can settle (see <see cref="VizMath.AutoScaleMax"/>).</summary>
    private double _tempoMax = 1;

    private static Color C(int r, int g, int b, int a = 255) => Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b);
    private static Brush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static readonly Color BackgroundColor = C(18, 18, 24, 235), GraphBackgroundColor = C(34, 34, 44), GridColor = C(255, 255, 255, 40),
        TextColor = C(225, 225, 230), DimColor = C(150, 150, 165), GreenColor = C(90, 220, 120), OrangeColor = C(255, 170, 60),
        RedColor = C(255, 100, 100), BlueColor = C(110, 170, 255), CyanColor = C(90, 220, 230), WhiteColor = C(245, 245, 250);
    private static readonly Brush Dim = B(DimColor), Green = B(GreenColor), Orange = B(OrangeColor), Red = B(RedColor),
        Cyan = B(CyanColor), White = B(WhiteColor);
    private static readonly Typeface Font = new("Consolas");

    protected override void OnRender(DrawingContext dc)
    {
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRoundedRectangle(B(BackgroundColor), null, new Rect(0, 0, BeatVisualizerWindow.PanelWidth, BeatVisualizerWindow.PanelHeight), 8, 8);
        var d = Data;
        if (d == null)
        {
            Label(dc, "waiting for audio...", Pad, 12, Dim, 11);
            return;
        }
        DrawHeader(dc, d);
        DrawTempo(dc, d, new Rect(Pad, BeatVisualizerWindow.GraphTop, GraphWidth, BeatVisualizerWindow.GraphHeight));
        DrawFooter(dc, d);
    }

    // ---- header and footer ----

    private static void DrawHeader(DrawingContext dc, BeatDiagnostics d)
    {
        var c = CultureInfo.CurrentCulture;
        double effective = d.Bpm > d.HalveAboveBpm ? d.Bpm / 2 : d.Bpm;
        string tempo = d.Bpm <= 0 ? "listening..." : d.Bpm > d.HalveAboveBpm
            ? $"{d.Bpm.ToString("0.0", c)} BPM  ->  {effective.ToString("0.0", c)} (halved)" : $"{d.Bpm.ToString("0.0", c)} BPM";
        Label(dc, tempo, Pad, 8, White, 13);
        string state = d.Locked ? "LOCKED" : "no lock";
        Label(dc, $"{state} {d.Confidence.ToString("0.00", c)}", BeatVisualizerWindow.PanelWidth - Pad, 9, d.Locked ? Green : Orange, 11, right: true);
    }

    private static void DrawFooter(DrawingContext dc, BeatDiagnostics d)
    {
        var c = CultureInfo.CurrentCulture;
        double y = BeatVisualizerWindow.GraphTop + BeatVisualizerWindow.GraphHeight + 14;
        Label(dc, $"phase {d.PhaseConfidence.ToString("0.00", c)}   lead {(d.LeadSeconds * 1000).ToString("0", c)} ms   level {d.LevelDb.ToString("0", c)} dB" +
                  (d.Silent ? "   SILENT" : ""), Pad, y, d.Silent ? Orange : Dim, 10);
        Label(dc, "drag to move  -  N closes", Pad, y + 17, Dim, 9);
    }

    // ---- tempo ----

    private void DrawTempo(DrawingContext dc, BeatDiagnostics d, Rect r)
    {
        var c = CultureInfo.CurrentCulture;
        const double minBpm = BeatTracker.MinBpm, maxBpm = BeatTracker.MaxBpm;
        // The y axis fits the scores currently on the graph (with some hysteresis, see VizMath.AutoScaleMax).
        _tempoMax = VizMath.AutoScaleMax(_tempoMax, d.CurveScore.Length > 0 ? d.CurveScore.Max() : 0);
        double top = _tempoMax;
        dc.DrawRectangle(B(GraphBackgroundColor), null, r);
        Label(dc, $"tempo score (top {top.ToString("0.##", c)})  blue = raw, white = x preference", r.X, r.Y - 13, Dim, 9);
        double Xb(double bpm) => r.X + r.Width * VizMath.BpmToFraction(bpm, minBpm, maxBpm);
        double Ys(double score) => r.Y + r.Height * (1 - Math.Clamp(score / top, 0, 1));
        var gridPen = Pen(GridColor, 1);

        foreach (int bpm in new[] { 60, 90, 120, 150, 180 })
        {
            dc.DrawLine(gridPen, new Point(Xb(bpm), r.Top), new Point(Xb(bpm), r.Bottom));
            Label(dc, $"{bpm}", Xb(bpm), r.Bottom + 1, Dim, 8, center: true);
        }

        // Lock / release confidence thresholds, on the same scale as the score. A threshold above the top of the
        // (auto-scaled) axis is pinned to the top edge and marked with ^. The release label moves below the lock
        // label when the two lines are close together.
        bool lockOff = d.LockConfidence > top, releaseOff = d.ReleaseConfidence > top;
        dc.DrawLine(Pen(GreenColor, 1, dashed: true), new Point(r.Left, Ys(d.LockConfidence)), new Point(r.Right, Ys(d.LockConfidence)));
        double lockLabelY = Ys(d.LockConfidence) + (lockOff ? 1 : -11);
        Label(dc, $"lock {d.LockConfidence.ToString("0.00", c)}{(lockOff ? " ^" : "")}", r.Right - 3, lockLabelY, Green, 8, right: true);
        dc.DrawLine(Pen(OrangeColor, 1, dashed: true), new Point(r.Left, Ys(d.ReleaseConfidence)), new Point(r.Right, Ys(d.ReleaseConfidence)));
        double releaseLabelY = Ys(d.ReleaseConfidence) + 1;
        if (Math.Abs(releaseLabelY - lockLabelY) < 11) releaseLabelY = lockLabelY + 11;
        Label(dc, $"release {d.ReleaseConfidence.ToString("0.00", c)}{(releaseOff ? " ^" : "")}", r.Right - 3, releaseLabelY, Orange, 8, right: true);

        if (d.HalveAboveBpm is > minBpm and < maxBpm)
        {
            dc.DrawLine(Pen(RedColor, 1, dashed: true), new Point(Xb(d.HalveAboveBpm), r.Top), new Point(Xb(d.HalveAboveBpm), r.Bottom));
            Label(dc, $"halve > {d.HalveAboveBpm.ToString("0", c)}", Xb(d.HalveAboveBpm) - 3, r.Y + r.Height * 0.42, Red, 8, right: true);
        }

        var candidatePen = Pen(C(CyanColor.R, CyanColor.G, CyanColor.B, 153), 1, dashed: true);
        for (int i = 0; i < d.Candidates.Count; i++)
        {
            double x = Xb(d.Candidates[i].Bpm);
            dc.DrawLine(candidatePen, new Point(x, r.Top), new Point(x, r.Bottom));
            Label(dc, d.Candidates[i].Bpm.ToString("0", c), x + 2, r.Y + 2 + i * 10, Cyan, 8);
        }
        if (d.Bpm > 0) dc.DrawLine(Pen(GreenColor, 2), new Point(Xb(d.Bpm), r.Top), new Point(Xb(d.Bpm), r.Bottom));

        var raw = new List<Point>(); var weighted = new List<Point>();
        for (int i = 0; i < d.CurveBpm.Length; i++)
        {
            raw.Add(new Point(Xb(d.CurveBpm[i]), Ys(d.CurveScore[i])));
            weighted.Add(new Point(Xb(d.CurveBpm[i]), Ys(d.CurveWeighted[i])));
        }
        Polyline(dc, raw, Pen(BlueColor, 1.2));
        Polyline(dc, weighted, Pen(C(WhiteColor.R, WhiteColor.G, WhiteColor.B, 204), 1));
    }

    // ---- drawing helpers ----

    private static Pen Pen(Color color, double width, bool dashed = false)
    {
        var pen = new Pen(B(color), width) { LineJoin = PenLineJoin.Round };
        if (dashed) pen.DashStyle = new DashStyle(new double[] { 4 / width, 3 / width }, 0);
        pen.Freeze();
        return pen;
    }

    private static void Polyline(DrawingContext dc, IReadOnlyList<Point> points, Pen pen)
    {
        if (points.Count < 2) return;
        var figure = new PathFigure { StartPoint = points[0], IsClosed = false };
        figure.Segments.Add(new PolyLineSegment(points.Skip(1), true));
        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static double _pixelsPerDip = 1;

    private static void Label(DrawingContext dc, string text, double x, double y, Brush brush, double size, bool right = false, bool center = false)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, size * 0.95, brush, _pixelsPerDip);
        dc.DrawText(formatted, new Point(right ? x - formatted.WidthIncludingTrailingWhitespace : center ? x - formatted.WidthIncludingTrailingWhitespace / 2 : x, y));
    }
}
