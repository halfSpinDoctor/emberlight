namespace Emberlight.Mac;

/// <summary>
/// A small floating debug window for beat sync (N in the slideshow): the FFT spectrum with its band boundaries and
/// per-band flux, the onset-strength curve with the silence thresholds and the beat grid, and the tempo score curve
/// with the candidates and the lock/release confidence thresholds. It is a child of the slideshow window (so it stays
/// on top of it, in its Space and level), never takes keyboard focus (the slideshow keeps getting the keys) and can be
/// dragged by its background. Redrawn 30 times a second from <see cref="BeatDiagnostics"/> snapshots.
/// </summary>
internal sealed class BeatVisualizerWindow : NSPanel
{
    public const double Width = 500, Height = 444;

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
        Blue = C(110, 170, 255), Cyan = C(90, 220, 230), White = C(245, 245, 250), BandTintA = C(255, 255, 255, 14), BandTintB = C(255, 255, 255, 0);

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
        DrawSpectrum(d, new CGRect(Margin, 44, GraphWidth, 104));
        DrawEnvelope(d, new CGRect(Margin, 182, GraphWidth, 92));
        DrawTempo(d, new CGRect(Margin, 300, GraphWidth, 92));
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
        Label($"{state}   confidence {d.Confidence:0.00}", Bounds.Width - Margin, 9, d.Locked ? Green : Orange, 11, right: true);
    }

    private void DrawFooter(BeatDiagnostics d)
    {
        Label($"phase {d.PhaseConfidence:0.00}   lead {d.LeadSeconds * 1000:0} ms   level {d.LevelDb:0} dB   " +
              $"silent {(d.Silent ? "YES" : "no")}   max {d.WindowMax:0.0} / recent {d.RecentMax:0.0}",
              Margin, 410, d.Silent ? Orange : Dim, 10);
        Label("drag to move  -  N closes", Margin, 427, Dim, 9);
    }

    // ---- spectrum ----

    private const int SpectrumBars = 48;
    private static readonly NSColor[] BandColors = [C(235, 90, 90), C(240, 150, 70), C(235, 210, 80), C(110, 210, 120), C(80, 190, 230), C(150, 130, 240)];
    private readonly double[] _peaks = new double[SpectrumBars];

    private void DrawSpectrum(BeatDiagnostics d, CGRect r)
    {
        Panel(r, "spectrum (30 Hz - 12 kHz, dB)   bars = level, line = peak hold, number = band flux");

        // dB grid behind the bars.
        foreach (int db in new[] { -20, -40, -60, -80 })
        {
            double y = Y(r, VizMath.DbToFraction(db));
            HLine(r.X, r.Right, y, Grid);
            Label($"{db}", r.X + 2, y - 11, Dim, 8);
        }

        // One bar per 1/5.6 octave, coloured by the beat tracker's band it falls in. Peak marks fall slowly.
        var bars = VizMath.SpectrumBarsDb(d.Magnitudes, d.SampleRate, d.FrameSize, SpectrumBars);
        double ratio = Math.Pow(VizMath.SpectrumMaxHz / VizMath.SpectrumMinHz, 1.0 / SpectrumBars);
        for (int i = 0; i < SpectrumBars; i++)
        {
            double lo = VizMath.SpectrumMinHz * Math.Pow(ratio, i), hi = lo * ratio;
            double x0 = X(r, VizMath.SpectrumFraction(lo)), x1 = X(r, VizMath.SpectrumFraction(hi));
            int band = 0;
            while (band < BandColors.Length - 1 && Math.Sqrt(lo * hi) >= d.BandEdgesHz[band + 1]) band++;
            double top = Y(r, VizMath.DbToFraction(bars[i]));
            BandColors[band].SetFill();
            NSBezierPath.FillRect(new CGRect(x0 + 0.5, top, Math.Max(1, x1 - x0 - 1), r.Bottom - top));

            _peaks[i] = Math.Max(bars[i], _peaks[i] - 1.2);   // about 36 dB per second at 30 Hz redraws
            double py = Y(r, VizMath.DbToFraction(_peaks[i]));
            White.SetFill();
            NSBezierPath.FillRect(new CGRect(x0 + 0.5, py, Math.Max(1, x1 - x0 - 1), 1.5));
        }

        // Band boundaries and the flux of each band this frame.
        for (int b = 0; b < d.BandFlux.Length; b++)
        {
            double x0 = X(r, VizMath.SpectrumFraction(d.BandEdgesHz[b])), x1 = X(r, VizMath.SpectrumFraction(d.BandEdgesHz[b + 1]));
            VLine(x0, r.Y, r.Bottom, Grid);
            Label($"{d.BandFlux[b]:0.0}", (x0 + x1) / 2, r.Y + 2, d.BandFlux[b] > 0.3 ? Orange : Dim, 9, center: true);
        }
        VLine(X(r, VizMath.SpectrumFraction(d.BandEdgesHz[^1])), r.Y, r.Bottom, Grid);

        foreach (double hz in new[] { 50.0, 100, 200, 500, 1000, 2000, 5000, 10000 })
            Label(hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}", X(r, VizMath.SpectrumFraction(hz)), r.Bottom + 1, Dim, 8, center: true);
    }

    // ---- onset strength ----

    private void DrawEnvelope(BeatDiagnostics d, CGRect r)
    {
        double ymax = VizMath.NiceMax(Math.Max(d.Envelope.Length > 0 ? d.Envelope.Max() : 0, d.ActivityFloor * 1.2));
        Panel(r, $"onset strength (last {VizMath.PastSeconds:0.#} s + {VizMath.FutureSeconds:0.#} s ahead)   top = {ymax:0.#}");
        double Yv(double v) => Y(r, Math.Clamp(v / ymax, 0, 1));
        double Xt(double t) => X(r, VizMath.TimeToFraction(t, d.NewestTime));

        // Beat grid: green where a slide advances, grey on the beats in between.
        if (d.HasGrid)
        {
            foreach (var (time, advances) in VizMath.GridBeats(d.GridAnchor, d.GridPeriod, d.FireOffset, d.GridM,
                         d.NewestTime - VizMath.PastSeconds, d.NewestTime + VizMath.FutureSeconds))
            {
                double x = Xt(time);
                if (advances) VLine(x, r.Y, r.Bottom, Green.ColorWithAlphaComponent(0.8f), 2);
                else VLine(x, r.Y + r.Height * 0.5, r.Bottom, Grid, 1);
            }
        }
        VLine(Xt(d.NewestTime), r.Y, r.Bottom, White.ColorWithAlphaComponent(0.35f));

        // Silence thresholds: the activity floor, and 30% of the window's peak.
        HLine(r.X, r.Right, Yv(d.ActivityFloor), Orange, dashed: true);
        Label($"floor {d.ActivityFloor:0.0}", r.Right - 3, Yv(d.ActivityFloor) - 11, Orange, 8, right: true);
        if (d.WindowMax > 0)
        {
            double t = d.SilenceFraction * d.WindowMax;
            HLine(r.X, r.Right, Yv(t), Red, dashed: true);
            Label($"{d.SilenceFraction * 100:0}% of peak", r.X + 3, Yv(t) - 11, Red, 8);
        }

        var points = new List<CGPoint>();
        for (int i = 0; i < d.Envelope.Length; i++)
            points.Add(new CGPoint(Xt(d.NewestTime - (d.Envelope.Length - 1 - i) * d.HopSeconds), Yv(d.Envelope[i])));
        Polyline(points, White, 1.2);
    }

    // ---- tempo ----

    private void DrawTempo(BeatDiagnostics d, CGRect r)
    {
        const double minBpm = BeatTracker.MinBpm, maxBpm = BeatTracker.MaxBpm;
        // The y axis fits the scores currently on the graph (with some hysteresis, see VizMath.AutoScaleMax).
        _tempoMax = VizMath.AutoScaleMax(_tempoMax, d.CurveScore.Length > 0 ? d.CurveScore.Max() : 0);
        double top = _tempoMax;
        Panel(r, $"tempo score (top = {top:0.##})   blue = score, white = x 120 BPM preference");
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
