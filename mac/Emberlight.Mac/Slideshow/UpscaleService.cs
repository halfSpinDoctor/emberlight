using CoreGraphics;
using Emberlight.Core;
using System.Diagnostics;

namespace Emberlight.Mac;

/// <summary>
/// Runs AI upscales one at a time on a worker thread (the Neural Engine is a single device, and a second job would only
/// slow the first), cheapest-to-wait-for first: the slide on screen, then the next one, and so on. Results go to the
/// disk <see cref="UpscaleCache"/>. <see cref="Request"/> is cheap and can be repeated: a picture that is cached or
/// already queued isn't done twice, and a later request only raises its priority and adds a callback.
/// <see cref="Retain"/> drops queued jobs for slides the user has moved away from.
/// </summary>
internal sealed class UpscaleService
{
    private static readonly Lazy<UpscaleService> LazyShared = new(() => new UpscaleService());
    public static UpscaleService Shared => LazyShared.Value;
    /// <summary>Deletes the cache folder, if the service was ever used. Called when the app quits.</summary>
    public static void ShutdownIfCreated() { if (LazyShared.IsValueCreated) LazyShared.Value._cache.Delete(); }

    private static int _warmed;   // bit per UpscaleModel already warmed up
    /// <summary>If upscaling is on and the selected model is there, loads it in the background now (once per model), so the first picture doesn't
    /// wait for that. Called when the app starts, when a slideshow opens and when the model is changed.</summary>
    public static void WarmUpIfEnabled()
    {
        if (!AppDelegate.MacSettings.UpscaleEnabled) return;
        var model = AppDelegate.MacSettings.UpscaleModel;
        if (!ImageUpscaler.IsInstalled(model)) return;
        int bit = 1 << (int)model;
        if ((Interlocked.Or(ref _warmed, bit) & bit) != 0) return;
        Task.Run(() => { try { Shared._upscaler.WarmUp(model); } catch (Exception ex) { Debug.WriteLine("upscale warm-up failed: " + ex); } });
    }

    private sealed class Job
    {
        public required string Path;
        public int Priority;
        public bool Running;
        public List<Action<string?>> Done = new();
    }

    private readonly ImageUpscaler _upscaler = new();
    private readonly UpscaleCache _cache;
    private readonly Dictionary<string, Job> _jobs = new(PathUtil.Comparer);
    private readonly object _lock = new();
    private Thread? _worker;

    private UpscaleService() => _cache = new UpscaleCache((long)AppDelegate.MacSettings.UpscaleCacheMegabytes * 1024 * 1024);

    /// <summary>Raised (on any thread) when the queue or the cache changed: a request, a dropped job, a finished upscale.</summary>
    public event Action? Changed;

    public bool IsAvailable => ImageUpscaler.IsInstalled(AppDelegate.MacSettings.UpscaleModel);
    public string? LastError => _upscaler.LoadError;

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
    public double ModelLoadMs => _upscaler.LastLoadMs;
    public int Pending { get { lock (_lock) return _jobs.Count; } }
    public long CacheBytes => _cache.TotalBytes;
    public int CacheCount => _cache.Count;

    /// <summary>The cached upscale of <paramref name="path"/> (a file path), or null.</summary>
    /// <summary>What was used to make an upscale, as the cache key: the model and whether its colour was matched to the original. Changing either
    /// setting must not show pictures made the old way.</summary>
    private static string Variant(UpscaleModel model, bool matchColour) => model + (model == UpscaleModel.RealEsrgan && matchColour ? "+colour" : "");

    private static string CurrentVariant() { var m = AppDelegate.MacSettings; return Variant(m.UpscaleModel, m.UpscaleMatchColour); }

    public string? TryGetCached(string path) => _cache.TryGetFile(path, CurrentVariant());

    public bool IsQueued(string path) { lock (_lock) return _jobs.ContainsKey(path); }

