using System.Diagnostics;
using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The slideshow window. Round 2 added zoom/pan/rotate/flip (<see cref="SlideImageView"/>/<see cref="ImageViewport"/>),
/// EXIF-default orientation, per-slide view-state memory for the running session (<see cref="SlideshowState.GetViewState"/>),
/// and the full-resolution re-decode once zoomed in past what the current decode can render sharply
/// (<see cref="DecodePolicy.NeedsFullResolution"/>). Round 3 added the info/EXIF overlay, the help screen, the path
/// toggle, and the "no more images" / "could not open" message overlay - all via <see cref="OverlayPanel"/>, the
/// Mac equivalent of Windows' Border+TextBlock overlays. Round 4 adds auto-advance (an <see cref="NSTimer"/>
/// standing in for Windows' DispatcherTimer), random order with a toast (a bottom-centred <see cref="OverlayPanel"/>),
/// and wheel-to-advance (debounced in <see cref="SlideImageView"/> itself, once it has ruled out zoom/pan for a
/// wheel event). Round 5 adds preloading nearby slides once the user has settled on one
/// (<see cref="SlidePreloadCache"/>, shared with <see cref="MainWindowController"/> so the browser can start
/// warming it up before a slideshow even exists), folder jumps (<see cref="FolderJumper"/>, Ctrl+Right/Ctrl+Left),
/// and the <see cref="FolderJumped"/> event the browser listens to so it can follow along. Still to come:
/// delete (Delete key, <see cref="DeleteCurrent"/>).
/// </summary>
internal sealed class SlideshowWindowController : NSWindowController
{
    /// <summary>The key names for the help screen (H), on a US keyboard - the Mac equivalent of Windows'
    /// SlideshowWindow.HelpKeys (same topics, same order, including Ctrl+Right/Left for folder jumps - that
    /// normally switches Spaces on macOS, but the user prefers matching Windows exactly and confirmed it's free
    /// on their own machines; see SlideshowCommandMap). Only "in original order" differs from Windows, using
    /// Option throughout rather than mixing Alt (arrows) and Shift (Space).</summary>
    private static readonly Dictionary<SlideshowHelpTopic, string> HelpKeys = new()
    {
        [SlideshowHelpTopic.Next] = "Right  Down  Space",
        [SlideshowHelpTopic.Previous] = "Left  Up  Option+Space",
        [SlideshowHelpTopic.InOrder] = "Option+Right  Option+Left",
        [SlideshowHelpTopic.FirstLast] = "Home  End",
        [SlideshowHelpTopic.Folders] = "Ctrl+Right  Ctrl+Left",
        [SlideshowHelpTopic.Subfolders] = ".  ,",
        [SlideshowHelpTopic.Pages] = "Page Up  Page Down",
        [SlideshowHelpTopic.Timer] = "1-9",
        [SlideshowHelpTopic.StopTimer] = "0",
        [SlideshowHelpTopic.QuickTimer] = "Shift+1  Shift+2",
        [SlideshowHelpTopic.Pause] = "Space",
        [SlideshowHelpTopic.Zoom] = "+  -",
        [SlideshowHelpTopic.ActualSize] = "=",
        [SlideshowHelpTopic.ResetView] = "*",
        [SlideshowHelpTopic.Rotate] = "L  R",
        [SlideshowHelpTopic.Flip] = "F",
        [SlideshowHelpTopic.Pan] = "Keypad 1-9",
        [SlideshowHelpTopic.Info] = "I",
        [SlideshowHelpTopic.Exif] = "E",
        [SlideshowHelpTopic.MoreExif] = "Shift+I",
        [SlideshowHelpTopic.Path] = "P",
        [SlideshowHelpTopic.Delete] = "Delete",
        [SlideshowHelpTopic.Random] = "S",
        [SlideshowHelpTopic.Reshuffle] = "D",
        [SlideshowHelpTopic.BeatSync] = "B",
        [SlideshowHelpTopic.BeatVisualizer] = "N",
        [SlideshowHelpTopic.FastMode] = "`",
        [SlideshowHelpTopic.Help] = "H  ?",
        [SlideshowHelpTopic.Quit] = "Q  Esc  /",
    };

    private const string BeatHelp =
        "Beat sync: B = change slides to the music playing on this Mac (B again, or a timer key, turns it off)\n" +
        "           N = show or hide the beat debug graphs (while beat sync is on)";

    private const string UpscaleHelp =
        "Upscale: U = AI upscaling of small pictures on or off (same as the Slideshow menu item)\n" +
        "         Y = show or hide the badge in the lower-left corner (\"AI\" lit = this slide is upscaled; the pie fills as the upscale queue empties)";

    private const string MouseHelp =
        "Mouse: click = next, double-click = quit, wheel = previous / next,\n" +
        "       Ctrl+wheel or pinch = zoom, drag or wheel = pan when zoomed";

    private readonly FullScreenWindow _window;
    private readonly AppSettings _settings;
    private readonly SlideshowState _state;
    private readonly SlideImageView _imageView;
    private readonly SlideshowOverlay _overlay;
    private readonly OverlayPanel _infoPanel;
    private readonly OverlayPanel _helpPanel;
    private readonly OverlayPanel _messagePanel;
    private readonly OverlayPanel _toastPanel;
    private readonly UpscaleIndicator _upscaleIndicator = new();
    /// <summary>Whether the picture on screen is the AI upscale (not the ordinary one, nor a pending one).</summary>
    private bool _showingUpscale;
    /// <summary>The slide on screen should get an upscale that isn't there yet (it is being made, or queued): the indicator's ring turns red.</summary>
    private bool _waitingForUpscale;
    private readonly string _helpText;
    private readonly FolderJumper _jumper;
    private readonly SlidePreloadCache _preloadCache;
    private NSApplicationPresentationOptions _previousPresentationOptions;
    private bool _ownSpace;
    private bool _closeAfterExit;
    private NSObject? _occlusionObserver;
    /// <summary>True while the window is hidden from view (another Space or app in front). Holds auto-advance
    /// without touching <see cref="SlideshowState.Paused"/>, so a slideshow the user had already paused stays
    /// paused when they come back, and a running one resumes.</summary>
    private bool _awayHold;
    private bool _presentationOptionsSet;
    private NSTimer? _timer;
    private NSTimer? _toastTimer;
    private int _displayVersion;
    private NSTimer? _preloadTimer;
    private long _lastNavTicks;
    private bool _closed;
    private LoadedImage? _current;
    private GifPlayer? _gifPlayer;
    /// <summary>What happened with AI upscaling for the slide on screen, for the info overlay (see <see cref="UpscaleDebugText"/>).</summary>
    private string _upscaleState = "";

    /// <summary>The slideshow jumped to another folder (Ctrl+Right/Ctrl+Left) - the browser follows along in the
    /// background (<see cref="MainWindowController"/>'s own debounce, matching Windows' SlideshowFollow).</summary>
    public event Action<string>? FolderJumped;

