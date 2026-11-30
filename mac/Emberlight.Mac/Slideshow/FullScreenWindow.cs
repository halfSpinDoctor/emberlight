namespace Emberlight.Mac;

/// <summary>A borderless window that can still become key, so it receives keyboard input - AppKit's default for
/// <see cref="NSWindowStyle.Borderless"/> is to never become key, which would leave the slideshow unable to see
/// key presses at all.</summary>
internal sealed class FullScreenWindow : NSWindow
{
    public Action<NSEvent>? HandleKeyDown;

    /// <param name="ownSpace">Make the window a standard macOS full-screen window (its own Space). AppKit only
    /// offers native full screen to a titled, resizable window, so it gets those styles, with the title bar
    /// hidden; <see cref="NSWindow.ToggleFullScreen"/> then moves it into its Space.</param>
    public FullScreenWindow(CGRect frame, bool ownSpace = false)
        : base(frame,
            ownSpace
                ? NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable | NSWindowStyle.FullSizeContentView
                : NSWindowStyle.Borderless,
            NSBackingStore.Buffered, false)
    {
        if (ownSpace)
        {
            CollectionBehavior = NSWindowCollectionBehavior.FullScreenPrimary;
            TitlebarAppearsTransparent = true;
            TitleVisibility = NSWindowTitleVisibility.Hidden;
            Title = "Emberlight";
        }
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
}
