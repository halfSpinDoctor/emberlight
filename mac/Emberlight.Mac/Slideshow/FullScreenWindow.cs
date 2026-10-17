namespace Emberlight.Mac;

/// <summary>A borderless window that can still become key, so it receives keyboard input - AppKit's default for
/// <see cref="NSWindowStyle.Borderless"/> is to never become key, which would leave the slideshow unable to see
/// key presses at all.</summary>
internal sealed class FullScreenWindow : NSWindow
{
    public Action<NSEvent>? HandleKeyDown;
    public Action<NSEvent>? HandleMouseDown;

    public FullScreenWindow(CGRect frame)
        : base(frame, NSWindowStyle.Borderless, NSBackingStore.Buffered, false)
    {
        // Not created from a nib; we own its lifetime through this managed wrapper, so don't let AppKit
        // deallocate the native object out from under it when the window closes.
        // The non-deprecated ReleaseWhenClosed(false) throws here ("TrackReleasedWhenClosed field must be set
        // to true when calling this method") - a real bug in this binding, not just stylistic; the old
        // property setter actually works, so using it deliberately despite the obsolete warning.
#pragma warning disable CS0618
        ReleasedWhenClosed = false;
#pragma warning restore CS0618
    }

    public override bool CanBecomeKeyWindow => true;

    public override void KeyDown(NSEvent theEvent) => HandleKeyDown?.Invoke(theEvent);

    public override void MouseDown(NSEvent theEvent) => HandleMouseDown?.Invoke(theEvent);
}
