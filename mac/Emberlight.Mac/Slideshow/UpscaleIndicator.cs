namespace Emberlight.Mac;

/// <summary>
/// The small badge in the slideshow's lower-left corner (Y shows or hides it): "AI" is bright while the slide on screen is the AI upscale
/// and dim while it isn't (not upscaled, or the upscale is still being made), and the little pie beside it shows how far the upscale
/// queue has been worked off - a full disc when nothing is waiting, empty when as many pictures are waiting as the look-ahead holds. Frame-based and
/// drawn by hand, like the other overlays; the content view isn't flipped, so Y points up.
/// </summary>
internal sealed class UpscaleIndicator : NSView
{
    public const double Margin = 16;
    private const double BadgeWidth = 62, BadgeHeight = 30, PieRadius = 8.5;

    private bool _upscaled, _waiting;
    private double _fill;

    public UpscaleIndicator() : base(new CGRect(Margin, Margin, BadgeWidth, BadgeHeight))
    {
        WantsLayer = true;
        Layer!.BackgroundColor = NSColor.FromRgba((byte)0, (byte)0, (byte)0, (byte)0xAA).CGColor;
        Layer!.CornerRadius = 8;
        AutoresizingMask = NSViewResizingMask.MaxXMargin | NSViewResizingMask.MaxYMargin;   // stays in the lower-left corner
        Hidden = true;
    }

    /// <summary>Redraws when something changed. <paramref name="fill"/> is how much of the pie is filled, 0 to 1 (1 = the queue is empty).</summary>
    /// <param name="waiting">The slide on screen is still waiting for its upscale: the ring is dark red.</param>
    public void Set(bool upscaled, double fill, bool waiting = false)
    {
        fill = Math.Clamp(fill, 0, 1);
        if (upscaled == _upscaled && waiting == _waiting && Math.Abs(fill - _fill) < 1e-6) return;
        _waiting = waiting;
        _upscaled = upscaled;
        _fill = fill;
        NeedsDisplay = true;
    }

    public override void DrawRect(CGRect dirtyRect)
    {
        var ctx = NSGraphicsContext.CurrentContext?.CGContext;
        if (ctx == null) return;
        var centre = new CGPoint(8 + PieRadius + 1, BadgeHeight / 2);
        static NSColor White(double alpha) => NSColor.FromRgba((byte)255, (byte)255, (byte)255, (byte)Math.Round(alpha * 255));
        nfloat cx = centre.X, cy = centre.Y, r = (nfloat)PieRadius, r2 = (nfloat)(PieRadius - 2);

        // the pie: a faint ring (dark red and a little thicker while the slide on screen waits for its upscale), with the filled share from 12 o'clock round clockwise
        ctx.SetStrokeColor((_waiting ? NSColor.FromRgba((byte)205, (byte)35, (byte)35, (byte)255) : White(0.45)).CGColor);
        ctx.SetLineWidth(_waiting ? 2.25f : 1.5f);
        ctx.AddArc(cx, cy, r, 0, (nfloat)(2 * Math.PI), false);
        ctx.StrokePath();
        if (_fill > 0)
        {
            ctx.SetFillColor(White(0.95).CGColor);
            ctx.MoveTo(centre.X, centre.Y);
            if (_fill >= 0.999) ctx.AddArc(cx, cy, r2, 0, (nfloat)(2 * Math.PI), false);
            else ctx.AddArc(cx, cy, r2, (nfloat)(Math.PI / 2), (nfloat)(Math.PI / 2 - 2 * Math.PI * _fill), true);
            ctx.ClosePath();
            ctx.FillPath();
        }

        var attrs = new NSStringAttributes
        {
            Font = NSFont.BoldSystemFontOfSize(14),
            ForegroundColor = White(_upscaled ? 1 : 0.35),
        };
        var text = new NSString("AI");
        var size = text.StringSize(attrs.Dictionary);
        text.DrawString(new CGPoint(cx + r + 9, (BadgeHeight - size.Height) / 2), attrs.Dictionary);
    }
}