    /// <summary>EXIF for the slide on screen, read once alongside its decode (<see cref="DisplayCurrentAsync"/>)
    /// rather than every time the info overlay refreshes - zoom, pan, rotate and flip all call
    /// <see cref="UpdateInfo"/>, and re-reading the file from disk on every one of those was the actual cost
    /// behind what looked like lag from just cycling the overlay with I.</summary>
    private ExifData? _currentExif;

    public string? LastShownPath { get; private set; }
    public event Action? Closed;

    /// <param name="startFolder">The folder the slideshow was started from, if there was one - Ctrl+Right/
    /// Ctrl+Left are relative to it while the slide on screen is inside it (<see cref="FolderJumper"/>).</param>
    /// <param name="preloadCache">The browser's own preload cache (<see cref="MainWindowController"/>) - reused
    /// rather than starting fresh, so a slide the browser already warmed up doesn't get decoded twice.</param>
    public SlideshowWindowController(AppSettings settings, IReadOnlyList<string> files, int startIndex, bool random,
        DirectoryScanner scanner, SortOrder sortOrder, bool includeSubfolders, string? startFolder, SlidePreloadCache preloadCache)
        : this(settings, CreateWindow(AppDelegate.MacSettings), scanner, sortOrder, includeSubfolders, startFolder, preloadCache)
    {
        _state.Load(files, startIndex, random);
    }

    private SlideshowWindowController(AppSettings settings, FullScreenWindow window,
        DirectoryScanner scanner, SortOrder sortOrder, bool includeSubfolders, string? startFolder,
        SlidePreloadCache preloadCache) : base(window)
    {
        _settings = settings;
        _window = window;
        // CreateWindow() below has no settings to read from (it also builds the very first instance's window
        // before any SlideshowWindowController exists to hand it one) - overridden here from the user's actual
        // preference instead of staying hard-coded black. TransparentImageBackgroundColor is intentionally not
        // wired up yet: showing it only behind a transparent image's own alpha pixels (rather than here, which
        // would also tint the letterboxing margins around a smaller, non-scaled-up picture) needs compositing
        // support SlideImageView/SlideDecoder don't have.
        if (ColorConversion.ToNSColor(settings.SlideshowBackgroundColor) is { } backgroundColor)
            window.BackgroundColor = backgroundColor;
        _state = new SlideshowState { Loop = settings.SlideshowLoop, RerandomizeOnLoop = settings.RerandomizeOnLoop };
        if (settings.SlideshowAutoAdvance) _state.SetAutoAdvance(settings.SlideshowAutoAdvanceSeconds);
        _overlay = new SlideshowOverlay(settings);
        _helpText = SlideshowHelp.Build(HelpKeys, BeatHelp + "\n" + UpscaleHelp + "\n" + MouseHelp, trashName: "Trash");
        _jumper = new FolderJumper(startFolder, scanner, sortOrder, includeSubfolders);
        _preloadCache = preloadCache;

        _imageView = new SlideImageView(window.ContentView!.Bounds)
        {
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        _imageView.Viewport.ScaleUp = settings.SlideshowScaleUp;
        _imageView.Viewport.ShowActualSize = settings.SlideshowActualSize;
        _imageView.Clicked += () => Navigate(() => _state.Jump(1));
        _imageView.DoubleClicked += CloseSlideshow;
        _imageView.ViewChanged += AfterViewChanged;
        _imageView.WheelAdvance += steps => Navigate(() => _state.Jump(steps));
        window.ContentView!.AddSubview(_imageView);

        _infoPanel = new OverlayPanel(
            anchor: OverlayPanel.Anchor.TopLeft, maxWidth: 720, padding: 10, margin: 14,
            background: NSColor.FromRgba((byte)0, (byte)0, (byte)0, (byte)0xB3), cornerRadius: 6,
            alignment: NSTextAlignment.Left, primaryFont: NSFont.SystemFontOfSize(14)!, primaryColor: NSColor.White,
            secondaryFont: NSFont.SystemFontOfSize(12), secondaryColor: NSColor.FromRgba((byte)0xDD, (byte)0xDD, (byte)0xDD, (byte)0xFF));
        _helpPanel = new OverlayPanel(
            anchor: OverlayPanel.Anchor.Center, maxWidth: 2000, padding: 18, margin: 0,
            background: NSColor.FromRgba((byte)0x10, (byte)0x10, (byte)0x10, (byte)0xE6), cornerRadius: 8,
            alignment: NSTextAlignment.Left, primaryFont: NSFont.UserFixedPitchFontOfSize(13)!, primaryColor: NSColor.White);
        _messagePanel = new OverlayPanel(
            anchor: OverlayPanel.Anchor.Center, maxWidth: 800, padding: 0, margin: 0,
            background: null, cornerRadius: 0,
            alignment: NSTextAlignment.Center, primaryFont: NSFont.SystemFontOfSize(22)!, primaryColor: NSColor.FromRgba((byte)0xBB, (byte)0xBB, (byte)0xBB, (byte)0xFF));
        _toastPanel = new OverlayPanel(
            anchor: OverlayPanel.Anchor.BottomCenter, maxWidth: 600, padding: 14, margin: 48,
            background: NSColor.FromRgba((byte)0, (byte)0, (byte)0, (byte)0xCC), cornerRadius: 8,
            alignment: NSTextAlignment.Center, primaryFont: NSFont.SystemFontOfSize(18)!, primaryColor: NSColor.White);
        window.ContentView!.AddSubview(_infoPanel);
        window.ContentView!.AddSubview(_messagePanel);
        window.ContentView!.AddSubview(_toastPanel);
        window.ContentView!.AddSubview(_upscaleIndicator);
        window.ContentView!.AddSubview(_helpPanel);

        window.HandleKeyDown = evt =>
        {
            if (SlideshowCommandMap.IsUpscaleToggle(evt)) ToggleUpscale();
            else if (SlideshowCommandMap.IsIndicatorToggle(evt)) ToggleUpscaleIndicator();
            else Execute(SlideshowCommandMap.Map(evt, _imageView.Viewport.CanPan));
        };
        window.WillClose += (_, _) => OnWillClose();

        _state.CurrentChanged += () => _ = DisplayCurrentAsync();
    }

    /// <summary>The slideshow is already running and the user asked for another one from the browser (Slideshow
    /// button, Return, double-click, "Open with"): carry on in this one, showing the new pictures, and bring its
    /// window (and its Space) to the front instead of opening a second slideshow.</summary>
    public void Retarget(IReadOnlyList<string> files, int startIndex)
    {
        if (_closed) return;
        if (files.Count > 0) _state.Load(files, startIndex, _state.RandomMode);   // raises CurrentChanged -> shows the slide
        BringToFront();
    }

    /// <summary>Switches to the slideshow's window, including its full-screen Space.</summary>
    public void BringToFront()
    {
        if (_closed) return;
        if (_window.IsMiniaturized) _window.Deminiaturize(null);
        _window.MakeKeyAndOrderFront(null);
    }

    public void Show()
    {
        UpscaleService.WarmUpIfEnabled();
        UpscaleService.Shared.Changed += OnUpscaleChanged;
        _ownSpace = AppDelegate.MacSettings.SlideshowInOwnSpace;
        _occlusionObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("NSWindowDidChangeOcclusionStateNotification"), _ => OnOcclusionChanged(), _window);
        if (_ownSpace)
        {
            // Standard macOS full screen: the system hides the menu bar and Dock itself and gives the window its
            // own Space. Leaving full screen (green button, Ctrl+Cmd+F) keeps the slideshow running in a normal
            // window that can be taken back into full screen; Esc/Q quit (CloseSlideshow).
            _window.DidExitFullScreen += (_, _) => OnExitedFullScreen();
            _window.DidEnterFullScreen += (_, _) => _window.TitleVisibility = NSWindowTitleVisibility.Hidden;
            _window.MakeKeyAndOrderFront(null);
            _window.ToggleFullScreen(null);
        }
        else
        {
            _previousPresentationOptions = NSApplication.SharedApplication.PresentationOptions;
            _presentationOptionsSet = true;
            NSApplication.SharedApplication.PresentationOptions =
                NSApplicationPresentationOptions.HideDock | NSApplicationPresentationOptions.HideMenuBar;
            _window.MakeKeyAndOrderFront(null);
        }
        _ = DisplayCurrentAsync();
    }

