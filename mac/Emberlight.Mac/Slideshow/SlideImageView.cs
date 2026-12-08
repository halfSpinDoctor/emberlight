using CoreAnimation;
using Emberlight.Core;
using System.Runtime.InteropServices;

namespace Emberlight.Mac;

/// <summary>
/// Displays one slide with zoom/pan/rotate/flip, driven entirely by <see cref="ImageViewport"/> (Core, pure
/// math) and <see cref="ImageOrientation"/>. A single CALayer holds the decoded bitmap; its bounds are always
/// the *true* full pixel size from the file (<see cref="ImageInfo"/>, not the possibly-smaller decoded bitmap),
/// with <c>ContentsGravity = "resize"</c> stretching whatever resolution is actually loaded to fill it - the
/// same trick Windows' Stretch="Fill" on a full-size host Border does, and why swapping in a full-resolution
/// decode later (<see cref="SwapBitmap"/>) doesn't disturb zoom/pan: the bounds don't change, only the pixels do.
/// Flip/Rotate/Scale are composed as one CALayer.AffineTransform, anchored at the layer's own centre (so, unlike
/// WPF's explicit translate-to-centre step, CALayer's AnchorPoint does that part for free) - see Relayout.
/// </summary>
internal sealed class SlideImageView : NSView
{
    public ImageViewport Viewport { get; } = new();
    public ImageOrientation Orientation { get; private set; } = ImageOrientation.Identity;

    /// <summary>Fired after a mouse-driven pan/zoom, so the controller can save per-slide view state and check
    /// whether a full-resolution re-decode is now warranted. Keyboard-driven changes go through the controller
    /// directly instead (it already owns the Viewport call that triggered them).</summary>
    public Action? ViewChanged;
    public Action? Clicked;
    public Action? DoubleClicked;

    /// <summary>A plain (non-Ctrl) wheel event the view itself has no use for - not zooming, and not panning
    /// because the image isn't zoomed in. Fires with +1/-1 once per debounced wheel gesture (see
    /// <see cref="ScrollWheel"/>) for the controller to jump a slide.</summary>
    public Action<int>? WheelAdvance;

    /// <summary>How long a burst of wheel events (one flick or click of the wheel) can stay quiet before the
    /// next event is treated as a new gesture rather than a continuation of this one. Measured against this
    /// app's own debug logging of a real wheel mouse: events within one flick arrive 40-70ms apart, a deliberate
    /// separate tap is hundreds of ms later.</summary>
    private static readonly TimeSpan WheelGestureGap = TimeSpan.FromMilliseconds(100);

    private NSTimer? _advanceWheelCooldown;
    private NSTimer? _zoomWheelCooldown;
    private readonly CALayer _imageLayer = new();
    private int _rawWidth, _rawHeight;
    private CGPoint? _dragStart;
    private bool _wasDrag;

    public SlideImageView(CGRect frame) : base(frame)
    {
        WantsLayer = true;
        Layer!.AddSublayer(_imageLayer);
        _imageLayer.AnchorPoint = new CGPoint(0.5, 0.5);
        _imageLayer.ContentsGravity = "resize";

        // initWithFrame: doesn't route through SetFrameSize, so without this the Viewport never learns the
        // real view size until an actual resize happens (never, for this full-screen borderless window) -
        // every Scale/Translate computation then runs against 0x0 and the image renders pinned to the corner.
        Viewport.SetView(frame.Width, frame.Height);
    }

    // Y-down, matching ImageViewport's model (ported from WPF, which is Y-down) - keeps every pan/zoom
    // coordinate used here and in ImageViewport in the same sense with no sign-flipping needed anywhere.
    public override bool IsFlipped => true;

    public override void SetFrameSize(CGSize newSize)
    {
        base.SetFrameSize(newSize);
        Viewport.SetView(newSize.Width, newSize.Height);
        Relayout();
    }

    public void SetImage(CGImage bitmap, ImageInfo info, ImageOrientation orientation)
    {
        CancelFade();   // a cross-fade to the previous slide's upscale may still be running
        Orientation = orientation;
        _rawWidth = info.PixelWidth;
        _rawHeight = info.PixelHeight;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _imageLayer.Contents = bitmap;
        _imageLayer.Bounds = new CGRect(0, 0, _rawWidth, _rawHeight);
        CATransaction.Commit();
        var (ow, oh) = orientation.ApplyToSize(_rawWidth, _rawHeight);
        Viewport.SetImage(ow, oh);
        Relayout();
    }

