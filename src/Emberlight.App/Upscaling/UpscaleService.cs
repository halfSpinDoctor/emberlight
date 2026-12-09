using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Emberlight.App.Services;
using Emberlight.Core;

namespace Emberlight.App.Upscaling;

/// <summary>
/// Runs AI upscales one at a time on a worker thread (the GPU is one device, and a second job would only slow the first),
/// most urgent first: the slide on screen, then the next one, and so on. Results go to the disk <see cref="UpscaleCache"/>.
/// <see cref="Request"/> is cheap and can be repeated: a picture that is cached or already queued isn't done twice, and a later request
/// only raises its priority and adds a callback. <see cref="Retain"/> drops queued jobs for slides the user has moved away from.
/// Several slideshows can run at once (windowed and full screen), so every request names its <c>owner</c> (the slideshow window): a job
/// is shared by the owners that want it, <see cref="Retain"/> only gives up the calling owner's claims, and a job is dropped when no owner
/// wants it any more. Each owner has its own priorities; the owner set with <see cref="SetForeground"/> (the active window) goes first.
/// The network is <see cref="DirectMlTileModel"/> behind Core's <see cref="TileUpscaler"/>.
/// </summary>
public sealed class UpscaleService
{
    private static UpscaleService? _shared;
    private static readonly object SharedLock = new();

    /// <summary>The one service of the app (created with the first settings object it is given).</summary>
    public static UpscaleService For(AppSettings settings)
    {
        lock (SharedLock) return _shared ??= new UpscaleService(settings);
    }

    /// <summary>Deletes the cache folder, if the service was ever used. Called when the app quits.</summary>
    public static void ShutdownIfCreated()
    {
        lock (SharedLock)
        {
            _shared?._model.Dispose();   // ends the worker process
            _shared?._cache.Delete();
        }
    }

    private sealed class Job
    {
        public required string Path;
        public Dictionary<object, int> Owners = new();   // owner -> that owner's priority for this job
        public bool Running;
        public List<(object Owner, Action<string?> Action)> Done = new();
    }

    /// <summary>Added to the priority of jobs that only windows other than the foreground one want. Deliberately small: the slide each window is
    /// showing (priority 0) must not wait behind the other window's look-ahead (1, 2, ...), so focus only decides who goes first at the same
    /// depth (the focused window's slide, then the other's slide, then the focused window's next slide, and so on).</summary>
    private const int BackgroundPenalty = 1;
    private object? _foreground;

    /// <summary>Marks the slideshow whose jobs go first (the one the user is looking at). Called when a slideshow window is activated.</summary>
    public void SetForeground(object owner) { lock (_lock) _foreground = owner; }

    private int EffectivePriority(Job j)
    {
        int best = int.MaxValue;
        foreach (var (owner, pr) in j.Owners)
            best = Math.Min(best, pr + (ReferenceEquals(owner, _foreground) ? 0 : BackgroundPenalty));
        return best;
    }

    private readonly AppSettings _settings;
    private readonly TileWorkerProcess.Client _model = new();   // the network runs in a second process; see TileWorkerProcess
    private readonly TileUpscaler _upscaler;
    private readonly UpscaleCache _cache;
    private readonly Dictionary<string, Job> _jobs = new(PathUtil.Comparer);
    private readonly object _lock = new();
    private Thread? _worker;
    private int _warmStarted;

    private UpscaleService(AppSettings settings)
    {
        _settings = settings;
        _upscaler = new TileUpscaler(_model);
        _cache = new UpscaleCache((long)settings.UpscaleCacheMegabytes * 1024 * 1024);
    }

    /// <summary>Raised (on any thread) when the queue or the cache changed: a request, a dropped job, a finished upscale.</summary>
    public event Action? Changed;

    /// <summary>Whether at least one model file is installed (see <see cref="DirectMlTileModel"/>).</summary>
    public bool IsAvailable => _model.Shapes.Count > 0;
    public string? LastError { get; private set; }

    // Numbers for the slideshow's info overlay.
    public double LastJobMs { get; private set; }
    public int LastJobTiles { get; private set; }
    /// <summary>Upscales actually run this session (cache hits don't count), their total time and tiles, for the average.</summary>
    public int TimedJobs { get; private set; }
    private double _totalJobMs;
    private long _totalTiles;
    public double AverageJobMs => TimedJobs == 0 ? 0 : _totalJobMs / TimedJobs;
    public double AverageTileMs => _totalTiles == 0 ? 0 : _totalJobMs / _totalTiles;
    public int JobsDone { get; private set; }
    public int JobsFailed { get; private set; }
    public int Pending { get { lock (_lock) return _jobs.Count; } }
    /// <summary>Jobs this owner wants that are queued or running.</summary>
    public int PendingFor(object owner) { lock (_lock) return _jobs.Values.Count(j => j.Owners.ContainsKey(owner)); }
    public long CacheBytes => _cache.TotalBytes;
    public int CacheCount => _cache.Count;

    /// <summary>What was used to make an upscale, as the cache key. Changing the colour setting must not show pictures made the old way.</summary>
    private const string Variant = "RealESRGANx2-fp16";   // colour matching (ColourMatch) is not used for now

    public string? TryGetCached(string path) => _cache.TryGetFile(path, Variant);