    /// <summary>Queues an upscale. <paramref name="priority"/> 0 is the most urgent (lower runs first). <paramref name="done"/>, if
    /// given, is called on the worker thread with the cache file, or null when it failed or was dropped by <see cref="Retain"/>.</summary>
    public void Request(string path, int priority, Action<string?>? done = null)
    {
        if (_cache.TryGetFile(path, CurrentVariant()) is { } cached) { done?.Invoke(cached); return; }
        lock (_lock)
        {
            if (_jobs.TryGetValue(path, out var job))
            {
                job.Priority = Math.Min(job.Priority, priority);
                if (done != null) job.Done.Add(done);
            }
            else
            {
                job = new Job { Path = path, Priority = priority };
                if (done != null) job.Done.Add(done);
                _jobs[path] = job;
            }
            if (_worker == null)
            {
                _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Emberlight upscale", Priority = ThreadPriority.BelowNormal };
                _worker.Start();
            }
            Monitor.PulseAll(_lock);
        }
        Changed?.Invoke();
    }

    /// <summary>Drops every queued (not yet running) job whose path isn't in <paramref name="wanted"/>.</summary>
    public void Retain(ISet<string> wanted)
    {
        List<Job> dropped;
        lock (_lock)
        {
            dropped = _jobs.Values.Where(j => !j.Running && !wanted.Contains(j.Path)).ToList();
            foreach (var j in dropped) _jobs.Remove(j.Path);
        }
        foreach (var j in dropped) foreach (var d in j.Done) d(null);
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
                while ((next = _jobs.Values.Where(j => !j.Running).MinBy(j => j.Priority)) == null) Monitor.Wait(_lock);
                next.Running = true;
                job = next;
            }
            string? result = null;
            // This thread lives as long as the app and has no run loop, so its one autorelease pool (around the whole thread) would
            // never drain: give each job its own, for what decoding and the PNG write leave autoreleased (ImageUpscaler drains per tile).
            using (new NSAutoreleasePool())
            {
                try { result = Process(job); }
                catch (Exception ex) { Debug.WriteLine("upscale failed: " + ex); }
            }
            List<Action<string?>> callbacks;
            lock (_lock) { _jobs.Remove(job.Path); callbacks = job.Done; if (result == null) JobsFailed++; else JobsDone++; }
            foreach (var d in callbacks)
            {
                try { d(result); } catch (Exception ex) { Debug.WriteLine("upscale callback failed: " + ex); }
            }
            Changed?.Invoke();
        }
    }

    /// <summary>Decodes <paramref name="path"/> and upscales it: one job's work, apart from the cache. Also used by <c>--upscale-soak</c>.</summary>
    internal static CGImage? RunJob(ImageUpscaler upscaler, string path, UpscaleModel model, bool matchColour, out int tiles)
    {
        tiles = 0;
        // Full resolution: only pictures smaller than the display get here, so this is a small decode.
        var loaded = SlideDecoder.Load(path, 0);
        if (loaded == null) return null;
        // Apply nothing here: EXIF orientation is a separate display transform (see SlideDecoder), and the
        // upscale keeps the picture's own pixel layout, so the same orientation applies to it.
        return upscaler.Upscale(loaded.Bitmap, model, matchColour, out tiles);
    }

    private string? Process(Job job)
    {
        var model = AppDelegate.MacSettings.UpscaleModel;   // as of now: the cache entry is stored under what made it
        bool matchColour = AppDelegate.MacSettings.UpscaleMatchColour;
        string variant = Variant(model, matchColour);
        if (_cache.TryGetFile(job.Path, variant) is { } hit) return hit;
        var sw = Stopwatch.StartNew();
        using var up = RunJob(_upscaler, job.Path, model, matchColour, out int tiles);
        if (up == null) return null;
        string? file = _cache.Store(job.Path, up, variant);
        LastJobMs = sw.Elapsed.TotalMilliseconds;
        LastJobTiles = tiles;
        _totalJobMs += LastJobMs; _totalTiles += tiles; TimedJobs++;
        return file;
    }
}