    private void Execute(SlideshowInput input)
    {
        if (input.Command == SlideshowCommand.None) return;
        if (_state.IsPastEnd && SlideshowCommands.WhenPastEnd(input.Command) == PastEndRule.Ignore) return;

        switch (input.Command)
        {
            case SlideshowCommand.Next: Navigate(() => _state.Jump(1, input.InOrder)); break;
            case SlideshowCommand.Previous: Navigate(() => _state.Jump(-1, input.InOrder)); break;
            case SlideshowCommand.PauseOrNext:
                if (Navigate(() => _state.PauseOrNext(input.InOrder)) == null) { RestartTimer(); UpdateInfo(); }
                break;
            case SlideshowCommand.First: Navigate(() => _state.JumpToFirst()); break;
            case SlideshowCommand.Last: Navigate(() => _state.JumpToLast()); break;
            case SlideshowCommand.BackPage: Navigate(() => _state.Jump(-SlideshowCommands.PageSize)); break;
            case SlideshowCommand.ForwardPage: Navigate(() => _state.Jump(SlideshowCommands.PageSize)); break;
            case SlideshowCommand.Quit: CloseSlideshow(); break;
            case SlideshowCommand.ToggleRandom: ToggleRandom(); break;
            case SlideshowCommand.Reshuffle: Reshuffle(); break;
            case SlideshowCommand.ToggleBeatSync: ToggleBeatMode(); break;
            case SlideshowCommand.ToggleBeatVisualizer: ToggleVisualizer(); break;
            case SlideshowCommand.ToggleFastMode: ToggleFastMode(); break;
            case SlideshowCommand.StartAutoAdvance:
                StopFastMode(restoreInterval: false);
                StopBeatMode(restoreInterval: false);   // a timer key means "use the timer", whatever it set
                Navigate(() => _state.StartAutoAdvance(input.Value));
                RestartTimer();
                UpdateInfo();
                break;
            case SlideshowCommand.SetAutoAdvance: SetAutoAdvance(input.Value); break;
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
            case SlideshowCommand.ToggleInfo: _overlay.ToggleInfo(); UpdateInfo(); break;
            case SlideshowCommand.ToggleExif: _overlay.ToggleExif(); UpdateInfo(); break;
            case SlideshowCommand.MoreExif: _overlay.ToggleMoreExif(); UpdateInfo(); break;
            case SlideshowCommand.TogglePath: _overlay.TogglePath(); UpdateInfo(); break;
            case SlideshowCommand.Help: ToggleHelp(); break;
            case SlideshowCommand.NextFolder: _ = JumpToSiblingFolderAsync(+1); break;
            case SlideshowCommand.PreviousFolder: _ = JumpToSiblingFolderAsync(-1); break;
            case SlideshowCommand.NextSubfolder: JumpToSubfolder(+1); break;
            case SlideshowCommand.PreviousSubfolder: JumpToSubfolder(-1); break;
            case SlideshowCommand.Delete: DeleteCurrent(); break;
        }
    }

    /// <summary>Notes that the user is moving to another slide now, and whether that is rapid flipping (the previous move was
    /// less than <see cref="SlidePreload.SettleMilliseconds"/> ago, as with a held arrow key). Only then is the queued upscale
    /// look-ahead thrown away (<see cref="Preload"/>): a single step or an auto-advance keeps the jobs that are still wanted.</summary>
    private void MarkNavigation()
    {
        long now = Environment.TickCount64;
        _flipping = now - _lastNavTicks < SlidePreload.SettleMilliseconds;
        _lastNavTicks = now;
    }

    private bool _flipping;

    /// <summary>Runs a move, beeping if it was blocked (e.g. Next at the last slide with Loop off). SlideshowState
    /// raises CurrentChanged on an actual move, which triggers <see cref="DisplayCurrentAsync"/>.</summary>
    private JumpResult? Navigate(Func<JumpResult?> move)
    {
        MarkNavigation();   // before moving: a cached slide displays (and preloads) synchronously
        var result = move();
        if (result == JumpResult.Blocked) AppKitFramework.NSBeep();
        return result;
    }

    /// <summary>Ctrl+Right/Ctrl+Left: loads the next or previous folder with images (<see cref="FolderJumper"/>
    /// decides which, and what to say in the toast). Key repeat while a folder is still loading is ignored.</summary>
    private async Task JumpToSiblingFolderAsync(int direction)
    {
        if (_closed) return;
        var result = await _jumper.JumpAsync(direction, _state.CurrentFile ?? LastShownPath, text => ShowToast(text, 0));   // stays up until the search is done and the new slide is on screen
        if (_closed || result.Outcome == FolderJumpOutcome.Busy) return;
        if (result.ShouldBeep) AppKitFramework.NSBeep();
        if (result.Target is { } target)
        {
            // Keep a shuffled slideshow shuffled; the new folder starts on its first image and is then shuffled.
            // The "Next folder…" toast stays up until that slide has loaded; the result message replaces it then.
            _toastAfterDisplay = result.Message;
            _state.Load(target.Files, 0, _state.RandomMode);   // raises CurrentChanged -> shows the first slide
            FolderJumped?.Invoke(target.Path);
        }
        else if (result.Message is { } message) ShowToast(message);
    }

    /// <summary>. / , : the first slide of the next or previous subfolder among the slides on show
    /// (<see cref="SubfolderJumper"/> decides which, and what to say).</summary>
    private void JumpToSubfolder(int direction)
    {
        MarkNavigation();
        var result = _state.JumpSubfolder(direction);   // raises CurrentChanged -> shows the slide
        if (result.ShouldBeep) AppKitFramework.NSBeep();
        ShowToast(result.Message);
    }

    /// <summary>Rotate/Flip are temporary, in-memory-only adjustments for this slideshow session - never
    /// written to EXIF (that's the browser's separate "Rotate" command, which edits the file).</summary>
    private void ApplyOrientation(ImageOrientation next)
    {
        _imageView.SetOrientation(next);
        SaveViewState();
        UpdateInfo();
    }

