using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// A small floating debug window for beat sync (N in the slideshow): the tempo score curve with the candidates, the
/// tracked tempo and the lock/release confidence thresholds, under a one-line tempo/lock header. (It used to also
/// draw the FFT spectrum and the onset curve; they didn't help in practice and were removed 2026-12-02.) It is a child of the slideshow window (so it stays
/// on top of it, in its Space and level), never takes keyboard focus (the slideshow keeps getting the keys) and can be
/// dragged by its background. Redrawn 30 times a second from <see cref="BeatDiagnostics"/> snapshots.
/// </summary>
internal sealed class BeatVisualizerWindow : NSPanel
{
    public const double Width = 380, GraphTop = 42, GraphHeight = 120;
    /// <summary>Header, the tempo graph with its BPM labels, and a two-line footer.</summary>
    public const double Height = GraphTop + GraphHeight + 14 + 36;

    private readonly NSWindow _parent;
    private readonly Func<BeatDiagnostics?> _source;
    private readonly BeatVisualizerView _view;
    private NSTimer? _timer;
    private bool _stopped;

    public BeatVisualizerWindow(NSWindow parent, Func<BeatDiagnostics?> source)
        : base(new CGRect(parent.Frame.Right - Width - 16, parent.Frame.Y + 16, Width, Height),
            NSWindowStyle.Borderless | NSWindowStyle.NonactivatingPanel, NSBackingStore.Buffered, false)
    {
        _parent = parent;
        _source = source;
        _view = new BeatVisualizerView(new CGRect(0, 0, Width, Height));
        ContentView = _view;
        IsOpaque = false;
        BackgroundColor = NSColor.Clear;
        HasShadow = true;
        MovableByWindowBackground = true;
        HidesOnDeactivate = false;
        Level = parent.Level;
        // Like FullScreenWindow: this wrapper owns the window's lifetime, so AppKit must not free it on close.
#pragma warning disable CS0618
        ReleasedWhenClosed = false;
#pragma warning restore CS0618
    }

    public override bool CanBecomeKeyWindow => false;
    public override bool CanBecomeMainWindow => false;

    public void Start()
    {
        _parent.AddChildWindow(this, NSWindowOrderingMode.Above);
        OrderFront(null);
        Refresh();
        _timer = NSTimer.CreateScheduledTimer(1.0 / 30, true, _ => Refresh());
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _timer?.Invalidate();
        _timer = null;
        _parent.RemoveChildWindow(this);
        OrderOut(null);
        Close();
    }

    private void Refresh()
    {
        _view.Data = _source();
        _view.NeedsDisplay = true;
    }
}

/// <summary>The drawing for <see cref="BeatVisualizerWindow"/>: plain CoreGraphics paths and text, laid out in code.</summary>
internal sealed class BeatVisualizerView : NSView
{
    private const double Margin = 10, GraphWidth = BeatVisualizerWindow.Width - 2 * Margin;

    public BeatVisualizerView(CGRect frame) : base(frame) { }

    public BeatDiagnostics? Data { get; set; }

    /// <summary>Top of the tempo graph's y axis, kept between frames so it can settle (see <see cref="VizMath.AutoScaleMax"/>).</summary>
    private double _tempoMax = 1;

    public override bool IsFlipped => true;

    // ---- colours ----
    private static NSColor C(int r, int g, int b, int a = 255) => NSColor.FromRgba((byte)r, (byte)g, (byte)b, (byte)a);
    private static readonly NSColor Background = C(18, 18, 24, 235), GraphBackground = C(34, 34, 44), Grid = C(255, 255, 255, 40),
        Text = C(225, 225, 230), Dim = C(150, 150, 165), Green = C(90, 220, 120), Orange = C(255, 170, 60), Red = C(255, 100, 100),
        Blue = C(110, 170, 255), Cyan = C(90, 220, 230), White = C(245, 245, 250);

    public override void DrawRect(CGRect dirtyRect)
    {
        Background.SetFill();
        NSBezierPath.FromRoundedRect(Bounds, 8, 8).Fill();
        var d = Data;
        if (d == null)
        {
            Label("waiting for audio...", Margin, 12, Dim, 11);
            return;
        }

        DrawHeader(d);
        DrawTempo(d, new CGRect(Margin, BeatVisualizerWindow.GraphTop, GraphWidth, BeatVisualizerWindow.GraphHeight));
        DrawFooter(d);
    }

    // ---- header and footer ----

    private void DrawHeader(BeatDiagnostics d)
    {
        double effective = d.Bpm > d.HalveAboveBpm ? d.Bpm / 2 : d.Bpm;
        string tempo = d.Bpm <= 0 ? "listening..." : d.Bpm > d.HalveAboveBpm
            ? $"{d.Bpm:0.0} BPM  ->  {effective:0.0} (halved)" : $"{d.Bpm:0.0} BPM";
        Label(tempo, Margin, 8, White, 13);
        string state = d.Locked ? "LOCKED" : "no lock";
        Label($"{state} {d.Confidence:0.00}", Bounds.Width - Margin, 9, d.Locked ? Green : Orange, 11, right: true);
    }

    private void DrawFooter(BeatDiagnostics d)
    {
        double y = BeatVisualizerWindow.GraphTop + BeatVisualizerWindow.GraphHeight + 14;
        Label($"phase {d.PhaseConfidence:0.00}   lead {d.LeadSeconds * 1000:0} ms   level {d.LevelDb:0} dB" + (d.Silent ? "   SILENT" : ""),
              Margin, y, d.Silent ? Orange : Dim, 10);
        Label("drag to move  -  N closes", Margin, y + 17, Dim, 9);
    }

    // ---- tempo ----

