using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Emberlight.App.Controls;

/// <summary>
/// The small badge in the slideshow's lower-left corner (Y shows or hides it): "AI" is bright while the slide on screen is the AI upscale
/// and dim while it isn't (not upscaled, or the upscale is still being made), and the little pie beside it shows how far the upscale queue
/// has been worked off - a full disc when nothing is waiting, empty when as many pictures are waiting as the look-ahead holds. The pie's
/// ring is dark red while the slide on screen is still waiting for its own upscale. Drawn by hand, like the Mac version.
/// </summary>
public sealed class UpscaleIndicator : FrameworkElement
{
    private const double BadgeWidth = 62, BadgeHeight = 30, PieRadius = 8.5;
    private bool _upscaled, _waiting;
    private double _fill;

    public UpscaleIndicator()
    {
        Width = BadgeWidth;
        Height = BadgeHeight;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
    }

    /// <param name="fill">How much of the pie is filled, 0 to 1 (1 = the queue is empty).</param>
    /// <param name="waiting">The slide on screen is still waiting for its upscale: the ring is dark red.</param>
    public void Set(bool upscaled, double fill, bool waiting)
    {
        fill = Math.Clamp(fill, 0, 1);
        if (upscaled == _upscaled && waiting == _waiting && Math.Abs(fill - _fill) < 1e-6) return;
        _upscaled = upscaled; _waiting = waiting; _fill = fill;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)), null, new Rect(0, 0, BadgeWidth, BadgeHeight), 8, 8);
        var centre = new Point(8 + PieRadius + 1, BadgeHeight / 2);
        static Brush White(double a) => new SolidColorBrush(Color.FromArgb((byte)Math.Round(a * 255), 255, 255, 255));
        var ringBrush = _waiting ? new SolidColorBrush(Color.FromRgb(205, 35, 35)) : White(0.45);
        dc.DrawEllipse(null, new Pen(ringBrush, _waiting ? 2.25 : 1.5), centre, PieRadius, PieRadius);
        double r2 = PieRadius - 2;
        if (_fill >= 0.999) dc.DrawEllipse(White(0.95), null, centre, r2, r2);
        else if (_fill > 0)
        {
            // from 12 o'clock round clockwise
            double angle = 2 * Math.PI * _fill;
            var start = new Point(centre.X, centre.Y - r2);
            var end = new Point(centre.X + r2 * Math.Sin(angle), centre.Y - r2 * Math.Cos(angle));
            var figure = new PathFigure(centre, new PathSegment[]
            {
                new LineSegment(start, true),
                new ArcSegment(end, new Size(r2, r2), 0, angle > Math.PI, SweepDirection.Clockwise, true),
            }, true);
            var geometry = new PathGeometry(new[] { figure });
            geometry.Freeze();
            dc.DrawGeometry(White(0.95), null, geometry);
        }
        var text = new FormattedText("AI", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 14, White(_upscaled ? 1 : 0.35),
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(centre.X + PieRadius + 9, (BadgeHeight - text.Height) / 2));
    }
}
