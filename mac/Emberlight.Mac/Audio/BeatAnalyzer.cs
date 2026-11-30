namespace Emberlight.Mac;

/// <param name="HalveAboveBpm">A tempo above this is halved for slide-advance purposes (a slide per beat at 140 BPM is frantic).</param>
/// <param name="WindowSeconds">How much history the tempo estimate averages over.</param>
internal readonly record struct BeatOptions(double HalveAboveBpm = 120, double WindowSeconds = 15);

/// <summary>What the beat tracker currently thinks, for the debug overlay and the fallback decision.</summary>
/// <param name="RawBpm">The octave-folded tempo (see <see cref="TempoEstimate"/>), 0 until enough onsets were heard.</param>
/// <param name="EffectiveBpm">The pace slides advance at: <see cref="RawBpm"/>, halved when above the threshold.</param>
/// <param name="Confidence">0-1, how much of the tempo vote sits on the winning peak.</param>
/// <param name="Onsets">Onsets inside the averaging window.</param>
/// <param name="LevelDb">Level of the latest audio block; about -99 means silence (or a denied audio permission).</param>
/// <param name="Locked">True while a trustworthy tempo exists and audio is still arriving.</param>
internal readonly record struct BeatSnapshot(double RawBpm, double EffectiveBpm, bool Halved, double Confidence,
    int Onsets, double LevelDb, bool Locked);

/// <summary>
/// Mono audio in, "advance the slide now" events out. Onsets (<see cref="OnsetDetector"/>) feed a tempo estimate
/// (<see cref="TempoEstimator"/>); once it is confident, an onset advances the slide when at least 75% of the
/// effective beat period has passed since the last advance - so with halving, every second onset is skipped, and an
/// off-beat extra hit doesn't fire. Process runs on one thread; <see cref="Snapshot"/> and the
/// <see cref="AdvanceDue"/> event are safe to use from anywhere.
/// </summary>
internal sealed class BeatAnalyzer
{
    public const double MinConfidence = 0.3;
    private const double StaleOnsetSeconds = 2.5;   // no onset for this long: the beat is gone
    private const long StaleAudioMillis = 1500;     // no audio blocks for this long: capture stopped
    private const double AdvanceFraction = 0.75;

    private readonly OnsetDetector _detector;
    private readonly TempoEstimator _tempo;
    private readonly BeatOptions _options;
    private readonly int _sampleRate;
    private readonly object _lock = new();
    private double _lastAdvance = double.NegativeInfinity;
    private double _lastOnset = double.NegativeInfinity;
    private long _samples;
    private double _levelDb = -99;
    private TempoEstimate? _estimate;
    private int _onsetCount;
    private long _lastBlockTicks;

    /// <summary>Time source for the stale-audio check; tests replace it.</summary>
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    /// <summary>Raised on the thread that called <see cref="Process"/>.</summary>
    public event Action? AdvanceDue;

    public BeatAnalyzer(int sampleRate, BeatOptions options)
    {
        _sampleRate = sampleRate;
        _options = options;
        _tempo = new TempoEstimator(options.WindowSeconds);
        _detector = new OnsetDetector(sampleRate);
        _detector.Onset += OnOnset;
    }

    public void Process(ReadOnlySpan<float> mono)
    {
        double sumSq = 0;
        foreach (float s in mono) sumSq += (double)s * s;
        double rms = mono.Length > 0 ? Math.Sqrt(sumSq / mono.Length) : 0;
        lock (_lock)
        {
            _levelDb = Math.Max(-99, 20 * Math.Log10(rms + 1e-9));
            _lastBlockTicks = Clock();
            _samples += mono.Length;
        }
        _detector.Process(mono);
    }

    private void OnOnset(double time, float strength)
    {
        bool advance = false;
        lock (_lock)
        {
            _lastOnset = time;
            _tempo.Add(time);
            _estimate = _tempo.Estimate();
            _onsetCount = _tempo.Count;
            if (_estimate is { } e && e.Confidence >= MinConfidence)
            {
                double period = 60 / EffectiveBpm(e.Bpm, out _);
                if (time - _lastAdvance >= AdvanceFraction * period)
                {
                    _lastAdvance = time;
                    advance = true;
                }
            }
        }
        if (advance) AdvanceDue?.Invoke();
    }

    private double EffectiveBpm(double raw, out bool halved)
    {
        halved = raw > _options.HalveAboveBpm;
        return halved ? raw / 2 : raw;
    }

    public BeatSnapshot Snapshot()
    {
        lock (_lock)
        {
            double now = (double)_samples / _sampleRate;
            bool fresh = Clock() - _lastBlockTicks < StaleAudioMillis && now - _lastOnset < StaleOnsetSeconds;
            if (_estimate is not { } e) return new BeatSnapshot(0, 0, false, 0, _onsetCount, _levelDb, false);
            double effective = EffectiveBpm(e.Bpm, out bool halved);
            return new BeatSnapshot(e.Bpm, effective, halved, e.Confidence, _onsetCount, _levelDb,
                Locked: fresh && e.Confidence >= MinConfidence);
        }
    }
}
