namespace Emberlight.Core;

/// <summary>
/// "Fast as possible" slideshow mode (the ` key): instead of a fixed auto-advance time, the interval follows how long
/// slides really take. Each decode (foreground or preload) and each display is timed; the interval is the average
/// decode time plus the average display time over the last <see cref="WindowSize"/> of each, so slides come at an even
/// rate that the computer can keep up with. Safe to call from any thread (preloads report from worker threads).
/// </summary>
public sealed class SlidePace
{
    public const int WindowSize = 12;
    /// <summary>Used until the first slide has been timed.</summary>
    public const double InitialSeconds = 0.5;
    public const double MinSeconds = 0.03;
    public const double MaxSeconds = 10;

    private readonly object _lock = new();
    private readonly Queue<double> _loads = new();
    private readonly Queue<double> _displays = new();

    /// <summary>Records how long one slide took to decode (a slide that failed to load isn't a sample).</summary>
    public void RecordLoad(TimeSpan duration) { lock (_lock) Add(_loads, duration); }

    /// <summary>Records how long putting one slide on screen took (on the UI thread).</summary>
    public void RecordDisplay(TimeSpan duration) { lock (_lock) Add(_displays, duration); }

    /// <summary>Forgets every sample.</summary>
    public void Reset() { lock (_lock) { _loads.Clear(); _displays.Clear(); } }

    /// <summary>The auto-advance interval in seconds, kept within <see cref="MinSeconds"/> and <see cref="MaxSeconds"/>.</summary>
    public double Seconds
    {
        get
        {
            lock (_lock)
            {
                if (_loads.Count == 0) return InitialSeconds;
                double seconds = _loads.Average() + (_displays.Count > 0 ? _displays.Average() : 0);
                return Math.Clamp(seconds, MinSeconds, MaxSeconds);
            }
        }
    }

    private static void Add(Queue<double> window, TimeSpan duration)
    {
        window.Enqueue(Math.Max(0, duration.TotalSeconds));
        while (window.Count > WindowSize) window.Dequeue();
    }
}
