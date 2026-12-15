using System.Diagnostics;
using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// Decodes and caches slides near a position in a file list, ahead of time, so displaying them is instant -
/// the Mac-side decode/caching half of Core's <see cref="SlidePreload"/> (which slide, when), matching Windows'
/// SlideshowWindow._cache/_preloading. Shared between <see cref="MainWindowController"/> (which can start
/// warming the cache around where a slideshow would start, before one even exists) and
/// <see cref="SlideshowWindowController"/> itself - the same instance is handed to a new slideshow, so a slide
/// the browser already decoded doesn't get decoded again.
/// </summary>
internal sealed class SlidePreloadCache
{
    /// <summary>How many slides ahead/behind to preload - shared by the browser's anticipatory preload and the
    /// slideshow's own, so the browser warms up exactly what the slideshow will want once started. Widened from
    /// Windows' 2/1 default (<see cref="SlidePreload.Candidates{T}"/>'s own default) once preloading was
    /// confirmed to help on the original (slower, 2018) dev Mac.</summary>
    public const int Ahead = 4, Behind = 1;

    /// <summary>Candidates (Ahead+Behind) plus the slide on screen - the minimum capacity to hold every slide
    /// a slideshow wants simultaneously without evicting one that's still wanted.</summary>
    public const int Capacity = Ahead + Behind + 1;

    private readonly LruCache<string, LoadedImage> _cache;
    private readonly HashSet<string> _preloading = new(PathUtil.Comparer);
    private readonly object _lock = new();

    public SlidePreloadCache(int capacity) => _cache = new LruCache<string, LoadedImage>(capacity, comparer: PathUtil.Comparer);

    public bool TryGet(string path, out LoadedImage image) => _cache.TryGet(path, out image);
    public bool ContainsKey(string path) => _cache.ContainsKey(path);
    public void Set(string path, LoadedImage image) => _cache.Set(path, image);
    public void Remove(string path) => _cache.Remove(path);

    /// <summary>Decodes the slides <see cref="SlidePreload.Candidates{T}"/> wants around <paramref name="current"/>
    /// in the background, skipping any already cached or already being decoded by an earlier call.</summary>
    public void Preload(IReadOnlyList<string> files, int current, int decodeTarget, int ahead = 2, int behind = 1, SlidePace? pace = null)
    {
        foreach (string p in SlidePreload.Candidates(files, current, ahead, behind))
        {
            if (_cache.ContainsKey(p)) continue;
            lock (_lock) { if (!_preloading.Add(p)) continue; }
            Task.Run(() =>
            {
                try
                {
                    long start = Stopwatch.GetTimestamp();
                    var loaded = SlideDecoder.Load(p, decodeTarget);
                    if (loaded != null) { pace?.RecordLoad(Stopwatch.GetElapsedTime(start)); _cache.Set(p, loaded); }   // the cache is thread-safe
                }
                finally
                {
                    lock (_lock) _preloading.Remove(p);
                }
            });
        }
    }
}