    /// <summary>Back to the EXIF-driven default orientation and the default fit/actual-size zoom, discarding
    /// any saved view state for this slide entirely (not just resetting the live view).</summary>
    private void ResetCurrentView()
    {
        if (_state.CurrentFile is { } path) _state.ResetViewState(path);
        _imageView.SetOrientation(DefaultOrientation());
        _imageView.Viewport.Reset();
        _imageView.Relayout();
        UpdateInfo();
    }

    private void AfterViewChanged()
    {
        _imageView.Relayout();
        SaveViewState();
        UpdateInfo();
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

    // ============================================================================================
    // Delete
    // ============================================================================================

    /// <summary>Delete key: asks first (every time, Yes/No), then moves the slide on screen to the Trash and carries on
    /// with the next one; the browser's folder watcher drops it from the grid. Auto-advance is held while asking.</summary>
    private void DeleteCurrent()
    {
        if (_state.CurrentFile is not { } path) return;
        if (ArchivePath.IsInArchive(path))
        {
            ShowToast(DisplayText.ArchiveReadOnly);
            return;
        }
        _timer?.Invalidate();
        _timer = null;

        // The slideshow window can sit above everything (screen-saver level), which would hide the alert behind it.
        var level = _window.Level;
        _window.Level = NSWindowLevel.Normal;
        var alert = new NSAlert
        {
            AlertStyle = NSAlertStyle.Informational,
            MessageText = FileDeletion.ConfirmationText([path], "Trash")!,
        };
        alert.AddButton("Yes");
        alert.AddButton("No");
        bool yes = alert.RunModal() == (nint)NSAlertButtonReturn.First;
        _window.Level = level;
        _window.MakeKeyAndOrderFront(null);
        if (!yes)
        {
            RestartTimer();
            return;
        }

        // Not every volume has a Trash: then Finder's "delete immediately?" warning is asked instead (also in front of the slideshow).
        var result = MacTrash.TrashOrDelete([path], _ => { },
            beforeAsk: () => _window.Level = NSWindowLevel.Normal,
            afterAsk: () => { _window.Level = level; _window.MakeKeyAndOrderFront(null); });
        if (result.Deleted.Count == 0)
        {
            if (result.FailureText != null)    // null when the user cancelled the "delete immediately" warning
                _messagePanel.Show(DisplayText.RecycleFailed(result.FirstError, "Trash"), null, _window.ContentView!.Bounds);
            RestartTimer();
            return;
        }
        _preloadCache.Remove(path);
        _state.RemoveFile(path);    // raises CurrentChanged if that was the slide on screen
    }

    // ============================================================================================
    // Auto-advance / random (this slideshow session only - neither touches AppSettings)
    // ============================================================================================

    private void RestartTimer()
    {
        _timer?.Invalidate();
        _timer = null;
        if (!_state.IsTimerActive || _awayHold) return;
        if (_fast) _state.SetAutoAdvance(_pace.Seconds);     // follow the measured load times (not paused: IsTimerActive)
        // SlideshowGifsFinish: a short auto-advance time shouldn't keep restarting an animated GIF from its first
        // frame - wait for at least one full play-through instead, matching Windows' RestartTimer.
        TimeSpan? playThrough = _settings.SlideshowGifsFinish ? _current?.Info.Animation?.Duration : null;
        _timer = NSTimer.CreateScheduledTimer(_state.AutoAdvanceInterval(playThrough), OnTimerTick);
    }

    private void OnTimerTick(NSTimer timer)
    {
        _timer = null;
        if (!_state.IsTimerActive || _awayHold) return;
        // Beat sync: while a beat is being tracked the music drives the slides, so the timer (which is then only the
        // fallback, running at BeatFallbackSeconds) just waits another round.
        if (_beat != null && _beat.Snapshot().Locked) { RestartTimer(); return; }
        AutoAdvanceStep();
    }

    private void AutoAdvanceStep()
    {
        if (!_state.ContinueAutoAdvance())
        {
            UpdateInfo();   // reached the end: the timer is off now
            return;
        }
        Navigate(() => _state.Jump(1));
    }

    // ============================================================================================
    // Beat sync (B): slides change to the music playing on the Mac. Mac-only, so it lives here and not in Core.
    // The Core timer state stays "active" with the fallback interval as its seconds - that keeps Space-to-pause,
    // stopping at the end and the info line working unchanged, and makes the NSTimer the no-beat fallback.
    // ============================================================================================

    private BeatEngine? _beat;
    private NSTimer? _beatInfoTimer;
    private double _intervalBeforeBeat;

    private void ToggleBeatMode()
    {
        if (_beat != null)
        {
            StopBeatMode(restoreInterval: true);
            ShowToast("Beat sync off");
            return;
        }
        if (_state.Files.Count == 0) { AppKitFramework.NSBeep(); return; }
        StopFastMode(restoreInterval: true);

        var engine = BeatEngine.TryStart(() => new SystemAudioTap(), BeatText.OptionsFrom(_settings), out string? error);
        if (engine == null)
        {
            ShowToast("Beat sync unavailable: " + error, 6);
            return;
        }
        _beat = engine;
        _beat.AdvanceDue += () => BeginInvokeOnMainThread(OnBeat);
        _intervalBeforeBeat = _state.AutoAdvanceSeconds;
        _state.SetAutoAdvance(_settings.BeatFallbackSeconds);
        // The debug lines in the info overlay (I) change many times a second.
        _beatInfoTimer = NSTimer.CreateScheduledTimer(0.25, true, _ => { if (_overlay.ShowsInfo) UpdateInfo(); });
        ShowToast("Beat sync on (I shows the details)");
        RestartTimer();
        UpdateInfo();
    }

    /// <param name="restoreInterval">Go back to the interval that was running before beat sync (B again). False when a
    /// timer key is replacing it anyway.</param>
    private void StopBeatMode(bool restoreInterval)
    {
        if (_beat == null) return;
        CloseVisualizer();
        _beat.Dispose();
        _beat = null;
        _beatInfoTimer?.Invalidate();
        _beatInfoTimer = null;
        if (restoreInterval) _state.SetAutoAdvance(_intervalBeforeBeat);
        RestartTimer();
        UpdateInfo();
    }

    // ============================================================================================
    // Fast as possible (`): the auto-advance interval follows how long slides take to decode and show (Core's
    // SlidePace), so they come at the fastest even rate this Mac sustains. Like beat sync it uses the Core timer
    // state with a changing interval (kept up to date by RestartTimer), so Space-to-pause and the end of the show work.
    // ============================================================================================

    private readonly SlidePace _pace = new();
    private bool _fast;
    private double _intervalBeforeFast;
    private bool _upscaleBeforeFast;     // AI upscaling was on when fast mode started (it is paused while fast mode runs)

    private void ToggleFastMode()
    {
        if (_fast)
        {
            StopFastMode(restoreInterval: true);
            ShowToast("Fast mode off");
            return;
        }
        if (_state.Files.Count == 0) { AppKitFramework.NSBeep(); return; }
        StopBeatMode(restoreInterval: true);
        _intervalBeforeFast = _state.AutoAdvanceSeconds;
        _fast = true;
        _upscaleBeforeFast = AppDelegate.MacSettings.UpscaleEnabled;
        if (_upscaleBeforeFast) SetUpscale(false, toast: false);   // upscaling would only hold the show up
        _state.SetAutoAdvance(_pace.Seconds);
        ShowToast(_upscaleBeforeFast ? "Fast mode on: AI upscaling paused (` again to stop)"
                                     : "Fast mode on: pace follows load times (` again to stop)");
        Preload();
        RestartTimer();
        UpdateInfo();
    }

    /// <param name="restoreInterval">Go back to the interval that was running before fast mode (` again). False when a
    /// timer key or beat sync is replacing it anyway.</param>
    private void StopFastMode(bool restoreInterval)
    {
        if (!_fast) return;
        _fast = false;
        if (_upscaleBeforeFast)
        {
            _upscaleBeforeFast = false;
            if (!AppDelegate.MacSettings.UpscaleEnabled) SetUpscale(true, toast: false);   // only if still off (U may have turned it on meanwhile)
        }
        if (restoreInterval) _state.SetAutoAdvance(_intervalBeforeFast);
        RestartTimer();
        UpdateInfo();
    }

    /// <summary>Decodes a slide for display and, if it worked, tells <see cref="_pace"/> how long that took.</summary>
    private LoadedImage? LoadTimed(string path, int decodeTarget)
    {
        long start = Stopwatch.GetTimestamp();
        var loaded = SlideDecoder.Load(path, decodeTarget);
        if (loaded != null) _pace.RecordLoad(Stopwatch.GetElapsedTime(start));
        return loaded;
    }

    private BeatVisualizerWindow? _visualizer;

    /// <summary>N: a floating window of graphs over the slideshow (spectrum, onset strength, tempo scores and the
    /// thresholds), for tuning. Needs beat sync on, since that is what produces the data.</summary>
    private void ToggleVisualizer()
    {
        if (_visualizer != null) { CloseVisualizer(); return; }
        if (_beat == null) { ShowToast("Turn beat sync on first (B)"); return; }
        var beat = _beat;
        _visualizer = new BeatVisualizerWindow(_window, () => beat.Diagnostics());
        _visualizer.Start();
    }

    private void CloseVisualizer()
    {
        _visualizer?.Stop();
        _visualizer = null;
    }

    /// <summary>A beat advance is due (on the main thread). Ignored while paused, away, or past the end.</summary>
    private void OnBeat()
    {
        if (_closed || _beat == null || _awayHold || !_state.IsTimerActive || _state.IsPastEnd) return;
        AutoAdvanceStep();
    }

    /// <summary>The beat lines appended to the info overlay while beat sync is on. More variables are added here as
    /// the tuning needs them.</summary>
    private string BeatDebugText()
    {
        if (_beat == null || !_settings.BeatShowDebug) return "";
        return BeatText.DebugLines(_beat.Snapshot(), _settings);
    }

    private void SetAutoAdvance(double seconds)
    {
        StopFastMode(restoreInterval: false);
        StopBeatMode(restoreInterval: false);
        _state.SetAutoAdvance(seconds);
        RestartTimer();
        UpdateInfo();
    }

    /// <summary>S: toggles random order for the running slideshow only (the browser's own Random setting is
    /// untouched). The slide on screen never changes: off continues in sort order from here, on reshuffles
    /// the rest and keeps this slide first.</summary>
    private void ToggleRandom()
    {
        if (_state.Files.Count == 0) { AppKitFramework.NSBeep(); return; }
        bool on = !_state.RandomMode;
        _state.SetRandom(on);
        ShowToast(DisplayText.RandomToggled(on));
        UpdateInfo();
    }

    /// <summary>D: reshuffles in random order (this slide stays first); with random off, jumps to a random slide.</summary>
    private void Reshuffle()
    {
        if (_state.Files.Count == 0) { AppKitFramework.NSBeep(); return; }
        ShowToast(DisplayText.Reshuffled(_state.Reshuffle()));
        UpdateInfo();
    }

    /// <summary>A toast to show once the slide being loaded is on screen (see <see cref="JumpToSiblingFolderAsync"/>).</summary>
    private string? _toastAfterDisplay;

    private void ShowDeferredToast()
    {
        if (_toastAfterDisplay is not { } text) return;
        _toastAfterDisplay = null;
        ShowToast(text);
    }

    /// <param name="seconds">How long it stays; 0 or less = until another toast replaces it.</param>
    private void ShowToast(string text, double seconds = 2.4)
    {
        _toastPanel.Show(text, null, _window.ContentView!.Bounds);
        _toastTimer?.Invalidate();
        _toastTimer = null;
        if (seconds <= 0) return;
        _toastTimer = NSTimer.CreateScheduledTimer(TimeSpan.FromSeconds(seconds), _ => _toastPanel.Hidden = true);
    }

    private void ToggleHelp()
    {
        if (_helpPanel.Hidden) _helpPanel.Show(_helpText, null, _window.ContentView!.Bounds);
        else _helpPanel.Hidden = true;
    }

    /// <summary>Refreshes the info/EXIF overlay (top-left) from current state - called after every slide change,
    /// zoom/pan/rotate/flip, and the I/Shift+I/P keys that control what it shows.</summary>
    private void UpdateInfo()
    {
        UpdateUpscaleIndicator();
        // The file info and the EXIF data are separate switches that share one panel.
        if (!_overlay.ShowsAny) { _infoPanel.Hidden = true; return; }

        string? info = _overlay.ShowsInfo
            ? DisplayText.SlideshowInfo(_state, _settings.SlideshowShowPath, _current?.Info,
                _imageView.Viewport.Scale, _imageView.Orientation) + BeatDebugText() + UpscaleDebugText()
            : null;
        _infoPanel.Show(info, ExifOverlayText(), _window.ContentView!.Bounds);
    }

    /// <summary>Formats the cached <see cref="_currentExif"/> exactly as <see cref="DisplayText.ExifOverlay"/>
    /// would from the file, without its file read.</summary>
    private string? ExifOverlayText()
    {
        if (!_overlay.ShowsExif || _state.CurrentFile == null) return null;
        string text = _currentExif?.ToDisplayString(_overlay.MoreExif) ?? "";
        return text.Length > 0 ? text : "(no EXIF data)";
    }

    private async Task DisplayCurrentAsync()
    {
        int version = ++_displayVersion;
        _timer?.Invalidate();
        _timer = null;
        StopGif();
        string? path = _state.CurrentFile;
        if (path != null) LastShownPath = path;
        _waitingForUpscale = false;

        if (path == null)
        {
            _current = null;
            _currentExif = null;
            _showingUpscale = false;
            _imageView.Clear();
            _window.Title = "Emberlight";
            _messagePanel.Show(DisplayText.PastEnd(_state.Files.Count), null, _window.ContentView!.Bounds);
            UpdateInfo();
            ShowDeferredToast();
            return;
        }

        _window.Title = DisplayText.SlideshowTitle(path);

        LoadedImage? loaded;
        if (_preloadCache.TryGet(path, out var cached) && cached.Info.MatchesFile(path))
        {
            loaded = cached;
            _currentExif = await Task.Run(() => ExifReader.Read(path));
        }
        else
        {
            int decodeTarget = DecodePolicy.SlideDecodeTarget(_settings.SlideshowActualSize, _window.Frame.Width, _window.Frame.Height);
            ExifData? exif;
            (loaded, exif) = await Task.Run(() => (LoadTimed(path, decodeTarget), ExifReader.Read(path)));
            _currentExif = exif;
            if (loaded != null) _preloadCache.Set(path, loaded);
        }
        if (version != _displayVersion) return;
        ShowDeferredToast();

        _current = loaded;
        if (loaded == null)
        {
            _showingUpscale = false;
            _imageView.Clear();
            _messagePanel.Show(DisplayText.CouldNotOpen(path), null, _window.ContentView!.Bounds);
            UpdateInfo();
            RestartTimer();
            Preload();
            return;
        }

        _state.TryGetViewState(path, out var saved);
        var orientation = saved?.Orientation ?? DefaultOrientation();

        // AI upscale (only for a still picture smaller than the display): use the cached one from the start if there is one;
        // in WaitForIt mode hold the slide back for it; otherwise show the ordinary picture now and fade to the upscale later.
        var bitmap = loaded.Bitmap;
        bool upscalePending = false;
        long upscaleStart = Environment.TickCount64;
        if (WantsUpscale(path, loaded.Info, orientation))
        {
            var mac = AppDelegate.MacSettings;
            var svc = UpscaleService.Shared;
            string? file = svc.TryGetCached(path);
            string how = file != null ? "cached" : "";
            if (file == null) { _waitingForUpscale = true; UpdateUpscaleIndicator(); }   // in WaitForIt mode the previous slide stays up meanwhile
            if (file == null && mac.UpscaleMode == UpscaleMode.WaitForIt)
            {
                file = await WaitForUpscaleAsync(path, mac.UpscaleWaitMs);
                if (version != _displayVersion) return;
                how = file != null ? $"waited {Environment.TickCount64 - upscaleStart} ms" : "";
            }
            if (file != null)
            {
                var up = await Task.Run(() => UpscaleCache.Read(file));
                if (version != _displayVersion) return;
                if (up != null) { bitmap = up; _upscaleState = $"shown ({how})"; }
            }
            if (bitmap == loaded.Bitmap) { upscalePending = true; _upscaleState = "pending..."; }
        }
        else _upscaleState = UpscaleSkipReason(path, loaded.Info, orientation);

        _messagePanel.Hidden = true;
        _showingUpscale = !ReferenceEquals(bitmap, loaded.Bitmap);
        _waitingForUpscale = upscalePending;
        long shownAt = Stopwatch.GetTimestamp();
        _imageView.SetImage(bitmap, loaded.Info, orientation);
        _imageView.Viewport.ApplyZoomInfo(saved?.Zoom);
        _imageView.Relayout();
        _pace.RecordDisplay(Stopwatch.GetElapsedTime(shownAt));
        if (_settings.SlideshowPlayGifs && loaded.Info.Animation is { } animation)
        {
            _gifPlayer = new GifPlayer(animation, _imageView.SwapBitmap);
            _gifPlayer.Start();
        }
        UpdateInfo();
        RestartTimer();

        if (upscalePending) _ = FadeToUpscaleAsync(path, version, upscaleStart);
        _ = EnsureFullResolutionIfNeededAsync();
        Preload();
    }

    private void StopGif()
    {
        _gifPlayer?.Dispose();
        _gifPlayer = null;
    }

    /// <summary>Decodes the next few slides and the previous one ahead of time (<see cref="SlidePreloadCache.Ahead"/>/
    /// <see cref="SlidePreloadCache.Behind"/>), so advancing feels instant - but not while the user is still
    /// flipping through slides quickly (holding an arrow key, or spinning the wheel), since whatever's decoded
    /// in between gets thrown away unseen. A slide shown less than <see cref="SlidePreload.SettleMilliseconds"/> after the last
    /// navigation (which is every slide of an auto-advancing show, as its small pictures display in a few ms) isn't skipped:
    /// the preload is put off until it has settled, and cancelled if the next navigation comes first. (Until 2026-12-07 it was
    /// skipped outright, so a slideshow only preloaded when a slide took 200 ms or more to appear.)</summary>
    private void Preload()
    {
        _preloadTimer?.Invalidate();
        _preloadTimer = null;
        // Fast mode navigates constantly and its pacing depends on the next slides being ready, so it always preloads
        // (and only ahead).
        long wait = _fast ? 0 : SlidePreload.SettleMilliseconds - (Environment.TickCount64 - _lastNavTicks);
        if (wait > 0)
        {
            // Flipping quickly: queued upscales for slides the user has just left would only delay the one on screen.
            // A single step (or auto-advance) instead moves the look-ahead window now, keeping the jobs still in it, so the queue never empties.
            if (_flipping) DropStaleUpscales(); else PreloadUpscales();
            int version = _displayVersion;
            _preloadTimer = NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(wait + 20), _ =>
            {
                _preloadTimer = null;
                if (!_closed && version == _displayVersion) Preload();
            });
            return;
        }
        int decodeTarget = DecodePolicy.SlideDecodeTarget(_settings.SlideshowActualSize, _window.Frame.Width, _window.Frame.Height);
        _preloadCache.Preload(_state.Files, _state.CurrentIndex, decodeTarget, SlidePreloadCache.Ahead, _fast ? 0 : SlidePreloadCache.Behind, _pace);
        PreloadUpscales();
    }

