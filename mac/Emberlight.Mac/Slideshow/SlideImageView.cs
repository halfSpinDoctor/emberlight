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
    /// because the image isn't zoomed in. The delta is passed through unscaled (matching the *40 notch-ish
    /// scale already used for pan/zoom below) for the controller's own WheelStepper to accumulate into slides.</summary>
    public Action<double>? WheelAdvance;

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

    public void Clear()
    {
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
            double step = ViewerInput.WheelZoomStep(theEvent.DeltaY > 0 ? 1 : -1);
            if (Viewport.ZoomBy(step, p.X, p.Y)) { Relayout(); ViewChanged?.Invoke(); }
            return;
        }
        if (Viewport.CanPan)
        {
            // A trackpad's two-finger scroll gives independent X and Y deltas directly, unlike the single-axis
            // mouse wheel ViewerInput.WheelPan's Shift-for-horizontal convention was designed around (Windows
            // has no routine two-axis wheel input) - so feed each axis through it separately instead of trying
            // to pick one axis via Shift.
            var (_, dy) = ViewerInput.WheelPan((int)(theEvent.DeltaY * 40), 1.0, horizontal: false);
            var (dx, _) = ViewerInput.WheelPan((int)(theEvent.DeltaX * 40), 1.0, horizontal: true);
            Viewport.PanBy(dx, dy);
            Relayout();
            ViewChanged?.Invoke();
            return;
        }
        WheelAdvance?.Invoke(theEvent.DeltaY * 40);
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
