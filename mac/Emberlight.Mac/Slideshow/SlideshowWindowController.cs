using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The slideshow window. Round 2 adds zoom/pan/rotate/flip (<see cref="SlideImageView"/>/<see cref="ImageViewport"/>),
/// EXIF-default orientation, per-slide view-state memory for the running session (<see cref="SlideshowState.GetViewState"/>),
/// and the full-resolution re-decode once zoomed in past what the current decode can render sharply
/// (<see cref="DecodePolicy.NeedsFullResolution"/>). Still to come: the info/EXIF overlay, auto-advance, random,
/// preload, folder jumps, delete - their keys are already mapped but <see cref="Execute"/> doesn't act on them yet.
/// </summary>
internal sealed class SlideshowWindowController : NSWindowController
{
    private readonly FullScreenWindow _window;
    private readonly AppSettings _settings;
    private readonly SlideshowState _state = new();
    private readonly SlideImageView _imageView;
    private NSApplicationPresentationOptions _previousPresentationOptions;
    private int _displayVersion;
    private LoadedImage? _current;

    public string? LastShownPath { get; private set; }
    public event Action? Closed;

    public SlideshowWindowController(AppSettings settings, IReadOnlyList<string> files, int startIndex, bool random)
        : this(settings, CreateWindow())
    {
        _state.Load(files, startIndex, random);
    }

    private SlideshowWindowController(AppSettings settings, FullScreenWindow window) : base(window)
    {
        _settings = settings;
        _window = window;

        _imageView = new SlideImageView(window.ContentView!.Bounds)
        {
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        _imageView.Viewport.ScaleUp = settings.SlideshowScaleUp;
        _imageView.Viewport.ShowActualSize = settings.SlideshowActualSize;
        _imageView.Clicked += () => _state.Jump(1);
        _imageView.DoubleClicked += CloseSlideshow;
        _imageView.ViewChanged += AfterViewChanged;
        window.ContentView!.AddSubview(_imageView);

        window.HandleKeyDown = evt => Execute(SlideshowCommandMap.Map(evt));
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
            case SlideshowCommand.ZoomIn: if (_imageView.Viewport.ZoomIn()) AfterViewChanged(); break;
            case SlideshowCommand.ZoomOut: if (_imageView.Viewport.ZoomOut()) AfterViewChanged(); break;
            case SlideshowCommand.ActualSize: _imageView.Viewport.ZoomActualSize(); AfterViewChanged(); break;
            case SlideshowCommand.ResetView: ResetCurrentView(); break;
            case SlideshowCommand.RotateLeft: ApplyOrientation(_imageView.Orientation.RotatedBy(-90)); break;
            case SlideshowCommand.RotateRight: ApplyOrientation(_imageView.Orientation.RotatedBy(90)); break;
            case SlideshowCommand.Flip: ApplyOrientation(_imageView.Orientation.FlippedDisplay()); break;
            case SlideshowCommand.KeypadPan:
                if (_imageView.Viewport.CanPan &&
                    ViewerInput.KeypadPan((int)input.Value, _window.Frame.Width, _window.Frame.Height) is { } pan)
                {
                    _imageView.Viewport.PanBy(pan.Dx, pan.Dy);
                    AfterViewChanged();
                }
                break;
            // CycleInfo/MoreExif/TogglePath/Help: Round 3. ToggleRandom/StartAutoAdvance/SetAutoAdvance: Round 4.
            // NextFolder/PreviousFolder: Round 5. Delete: Round 6.
        }
    }

    /// <summary>Rotate/Flip are temporary, in-memory-only adjustments for this slideshow session - never
    /// written to EXIF (that's the browser's separate "Rotate" command, which edits the file).</summary>
    private void ApplyOrientation(ImageOrientation next)
    {
        _imageView.SetOrientation(next);
        SaveViewState();
    }

    /// <summary>Back to the EXIF-driven default orientation and the default fit/actual-size zoom, discarding
    /// any saved view state for this slide entirely (not just resetting the live view).</summary>
    private void ResetCurrentView()
    {
        if (_state.CurrentFile is { } path) _state.ResetViewState(path);
        _imageView.SetOrientation(DefaultOrientation());
        _imageView.Viewport.Reset();
        _imageView.Relayout();
    }

    private void AfterViewChanged()
    {
        _imageView.Relayout();
        SaveViewState();
        _ = EnsureFullResolutionIfNeededAsync();
    }

    private void SaveViewState()
    {
        if (_state.CurrentFile is not { } path) return;
        var vs = _state.GetViewState(path);
        vs.Orientation = _imageView.Orientation;
        vs.Zoom = _imageView.Viewport.GetZoomInfo();
    }

    private ImageOrientation DefaultOrientation()
        => _current != null && _settings.AutoRotateByOrientationTag ? _current.Info.ExifOrientation : ImageOrientation.Identity;

    private async Task DisplayCurrentAsync()
    {
        int version = ++_displayVersion;
        string? path = _state.CurrentFile;
        if (path != null) LastShownPath = path;

        if (path == null)
        {
            _current = null;
            _imageView.Clear();
            _window.Title = "Emberlight";
            return;
        }

        _window.Title = DisplayText.SlideshowTitle(path);

        int decodeTarget = DecodePolicy.SlideDecodeTarget(_settings.SlideshowActualSize, _window.Frame.Width, _window.Frame.Height);
        var loaded = await Task.Run(() => SlideDecoder.Load(path, decodeTarget));
        if (version != _displayVersion) return;

        _current = loaded;
        if (loaded == null) { _imageView.Clear(); return; }

        _state.TryGetViewState(path, out var saved);
        var orientation = saved?.Orientation ?? DefaultOrientation();
        _imageView.SetImage(loaded.Bitmap, loaded.Info, orientation);
        _imageView.Viewport.ApplyZoomInfo(saved?.Zoom);
        _imageView.Relayout();

        _ = EnsureFullResolutionIfNeededAsync();
    }

    /// <summary>If the user has zoomed in far enough that the current (possibly scaled) decode would look
    /// soft, decodes the slide again at full resolution and swaps it in without disturbing zoom/pan.</summary>
    private async Task EnsureFullResolutionIfNeededAsync()
    {
        if (_current == null || _current.Info.IsFullResolution) return;
        if (_state.CurrentFile is not { } path) return;

        double scale = _imageView.Viewport.Scale;
        if (!DecodePolicy.NeedsFullResolution((int)_current.Bitmap.Width, (int)_current.Bitmap.Height,
                _current.Info.PixelWidth, _current.Info.PixelHeight, scale))
            return;

        int version = _displayVersion;
        var full = await Task.Run(() => SlideDecoder.Load(path, 0));
        if (version != _displayVersion || full == null) return;
        _current = full;
        _imageView.SwapBitmap(full.Bitmap);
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