    // ---- AI upscaling (Imaging/ImageUpscaler.cs, UpscaleService) ------------------------------------------------------

    /// <summary>U: switches AI upscaling on or off (the Slideshow menu's setting) and applies it to the slide on screen:
    /// off puts the ordinary picture back, on fades to the upscale if this slide qualifies. Later slides follow the setting.</summary>
    private void ToggleUpscale()
    {
        var mac = AppDelegate.MacSettings;
        if (!mac.UpscaleEnabled && !UpscaleService.Shared.IsAvailable)
        {
            AppKitFramework.NSBeep();
            ShowToast("AI upscaling isn't installed");
            return;
        }
        SetUpscale(!mac.UpscaleEnabled, toast: true);
    }

    /// <summary>Switches AI upscaling on or off and applies it to the slide on screen (shared by U and fast mode).</summary>
    private void SetUpscale(bool on, bool toast)
    {
        var mac = AppDelegate.MacSettings;
        mac.UpscaleEnabled = on;
        if (mac.UpscaleEnabled)
        {
            UpscaleService.WarmUpIfEnabled();
            if (toast) ShowToast("AI upscaling on");
            if (_current != null && _state.CurrentFile is { } path)
            {
                _state.TryGetViewState(path, out var saved);
                var orientation = saved?.Orientation ?? DefaultOrientation();
                if (WantsUpscale(path, _current.Info, orientation))
                {
                    _upscaleState = "pending...";
                    _waitingForUpscale = true;
                    _ = FadeToUpscaleAsync(path, _displayVersion, Environment.TickCount64);
                }
            }
            PreloadUpscales();
        }
        else
        {
            UpscaleService.Shared.Retain(new HashSet<string>(PathUtil.Comparer));
            if (toast) ShowToast("AI upscaling off");
            if (_current != null) { _imageView.CrossfadeTo(_current.Bitmap, mac.UpscaleFadeMs / 1000.0); _showingUpscale = false; _waitingForUpscale = false; _upscaleState = "off"; }
        }
        UpdateInfo();
    }

