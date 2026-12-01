namespace Emberlight.Mac;

/// <param name="HalveAboveBpm">A tempo above this is halved for slide-advance purposes (a slide per beat at 140 BPM is frantic).</param>
/// <param name="WindowSeconds">How much history the tempo estimate looks at.</param>
/// <param name="LeadSeconds">Release each advance this much before its beat (negative: after it). Makes up for the time
/// the next slide takes to appear and for output devices that delay the sound.</param>
/// <param name="LockConfidence">The tracker locks onto the music when its confidence (0-1) reaches this...</param>
/// <param name="ReleaseConfidence">...and lets go when it drops below this (at most the lock value).</param>
internal readonly record struct BeatOptions(double HalveAboveBpm, double WindowSeconds, double LeadSeconds = 0,
    double LockConfidence = 0.10, double ReleaseConfidence = 0.05)
{
    // Default parameter values don't apply to a struct's parameterless constructor (it would give all zeros).
    public BeatOptions() : this(120, 15, 0, 0.10, 0.05) { }
}

/// <summary>What the beat tracker currently thinks, for the debug overlay and the fallback decision.</summary>
/// <param name="RawBpm">The tracked tempo, 0 until there is one.</param>
/// <param name="EffectiveBpm">The pace slides advance at: <see cref="RawBpm"/>, halved when above the threshold.</param>
/// <param name="Confidence">0-1, how strongly the music repeats at that tempo.</param>
/// <param name="PhaseConfidence">0-1, how clearly the beat position stands out.</param>
/// <param name="Tempos">The best few tempo candidates, best first.</param>
/// <param name="LevelDb">Level of the latest audio block; about -99 means silence (or a denied audio permission).</param>
/// <param name="Locked">True while a trustworthy tempo exists and audio is still arriving.</param>
internal readonly record struct BeatSnapshot(double RawBpm, double EffectiveBpm, bool Halved, double Confidence,
    double PhaseConfidence, IReadOnlyList<TempoCandidate> Tempos, double LevelDb, bool Locked);

/// <summary>
/// Mono audio in, "advance the slide now" events out: <see cref="OnsetEnvelope"/> measures how much new sound starts
/// each ~10 ms, <see cref="BeatTracker"/> finds the tempo and beat positions in that and says when a beat is due.
/// Process runs on one thread; <see cref="Snapshot"/> is safe to call from anywhere, and <see cref="AdvanceDue"/> is
/// raised on the thread that called <see cref="Process"/>.
/// </summary>
internal sealed class BeatAnalyzer
{
    private const long StaleAudioMillis = 1500;     // no audio blocks for this long: capture stopped

    private readonly OnsetEnvelope _envelope;
    private readonly BeatTracker _tracker;
    private readonly BeatOptions _options;
    private readonly object _lock = new();
    private readonly List<BeatAdvance> _due = new();
    private double _levelDb = -99;
    private long _lastBlockTicks;

    /// <summary>Time source for the stale-audio check; tests replace it.</summary>
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    public event Action<BeatAdvance>? AdvanceDue;

    public BeatAnalyzer(int sampleRate, BeatOptions options)
    {
        _options = options;
        _envelope = new OnsetEnvelope(sampleRate);
        _tracker = new BeatTracker(_envelope.HopSeconds, options);
        _envelope.Frame += OnFrame;
    }

    public void Process(ReadOnlySpan<float> mono)
    {
        double sumSq = 0;
        foreach (float s in mono) sumSq += (double)s * s;
        double rms = mono.Length > 0 ? Math.Sqrt(sumSq / mono.Length) : 0;
        BeatAdvance[] due;
        lock (_lock)
        {
            _levelDb = Math.Max(-99, 20 * Math.Log10(rms + 1e-9));
            _lastBlockTicks = Clock();
            _envelope.Process(mono);
            due = _due.ToArray();
            _due.Clear();
        }
        foreach (var advance in due) AdvanceDue?.Invoke(advance);
    }

    private void OnFrame(double centreTime, double endTime, float value, float[] bandFlux)
    {
        _tracker.AddFrame(centreTime, value, bandFlux);
        if (_tracker.Tick(endTime) is { } advance) _due.Add(advance);
    }

    /// <summary>A consistent copy of everything the debug visualiser draws (about 6 s of onset curve, the latest
    /// spectrum, the tempo curve and the beat grid).</summary>
    public BeatDiagnostics Diagnostics()
    {
        lock (_lock)
        {
            int frames = (int)Math.Ceiling(VizMath.PastSeconds / _tracker.HopSeconds) + 1;
            bool fresh = Clock() - _lastBlockTicks < StaleAudioMillis;
            return new BeatDiagnostics(
                _envelope.SampleRate, OnsetEnvelope.FrameSize, _envelope.CopyMagnitudes(), OnsetEnvelope.EdgesHz,
                _envelope.CopyBandLevels(), _envelope.CopyBandFlux(),
                _tracker.HopSeconds, _tracker.RecentEnvelope(frames), _tracker.NewestTime,
                BeatTracker.ActivityFloor, BeatTracker.SilenceFraction, _tracker.WindowMax, _tracker.RecentMax, _tracker.Silent,
                _tracker.HasGrid, _tracker.GridAnchor, _tracker.GridPeriod, _tracker.FireOffset, _tracker.GridM,
                _tracker.CurveBpm, _tracker.CurveScore, _tracker.CurveWeighted, _tracker.Candidates,
                _tracker.Bpm, _options.HalveAboveBpm, _tracker.Confidence, _tracker.PhaseConfidence,
                _options.LockConfidence, _options.ReleaseConfidence, fresh && _tracker.Locked, _options.LeadSeconds, _levelDb);
        }
    }

    public BeatSnapshot Snapshot()
    {
        lock (_lock)
        {
            bool fresh = Clock() - _lastBlockTicks < StaleAudioMillis;
            return new BeatSnapshot(_tracker.Bpm, _tracker.EffectiveBpm, _tracker.Halved, _tracker.Confidence,
                _tracker.PhaseConfidence, _tracker.Candidates, _levelDb, Locked: fresh && _tracker.Locked);
        }
    }
}
