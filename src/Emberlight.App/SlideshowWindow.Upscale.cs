using System.Collections.Concurrent;
using System.Diagnostics;
using System.Media;
using System.Windows;
using System.Windows.Media.Imaging;
using Emberlight.App.Services;
using Emberlight.App.Upscaling;
using Emberlight.Core;

namespace Emberlight.App;

// AI upscaling of small slides (Real-ESRGAN x2 through DirectML; the design is the Mac version's, see Core's UpscalePlan).
// A picture the slideshow would enlarge a lot is upscaled in the background; the ordinary picture is shown at once and cross-faded to
// the upscale when it is ready (or, in "wait" mode, the slide is held back for it for a short while). The next few slides are upscaled
// ahead of time into a temporary disk cache. U switches it on or off, Y the lower-left indicator.
public partial class SlideshowWindow
{
    private UpscaleService? _upscaleService;
    private bool _upscaleSubscribed;
    /// <summary>Whether the picture on screen is the AI upscale (not the ordinary one, nor a pending one).</summary>
    private bool _showingUpscale;
    /// <summary>The slide on screen should get an upscale that isn't there yet (it is being made, or queued): the indicator's ring turns red.</summary>
    private bool _waitingForUpscale;
    /// <summary>The upscale of the slide on screen, once it has been shown (so Reset view can show it again).</summary>
    private BitmapSource? _upscaledBitmap;
    /// <summary>What happened with upscaling for the slide on screen, for the info overlay.</summary>
    private string _upscaleState = "";
    private int _infoRefreshQueued;

    /// <summary>How many slides the look-ahead looks at, at most, to find the ones that need an upscale.</summary>
    private const int UpscaleScanLimit = 100;

    /// <summary>The look-ahead's answers for files it has already looked at (path -> wants an upscale), valid for the view size and
    /// settings in <see cref="_wantsSignature"/>; looking at a file means reading its header and EXIF.</summary>
    private readonly ConcurrentDictionary<string, bool> _wantsCache = new(PathUtil.Comparer);
    private string _wantsSignature = "";

    private UpscaleService Upscale => _upscaleService ??= UpscaleService.For(_settings);

    private bool UpscaleActive => _settings.UpscaleEnabled && Upscale.IsAvailable;

    /// <summary>Starts listening to the service and loads the models in the background; called when the slideshow opens and when upscaling is switched on.</summary>
    private void StartUpscaleSupport()
    {
        if (!_settings.UpscaleEnabled || !Upscale.IsAvailable) return;
        if (!_upscaleSubscribed)
        {
            Upscale.Changed += OnUpscaleChanged; _upscaleSubscribed = true;
            Activated += (_, _) => _upscaleService?.SetForeground(this);   // the active slideshow's upscales go first
            if (IsActive) Upscale.SetForeground(this);
        }
        Upscale.WarmUpIfEnabled();
    }

    private void StopUpscaleSupport()
    {
        if (_upscaleService == null) return;
        if (_upscaleSubscribed) { _upscaleService.Changed -= OnUpscaleChanged; _upscaleSubscribed = false; }
        _upscaleService.Retain(this, new HashSet<string>(PathUtil.Comparer));   // nothing queued is wanted any more
    }

    /// <summary>Whether this picture should get an AI upscale. <paramref name="orientation"/> is how it is displayed (rotation swaps width and
    /// height, which changes how much it has to be enlarged).</summary>
    private bool WantsUpscale(string path, ImageInfo info, ImageOrientation orientation)
    {
        if (!UpscaleActive) return false;
        var (ow, oh) = orientation.ApplyToSize(info.PixelWidth, info.PixelHeight);
        var vp = Viewer.Viewport;
        return UpscalePlan.ShouldUpscale(ow, oh, vp.ViewWidth, vp.ViewHeight, 1, _settings.SlideshowScaleUp, _settings.SlideshowActualSize,
            info.Animation != null || ImageFileTypes.IsGif(path), _settings.UpscaleMaxMegapixels * 1_000_000, _settings.UpscaleMinGain);
    }