    private bool UpscaleActive => AppDelegate.MacSettings.UpscaleEnabled && UpscaleService.Shared.IsAvailable;

    /// <summary>Whether this picture should get an AI upscale. <paramref name="orientation"/> is how it is displayed (rotation
    /// swaps width and height, which changes how much it has to be enlarged).</summary>
    private bool WantsUpscale(string path, ImageInfo info, ImageOrientation orientation)
    {
        if (!UpscaleActive) return false;
        var (ow, oh) = orientation.ApplyToSize(info.PixelWidth, info.PixelHeight);
        var b = _window.ContentView!.Bounds;
        var mac = AppDelegate.MacSettings;
        return UpscalePlan.ShouldUpscale(ow, oh, b.Width, b.Height, _window.BackingScaleFactor,
            _settings.SlideshowScaleUp, _settings.SlideshowActualSize,
            info.Animation != null || ImageFileTypes.IsGif(path), mac.UpscaleMaxMegapixels * 1_000_000, mac.UpscaleMinGain);
    }

    /// <summary>The same decision for a file not yet decoded (reads only its header and EXIF orientation); call off the main
    /// thread. The window measurements are passed in because AppKit objects belong to the main thread.</summary>
    private bool WantsUpscaleFile(string path, double viewWidth, double viewHeight, double backingScale, bool scaleUp, bool actualSize)
    {
        if (ImageFileTypes.IsGif(path)) return false;
        using var source = ImageIOHelpers.OpenSource(path);
        if (source == null || !ImageIOHelpers.TryReadSize(source, out int w, out int h)) return false;
        var orientation = ImageOrientation.FromExif(ExifReader.GetOrientation(path));
        var (ow, oh) = orientation.ApplyToSize(w, h);
        var mac = AppDelegate.MacSettings;
        return UpscalePlan.ShouldUpscale(ow, oh, viewWidth, viewHeight, backingScale, scaleUp, actualSize, false,
            mac.UpscaleMaxMegapixels * 1_000_000, mac.UpscaleMinGain);
    }

