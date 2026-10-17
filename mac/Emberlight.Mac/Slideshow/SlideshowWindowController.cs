using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The slideshow window - Round 1: full-screen display and navigation only. Zoom/pan/rotate, the info/EXIF
/// overlay, auto-advance, random, preload, folder jumps and delete all arrive in later rounds; their keys are
/// already mapped (<see cref="SlideshowCommandMap"/>) but <see cref="Execute"/> doesn't act on them yet.
/// </summary>
internal sealed class SlideshowWindowController : NSWindowController
{
    private readonly FullScreenWindow _window;
    private readonly SlideshowState _state = new();
    private readonly NSImageView _imageView;
    private NSApplicationPresentationOptions _previousPresentationOptions;
    private int _displayVersion;

    public string? LastShownPath { get; private set; }
    public event Action? Closed;

    public SlideshowWindowController(IReadOnlyList<string> files, int startIndex, bool random)
        : this(CreateWindow())
    {
        _state.Load(files, startIndex, random);
    }

    private SlideshowWindowController(FullScreenWindow window) : base(window)
    {
        _window = window;

        _imageView = new NSImageView(window.ContentView!.Bounds)
        {
            ImageScaling = NSImageScale.ProportionallyUpOrDown,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        window.ContentView!.AddSubview(_imageView);

        window.HandleKeyDown = evt => Execute(SlideshowCommandMap.Map(evt));
        window.HandleMouseDown = evt =>
        {
            if (evt.ClickCount >= 2) CloseSlideshow();
            else _state.Jump(1);
        };
        window.WillClose += (_, _) => OnWillClose();

        _state.CurrentChanged += () => _ = DisplayCurrentAsync();
    }

    public void Show()
    {
        _previousPresentationOptions = NSApplication.SharedApplication.PresentationOptions;
        NSApplication.SharedApplication.PresentationOptions =
            NSApplicationPresentationOptions.HideDock | NSApplicationPresentationOptions.HideMenuBar;
        _window.MakeKeyAndOrderFront(null);
        _ = DisplayCurrentAsync();
    }

    private void Execute(SlideshowInput input)
    {
        if (input.Command == SlideshowCommand.None) return;
        if (_state.IsPastEnd && SlideshowCommands.WhenPastEnd(input.Command) == PastEndRule.Ignore) return;

        switch (input.Command)
        {
            case SlideshowCommand.Next: _state.Jump(1, input.InOrder); break;
            case SlideshowCommand.Previous: _state.Jump(-1, input.InOrder); break;
            case SlideshowCommand.PauseOrNext: _state.PauseOrNext(input.InOrder); break;
            case SlideshowCommand.First: _state.JumpToFirst(); break;
            case SlideshowCommand.Last: _state.JumpToLast(); break;
            case SlideshowCommand.BackPage: _state.Jump(-SlideshowCommands.PageSize); break;
            case SlideshowCommand.ForwardPage: _state.Jump(SlideshowCommands.PageSize); break;
            case SlideshowCommand.Quit: CloseSlideshow(); break;
            // ZoomIn/Out/ActualSize/ResetView/RotateLeft/RotateRight/Flip/KeypadPan: Round 2.
            // CycleInfo/MoreExif/TogglePath/Help: Round 3. ToggleRandom/StartAutoAdvance/SetAutoAdvance: Round 4.
            // NextFolder/PreviousFolder: Round 5. Delete: Round 6.
        }
    }

    private async Task DisplayCurrentAsync()
    {
        int version = ++_displayVersion;
        string? path = _state.CurrentFile;
        if (path != null) LastShownPath = path;

        if (path == null)
        {
            _imageView.Image = null;
            _window.Title = "Emberlight";
            return;
        }

        _window.Title = DisplayText.SlideshowTitle(path);

        // Fit-to-screen decode for now (no zoom yet, so nothing ever needs more than this); Round 2 adds the
        // full-resolution re-decode once the view is actually zoomed in (DecodePolicy.NeedsFullResolution).
        int decodeTarget = DecodePolicy.SlideDecodeTarget(false, _window.Frame.Width, _window.Frame.Height);
        var loaded = await Task.Run(() => SlideDecoder.Load(path, decodeTarget));
        if (version != _displayVersion) return;

        // EXIF orientation isn't applied yet - Round 2's transform-based view handles rotation/flip (both EXIF
        // and user-applied), and a plain NSImageView can't rotate without that. Sideways photos until then.
        _imageView.Image = loaded == null ? null : new NSImage(loaded.Bitmap, new CGSize(loaded.Bitmap.Width, loaded.Bitmap.Height));
    }

    private void CloseSlideshow() => _window.Close();

    private void OnWillClose()
    {
        NSApplication.SharedApplication.PresentationOptions = _previousPresentationOptions;
        Closed?.Invoke();
    }

    private static FullScreenWindow CreateWindow()
    {
        var frame = NSScreen.MainScreen?.Frame ?? new CGRect(0, 0, 1024, 768);
        return new FullScreenWindow(frame)
        {
            BackgroundColor = NSColor.Black,
            Level = NSWindowLevel.ScreenSaver,
        };
    }
}