    /// <summary>If upscaling is on and a model is installed, loads the models in the background now (once), so the first picture doesn't wait
    /// for the sessions to be created (about 2 s each). Called when a slideshow opens and when upscaling is switched on.</summary>
    public void WarmUpIfEnabled()
    {
        if (!_settings.UpscaleEnabled || !IsAvailable) return;
        if (Interlocked.Exchange(ref _warmStarted, 1) != 0) return;
        Task.Run(() =>
        {
            try
            {
                foreach (var (w, h) in _model.Shapes)
                    lock (_runLock) _model.Run(w, h, new float[3 * w * h], new float[3 * w * 2 * h * 2]);
            }
            catch (Exception ex) { LastError = ex.Message; Debug.WriteLine("upscale warm-up failed: " + ex); }
        });
    }

    private readonly object _runLock = new();

    /// <summary>Queues an upscale. <paramref name="priority"/> 0 is the most urgent (lower runs first). <paramref name="done"/>, if
    /// given, is called on the worker thread with the cache file, or null when it failed or was dropped by <see cref="Retain"/>.</summary>
    public void Request(object owner, string path, int priority, Action<string?>? done = null)
    {
        if (_cache.TryGetFile(path, Variant) is { } cached) { done?.Invoke(cached); return; }
        lock (_lock)
        {
            if (!_jobs.TryGetValue(path, out var job)) _jobs[path] = job = new Job { Path = path };
            job.Owners[owner] = job.Owners.TryGetValue(owner, out var old) ? Math.Min(old, priority) : priority;
            if (done != null) job.Done.Add((owner, done));
            if (_worker == null)
            {
                _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Emberlight upscale", Priority = ThreadPriority.BelowNormal };
                _worker.Start();
            }
            Monitor.PulseAll(_lock);
        }
        Changed?.Invoke();
    }

    /// <summary>Gives up <paramref name="owner"/>'s claim on every queued (not yet running) job whose path isn't in <paramref name="wanted"/>.
    /// That owner's callbacks are called with null; a job other owners still want stays, and one nobody wants is removed.</summary>
    public void Retain(object owner, ISet<string> wanted)
    {
        var dropped = new List<Action<string?>>();
        lock (_lock)
        {
            foreach (var j in _jobs.Values.Where(j => !j.Running && j.Owners.ContainsKey(owner) && !wanted.Contains(j.Path)).ToList())
            {
                j.Owners.Remove(owner);
                dropped.AddRange(j.Done.Where(d => ReferenceEquals(d.Owner, owner)).Select(d => d.Action));
                j.Done.RemoveAll(d => ReferenceEquals(d.Owner, owner));
                if (j.Owners.Count == 0) _jobs.Remove(j.Path);
            }
        }
        foreach (var d in dropped) d(null);
        if (dropped.Count > 0) Changed?.Invoke();
    }

    private void WorkerLoop()
    {
        while (true)
        {
            Job job;
            lock (_lock)
            {
                Job? next;
                while ((next = _jobs.Values.Where(j => !j.Running).MinBy(EffectivePriority)) == null) Monitor.Wait(_lock);
                next.Running = true;
                job = next;
            }
            string? result = null;
            try { result = Process(job); }
            catch (Exception ex) { LastError = ex.Message; Debug.WriteLine("upscale failed: " + ex); }
            List<(object Owner, Action<string?> Action)> callbacks;
            lock (_lock) { _jobs.Remove(job.Path); callbacks = job.Done; if (result == null) JobsFailed++; else JobsDone++; }
            foreach (var d in callbacks)
            {
                try { d.Action(result); } catch (Exception ex) { Debug.WriteLine("upscale callback failed: " + ex); }
            }
            Changed?.Invoke();
        }
    }

    private string? Process(Job job)
    {
        if (_cache.TryGetFile(job.Path, Variant) is { } hit) return hit;
        var sw = Stopwatch.StartNew();
        // Full resolution: only pictures smaller than the display get here, so this is a small decode.
        var loaded = ImageService.LoadDisplay(job.Path, 0, animateGifs: false);
        if (loaded == null) { LastError = "could not read the picture"; return null; }
        int w = loaded.Bitmap.PixelWidth, h = loaded.Bitmap.PixelHeight;
        var bgra = new byte[w * h * 4];
        new FormatConvertedBitmap(loaded.Bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(bgra, w * 4, 0);
        var rgba = new byte[bgra.Length];
        bool opaque = true;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            rgba[i] = bgra[i + 2]; rgba[i + 1] = bgra[i + 1]; rgba[i + 2] = bgra[i];
            if (bgra[i + 3] != 255) { opaque = false; break; }
        }
        // The result is opaque, so a picture with see-through areas would lose them: leave those as they are.
        if (!opaque) { LastError = "the picture has transparency"; return null; }
        // Orientation is a separate display transform, and the upscale keeps the picture's own pixel layout, so the same orientation applies to it.
        byte[]? up;
        int tiles;
        lock (_runLock) up = _upscaler.Upscale(rgba, w, h, false, out tiles);
        if (up == null) return null;
        string? file = _cache.Store(job.Path, up, w * 2, h * 2, Variant);
        LastJobMs = sw.Elapsed.TotalMilliseconds;
        LastJobTiles = tiles;
        _totalJobMs += LastJobMs; _totalTiles += tiles; TimedJobs++;
        LastError = null;
        return file;
    }
}