    /// <summary>The same decision for a file not yet decoded (reads only its header and EXIF orientation); call off the UI thread. The view
    /// measurements are passed in because the viewer belongs to the UI thread.</summary>
    private bool WantsUpscaleFile(string path, double viewWidth, double viewHeight, bool scaleUp, bool actualSize)
    {
        if (ImageFileTypes.IsGif(path) || !ImageService.TryReadSize(path, out int w, out int h)) return false;
        var orientation = _settings.AutoRotateByOrientationTag ? ImageOrientation.FromExif(ExifReader.GetOrientation(path)) : ImageOrientation.Identity;
        var (ow, oh) = orientation.ApplyToSize(w, h);
        return UpscalePlan.ShouldUpscale(ow, oh, viewWidth, viewHeight, 1, scaleUp, actualSize, false,
            _settings.UpscaleMaxMegapixels * 1_000_000, _settings.UpscaleMinGain);
    }

    private string UpscaleSkipReason(string path, ImageInfo info, ImageOrientation orientation)
    {
        if (!_settings.UpscaleEnabled) return "off";
        if (!Upscale.IsAvailable) return "N/A (model not installed)";
        var (ow, oh) = orientation.ApplyToSize(info.PixelWidth, info.PixelHeight);
        var vp = Viewer.Viewport;
        var verdict = UpscalePlan.Evaluate(ow, oh, vp.ViewWidth, vp.ViewHeight, 1, _settings.SlideshowScaleUp, _settings.SlideshowActualSize,
            info.Animation != null || ImageFileTypes.IsGif(path), _settings.UpscaleMaxMegapixels * 1_000_000, _settings.UpscaleMinGain);
        return UpscalePlan.Explain(verdict, _settings.UpscaleMinGain, _settings.UpscaleMaxMegapixels);
    }

    /// <summary>Decides what to show first for a slide that has just been decoded: the cached upscale if there is one, in wait mode the upscale
    /// once it is made (up to the preference's limit), otherwise the ordinary picture with <c>pending</c> set (the upscale is then faded in by
    /// <see cref="FadeToUpscaleAsync"/>). <c>bitmap</c> is null for the ordinary picture.</summary>
    private async Task<(BitmapSource? Bitmap, bool Pending, long Start)> PrepareUpscaleAsync(string path, LoadedImage img, ImageOrientation orientation, int version)
    {
        long start = Environment.TickCount64;
        if (!WantsUpscale(path, img.Info, orientation))
        {
            _upscaleState = UpscaleSkipReason(path, img.Info, orientation);
            return (null, false, start);
        }
        var svc = Upscale;
        string? file = svc.TryGetCached(path);
        string how = file != null ? "cached" : "";
        if (file == null) { _waitingForUpscale = true; UpdateUpscaleIndicator(); }   // in wait mode the previous slide stays up meanwhile
        if (file == null && _settings.UpscaleMode == UpscaleMode.WaitForIt)
        {
            file = await WaitForUpscaleAsync(path, _settings.UpscaleWaitMs);
            if (version != _displayVersion) return (null, false, start);
            how = file != null ? $"waited {Environment.TickCount64 - start} ms" : "";
        }
        if (file != null)
        {
            var up = await Task.Run(() => UpscaleCache.Read(file));
            if (version != _displayVersion) return (null, false, start);
            if (up != null) { _upscaleState = $"shown ({how})"; return (up, false, start); }
        }
        _upscaleState = "pending...";
        return (null, true, start);
    }

