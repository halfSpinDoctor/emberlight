using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// AppKit key event -&gt; <see cref="SlideshowInput"/> - the Mac equivalent of Windows' SlideshowWindow.MapKey.
/// Single-letter and digit commands are matched by the character the key actually produces
/// (<see cref="NSEvent.CharactersIgnoringModifiers"/>), which needs no hardcoded keycodes and - unlike Windows'
/// <c>Key</c> enum - is shift-insensitive for plain letters "for free" (Shift+L and L both produce 'l'/'L', and
/// both map to the same command, matching Windows' behaviour of ignoring Shift for those). Only the handful of
/// non-printable keys (arrows, Home/End, Page Up/Down, Escape, Delete, Space, numpad digits) need macOS's
/// well-known, stable virtual keycodes.
/// </summary>
internal static class SlideshowCommandMap
{
    private const ushort KeyReturn = 36, KeySpace = 49, KeyDelete = 51, KeyEscape = 53,
        KeyPageUp = 116, KeyPageDown = 121, KeyHome = 115, KeyEnd = 119, KeyForwardDelete = 117,
        KeyLeft = 123, KeyRight = 124, KeyDown = 125, KeyUp = 126;

    // Numpad digit keys are their own, separate virtual keycodes on macOS (unlike Windows' Key.NumPad0-9 vs
    // Key.D0-9 distinction made from the same event stream) - CharactersIgnoringModifiers can't tell a numpad
    // digit from a top-row one, both just produce the digit character.
    private const ushort KeyPad0 = 82, KeyPad1 = 83, KeyPad2 = 84, KeyPad3 = 85, KeyPad4 = 86,
        KeyPad5 = 87, KeyPad6 = 88, KeyPad7 = 89, KeyPad8 = 91, KeyPad9 = 92;

    /// <summary>B (no modifiers): switch between the timer and beat-synced advance. Not a Core
    /// <see cref="SlideshowCommand"/> - beat sync is Mac-only - so the controller checks this before <see cref="Map"/>.
    /// (It was going to be 9, but 1-9 are the auto-advance seconds.)</summary>
    public static bool IsBeatToggle(NSEvent evt) => IsPlainKey(evt, "b");

    /// <summary>N (no modifiers): show or hide the beat debug visualiser (next to B, which turns beat sync on).</summary>
    public static bool IsVisualizerToggle(NSEvent evt) => IsPlainKey(evt, "n");

    /// <summary>U (no modifiers): AI upscaling on or off, the same switch as Slideshow > AI Upscale Small Images. Mac-only, like B.</summary>
    public static bool IsUpscaleToggle(NSEvent evt) => IsPlainKey(evt, "u");

    /// <summary>Y (no modifiers): shows or hides the upscale indicator (the "AI" badge and queue pie in the lower-left corner). Mac-only.</summary>
    public static bool IsIndicatorToggle(NSEvent evt) => IsPlainKey(evt, "y");