    private string UpscaleSkipReason(string path, ImageInfo info, ImageOrientation orientation)
    {
        var mac = AppDelegate.MacSettings;
        if (!mac.UpscaleEnabled) return "off";
        if (!UpscaleService.Shared.IsAvailable) return "N/A (model not installed)";
        var (ow, oh) = orientation.ApplyToSize(info.PixelWidth, info.PixelHeight);
        var b = _window.ContentView!.Bounds;
        var verdict = UpscalePlan.Evaluate(ow, oh, b.Width, b.Height, _window.BackingScaleFactor, _settings.SlideshowScaleUp,
            _settings.SlideshowActualSize, info.Animation != null || ImageFileTypes.IsGif(path), mac.UpscaleMaxMegapixels * 1_000_000, mac.UpscaleMinGain);
        return UpscalePlan.Explain(verdict, mac.UpscaleMinGain, mac.UpscaleMaxMegapixels);
    }

    /// <summary>WaitForIt mode: asks for the upscale at top priority and waits for it, for at most <paramref name="maxMs"/>.
    /// Returns the cache file, or null if it wasn't ready in time (the job carries on; see <see cref="FadeToUpscaleAsync"/>).</summary>
    private static async Task<string?> WaitForUpscaleAsync(string path, int maxMs)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        UpscaleService.Shared.Request(path, 0, f => tcs.TrySetResult(f));
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(maxMs));
        return finished == tcs.Task ? tcs.Task.Result : null;
    }

    /// <summary>The ordinary picture is on screen: gets the upscale made (at top priority) and cross-fades to it when ready,
    /// unless the user has moved on by then.</summary>
    private async Task FadeToUpscaleAsync(string path, int version, long startTicks)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        UpscaleService.Shared.Request(path, 0, f => tcs.TrySetResult(f));
        string? file = await tcs.Task;
        if (version != _displayVersion || !UpscaleActive) return;
        if (file == null) { _waitingForUpscale = false; _upscaleState = "failed" + (UpscaleService.Shared.LastError is { } e ? ": " + e : ""); UpdateInfo(); return; }
        var up = await Task.Run(() => UpscaleCache.Read(file));
        if (up == null || version != _displayVersion) { if (version == _displayVersion) { _waitingForUpscale = false; UpdateUpscaleIndicator(); } return; }
        _imageView.CrossfadeTo(up, AppDelegate.MacSettings.UpscaleFadeMs / 1000.0);
        _showingUpscale = true;
        _waitingForUpscale = false;
        _upscaleState = $"faded in after {Environment.TickCount64 - startTicks} ms";
        UpdateInfo();
    }

    /// <summary>While the user is flipping through slides quickly: drops every queued upscale except the one for the slide on
    /// screen. <see cref="PreloadUpscales"/> queues the look-ahead again once they settle.</summary>
    private void DropStaleUpscales()
    {
        if (!UpscaleActive) return;
        var keep = new HashSet<string>(PathUtil.Comparer);
        if (_state.CurrentFile is { } cur) keep.Add(cur);
        UpscaleService.Shared.Retain(keep);
    }

    /// <summary>The upscale look-ahead's answers for files it has already looked at (path -> wants an upscale), valid for the
    /// view size and settings in <see cref="_wantsSignature"/>; looking at a file means reading its header and EXIF.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _wantsCache = new(PathUtil.Comparer);
    private string _wantsSignature = "";

    /// <summary>How many slides the look-ahead looks at, at most, to find the ones that need an upscale.</summary>
    private const int UpscaleScanLimit = 100;

    /// <summary>Queues upscales for the next <see cref="MacSettings.UpscaleAhead"/> slides that qualify - slides that don't (too big,
    /// nearly display size, animated) are skipped over and don't count - nearest first, so they are cached before they come up.
    /// Everything else queued is dropped.</summary>
    private void PreloadUpscales()
    {
        if (!UpscaleActive) return;
        var mac = AppDelegate.MacSettings;
        int version = _displayVersion;
        var files = _state.Files;
        int current = _state.CurrentIndex;
        string? currentFile = _state.CurrentFile;
        var b = _window.ContentView!.Bounds;
        double bw = b.Width, bh = b.Height, bs = _window.BackingScaleFactor;
        bool scaleUp = _settings.SlideshowScaleUp, actual = _settings.SlideshowActualSize;
        string signature = $"{bw}x{bh}@{bs}|{scaleUp}|{actual}|{mac.UpscaleMinGain}|{mac.UpscaleMaxMegapixels}";
        if (signature != _wantsSignature) { _wantsCache.Clear(); _wantsSignature = signature; }
        int ahead = mac.UpscaleAhead;

        Task.Run(() =>
        {
            var wanted = UpscalePlan.LookAhead(files, current, ahead, UpscaleScanLimit, p =>
                version == _displayVersion && _wantsCache.GetOrAdd(p, f => WantsUpscaleFile(f, bw, bh, bs, scaleUp, actual)));
            if (version != _displayVersion) return;   // the user moved on; the next Preload takes over
            var keep = new HashSet<string>(wanted, PathUtil.Comparer);
            if (currentFile != null) keep.Add(currentFile);
            UpscaleService.Shared.Retain(keep);
            for (int i = 0; i < wanted.Count; i++) UpscaleService.Shared.Request(wanted[i], i + 1);
        });
    }

    private int _infoRefreshQueued;

    /// <summary>The upscale queue or cache changed (any thread): refresh the info overlay, once for a burst of changes, so its
    /// queue and cache numbers aren't stale until the next slide change.</summary>
    private void OnUpscaleChanged()
    {
        if (_closed) return;
        if (Interlocked.Exchange(ref _infoRefreshQueued, 1) != 0) return;
        BeginInvokeOnMainThread(() =>
        {
            _infoRefreshQueued = 0;
            if (_closed) return;
            UpdateUpscaleIndicator();
            if (_overlay.ShowsInfo) UpdateInfo();
        });
    }

    /// <summary>Y: shows or hides the lower-left badge (the setting is saved with the others when the app quits).</summary>
    private void ToggleUpscaleIndicator()
    {
        var mac = AppDelegate.MacSettings;
        mac.UpscaleIndicator = !mac.UpscaleIndicator;
        ShowToast((mac.UpscaleIndicator ? "Upscale indicator on" : "Upscale indicator off") + (mac.UpscaleEnabled ? "" : " (AI upscaling is off, so it isn't shown)"));
        UpdateUpscaleIndicator();
    }

    /// <summary>Updates the lower-left badge: hidden unless AI upscaling is on, its model is installed and the user hasn't hidden it (Y).
    /// The pie is how much of the look-ahead is done: full when nothing is waiting for the upscaler, empty when as many pictures are
    /// waiting (the one being made included) as the look-ahead holds (the slide on screen plus <see cref="MacSettings.UpscaleAhead"/>). The pie's
    /// outer ring is dark red while the slide on screen is still waiting for its own upscale.</summary>
    private void UpdateUpscaleIndicator()
    {
        var mac = AppDelegate.MacSettings;
        bool visible = !_closed && mac.UpscaleIndicator && UpscaleActive && _state.CurrentFile != null;
        _upscaleIndicator.Hidden = !visible;
        if (!visible) return;
        _upscaleIndicator.Set(_showingUpscale, 1 - UpscaleService.Shared.Pending / (double)(mac.UpscaleAhead + 1), _waitingForUpscale);
    }

    /// <summary>Info overlay lines about AI upscaling (shown with the file info, I).</summary>
    private string UpscaleDebugText()
    {
        var mac = AppDelegate.MacSettings;
        if (!mac.UpscaleEnabled) return "";
        string line = $"\n\nUpscale: {_upscaleState}";   // a blank line sets it apart from the file info above
        if (!UpscaleService.Shared.IsAvailable) return line;
        var svc = UpscaleService.Shared;
        string times = svc.TimedJobs == 0
            ? "none yet"
            : $"average {svc.AverageJobMs:0} ms ({svc.AverageTileMs:0} ms/tile) | last {svc.LastJobMs:0} ms ({svc.LastJobMs / Math.Max(svc.LastJobTiles, 1):0} ms/tile, {svc.LastJobTiles} tiles)";
        return line + $"\nUpscaler: {times}\n          done {svc.JobsDone}, failed {svc.JobsFailed}, queued {svc.Pending}   " +
               $"cache {svc.CacheCount} files, {svc.CacheBytes / 1048576.0:0} MB";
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
        if (full == null) return;
        _preloadCache.Set(path, full);
        if (version != _displayVersion) return;
        _current = full;
        _imageView.SwapBitmap(full.Bitmap);
    }

    private void CloseSlideshow()
    {
        // Leave the Space first (the exit handler then closes the window) so the desktop slides back cleanly.
        if (_ownSpace && (_window.StyleMask & NSWindowStyle.FullScreenWindow) != 0)
        {
            _closeAfterExit = true;
            _window.ToggleFullScreen(null);
        }
        else _window.Close();
    }

    private void OnExitedFullScreen()
    {
        if (_closed) return;
        if (_closeAfterExit) { _window.Close(); return; }
        // Back to an ordinary window: AppKit restores the old full-screen-sized frame, so shrink it to something
        // usable and bring the title back.
        _window.TitleVisibility = NSWindowTitleVisibility.Visible;
        var screen = (_window.Screen ?? NSScreen.MainScreen)?.VisibleFrame ?? new CGRect(0, 0, 1024, 768);
        double w = screen.Width * 0.7, h = screen.Height * 0.7;
        _window.SetFrame(new CGRect(screen.X + (screen.Width - w) / 2, screen.Y + (screen.Height - h) / 2, w, h), true);
    }

    /// <summary>Auto-advance holds while the slideshow's window can't be seen (another Space or app in front) and
    /// picks up again when it can; <see cref="RestartTimer"/> does nothing for a slideshow the user paused.</summary>
    private void OnOcclusionChanged()
    {
        if (_closed) return;
        bool visible = (_window.OcclusionState & NSWindowOcclusionState.Visible) != 0;
        if (visible != _awayHold) return;
        _awayHold = !visible;
        if (_awayHold) { _timer?.Invalidate(); _timer = null; }
        else RestartTimer();
    }

    private void OnWillClose()
    {
        _closed = true;
        if (_occlusionObserver != null) NSNotificationCenter.DefaultCenter.RemoveObserver(_occlusionObserver);
        _timer?.Invalidate();
        _toastTimer?.Invalidate();
        _preloadTimer?.Invalidate();
        UpscaleService.Shared.Changed -= OnUpscaleChanged;
        CloseVisualizer();
        _beat?.Dispose();
        _beat = null;
        if (_upscaleBeforeFast) AppDelegate.MacSettings.UpscaleEnabled = true;   // fast mode paused it
        _beatInfoTimer?.Invalidate();
        StopGif();
        if (_presentationOptionsSet) NSApplication.SharedApplication.PresentationOptions = _previousPresentationOptions;
        Closed?.Invoke();
    }

    private static FullScreenWindow CreateWindow(MacSettings mac)
    {
        var frame = NSScreen.MainScreen?.Frame ?? new CGRect(0, 0, 1024, 768);
        return new FullScreenWindow(frame, mac.SlideshowInOwnSpace)
        {
            BackgroundColor = NSColor.Black,
            // In its own Space the window stays at the normal level; otherwise the user's stacking choice applies.
            Level = !mac.SlideshowInOwnSpace && mac.SlideshowStacking == SlideshowStacking.AboveEverything
                ? NSWindowLevel.ScreenSaver : NSWindowLevel.Normal,
        };
    }
}