    private void DrawTempo(BeatDiagnostics d, CGRect r)
    {
        const double minBpm = BeatTracker.MinBpm, maxBpm = BeatTracker.MaxBpm;
        // The y axis fits the scores currently on the graph (with some hysteresis, see VizMath.AutoScaleMax).
        _tempoMax = VizMath.AutoScaleMax(_tempoMax, d.CurveScore.Length > 0 ? d.CurveScore.Max() : 0);
        double top = _tempoMax;
        Panel(r, $"tempo score (top {top:0.##})  blue = raw, white = x preference");
        double Xb(double bpm) => X(r, VizMath.BpmToFraction(bpm, minBpm, maxBpm));
        double Ys(double score) => Y(r, Math.Clamp(score / top, 0, 1));

        foreach (int bpm in new[] { 60, 90, 120, 150, 180 })
        {
            VLine(Xb(bpm), r.Y, r.Bottom, Grid);
            Label($"{bpm}", Xb(bpm), r.Bottom + 1, Dim, 8, center: true);
        }

        // Lock / release confidence thresholds, on the same scale as the score.
        // A threshold above the top of the (auto-scaled) axis is pinned to the top edge and marked with ^. The release
        // label moves below the lock label when the two lines are close together.
        bool lockOff = d.LockConfidence > top, releaseOff = d.ReleaseConfidence > top;
        HLine(r.X, r.Right, Ys(d.LockConfidence), Green, dashed: true);
        double lockLabelY = Ys(d.LockConfidence) + (lockOff ? 1 : -11);
        Label($"lock {d.LockConfidence:0.00}{(lockOff ? " ^" : "")}", r.Right - 3, lockLabelY, Green, 8, right: true);
        HLine(r.X, r.Right, Ys(d.ReleaseConfidence), Orange, dashed: true);
        double releaseLabelY = Ys(d.ReleaseConfidence) + 1;
        if (Math.Abs(releaseLabelY - lockLabelY) < 11) releaseLabelY = lockLabelY + 11;
        Label($"release {d.ReleaseConfidence:0.00}{(releaseOff ? " ^" : "")}", r.Right - 3, releaseLabelY, Orange, 8, right: true);

        if (d.HalveAboveBpm is > minBpm and < maxBpm)
        {
            VLine(Xb(d.HalveAboveBpm), r.Y, r.Bottom, Red, 1, dashed: true);
            Label($"halve > {d.HalveAboveBpm:0}", Xb(d.HalveAboveBpm) - 3, r.Y + r.Height * 0.42, Red, 8, right: true);
        }

        for (int i = 0; i < d.Candidates.Count; i++)
        {
            double x = Xb(d.Candidates[i].Bpm);
            VLine(x, r.Y, r.Bottom, Cyan.ColorWithAlphaComponent(0.6f), 1, dashed: true);
            Label($"{d.Candidates[i].Bpm:0}", x + 2, r.Y + 2 + i * 10, Cyan, 8);
        }
        if (d.Bpm > 0) VLine(Xb(d.Bpm), r.Y, r.Bottom, Green, 2);

        var raw = new List<CGPoint>(); var weighted = new List<CGPoint>();
        for (int i = 0; i < d.CurveBpm.Length; i++)
        {
            raw.Add(new CGPoint(Xb(d.CurveBpm[i]), Ys(d.CurveScore[i])));
            weighted.Add(new CGPoint(Xb(d.CurveBpm[i]), Ys(d.CurveWeighted[i])));
        }
        Polyline(raw, Blue, 1.2);
        Polyline(weighted, White.ColorWithAlphaComponent(0.8f), 1);
    }

    // ---- drawing helpers ----

    private static double X(CGRect r, double fraction) => r.X + r.Width * fraction;
    /// <summary>Vertical position for a value fraction (0 bottom, 1 top) in a graph; the view is flipped.</summary>
    private static double Y(CGRect r, double fraction) => r.Y + r.Height * (1 - fraction);

    private void Panel(CGRect r, string title)
    {
        GraphBackground.SetFill();
        NSBezierPath.FillRect(r);
        Label(title, r.X, r.Y - 13, Dim, 9);
    }

    private static void Polyline(IReadOnlyList<CGPoint> points, NSColor color, double width)
    {
        if (points.Count < 2) return;
        var path = new NSBezierPath { LineWidth = (nfloat)width, LineJoinStyle = NSLineJoinStyle.Round };
        path.MoveTo(points[0]);
        for (int i = 1; i < points.Count; i++) path.LineTo(points[i]);
        color.SetStroke();
        path.Stroke();
    }

    private static void Line(CGPoint a, CGPoint b, NSColor color, double width, bool dashed)
    {
        var path = new NSBezierPath { LineWidth = (nfloat)width };
        if (dashed) path.SetLineDash(new nfloat[] { 4, 3 }, 0);
        path.MoveTo(a);
        path.LineTo(b);
        color.SetStroke();
        path.Stroke();
    }

    private static void VLine(double x, double y0, double y1, NSColor color, double width = 1, bool dashed = false)
        => Line(new CGPoint(x, y0), new CGPoint(x, y1), color, width, dashed);

    private static void HLine(double x0, double x1, double y, NSColor color, double width = 1, bool dashed = false)
        => Line(new CGPoint(x0, y), new CGPoint(x1, y), color, width, dashed);

    private static void Label(string text, double x, double y, NSColor color, double size, bool right = false, bool center = false)
    {
        var attributes = new NSStringAttributes { Font = NSFont.UserFixedPitchFontOfSize((nfloat)size), ForegroundColor = color };
        using var s = new NSString(text);
        double width = right || center ? s.StringSize(attributes).Width : 0;
        s.DrawAtPoint(new CGPoint(right ? x - width : center ? x - width / 2 : x, y), attributes);
    }
}
