using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// AppKit key event -&gt; <see cref="SlideshowInput"/> - the Mac equivalent of Windows' SlideshowWindow.MapKey.
/// Single-letter and digit commands are matched by the character the key actually produces
/// (<see cref="NSEvent.CharactersIgnoringModifiers"/>), which needs no hardcoded keycodes and - unlike Windows'
/// <c>Key</c> enum - is shift-insensitive for plain letters "for free" (Shift+L and L both produce 'l'/'L', and
/// both map to the same command, matching Windows' behaviour of ignoring Shift for those). Only the handful of
/// non-printable keys (arrows, Home/End, Page Up/Down, Escape, Delete, Space) need macOS's well-known, stable
/// virtual keycodes. Round 1 doesn't wire zoom/pan/rotate yet, so those commands are mapped here already (reading
/// ahead from the same table Windows uses) but won't do anything until a later round.
/// </summary>
internal static class SlideshowCommandMap
{
    private const ushort KeyReturn = 36, KeySpace = 49, KeyDelete = 51, KeyEscape = 53,
        KeyPageUp = 116, KeyPageDown = 121, KeyHome = 115, KeyEnd = 119, KeyForwardDelete = 117,
        KeyLeft = 123, KeyRight = 124, KeyDown = 125, KeyUp = 126;

    public static SlideshowInput Map(NSEvent evt)
    {
        var mods = evt.ModifierFlags;
        bool cmd = (mods & NSEventModifierMask.CommandKeyMask) != 0;
        bool ctrl = (mods & NSEventModifierMask.ControlKeyMask) != 0;
        bool alt = (mods & NSEventModifierMask.AlternateKeyMask) != 0;
        ushort code = evt.KeyCode;

        // Cmd+Right/Left: folder jump. Windows uses Ctrl+Right/Left; Ctrl+arrows switch Spaces on macOS, so
        // mac/PLAN.md moves this to Cmd+Right/Left. Any other Cmd combination is left alone (e.g. Cmd+Q), same
        // as Windows leaves other Ctrl shortcuts alone.
        if (cmd && !ctrl && !alt)
        {
            if (code == KeyRight) return new SlideshowInput(SlideshowCommand.NextFolder);
            if (code == KeyLeft) return new SlideshowInput(SlideshowCommand.PreviousFolder);
        }
        if (cmd) return default;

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

        string chars = evt.CharactersIgnoringModifiers ?? "";
        if (chars.Length != 1) return default;

        return chars[0] switch
        {
            'q' or 'Q' or '.' => new SlideshowInput(SlideshowCommand.Quit),
            's' or 'S' => new SlideshowInput(SlideshowCommand.ToggleRandom),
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
            'i' => new SlideshowInput(SlideshowCommand.CycleInfo),
            'I' => new SlideshowInput(SlideshowCommand.MoreExif),
            'p' or 'P' => new SlideshowInput(SlideshowCommand.TogglePath),
            'h' or 'H' or '?' => new SlideshowInput(SlideshowCommand.Help),
            _ => default,
        };
    }
}
