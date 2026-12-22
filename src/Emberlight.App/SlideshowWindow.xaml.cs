using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Emberlight.App.Upscaling;
using System.Windows.Threading;
using Emberlight.App.Controls;
using Emberlight.App.Services;
using Emberlight.Core;
using Cmd = Emberlight.Core.SlideshowCommand;

namespace Emberlight.App;

/// <summary>
/// Full-screen (or windowed) slideshow. Port of SlideshowWindow: navigation, shuffle, loop, auto-advance,
/// zoom/rotate/flip, info and EXIF overlays. The navigation rules live in <see cref="SlideshowState"/> and
/// the zoom maths in <see cref="ImageViewport"/>; this class is the keyboard/mouse/timer glue.
/// </summary>
public partial class SlideshowWindow : Window
{
    /// <summary>
    /// The key names for the help screen (H), on a US keyboard. What each line says is <see cref="SlideshowHelp"/>
    /// (Core); keep these in step with <see cref="MapKey"/>. A topic missing here shows "?" on the help screen.
    /// </summary>
    private static readonly Dictionary<SlideshowHelpTopic, string> HelpKeys = new()
    {
        [SlideshowHelpTopic.Next] = "Right  Down  Space",
        [SlideshowHelpTopic.Previous] = "Left  Up  Shift+Space",
        [SlideshowHelpTopic.InOrder] = "Alt+Right  Alt+Left",
        [SlideshowHelpTopic.FirstLast] = "Home  End",
        [SlideshowHelpTopic.Folders] = "Ctrl+Right  Ctrl+Left",
        [SlideshowHelpTopic.Subfolders] = "Ctrl+Down  Ctrl+Up",
        [SlideshowHelpTopic.Pages] = "PageUp  PageDown",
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
        [SlideshowHelpTopic.Upscale] = "U",
        [SlideshowHelpTopic.UpscaleIndicator] = "Y",
        [SlideshowHelpTopic.Help] = "H  ?",
        [SlideshowHelpTopic.Quit] = "Q  Esc  .",
    };

    private const string MouseHelp =
        "Mouse: click = next, double-click = quit, wheel = previous / next,\n" +
        "       Ctrl+wheel = zoom, drag or wheel = pan when zoomed";

    private readonly AppSettings _settings;
    private readonly SlideshowState _state;
    private readonly WheelStepper _wheel = new();      // mouse wheel: one notch = one slide
    private GifPlayer? _gif;                           // the animated GIF on screen, if any
    private readonly DispatcherTimer _timer = new();
    private readonly DispatcherTimer _beatInfoTimer = new();
    private readonly LruCache<string, LoadedImage> _cache = new(5, comparer: PathUtil.Comparer);
    private readonly HashSet<string> _preloading = new(PathUtil.Comparer);
    private readonly object _preloadLock = new();
    private readonly bool _fullScreen;
    private readonly FolderJumper _jumper;           // Ctrl+Right / Ctrl+Left
    private readonly DispatcherTimer _toastTimer = new();

    private bool _closed;

    private LoadedImage? _current;
    private int _displayVersion;
    private long _lastNavTicks;
    private bool _flipping;                     // the last navigation came within SlidePreload.SettleMilliseconds of the one before
    private DispatcherTimer? _settleTimer;      // runs Preload() again once a quick flip has paused