    /// <summary>Wait mode: asks for the upscale at top priority and waits for it, for at most <paramref name="maxMs"/>. Returns the cache file, or null
    /// if it wasn't ready in time (the job carries on; see <see cref="FadeToUpscaleAsync"/>).</summary>
    private async Task<string?> WaitForUpscaleAsync(string path, int maxMs)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Upscale.Request(this, path, 0, f => tcs.TrySetResult(f));
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(maxMs));
        return finished == tcs.Task ? tcs.Task.Result : null;
    }

    /// <summary>The ordinary picture is on screen: gets the upscale made (at top priority) and cross-fades to it when ready, unless the user has
    /// moved on by then.</summary>
    private async Task FadeToUpscaleAsync(string path, int version, long startTicks)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Upscale.Request(this, path, 0, f => tcs.TrySetResult(f));
        string? file = await tcs.Task;
        if (_closed || version != _displayVersion || !UpscaleActive) return;
        if (file == null)
        {
            _waitingForUpscale = false;
            _upscaleState = "failed" + (Upscale.LastError is { } e ? ": " + e : "");
            UpdateUpscaleIndicator();
            UpdateInfo();
            return;
        }
        var up = await Task.Run(() => UpscaleCache.Read(file));
        if (_closed || version != _displayVersion) return;
        if (up == null) { _waitingForUpscale = false; UpdateUpscaleIndicator(); return; }
        Viewer.CrossfadeTo(up, _settings.UpscaleFadeMs / 1000.0);
        _upscaledBitmap = up;
        _showingUpscale = true;
        _waitingForUpscale = false;
        _upscaleState = $"faded in after {Environment.TickCount64 - startTicks} ms";
        UpdateUpscaleIndicator();
        UpdateInfo();
    }

    /// <summary>While the user is flipping through slides quickly: drops every queued upscale except the one for the slide on screen.
    /// <see cref="PreloadUpscales"/> queues the look-ahead again once they settle.</summary>
    private void DropStaleUpscales()
    {
        if (!UpscaleActive) return;
        var keep = new HashSet<string>(PathUtil.Comparer);
        if (_state.CurrentFile is { } cur) keep.Add(cur);
        Upscale.Retain(this, keep);
    }

    /// <summary>Queues upscales for the next <see cref="AppSettings.UpscaleAhead"/> slides that qualify - slides that don't (too big, nearly
    /// display size, animated) are skipped over and don't count - nearest first, so they are cached before they come up. Everything else queued is dropped.</summary>
    private void PreloadUpscales()
    {
        if (!UpscaleActive) return;
        int version = _displayVersion;
        var files = _state.Files;
        int current = _state.CurrentIndex;
        string? currentFile = _state.CurrentFile;
        double vw = Viewer.Viewport.ViewWidth, vh = Viewer.Viewport.ViewHeight;
        bool scaleUp = _settings.SlideshowScaleUp, actual = _settings.SlideshowActualSize;
        string signature = $"{vw}x{vh}|{scaleUp}|{actual}|{_settings.UpscaleMinGain}|{_settings.UpscaleMaxMegapixels}|{_settings.AutoRotateByOrientationTag}";
        if (signature != _wantsSignature) { _wantsCache.Clear(); _wantsSignature = signature; }
        int ahead = _settings.UpscaleAhead;
        var svc = Upscale;

        Task.Run(() =>
        {
            var wanted = UpscalePlan.LookAhead(files, current, ahead, UpscaleScanLimit, p =>
                version == _displayVersion && _wantsCache.GetOrAdd(p, f => WantsUpscaleFile(f, vw, vh, scaleUp, actual)));
            if (version != _displayVersion) return;   // the user moved on; the next Preload takes over
            var keep = new HashSet<string>(wanted, PathUtil.Comparer);
            if (currentFile != null) keep.Add(currentFile);
            svc.Retain(this, keep);
            for (int i = 0; i < wanted.Count; i++) svc.Request(this, wanted[i], i + 1);
        });
    }

    /// <summary>The upscale queue or cache changed (any thread): refreshes the indicator and the info overlay, once for a burst of changes, so
    /// their numbers aren't stale until the next slide change.</summary>
    private void OnUpscaleChanged()
    {
        if (_closed) return;
        if (Interlocked.Exchange(ref _infoRefreshQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            _infoRefreshQueued = 0;
            if (_closed) return;
            UpdateUpscaleIndicator();
            if (_overlay.ShowsInfo) UpdateInfo();
        });
    }

    /// <summary>U: switches AI upscaling on or off (the Preferences setting) and applies it to the slide on screen: off puts the ordinary
    /// picture back, on fades to the upscale if this slide qualifies. Later slides follow the setting.</summary>
    private void ToggleUpscale()
    {
        if (!_settings.UpscaleEnabled && !Upscale.IsAvailable)
        {
            SystemSounds.Beep.Play();
            ShowToast("AI upscaling isn't installed (see Preferences > Upscaling)", 6);
            return;
        }
        SetUpscale(!_settings.UpscaleEnabled, toast: true);
    }

    /// <summary>Switches AI upscaling on or off and applies it to the slide on screen (shared by U and fast mode).</summary>
    private void SetUpscale(bool on, bool toast)
    {
        _settings.UpscaleEnabled = on;
        if (_settings.UpscaleEnabled)
        {
            StartUpscaleSupport();
            if (toast) ShowToast("AI upscaling on");
            if (_state.CurrentFile is { } path && _current is { } img && !_showingUpscale)
            {
                var orientation = Viewer.Orientation;
                if (WantsUpscale(path, img.Info, orientation))
                {
                    _upscaleState = "pending...";
                    _waitingForUpscale = true;
                    _ = FadeToUpscaleAsync(path, _displayVersion, Environment.TickCount64);
                }
                else _upscaleState = UpscaleSkipReason(path, img.Info, orientation);
            }
            PreloadUpscales();
        }
        else
        {
            StopUpscaleSupport();
            if (toast) ShowToast("AI upscaling off");
            if (_current != null && _showingUpscale) Viewer.CrossfadeTo(_current.Bitmap, _settings.UpscaleFadeMs / 1000.0);
            _showingUpscale = false;
            _waitingForUpscale = false;
            _upscaledBitmap = null;
            _upscaleState = "off";
        }
        UpdateUpscaleIndicator();
        UpdateInfo();
    }

    /// <summary>Y: shows or hides the lower-left badge (the setting is saved with the others).</summary>
    private void ToggleUpscaleIndicator()
    {
        _settings.UpscaleIndicator = !_settings.UpscaleIndicator;
        ShowToast((_settings.UpscaleIndicator ? "Upscale indicator on" : "Upscale indicator off")
                  + (_settings.UpscaleEnabled ? "" : " (AI upscaling is off, so it isn't shown)"));
        UpdateUpscaleIndicator();
    }

    /// <summary>Updates the lower-left badge: hidden unless AI upscaling is on, a model is installed and the user hasn't hidden it (Y).</summary>
    private void UpdateUpscaleIndicator()
    {
        bool visible = !_closed && _settings.UpscaleIndicator && UpscaleActive && _state.CurrentFile != null;
        UpscaleBadge.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        UpscaleBadge.Set(_showingUpscale, UpscaleText.QueueFill(Upscale.PendingFor(this), _settings.UpscaleAhead), _waitingForUpscale);
    }

    /// <summary>Info overlay lines about AI upscaling (shown with the file info, I).</summary>
    private string UpscaleInfoText()
    {
        if (!_settings.UpscaleEnabled) return "";
        if (!Upscale.IsAvailable) return UpscaleText.Lines(true, false, _upscaleState, default);
        var s = Upscale;
        return UpscaleText.Lines(true, true, _upscaleState, new UpscaleStats(s.TimedJobs, s.AverageJobMs, s.AverageTileMs, s.LastJobMs, s.LastJobTiles,
            s.JobsDone, s.JobsFailed, s.PendingFor(this), s.CacheCount, s.CacheBytes));
    }
}