    /// <summary>Swaps in a higher-resolution decode of the same image - bounds/zoom/pan are untouched.</summary>
    public void SwapBitmap(CGImage bitmap)
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _imageLayer.Contents = bitmap;
        CATransaction.Commit();
    }

    private CALayer? _fadeLayer;

    /// <summary>Swaps in the AI-upscaled version of the same picture with a cross-fade (none if <paramref name="seconds"/> is 0).
    /// Bounds, zoom and pan are untouched, like <see cref="SwapBitmap"/>. The fade is a second layer on top of the picture whose
    /// opacity goes from 0 to 1 and which is then replaced by the picture itself: unlike a CATransition on the picture's own layer
    /// (which cross-fades whatever its contents become while it runs, so a slide change at the wrong moment faded the old slide into
    /// the new one) it belongs to this picture alone, and <see cref="CancelFade"/> removes it at once.</summary>
    public void CrossfadeTo(CGImage bitmap, double seconds)
    {
        CancelFade();
        if (seconds <= 0 || _rawWidth == 0) { SwapBitmap(bitmap); return; }
        var overlay = new CALayer
        {
            Frame = new CGRect(0, 0, _rawWidth, _rawHeight),   // the picture layer's own bounds: it follows its zoom, pan and rotation
            Contents = bitmap,
            ContentsGravity = "resize",
            MagnificationFilter = _imageLayer.MagnificationFilter,
            Opacity = 0,
        };
        _fadeLayer = overlay;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _imageLayer.AddSublayer(overlay);
        CATransaction.Commit();

        CATransaction.Begin();
        CATransaction.AnimationDuration = seconds;
        CATransaction.CompletionBlock = () =>
        {
            if (!ReferenceEquals(_fadeLayer, overlay)) return;   // cancelled: another slide is showing
            SwapBitmap(bitmap);
            CancelFade();
        };
        var anim = CABasicAnimation.FromKeyPath("opacity");
        anim.From = NSNumber.FromFloat(0);
        anim.To = NSNumber.FromFloat(1);
        anim.Duration = seconds;
        anim.TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut);
        overlay.AddAnimation(anim, "fade");
        overlay.Opacity = 1;
        CATransaction.Commit();
    }

    /// <summary>Removes a running upscale cross-fade (and its overlay) at once.</summary>
    private void CancelFade()
    {
        var overlay = _fadeLayer;
        _fadeLayer = null;
        if (overlay == null) return;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        overlay.RemoveAllAnimations();
        overlay.RemoveFromSuperLayer();
        CATransaction.Commit();
    }

    public void Clear()
    {
        CancelFade();
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _imageLayer.Contents = null!;
        CATransaction.Commit();
        _rawWidth = _rawHeight = 0;
        Viewport.SetImage(0, 0);
    }

    public void SetOrientation(ImageOrientation orientation)
    {
        Orientation = orientation;
        var (ow, oh) = orientation.ApplyToSize(_rawWidth, _rawHeight);
        Viewport.SetOrientedSize(ow, oh);
        Relayout();
    }

    public void Relayout()
    {
        double scale = Viewport.Scale;

        // Flip, then rotate, then scale - matches the order ImageOrientation's own RotatedBy/FlippedDisplay
        // assume (they only have to reason about combining with *this* fixed order, not with rendering code
        // that might apply them differently). RotationCw is clockwise *visually*; CoreGraphics' rotation is
        // positive-counter-clockwise in a Y-up space, but this view is Y-down (IsFlipped above), which flips
        // that convention back to positive-clockwise - so no extra sign flip is needed here either.
        var t = CGAffineTransform.MakeIdentity();
        if (Orientation.Flipped) t.Scale(-1, 1, MatrixOrder.Append);
        if (Orientation.RotationCw != 0) t.Rotate((NFloat)(Orientation.RotationCw * Math.PI / 180), MatrixOrder.Append);
        t.Scale((NFloat)scale, (NFloat)scale, MatrixOrder.Append);

        // A plain CALayer sublayer (unlike a view's own backing layer) implicitly animates property changes
        // like position/transform/contents by default - disable that explicitly, since every slide change,
        // zoom, pan and rotate goes through here and none of it should ever animate.
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _imageLayer.AffineTransform = t;
        _imageLayer.Position = new CGPoint(Viewport.TranslateX, Viewport.TranslateY);
        _imageLayer.MagnificationFilter = ViewerInput.UseNearestNeighbour(scale) ? "nearest" : "linear";
        _imageLayer.Hidden = _rawWidth == 0 || _rawHeight == 0;
        CATransaction.Commit();
    }

    public override void MouseDown(NSEvent theEvent)
    {
        if (theEvent.ClickCount >= 2) { DoubleClicked?.Invoke(); return; }
        if (Viewport.CanPan)
        {
            _dragStart = ConvertPointFromView(theEvent.LocationInWindow, null);
            _wasDrag = false;
        }
        else
        {
            Clicked?.Invoke();
        }
    }

    public override void MouseDragged(NSEvent theEvent)
    {
        if (_dragStart is not { } start) return;
        var p = ConvertPointFromView(theEvent.LocationInWindow, null);
        double dx = p.X - start.X, dy = p.Y - start.Y;
        if (!_wasDrag && ViewerInput.IsNegligibleMove(dx, dy)) return;
        _wasDrag = true;
        Viewport.PanBy(dx, dy);
        Relayout();
        ViewChanged?.Invoke();
        _dragStart = p;
    }

    public override void MouseUp(NSEvent theEvent)
    {
        if (_dragStart != null && !_wasDrag) Clicked?.Invoke();
        _dragStart = null;
    }

    public override void ScrollWheel(NSEvent theEvent)
    {
        bool ctrl = (theEvent.ModifierFlags & NSEventModifierMask.ControlKeyMask) != 0;
        var p = ConvertPointFromView(theEvent.LocationInWindow, null);
        if (ctrl)
        {
            // Ctrl+wheel zoom and plain-wheel advance are discrete, one-step-per-click actions, but a real
            // wheel mouse's DeltaY is an analog rate signal, not a click counter: logged against actual
            // hardware, one gentle nudge reports ~0.1, one fast flick ramps up to 5+ across several events sent
            // 40-70ms apart, with no fixed scale that turns either into "1.0 per click" without also making the
            // other wildly over- or under-sensitive. So instead of summing magnitude, treat the first event in
            // a burst (an event arriving more than WheelGestureGap since the last one) as the whole gesture and
            // ignore the rest of the burst - see WheelGestureGap for the timing this was calibrated against.
            if (_zoomWheelCooldown == null)
            {
                double step = ViewerInput.WheelZoomStep(theEvent.DeltaY > 0 ? 1 : -1);
                if (Viewport.ZoomBy(step, p.X, p.Y)) { Relayout(); ViewChanged?.Invoke(); }
            }
            _zoomWheelCooldown?.Invalidate();
            _zoomWheelCooldown = NSTimer.CreateScheduledTimer(WheelGestureGap, _ => _zoomWheelCooldown = null);
            return;
        }
        if (Viewport.CanPan)
        {
            // Panning is a continuous, analog interaction (unlike zoom/advance above) - the picture should
            // keep following the wheel's motion, not jump by one fixed step per gesture - so this stays on raw
            // magnitude. A trackpad's two-finger scroll gives independent X and Y deltas directly, unlike the
            // single-axis mouse wheel ViewerInput.WheelPan's Shift-for-horizontal convention was designed
            // around (Windows has no routine two-axis wheel input) - so feed each axis through it separately
            // rather than trying to pick one axis via Shift.
            var (_, dy) = ViewerInput.WheelPan((int)(theEvent.DeltaY * 40), 1.0, horizontal: false);
            var (dx, _) = ViewerInput.WheelPan((int)(theEvent.DeltaX * 40), 1.0, horizontal: true);
            Viewport.PanBy(dx, dy);
            Relayout();
            ViewChanged?.Invoke();
            return;
        }
        if (_advanceWheelCooldown == null && theEvent.DeltaY != 0)
            WheelAdvance?.Invoke(theEvent.DeltaY > 0 ? -1 : 1);
        _advanceWheelCooldown?.Invalidate();
        _advanceWheelCooldown = NSTimer.CreateScheduledTimer(WheelGestureGap, _ => _advanceWheelCooldown = null);
    }

    /// <summary>Trackpad pinch - the Mac equivalent of Ctrl+wheel. <see cref="NSEvent.Magnification"/> is
    /// already a relative delta (e.g. 0.02 per step), matching what <see cref="ImageViewport.ZoomBy"/> expects.</summary>
    public override void MagnifyWithEvent(NSEvent theEvent)
    {
        if (!Viewport.HasImage) return;
        var p = ConvertPointFromView(theEvent.LocationInWindow, null);
        if (Viewport.ZoomBy(theEvent.Magnification, p.X, p.Y)) { Relayout(); ViewChanged?.Invoke(); }
    }
}