    private static bool IsPlainKey(NSEvent evt, string letter)
    {
        const NSEventModifierMask blocked = NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ControlKeyMask | NSEventModifierMask.AlternateKeyMask;
        return (evt.ModifierFlags & blocked) == 0
            && string.Equals(evt.CharactersIgnoringModifiers, letter, StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="canPan"><see cref="Emberlight.Core.ImageViewport.CanPan"/> for the slide on screen - a numpad
    /// digit pans only while zoomed in (matching Windows' SlideshowWindow.MapKey); otherwise it falls through to
    /// the same auto-advance-timer handling as a top-row digit.</param>
    public static SlideshowInput Map(NSEvent evt, bool canPan)
    {
        var mods = evt.ModifierFlags;
        bool cmd = (mods & NSEventModifierMask.CommandKeyMask) != 0;
        bool ctrl = (mods & NSEventModifierMask.ControlKeyMask) != 0;
        bool alt = (mods & NSEventModifierMask.AlternateKeyMask) != 0;
        ushort code = evt.KeyCode;

        // Ctrl+Right/Left: folder jump, matching Windows' SlideshowWindow.MapKey exactly. (Ctrl+arrows usually
        // switch Spaces on macOS - mac/PLAN.md originally moved this to Cmd+Right/Left to avoid that collision,
        // but the user prefers matching Windows and confirmed Ctrl+arrows are free on their own machines.)
        if (ctrl && !cmd && !alt)
        {
            if (code == KeyRight) return new SlideshowInput(SlideshowCommand.NextFolder);
            if (code == KeyLeft) return new SlideshowInput(SlideshowCommand.PreviousFolder);
        }
        if (cmd || ctrl) return default;   // leave other Ctrl shortcuts alone (as Windows does)

        switch (code)
        {
            case KeyEscape: return new SlideshowInput(SlideshowCommand.Quit);
            case KeySpace: return alt
                ? new SlideshowInput(SlideshowCommand.Previous, InOrder: true)
                : new SlideshowInput(SlideshowCommand.PauseOrNext);
            case KeyRight: case KeyDown: return new SlideshowInput(SlideshowCommand.Next, InOrder: alt);
            case KeyLeft: case KeyUp: return new SlideshowInput(SlideshowCommand.Previous, InOrder: alt);
            case KeyHome: return new SlideshowInput(SlideshowCommand.First);
            case KeyEnd: return new SlideshowInput(SlideshowCommand.Last);
            case KeyPageUp: return new SlideshowInput(SlideshowCommand.BackPage);
            case KeyPageDown: return new SlideshowInput(SlideshowCommand.ForwardPage);
            case KeyDelete: case KeyForwardDelete: return new SlideshowInput(SlideshowCommand.Delete);
        }

        int keypadDigit = code switch
        {
            KeyPad0 => 0, KeyPad1 => 1, KeyPad2 => 2, KeyPad3 => 3, KeyPad4 => 4,
            KeyPad5 => 5, KeyPad6 => 6, KeyPad7 => 7, KeyPad8 => 8, KeyPad9 => 9,
            _ => -1,
        };
        if (keypadDigit == 0) return new SlideshowInput(SlideshowCommand.SetAutoAdvance, 0);
        if (keypadDigit >= 1 && canPan) return new SlideshowInput(SlideshowCommand.KeypadPan, keypadDigit);

        string chars = evt.CharactersIgnoringModifiers ?? "";
        if (chars.Length != 1) return default;

        return chars[0] switch
        {
            'q' or 'Q' or '/' => new SlideshowInput(SlideshowCommand.Quit),   // '/' (not '.': that is next subfolder)
            '.' or '>' => new SlideshowInput(SlideshowCommand.NextSubfolder),
            ',' or '<' => new SlideshowInput(SlideshowCommand.PreviousSubfolder),
            's' or 'S' => new SlideshowInput(SlideshowCommand.ToggleRandom),
            'd' or 'D' => new SlideshowInput(SlideshowCommand.Reshuffle),
            '0' => new SlideshowInput(SlideshowCommand.SetAutoAdvance, 0),
            >= '1' and <= '9' => new SlideshowInput(SlideshowCommand.StartAutoAdvance, chars[0] - '0'),
            '!' => new SlideshowInput(SlideshowCommand.SetAutoAdvance, 0.5),
            '@' => new SlideshowInput(SlideshowCommand.SetAutoAdvance, 1.5),
            '*' => new SlideshowInput(SlideshowCommand.ResetView),
            // Matches Windows: unshifted '=' is Actual Size, only shifted '+' zooms in (SlideshowWindow.MapKey).
            '=' => new SlideshowInput(SlideshowCommand.ActualSize),
            '+' => new SlideshowInput(SlideshowCommand.ZoomIn),
            '-' or '_' => new SlideshowInput(SlideshowCommand.ZoomOut),
            'l' or 'L' => new SlideshowInput(SlideshowCommand.RotateLeft),
            'r' or 'R' => new SlideshowInput(SlideshowCommand.RotateRight),
            'f' or 'F' => new SlideshowInput(SlideshowCommand.Flip),
            'i' => new SlideshowInput(SlideshowCommand.ToggleInfo),
            'e' or 'E' => new SlideshowInput(SlideshowCommand.ToggleExif),
            'I' => new SlideshowInput(SlideshowCommand.MoreExif),
            'p' or 'P' => new SlideshowInput(SlideshowCommand.TogglePath),
            'h' or 'H' or '?' => new SlideshowInput(SlideshowCommand.Help),
            _ => default,
        };
    }
}