    private void RestartSettleTimer()
    {
        _settleTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SlidePreload.SettleMilliseconds + 50) };
        _settleTimer.Tick -= OnSettled;
        _settleTimer.Tick += OnSettled;
        _settleTimer.Stop();
        _settleTimer.Start();
    }

    private void OnSettled(object? sender, EventArgs e)
    {
        _settleTimer?.Stop();
        if (_closed || _state.IsPastEnd) return;
        _flipping = false;
        Preload();
    }
    private readonly SlideshowOverlay _overlay;

    /// <summary>Raised after Ctrl+Left/Right loaded another folder, so the browser can follow along.</summary>
    public event Action<string>? FolderJumped;

    /// <summary>The slide that was showing when the window closed (so the browser can select it).</summary>
    public string? LastShownPath { get; private set; }

    /// <param name="sortOrder">Used to sort the files of any folder jumped to with Ctrl+Left/Right.</param>
    /// <param name="includeSubfolders">Whether those folders include their own subfolders' images.</param>
    /// <param name="startFolder">The folder the slideshow was started from, if there was one. Ctrl+Left/Right are
    /// relative to it while the slide on screen is inside it, even when its images are in subfolders.</param>
    public SlideshowWindow(AppSettings settings, IReadOnlyList<string> files, int startIndex,
                           SortOrder sortOrder, DirectoryScanner scanner, bool includeSubfolders,
                           string? startFolder, bool fullScreen)
    {
        InitializeComponent();
        _settings = settings;
        _overlay = new SlideshowOverlay(settings);
        _fullScreen = fullScreen;
        _jumper = new FolderJumper(startFolder, scanner, sortOrder, includeSubfolders);
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastPanel.Visibility = Visibility.Collapsed; };

        Background = BrushHelper.FromString(settings.SlideshowBackgroundColor, Brushes.Black);
        Viewer.ImageBackground = BrushHelper.FromString(settings.TransparentImageBackgroundColor, null);
        Viewer.ScaleUp = settings.SlideshowScaleUp;
        Viewer.ActualSize = settings.SlideshowActualSize;
        HelpText.Text = SlideshowHelp.Build(HelpKeys, MouseHelp);

        _state = new SlideshowState
        {
            Loop = settings.SlideshowLoop,
            RerandomizeOnLoop = settings.RerandomizeOnLoop,
        };
        _state.Load(files, startIndex, settings.SlideshowRandom);
        if (settings.SlideshowAutoAdvance) _state.SetAutoAdvance(settings.SlideshowAutoAdvanceSeconds);
        _state.CurrentChanged += () => _ = DisplayCurrentAsync();   // subscribed after Load: the first display happens in Loaded

        _timer.Tick += OnTimerTick;
        _beatInfoTimer.Interval = TimeSpan.FromMilliseconds(250);   // the beat lines in the info overlay change many times a second
        _beatInfoTimer.Tick += (_, _) => { if (_overlay.ShowsInfo) UpdateInfo(); };
        Viewer.Clicked += OnViewerClicked;
        Viewer.UserViewChanged += (_, _) => OnUserChangedView();

        if (fullScreen)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Topmost = true;
            // keep a fullscreen show from covering other apps after alt-tab
            Deactivated += (_, _) => Topmost = false;
            Activated += (_, _) => Topmost = true;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            StartUpscaleSupport();
            _ = DisplayCurrentAsync();
        };
        Closed += (_, _) => { _closed = true; _timer.Stop(); _toastTimer.Stop(); _beatInfoTimer.Stop(); _beat?.Dispose(); _beat = null; _settleTimer?.Stop(); StopGif(); StopUpscaleSupport(); if (_upscaleBeforeFast) _settings.UpscaleEnabled = true; };
    }

    // ============================================================================================
    // Display pipeline
    // ============================================================================================

    private async Task DisplayCurrentAsync()
    {
        int version = ++_displayVersion;
        _timer.Stop();
        try
        {
            _waitingForUpscale = false;
            if (_state.IsPastEnd)
            {
                StopGif();
                Viewer.Clear();
                _current = null;
                _showingUpscale = false;
                UpdateUpscaleIndicator();
                ShowMessage(DisplayText.PastEnd(_state.Files.Count));
                UpdateInfo();
                ShowDeferredToast();
                return;
            }

            string path = _state.CurrentFile!;
            LastShownPath = path;

            if (!_cache.TryGet(path, out var img) || !img.Info.MatchesFile(path))
            {
                int decode = DecodeTarget();
                img = await Task.Run(() => version != _displayVersion ? null : LoadTimed(path, decode, () => version != _displayVersion));
                if (version != _displayVersion) return;     // the user has already moved on
                if (img != null) _cache.Set(path, img);
            }

            // AI upscale (only for a still picture smaller than the display): see SlideshowWindow.Upscale.cs
            BitmapSource? upscaled = null;
            bool upscalePending = false;
            long upscaleStart = Environment.TickCount64;
            if (img != null) (upscaled, upscalePending, upscaleStart) = await PrepareUpscaleAsync(path, img, OrientationFor(path, img), version);
            if (version != _displayVersion) return;

            long shownAt = Stopwatch.GetTimestamp();
            ShowLoaded(path, img, upscaled);
            if (img != null) _pace.RecordDisplay(Stopwatch.GetElapsedTime(shownAt));
            ShowDeferredToast();
            _waitingForUpscale = upscalePending;
            UpdateUpscaleIndicator();
            if (upscalePending) _ = FadeToUpscaleAsync(path, version, upscaleStart);
            EnsureFullResolutionIfNeeded();
            RestartTimer();
            Preload();
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
    }

    /// <summary>Decodes a slide for display and, if it worked, tells <see cref="_pace"/> how long that took.</summary>
    private LoadedImage? LoadTimed(string path, int decode, Func<bool>? cancelled = null)
    {
        long start = Stopwatch.GetTimestamp();
        var img = ImageService.LoadDisplay(path, decode, cancelled, _settings.SlideshowPlayGifs);
        if (img != null) _pace.RecordLoad(Stopwatch.GetElapsedTime(start));
        return img;
    }

    private void StopGif()
    {
        _gif?.Dispose();
        _gif = null;
    }

    /// <summary>How the slide is displayed at first: the orientation the user gave it, else its EXIF one (if the preference is on).</summary>
    private ImageOrientation OrientationFor(string path, LoadedImage img)
    {
        _state.TryGetViewState(path, out var saved);
        return saved?.Orientation ?? (_settings.AutoRotateByOrientationTag ? img.Info.ExifOrientation : ImageOrientation.Identity);
    }

    /// <param name="upscaled">The AI upscale of the picture to show instead of its ordinary bitmap (same picture, twice the pixels), or null.</param>
    private void ShowLoaded(string path, LoadedImage? img, BitmapSource? upscaled = null)
    {
        StopGif();
        _current = img;
        _showingUpscale = upscaled != null;
        _upscaledBitmap = upscaled;
        if (img == null)
        {
            Viewer.Clear();
            ShowMessage(DisplayText.CouldNotOpen(path));
            UpdateInfo();
            return;
        }

        MessageText.Visibility = Visibility.Collapsed;
        _state.TryGetViewState(path, out var saved);
        ImageOrientation orientation = OrientationFor(path, img);
        FitWindowToImage(img, orientation);
        Viewer.SetImage(upscaled ?? img.Bitmap, img.Info.PixelWidth, img.Info.PixelHeight, orientation, saved?.Zoom);
        if (img.Info.Animation is { } animation)
        {
            _gif = new GifPlayer(animation);
            Viewer.ReplaceBitmap(_gif.Bitmap);     // same size as the first frame, so the view stays as it is
            _gif.Start();
        }

        if (!_fullScreen) Title = DisplayText.SlideshowTitle(path);
        UpdateInfo();
    }

    /// <summary>Windowed slideshows can resize themselves to each picture (preference), keeping the window centred.</summary>
    private void FitWindowToImage(LoadedImage img, ImageOrientation orientation)
    {
        if (_fullScreen || !_settings.SlideshowWindowFitToImage || WindowState != WindowState.Normal || !IsLoaded) return;

        var work = SystemParameters.WorkArea;                                    // device-independent units
        var fit = WindowFit.FitToImage(new WindowBounds(Left, Top, ActualWidth, ActualHeight),
            (ActualWidth - Viewer.ActualWidth, ActualHeight - Viewer.ActualHeight), (work.Width, work.Height),
            img.Info.PixelWidth, img.Info.PixelHeight, orientation, VisualTreeHelper.GetDpi(this).DpiScaleX);
        Left = fit.Left;
        Top = fit.Top;
        Width = fit.Width;
        Height = fit.Height;
    }

    /// <summary>
    /// Slides are first decoded at about screen size (fast, light on memory). If the user zooms past what
    /// that bitmap can show sharply, the full-resolution decode replaces it in the background.
    /// </summary>
    private void EnsureFullResolutionIfNeeded()
    {
        var img = _current;
        string? path = _state.CurrentFile;
        if (img == null || img.Info.IsFullResolution || path == null) return;
        if (!DecodePolicy.NeedsFullResolution(img.Bitmap.PixelWidth, img.Bitmap.PixelHeight, img.Info.PixelWidth, img.Info.PixelHeight,
                Viewer.Viewport.Scale)) return;                 // already sharp enough for this zoom level
        _ = LoadFullResolutionAsync(path, _displayVersion);
    }

    private async Task LoadFullResolutionAsync(string path, int version)
    {
        try
        {
            var full = await Task.Run(() => ImageService.LoadDisplay(path, 0, animateGifs: _settings.SlideshowPlayGifs));
            if (full == null) return;
            _cache.Set(path, full);
            if (version != _displayVersion || !string.Equals(_state.CurrentFile, path, PathUtil.Comparison)) return;
            _current = full;
            if (_showingUpscale) return;     // the upscale on screen is better than the decode that replaces a reduced one
            Viewer.ReplaceBitmap(full.Bitmap);
            UpdateInfo();
        }
        catch (Exception)
        {
            // keep showing the lower-resolution version
        }
    }

    private int DecodeTarget()
        => DecodePolicy.SlideDecodeTarget(_settings.SlideshowActualSize, Viewer.Viewport.ViewWidth, Viewer.Viewport.ViewHeight);

    private void Preload()
    {
        // While the user is flipping quickly (e.g. holding down an arrow key), don't burn CPU or the GPU on slides they'll skip: drop the queued
        // upscales and look again once they pause. A single step or an auto-advance moves the look-ahead window and keeps the jobs still in it.
        if (_flipping) { DropStaleUpscales(); RestartSettleTimer(); }
        else PreloadUpscales();
        // Fast mode navigates constantly, and its pacing depends on the next slides being ready, so it always preloads
        // (and only ahead).
        if (!_fast && !SlidePreload.IsSettled(Environment.TickCount64, _lastNavTicks)) return;
        int decode = DecodeTarget();
        foreach (string p in SlidePreload.Candidates(_state.Files, _state.CurrentIndex, behind: _fast ? 0 : 1))
        {
            if (_cache.ContainsKey(p)) continue;
            lock (_preloadLock) { if (!_preloading.Add(p)) continue; }
            Task.Run(() =>
            {
                try
                {
                    var li = LoadTimed(p, decode);
                    if (li != null) _cache.Set(p, li);   // the cache is thread-safe and the bitmap is frozen
                }
                finally
                {
                    lock (_preloadLock) _preloading.Remove(p);
                }
            });
        }
    }


    // ============================================================================================
    // Auto-advance
    // ============================================================================================

    private void RestartTimer()
    {
        _timer.Stop();
        if (!_state.IsTimerActive) return;
        // An animated GIF gets to play through at least once before the slideshow moves on (a preference).
        if (_fast) _state.SetAutoAdvance(_pace.Seconds);     // follow the measured load times (not paused: IsTimerActive)
        _timer.Interval = _state.AutoAdvanceInterval(_settings.SlideshowGifsFinish ? _current?.Info.Animation?.Duration : null);
        _timer.Start();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _timer.Stop();
        if (!_state.IsTimerActive) return;
        // Beat sync: while a beat is being tracked the music drives the slides, so the timer (then only the fallback)
        // just waits another round.
        if (_beat != null && _beat.Snapshot().Locked) { RestartTimer(); return; }
        if (!_state.ContinueAutoAdvance())
        {
            UpdateInfo();               // reached the end: the timer is off now
            return;
        }
        Navigate(() => _state.Jump(1));
    }

    // ============================================================================================
    // Beat sync (B): slides change to the music playing on this PC. The Core timer state stays "active" with the
    // fallback interval as its seconds, which keeps Space-to-pause and the end of the show working; the timer is
    // then only the fallback for when no beat is being tracked.
    // ============================================================================================

    private BeatEngine? _beat;
    private double _intervalBeforeBeat;

    private void ToggleBeatSync()
    {
        if (_beat != null)
        {
            StopBeatSync(restoreInterval: true);
            ShowToast("Beat sync off");
            return;
        }
        if (_state.Files.Count == 0) { SystemSounds.Beep.Play(); return; }
        StopFastMode(restoreInterval: true);

        var engine = BeatEngine.TryStart(() => new WasapiLoopbackSource(), BeatText.OptionsFrom(_settings), out string? error);
        if (engine == null)
        {
            ShowToast("Beat sync unavailable: " + error, 6);
            return;
        }
        _beat = engine;
        _beat.AdvanceDue += () => Dispatcher.BeginInvoke(OnBeat);
        _intervalBeforeBeat = _state.AutoAdvanceSeconds;
        _state.SetAutoAdvance(_settings.BeatFallbackSeconds);
        _beatInfoTimer.Start();
        ShowToast("Beat sync on (I shows the details)");
        RestartTimer();
        UpdateInfo();
    }

    /// <param name="restoreInterval">Go back to the interval that was running before beat sync (B again). False when a
    /// timer key is replacing it anyway.</param>
    private void StopBeatSync(bool restoreInterval)
    {
        if (_beat == null) return;
        CloseVisualizer();
        _beat.Dispose();
        _beat = null;
        _beatInfoTimer.Stop();
        if (restoreInterval) _state.SetAutoAdvance(_intervalBeforeBeat);
        RestartTimer();
        UpdateInfo();
    }

    private BeatVisualizerWindow? _visualizer;

    /// <summary>N: a floating window with the tempo graph, for tuning. Needs beat sync on, since that is what produces the data.</summary>
    private void ToggleVisualizer()
    {
        if (_visualizer != null) { CloseVisualizer(); return; }
        if (_beat == null) { ShowToast("Turn beat sync on first (B)"); return; }
        var beat = _beat;
        _visualizer = new BeatVisualizerWindow(this, () => beat.Diagnostics());
        _visualizer.Closed += (_, _) => { if (_visualizer?.IsLoaded != true) _visualizer = null; };
        _visualizer.Start();
    }

    private void CloseVisualizer()
    {
        var v = _visualizer;
        _visualizer = null;
        v?.Stop();
    }

    /// <summary>A beat advance is due (on the UI thread). Ignored while paused, closed, or past the end.</summary>
    private void OnBeat()
    {
        if (_closed || _beat == null || !_state.IsTimerActive || _state.IsPastEnd) return;
        if (!_state.ContinueAutoAdvance()) { UpdateInfo(); return; }
        Navigate(() => _state.Jump(1));
    }

    // ============================================================================================
    // Fast as possible (`): the auto-advance interval follows how long slides take to decode and show (SlidePace),
    // so they come at the fastest even rate this computer sustains. Like beat sync it uses the Core timer state with
    // a changing interval (kept up to date by RestartTimer), so Space-to-pause and the end of the show still work.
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
        if (_state.Files.Count == 0) { SystemSounds.Beep.Play(); return; }
        StopBeatSync(restoreInterval: true);
        _intervalBeforeFast = _state.AutoAdvanceSeconds;
        _fast = true;
        _upscaleBeforeFast = _settings.UpscaleEnabled;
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
            if (!_settings.UpscaleEnabled) SetUpscale(true, toast: false);   // only if it is still off (U may have turned it on meanwhile)
        }
        if (restoreInterval) _state.SetAutoAdvance(_intervalBeforeFast);
        RestartTimer();
        UpdateInfo();
    }

    private void SetAutoAdvance(double seconds)
    {
        StopFastMode(restoreInterval: false);
        StopBeatSync(restoreInterval: false);
        _state.SetAutoAdvance(seconds);
        RestartTimer();
        UpdateInfo();
    }

    // ============================================================================================
    // Navigation helpers
    // ============================================================================================

    /// <summary>Runs a move (null = it didn't move, e.g. Space paused), with a beep when blocked or the loop indicator.</summary>
    private JumpResult? Navigate(Func<JumpResult?> move)
    {
        // before moving: a cached slide is displayed (and preloads) synchronously. "Flipping" = this move follows the previous one closely.
        long now = Environment.TickCount64;
        _flipping = !SlidePreload.IsSettled(now, _lastNavTicks);
        _lastNavTicks = now;
        var result = move();
        if (result == JumpResult.Blocked) SystemSounds.Beep.Play();
        else if (result == JumpResult.Looped) ShowLoopIndicator();
        // SlideshowState raises CurrentChanged, which triggers the display
        return result;
    }

    private void ShowLoopIndicator()
    {
        if (_settings.SuppressLoopIndicator) return;
        LoopIndicator.BeginAnimation(OpacityProperty, new DoubleAnimation(0.85, 0, TimeSpan.FromMilliseconds(1100)));
    }

    private void OnViewerClicked(object? sender, int clickCount)
    {
        if (clickCount == 1) Navigate(() => _state.Jump(1));
        else if (clickCount == 2) Close();
    }

    // ============================================================================================
    // Keyboard
    // ============================================================================================

    /// <summary>
    /// Wheel up = previous slide, wheel down = next. The viewer sees the wheel first and keeps it for Ctrl+wheel
    /// zoom and for panning a zoomed-in picture; only what it leaves unhandled changes the slide.
    /// </summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Handled) return;
        int steps = _wheel.Add(e.Delta);
        if (steps != 0) Navigate(() => _state.Jump(steps));
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        if (HandleKey(e)) e.Handled = true;
    }

    private bool HandleKey(KeyEventArgs e)
    {
        var input = MapKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        if (input.Command == Cmd.None) return false;
        // After the last slide was deleted/finished, only some commands do anything (as in the original).
        if (_state.IsPastEnd)
        {
            switch (SlideshowCommands.WhenPastEnd(input.Command))
            {
                case PastEndRule.Ignore: return false;
                case PastEndRule.Swallow: return true;
            }
        }
        Execute(input);
        return true;
    }

    /// <summary>The slideshow's keys (US layout; see <see cref="HelpKeys"/>). None for keys it doesn't use.</summary>
    private SlideshowInput MapKey(Key key, ModifierKeys mods)
    {
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool alt = (mods & ModifierKeys.Alt) != 0;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        if (ctrl)                                                // leave other Ctrl shortcuts alone
        {
            if (alt || shift) return default;
            return key switch
            {
                Key.Right => new(Cmd.NextFolder),
                Key.Left => new(Cmd.PreviousFolder),
                Key.Down => new(Cmd.NextSubfolder),
                Key.Up => new(Cmd.PreviousSubfolder),
                _ => default,
            };
        }

        // ---- digits: auto-advance timer / keypad panning ---------------------------------------
        int digit = key switch
        {
            >= Key.D0 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
            _ => -1,
        };
        if (digit >= 0)
        {
            bool keypad = key >= Key.NumPad0 && key <= Key.NumPad9;
            if (keypad && digit != 0 && Viewer.Viewport.CanPan) return new(Cmd.KeypadPan, digit);
            if (digit == 0) return new(Cmd.SetAutoAdvance, 0);
            if (shift && key == Key.D1) return new(Cmd.SetAutoAdvance, 0.5);   // '!'
            if (shift && key == Key.D2) return new(Cmd.SetAutoAdvance, 1.5);   // '@'
            if (shift && key == Key.D8) return new(Cmd.ResetView);             // '*'
            if (shift) return default;
            return new(Cmd.StartAutoAdvance, digit);
        }

        return key switch
        {
            Key.Escape or Key.Q or Key.OemPeriod or Key.Decimal => new(Cmd.Quit),   // '.' and keypad '.'
            Key.S => new(Cmd.ToggleRandom),
            Key.D => new(Cmd.Reshuffle),
            Key.B => new(Cmd.ToggleBeatSync),
            Key.N => new(Cmd.ToggleBeatVisualizer),
            Key.OemTilde => shift ? default : new(Cmd.ToggleFastMode),   // ` (US layout; shifted is ~)
            Key.U => new(Cmd.ToggleUpscale),
            Key.Y => new(Cmd.ToggleUpscaleIndicator),
            Key.Space => shift ? new(Cmd.Previous) : new(Cmd.PauseOrNext, InOrder: alt),
            Key.Right or Key.Down => new(Cmd.Next, InOrder: alt),
            Key.Left or Key.Up => new(Cmd.Previous, InOrder: alt),
            Key.Home => new(Cmd.First),
            Key.End => new(Cmd.Last),
            Key.PageUp => new(Cmd.BackPage),
            Key.PageDown => new(Cmd.ForwardPage),
            Key.OemPlus => shift ? new(Cmd.ZoomIn) : new(Cmd.ActualSize),       // '=' unshifted, '+' shifted (US layout)
            Key.Add => new(Cmd.ZoomIn),
            Key.OemMinus or Key.Subtract => new(Cmd.ZoomOut),
            Key.Multiply => new(Cmd.ResetView),
            Key.L => new(Cmd.RotateLeft),
            Key.R => new(Cmd.RotateRight),
            Key.F => new(Cmd.Flip),
            Key.I => shift ? new(Cmd.MoreExif) : new(Cmd.ToggleInfo),
            Key.E => new(Cmd.ToggleExif),
            Key.P => new(Cmd.TogglePath),
            Key.H or Key.OemQuestion => new(Cmd.Help),
            Key.Delete => new(Cmd.Delete),
            _ => default,
        };
    }

    private void Execute(SlideshowInput input)
    {
        switch (input.Command)
        {
            case Cmd.Quit: Close(); break;
            case Cmd.ToggleRandom: ToggleRandom(); break;
            case Cmd.Reshuffle: Reshuffle(); break;
            case Cmd.ToggleBeatSync: ToggleBeatSync(); break;
            case Cmd.ToggleBeatVisualizer: ToggleVisualizer(); break;
            case Cmd.ToggleFastMode: ToggleFastMode(); break;
            case Cmd.ToggleUpscale: ToggleUpscale(); break;
            case Cmd.ToggleUpscaleIndicator: ToggleUpscaleIndicator(); break;

            case Cmd.Next: Navigate(() => _state.Jump(1, input.InOrder)); break;
            case Cmd.Previous: Navigate(() => _state.Jump(-1, input.InOrder)); break;
            case Cmd.PauseOrNext:
                if (Navigate(() => _state.PauseOrNext(input.InOrder)) == null) { RestartTimer(); UpdateInfo(); }   // paused
                break;
            case Cmd.First: Navigate(() => _state.JumpToFirst()); break;
            case Cmd.Last: Navigate(() => _state.JumpToLast()); break;
            case Cmd.BackPage: Navigate(() => _state.Jump(-SlideshowCommands.PageSize)); break;
            case Cmd.ForwardPage: Navigate(() => _state.Jump(SlideshowCommands.PageSize)); break;
            case Cmd.NextFolder: _ = JumpToSiblingFolderAsync(+1); break;
            case Cmd.PreviousFolder: _ = JumpToSiblingFolderAsync(-1); break;
            case Cmd.NextSubfolder: JumpToSubfolder(+1); break;
            case Cmd.PreviousSubfolder: JumpToSubfolder(-1); break;

            case Cmd.StartAutoAdvance:
                StopFastMode(restoreInterval: false);
                StopBeatSync(restoreInterval: false);   // a timer key means "use the timer", whatever it set
                Navigate(() => _state.StartAutoAdvance(input.Value));
                RestartTimer();
                UpdateInfo();
                break;
            case Cmd.SetAutoAdvance: SetAutoAdvance(input.Value); break;
            case Cmd.KeypadPan: KeypadPan((int)input.Value); break;

            case Cmd.ZoomIn: ZoomCommand(Viewer.ZoomIn); break;
            case Cmd.ZoomOut: ZoomCommand(Viewer.ZoomOut); break;
            case Cmd.ActualSize: ActualSizeCommand(); break;
            case Cmd.ResetView: ResetCurrentView(); break;
            case Cmd.RotateLeft: RotateCommand(-90); break;
            case Cmd.RotateRight: RotateCommand(+90); break;
            case Cmd.Flip: FlipCommand(); break;

            case Cmd.ToggleInfo: _overlay.ToggleInfo(); UpdateInfo(); break;
            case Cmd.ToggleExif: _overlay.ToggleExif(); UpdateInfo(); break;
            case Cmd.MoreExif: _overlay.ToggleMoreExif(); UpdateInfo(); break;
            case Cmd.TogglePath: _overlay.TogglePath(); UpdateInfo(); break;
            case Cmd.Help:
                HelpPanel.Visibility = HelpPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                break;
            case Cmd.Delete: DeleteCurrent(); break;
        }
    }

    private void KeypadPan(int digit)
    {
        if (ViewerInput.KeypadPan(digit, Viewer.Viewport.ViewWidth, Viewer.Viewport.ViewHeight) is not { } pan)
        {
            SystemSounds.Beep.Play();   // 5, as in the original
            return;
        }
        Viewer.PanBy(pan.Dx, pan.Dy);
        SaveViewState();
    }

    // ============================================================================================
    // Zoom / rotate / flip (remembered per slide)
    // ============================================================================================

    private void ZoomCommand(Func<bool> zoom)
    {
        if (_current == null) { SystemSounds.Beep.Play(); return; }
        if (!zoom()) SystemSounds.Beep.Play();
        OnUserChangedView();
    }

    private void ActualSizeCommand()
    {
        if (_current == null) { SystemSounds.Beep.Play(); return; }
        Viewer.ZoomActualSize();
        OnUserChangedView();
    }

    private void OnUserChangedView()
    {
        SaveViewState();
        EnsureFullResolutionIfNeeded();
        UpdateInfo();
    }

    private void SaveViewState()
    {
        if (_state.CurrentFile is not { } path) return;
        var vs = _state.GetViewState(path);
        vs.Orientation = Viewer.Orientation;
        vs.Zoom = Viewer.Viewport.GetZoomInfo();
    }

    private void RotateCommand(int degreesCw)
    {
        if (_current == null) { SystemSounds.Beep.Play(); return; }
        Viewer.Orientation = Viewer.Orientation.RotatedBy(degreesCw);
        SaveViewState();
        UpdateInfo();
    }

    private void FlipCommand()
    {
        if (_current == null) { SystemSounds.Beep.Play(); return; }
        Viewer.Orientation = Viewer.Orientation.FlippedDisplay();
        SaveViewState();
        UpdateInfo();
    }

    private void ResetCurrentView()
    {
        if (_state.CurrentFile is not { } path || _current == null) return;
        _state.ResetViewState(path);
        ShowLoaded(path, _current, _showingUpscale ? _upscaledBitmap : null);     // back to the EXIF orientation, fit-to-window
    }

    // ============================================================================================
    // Info overlays
    // ============================================================================================

    private void UpdateInfo()
    {
        // The file info and the EXIF data are separate switches that share one panel.
        InfoPanel.Visibility = _overlay.ShowsAny ? Visibility.Visible : Visibility.Collapsed;
        if (!_overlay.ShowsAny) return;

        InfoText.Visibility = _overlay.ShowsInfo ? Visibility.Visible : Visibility.Collapsed;
        if (_overlay.ShowsInfo)
            InfoText.Text = DisplayText.SlideshowInfo(_state, _settings.SlideshowShowPath, _current?.Info, Viewer.Viewport.Scale, Viewer.Orientation)
                + (_beat != null && _settings.BeatShowDebug ? BeatText.DebugLines(_beat.Snapshot(), _settings) : "")
                + UpscaleInfoText();
        if (_overlay.ShowsExif && _state.CurrentFile is { } path)
        {
            ExifText.Text = DisplayText.ExifOverlay(path, _overlay.MoreExif);
            ExifText.Margin = _overlay.ShowsInfo ? new Thickness(0, 8, 0, 0) : new Thickness(0);
            ExifText.Visibility = Visibility.Visible;
        }
        else
        {
            ExifText.Visibility = Visibility.Collapsed;
            if (!_overlay.ShowsInfo) InfoPanel.Visibility = Visibility.Collapsed;   // EXIF on, but no slide to read it from
        }
    }

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessageText.Visibility = Visibility.Visible;
    }

    // ============================================================================================
    // Next / previous folder (Ctrl+Right / Ctrl+Left)
    // ============================================================================================

    /// <summary>
    /// Ctrl+Right / Ctrl+Left: loads the next or previous folder with images (<see cref="FolderJumper"/> decides which,
    /// and what to say). Key repeat while a folder is still loading is ignored.
    /// </summary>
    private async Task JumpToSiblingFolderAsync(int direction)
    {
        if (_closed) return;
        var result = await _jumper.JumpAsync(direction, _state.CurrentFile ?? LastShownPath, text => ShowToast(text, 0));   // stays up until the search is done and the new slide is on screen
        if (_closed || result.Outcome == FolderJumpOutcome.Busy) return;
        if (result.ShouldBeep) SystemSounds.Beep.Play();
        if (result.Target is { } target)
        {
            // Keep a shuffled slideshow shuffled; the new folder starts on its first image and is then shuffled.
            // The "Next folder..." toast stays up until that slide is on screen; the result message replaces it then.
            _toastAfterDisplay = result.Message;
            _state.Load(target.Files, 0, _state.RandomMode);     // raises CurrentChanged -> shows the first slide
            FolderJumped?.Invoke(target.Path);
        }
        else if (result.Message is { } message) ShowToast(message);
        else { _toastTimer.Stop(); ToastPanel.Visibility = Visibility.Collapsed; }
    }

    /// <summary>Ctrl+Down / Ctrl+Up: the first slide of the next or previous subfolder among the slides on show
    /// (<see cref="SubfolderJumper"/> decides which, and what to say).</summary>
    private void JumpToSubfolder(int direction)
    {
        var result = _state.JumpSubfolder(direction);   // raises CurrentChanged -> shows the slide
        if (result.ShouldBeep) SystemSounds.Beep.Play();
        ShowToast(result.Message);
    }

    /// <summary>
    /// 'S': toggles random order for the running slideshow. The slide on screen never changes. Turning it off
    /// carries on in sort order from this slide; turning it on keeps this slide first and reshuffles the rest.
    /// (Only this slideshow is affected; the "Random" checkbox in the browser is left alone.)
    /// </summary>
    private void ToggleRandom()
    {
        if (_state.Files.Count == 0) { SystemSounds.Beep.Play(); return; }
        bool on = !_state.RandomMode;
        _state.SetRandom(on);
        ShowToast(DisplayText.RandomToggled(on));
        UpdateInfo();
    }

    /// <summary>'D': shuffles again (the slide on screen stays first) in random order; with random order off, jumps to
    /// a random slide and carries on in sort order. Like 'S', it affects only this slideshow.</summary>
    private void Reshuffle()
    {
        if (_state.Files.Count == 0) { SystemSounds.Beep.Play(); return; }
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
        ToastText.Text = text;
        ToastPanel.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        if (seconds <= 0) return;
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
    }

    // ============================================================================================
    // Delete
    // ============================================================================================

    private void DeleteCurrent()
    {
        if (_state.CurrentFile is not { } path) return;
        if (ArchivePath.IsInArchive(path))
        {
            ShowToast(DisplayText.ArchiveReadOnly);
            return;
        }
        // Hold auto-advance while asking, so the slide being asked about stays on screen.
        _timer.Stop();
        var result = FileDeletion.Run([path], RecycleBin.Instance, (text, permanent) => MessageBox.Show(this, text, "Emberlight",
            MessageBoxButton.YesNo, permanent ? MessageBoxImage.Warning : MessageBoxImage.Question,
            permanent ? MessageBoxResult.No : MessageBoxResult.Yes) == MessageBoxResult.Yes);
        if (result == null || result.Deleted.Count == 0)
        {
            if (result is { Failed: > 0 }) ShowMessage(DisplayText.RecycleFailed(result.FirstError));
            RestartTimer();
            return;
        }
        _cache.Remove(path);
        _state.RemoveFile(path);    // raises CurrentChanged if that was the slide on screen
    }
}
