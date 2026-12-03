namespace Emberlight.Mac;

/// <summary>A tempo the tracker considered, with how well the music repeats at that spacing (0-1).</summary>
internal readonly record struct TempoCandidate(double Bpm, double Score);

/// <summary>A slide advance: the beat it belongs to and the moment (both in seconds of audio heard) it was released.
/// <c>FireTime - BeatTime</c> is minus the lead setting (the slide is released early by the lead).</summary>
internal readonly record struct BeatAdvance(double BeatTime, double FireTime);

/// <summary>
/// Finds the tempo and the beat phase in an onset-strength curve (<see cref="OnsetEnvelope"/>) and predicts the
/// beats, so slides change on the beat itself rather than on whichever sound happens to arrive.
/// <list type="number">
/// <item><b>Tempo:</b> every 0.5 s, autocorrelate the last 5-30 s. The signal is the six band fluxes, each divided by
/// its own spread over the window (so a quiet band that carries the beat counts as much as a loud one that doesn't)
/// with the two bass bands doubled, added up and smoothed over about 5 frames (so a few milliseconds of timing
/// jitter don't spoil the match). A tempo's score is how strongly that repeats one, two and four beats apart (weights
/// 1, 0.5, 0.25), times a gentle preference for tempos near 120 BPM; the tempo itself is then refined on the score
/// without the preference, which would otherwise pull it toward 120. Counting the 2- and 4-beat repeats is what stops a syncopated pattern (hits 3/4 of a beat apart) from
/// beating the real pulse. A new tempo replaces the current one only after it won three updates in a row.</item>
/// <item><b>Phase:</b> a comb of the last 24 beats (older ones count less), on a signal that favours the bass bands, is slid over the curve; the offset where it
/// collects the most onset strength is where the beats fall. The beat grid moves toward each new estimate by 60%, so
/// it doesn't jump.</item>
/// <item><b>Advance:</b> <see cref="Tick"/> releases an advance when a beat on the grid is due (every second beat when
/// the tempo is above the halving limit), earlier or later by the lead setting.</item>
/// </list>
/// </summary>
internal sealed class BeatTracker
{
    public const double MinBpm = 60, MaxBpm = 190;
    private const double MinSeconds = 4;            // history needed before the first estimate
    private const double UpdateSeconds = 0.5;
    /// <summary>A window whose loudest onset is below this counts as silence.</summary>
    public const float ActivityFloor = 0.5f;
    /// <summary>Silence also means the last 2.5 s peaked below this fraction of the window's peak.</summary>
    public const float SilenceFraction = 0.3f;
    private const double LagStep = 0.25;            // frames
    private const double PriorBpm = 120, PriorSigmaOctaves = 0.8;
    /// <summary>How far the beat grid moves toward each new phase estimate (updates come every 0.5 s).</summary>
    private const double GridPull = 0.6;
    /// <summary>Stickiness: the bonus, as a fraction of the comb's spread (best minus mean score), for offsets within
    /// <see cref="StickReach"/> of a beat period around the grid's own, scaled by the grid's trust. Trust (0-1) rises
    /// <see cref="TrustUp"/> per update (every 0.5 s) while the plain best offset is near the grid and falls
    /// <see cref="TrustDown"/> while it isn't, and starts at 0 whenever the grid is restarted.
    /// Tuned 2026-12-03 on 15 EDM tracks against madmom: mean F 0.861 -> 0.926; the values sit in a smooth region
    /// (stick 0.7 and 1.4 and the others on each side give 0.84-0.92), but too strong a grip keeps a wrong lock.</summary>
    private const double Stick = 1, StickReach = 0.25, TrustUp = 0.0125, TrustDown = 0.02;
    /// <summary>Free-running: while the comb's confidence is under <see cref="HoldRelative"/> of its recent typical value
    /// (an average over the updates that were not held, rate <see cref="TypicalRate"/>) and the grid is trusted
    /// (<see cref="HoldTrust"/>), the grid isn't moved at all. In a kickless stretch the comb has little to go on, and
    /// following it drifted the grid 0.2-0.5 beat off for the length of the break. Held updates don't drain trust.
    /// Needs the trust, so a new tempo's grid is still fixed quickly. Tuned 2026-12-03: EDM mean F 0.926 -> 0.961,
    /// test.m4a 0.950 -> 0.985, boutine unchanged; 0.8-0.85 is a plateau, 0.95 fails (holds too often: test 0.81).</summary>
    private const double HoldRelative = 0.85, TypicalRate = 0.02, HoldTrust = 0.5;
    private double _typical = double.NaN;
    /// <summary>Early tempo switch (2026-12-03): besides the long tempo window (<see cref="BeatOptions.WindowSeconds"/>, whose
    /// old audio keeps the old tempo on top for ~8 s after a change), the autocorrelation also runs over only the last
    /// <see cref="QuickSeconds"/>. When that clearly prefers another tempo - its score at the new tempo at least
    /// <see cref="QuickMargin"/> times its score at the current one, and at least <see cref="QuickMin"/> in absolute terms (below that
    /// it is a break with nothing to read: 127 BPM test track flipped to 173 and 153 there) - for <see cref="QuickWins"/> updates in a row,
    /// the tempo switches at once, taking its exact value from the long window's nearest peak. Octave and 3:2 ratios
    /// (<see cref="IsHarmonic"/>) are left to the long window: the short one flipped 90 to 180 and 128 to 85 and 64 on boutine.
    /// Effect on 10 built tempo changes (EDM tracks joined, some time-stretched): tempo found 8.4 s -> 6.8 s after the change, beats
    /// back on the new grid 8.9 s -> 7.4 s; steady tracks, boutine and test.m4a unchanged. A 6 s window finds it ~1 s sooner but
    /// costs 0.007 mean F on steady tracks.</summary>
    private const double QuickSeconds = 8, QuickMargin = 1.2, QuickMin = 0.3;
    private const int QuickWins = 2;
    private int ElectFrames => (int)Math.Ceiling(QuickSeconds / _hop);
    private int _quickWins;
    /// <summary>Ratios that mean the same beat counted differently (double, half, 3:2, 2:3): the long window must confirm those.</summary>
    private static bool IsHarmonic(double ratio)
    {
        foreach (double h in new[] { 2.0, 0.5, 1.5, 2.0 / 3 })
            if (Math.Abs(ratio / h - 1) < 0.05) return true;
        return false;
    }
    private double _trust;
    private static double Mod2(double a, double m) => ((a % m) + m) % m;
    /// <summary>The phase search looks at the last this-many beats, each older one counting <see cref="CombDecay"/> times less.</summary>
    private const int CombBeats = 24;
    private const double CombDecay = 0.93;
    /// <summary>The two bass bands count this many times more in the phase search than in the tempo search: the
    /// kick is what lands on the beat, while hi-hats and snares often sit on the off-beat (tuned 2026-12-02 on
    /// boutine.m4a, where the tracker had locked onto the off-beats for 20 s after a tempo change).</summary>
    private const double PhaseBass = 15;
    /// <summary>How much each band counts (the two bass bands, where the kick lives, count double).</summary>
    private static readonly double[] BandWeights = { 2, 2, 1, 1, 1, 1 };
    /// <summary>A band's spread is padded by this fraction of the average spread, so a band with nothing in it
    /// (silence, or no highs in a bass-only intro) isn't blown up into noise.</summary>
    private const double NormalizationPad = 0.1;

    private readonly double _hop;
    private readonly BeatOptions _options;
    private readonly int _capacity, _updateEvery, _tempoFrames;
    /// <summary>The phase search needs this much history whatever the tempo window is.</summary>
    private const double MinHistorySeconds = 16;
    private readonly List<float> _env = new();
    private List<float>[]? _bands;
    private double[] _combined = Array.Empty<double>();
    private double[] _phaseSignal = Array.Empty<double>();
    private double _lastTime;
    private int _frameCount;

    private bool _hasTempo, _silent, _confident;
    private int _disagree;

    private bool _hasGrid;
    private double _anchor, _lastFired = double.NegativeInfinity;
    private long _fireOffset;
    private int _gridM = 1;

    public BeatTracker(double hopSeconds, BeatOptions options)
    {
        _hop = hopSeconds;
        _options = options;
        _capacity = (int)Math.Ceiling(Math.Max(options.WindowSeconds, MinHistorySeconds) / hopSeconds);
        _tempoFrames = (int)Math.Ceiling(options.WindowSeconds / hopSeconds);
        _updateEvery = Math.Max(1, (int)Math.Round(UpdateSeconds / hopSeconds));
    }

    /// <summary>The tracked tempo in BPM (not octave-folded: what the music repeats at), 0 until there is one.</summary>
    public double Bpm { get; private set; }
    /// <summary>0-1: how strongly the music repeats at the tempo (the winning tempo's score, before the 120 BPM preference).</summary>
    public double Confidence { get; private set; }
    /// <summary>0-1: how clearly one beat position stands out from the others.</summary>
    public double PhaseConfidence { get; private set; }
    public IReadOnlyList<TempoCandidate> Candidates { get; private set; } = Array.Empty<TempoCandidate>();

    // ---- for the debug visualiser ----
    /// <summary>The tempo score curve from the latest update: BPM, score, and score times the 120 BPM preference.</summary>
    public double[] CurveBpm { get; private set; } = Array.Empty<double>();
    public double[] CurveScore { get; private set; } = Array.Empty<double>();
    public double[] CurveWeighted { get; private set; } = Array.Empty<double>();
    /// <summary>Loudest onset strength in the whole window, and in its last 2.5 s (what the silence test compares).</summary>
    public float WindowMax { get; private set; }
    public float RecentMax { get; private set; }
    public bool Silent => _silent;
    public bool HasGrid => _hasGrid;
    public double GridAnchor => _anchor;
    public double GridPeriod => Bpm > 0 ? 60 / Bpm : 0;
    public long FireOffset => _fireOffset;
    /// <summary>1 when every beat advances a slide, 2 when every second one does (tempo above the halving limit).</summary>
    public int GridM => _gridM;
    public double HopSeconds => _hop;
    /// <summary>Centre time of the newest envelope frame.</summary>
    public double NewestTime => _lastTime;

    /// <summary>The last <paramref name="frames"/> onset-strength values, oldest first.</summary>
    public float[] RecentEnvelope(int frames)
    {
        int n = Math.Min(frames, _env.Count);
        var copy = new float[n];
        _env.CopyTo(_env.Count - n, copy, 0, n);
        return copy;
    }

    public bool Halved => Bpm > _options.HalveAboveBpm;
    public double EffectiveBpm => Halved ? Bpm / 2 : Bpm;
    public bool Locked => _hasTempo && _hasGrid && !_silent && _confident;

    /// <summary>The next "confident" state, with hysteresis: off to on at <paramref name="lockAt"/> or more, on to off
    /// below <paramref name="releaseBelow"/>, otherwise unchanged. So a score hovering near one value doesn't flip
    /// between beat advances and the fallback timer on every tempo update.</summary>
    internal static bool NextConfident(bool was, double confidence, double lockAt, double releaseBelow)
        => was ? confidence >= releaseBelow : confidence >= lockAt;

    public void AddFrame(double centreTime, float value, float[] bandFlux)
    {
        _bands ??= Enumerable.Range(0, bandFlux.Length).Select(_ => new List<float>()).ToArray();
        _env.Add(value);
        for (int b = 0; b < _bands.Length; b++) _bands[b].Add(bandFlux[b]);
        _lastTime = centreTime;
        if (_env.Count > _capacity + 256)
        {
            int drop = _env.Count - _capacity;
            _env.RemoveRange(0, drop);
            foreach (var band in _bands) band.RemoveRange(0, drop);
        }
        if (++_frameCount % _updateEvery == 0) Update();
    }

    private void Update()
    {
        int n = _env.Count;
        if (n < (int)(MinSeconds / _hop)) return;

        double mean = 0;
        float windowMax = 0, recentMax = 0;
        int recentFrames = (int)(2.5 / _hop);
        for (int i = 0; i < n; i++)
        {
            mean += _env[i];
            windowMax = Math.Max(windowMax, _env[i]);
            if (i >= n - recentFrames) recentMax = Math.Max(recentMax, _env[i]);
        }
        mean /= n;
        WindowMax = windowMax; RecentMax = recentMax;
        _silent = windowMax < ActivityFloor || recentMax < SilenceFraction * windowMax;

        _phaseSignal = CombineBands(n, PhaseBass);
        int nFull = n;
        var candidates = TempoPass(Math.Min(n, _tempoFrames), n, true, out bool flat, out _);
        if (flat) { _hasTempo = false; _confident = false; return; }
        if (candidates == null) return;
        Candidates = candidates;
        double best = candidates[0].Bpm;
        Confidence = candidates[0].Score;
        _confident = NextConfident(_confident, Confidence, _options.LockConfidence, _options.ReleaseConfidence);

        // Early switch: a shorter, more recent window that clearly prefers another tempo for a couple of updates.
        // (The long window then supplies the exact value; it needs only to have a peak near the quick one.)
        double early = 0;
        if (_hasTempo && ElectFrames < _tempoFrames)
        {
            var quick = TempoPass(Math.Min(n, ElectFrames), n, false, out _, out var quickScore);
            if (quick != null && quickScore != null && Math.Abs(quick[0].Bpm / Bpm - 1) > 0.03 && !IsHarmonic(quick[0].Bpm / Bpm)
                && quickScore(quick[0].Bpm) >= QuickMin && quickScore(quick[0].Bpm) > QuickMargin * quickScore(Bpm))
            {
                if (++_quickWins >= QuickWins)
                {
                    early = quick[0].Bpm;
                    foreach (var c in candidates)
                        if (Math.Abs(c.Bpm / early - 1) <= 0.04) { early = c.Bpm; break; }
                }
            }
            else _quickWins = 0;
        }

        bool adopted = false;
        if (!_hasTempo) { Bpm = best; _hasTempo = true; adopted = true; _disagree = 0; }
        else if (early > 0) { Bpm = early; adopted = true; _disagree = 0; _quickWins = 0; }
        else if (Math.Abs(best / Bpm - 1) <= 0.03) { Bpm = 0.7 * Bpm + 0.3 * best; _disagree = 0; }
        else if (++_disagree >= 3) { Bpm = best; adopted = true; _disagree = 0; }
        if (adopted) _hasGrid = false;

        UpdatePhase(nFull, adopted);
    }

    /// <summary>The autocorrelation tempo search over the last <paramref name="n"/> frames: up to three candidate tempos,
    /// best first; null if there is nothing to find (<paramref name="flat"/> when the signal has no variation at all).</summary>
    private List<TempoCandidate>? TempoPass(int n, int nFull, bool display, out bool flat, out Func<double, double>? scoreAtBpm)
    {
        flat = false; scoreAtBpm = null;
        _combined = CombineBands(n, 1, nFull - n);
        var x = Smooth5(_combined);
        double mean2 = 0;
        for (int i = 0; i < n; i++) mean2 += x[i];
        mean2 /= n;
        double r0 = 0;
        for (int i = 0; i < n; i++) { x[i] -= mean2; r0 += x[i] * x[i]; }
        if (r0 <= 1e-9) { flat = true; return null; }

        int minLag = (int)Math.Floor(60 / MaxBpm / _hop), maxLag = (int)Math.Ceiling(60 / MinBpm / _hop);
        int maxR = Math.Min(n / 2, maxLag * 4 + 2);
        if (maxR <= maxLag + 1) return null;
        var r = new double[maxR + 1];
        double variance = r0 / n;
        for (int l = 1; l <= maxR; l++)
        {
            double s = 0;
            for (int i = l; i < n; i++) s += x[i] * x[i - l];
            r[l] = s / (n - l) / variance;
        }

        double R(double lag)
        {
            int i = (int)lag;
            if (i >= maxR) return r[maxR];
            double f = lag - i;
            return r[i] * (1 - f) + r[i + 1] * f;
        }
        double Score(double lag)
        {
            double sum = 0, weight = 0;
            for (int k = 1, w4 = 4; k <= 4; k *= 2, w4 /= 2)
            {
                double l = k * lag;
                if (l > maxR - 1) continue;
                double w = w4 / 4.0;       // 1, 0.5, 0.25 for k = 1, 2, 4
                sum += w * R(l);
                weight += w;
            }
            return weight > 0 ? sum / weight : 0;
        }

        int steps = (int)((maxLag - minLag) / LagStep) + 1;
        var lags = new double[steps]; var scores = new double[steps]; var weighted = new double[steps]; var bpms = new double[steps];
        for (int i = 0; i < steps; i++)
        {
            lags[i] = minLag + i * LagStep;
            double bpm = 60 / (lags[i] * _hop);
            bpms[i] = bpm;
            scores[i] = Score(lags[i]);
            double octaves = Math.Log2(bpm / PriorBpm) / PriorSigmaOctaves;
            weighted[i] = scores[i] * Math.Exp(-0.5 * octaves * octaves);
        }

        if (display) { CurveBpm = bpms; CurveScore = scores; CurveWeighted = weighted; }

        var peaks = new List<int>();
        for (int i = 1; i < steps - 1; i++)
            if (weighted[i] > weighted[i - 1] && weighted[i] >= weighted[i + 1]) peaks.Add(i);
        if (peaks.Count == 0) return null;
        peaks.Sort((a, b) => weighted[b].CompareTo(weighted[a]));
        var candidates = new List<TempoCandidate>();
        foreach (int p0 in peaks)
        {
            // Refine on the score without the 120 BPM preference (its slope would drag the peak toward 120).
            int p = RefinePeak(scores, p0, LagStep, lags[p0], out double refinedLag);
            double bpm = 60 / (refinedLag * _hop);
            if (candidates.Any(c => Math.Abs(c.Bpm / bpm - 1) < 0.06)) continue;
            candidates.Add(new TempoCandidate(bpm, scores[p]));
            if (candidates.Count == 3) break;
        }
        scoreAtBpm = bpm => Score(60 / (bpm * _hop));
        return candidates;

    }

    /// <summary>The weighted, equalised sum of the band fluxes over the current window (see the class comment).</summary>
    private double[] CombineBands(int n, double bassBoost = 1, int start = 0)
    {
        var bands = _bands!;
        var sd = new double[bands.Length];
        double meanSd = 0;
        for (int b = 0; b < bands.Length; b++)
        {
            double m = 0, q = 0;
            for (int i = 0; i < n; i++) { double v = bands[b][start + i]; m += v; q += v * v; }
            m /= n;
            sd[b] = Math.Sqrt(Math.Max(0, q / n - m * m));
            meanSd += sd[b];
        }
        meanSd /= bands.Length;
        var sum = new double[n];
        for (int b = 0; b < bands.Length; b++)
        {
            double weight = (b < BandWeights.Length ? BandWeights[b] : 1) * (b < 2 ? bassBoost : 1) / (sd[b] + NormalizationPad * meanSd + 1e-9);
            for (int i = 0; i < n; i++) sum[i] += weight * bands[b][start + i];
        }
        return sum;
    }

    /// <summary>Triangular smoothing over 5 frames (1, 2, 3, 2, 1 / 9).</summary>
    private static double[] Smooth5(double[] v)
    {
        var o = new double[v.Length];
        for (int i = 0; i < v.Length; i++)
        {
            double a = 3 * v[i];
            a += 2 * (v[Math.Max(0, i - 1)] + v[Math.Min(v.Length - 1, i + 1)]);
            a += v[Math.Max(0, i - 2)] + v[Math.Min(v.Length - 1, i + 2)];
            o[i] = a / 9;
        }
        return o;
    }

    /// <summary>The best score within 4% of lag around <paramref name="around"/>, with its lag interpolated between
    /// grid points (a parabola through the three points at the top). Returns the grid index of that best point.</summary>
    private static int RefinePeak(double[] scores, int around, double lagStep, double lagAtAround, out double refinedLag)
    {
        int reach = Math.Max(1, (int)Math.Round(0.04 * lagAtAround / lagStep));
        int best = around;
        for (int i = Math.Max(0, around - reach); i <= Math.Min(scores.Length - 1, around + reach); i++)
            if (scores[i] > scores[best]) best = i;
        double offset = 0;
        if (best > 0 && best < scores.Length - 1)
        {
            double a = scores[best - 1], b = scores[best], c = scores[best + 1];
            double denom = a - 2 * b + c;
            if (denom < -1e-12) offset = Math.Clamp(0.5 * (a - c) / denom, -1, 1);
        }
        refinedLag = lagAtAround + (best - around + offset) * lagStep;
        return best;
    }

    private void UpdatePhase(int n, bool restart)
    {
        double pf = 60 / Bpm / _hop;                      // beat period in frames
        int beats = Math.Min(CombBeats, (int)Math.Floor((n - 2) / pf));
        if (beats < 3) return;

        var smooth = new float[n];
        for (int i = 0; i < n; i++)
            smooth[i] = (float)(0.25 * _phaseSignal[Math.Max(0, i - 1)] + 0.5 * _phaseSignal[i] + 0.25 * _phaseSignal[Math.Min(n - 1, i + 1)]);

        // Comb score at every offset (quarter-frame steps), phi = frames before the end of the window.
        double[] raw = new double[(int)Math.Ceiling(pf / 0.25) + 1];
        double rawMax = 0, rawSum = 0;
        int ri = 0;
        for (double phi = 0; phi < pf; phi += 0.25, ri++)
        {
            double s = 0, w = 1;
            for (int k = 0; k < beats; k++, w *= CombDecay)
            {
                double p = (n - 1) - phi - k * pf;
                if (p < 1) break;
                int i = (int)p;
                double f = p - i;
                s += w * (smooth[i] * (1 - f) + smooth[Math.Min(n - 1, i + 1)] * f);
            }
            raw[ri] = s; rawSum += s; if (s > rawMax) rawMax = s;
        }
        double rawMean = rawSum / ri;

        // Stickiness: offsets near where the current grid already puts its beats get a bonus that grows with the
        // grid's earned trust, so a break or a kickless stretch (where the off-beat hats and the bass line out-score
        // the missing kick) doesn't pull a grid that has been right for a while off the beat.
        bool known = _hasGrid && !restart;
        double gridPhi = known ? Mod2(_lastTime - _anchor, 60 / Bpm) / _hop : double.NaN;
        double reach = StickReach * pf, bestAdj = double.NegativeInfinity, bestPhi = 0, bestRaw = 0;
        int rawBest = 0;
        for (int q = 0; q < ri; q++)
        {
            double adj = raw[q];
            if (raw[q] > raw[rawBest]) rawBest = q;
            if (known)
            {
                double d = Math.Abs(q * 0.25 - gridPhi); d = Math.Min(d, pf - d);
                if (d < reach) adj += Stick * _trust * (rawMax - rawMean) * (1 - d / reach);
            }
            if (adj > bestAdj) { bestAdj = adj; bestPhi = q * 0.25; bestRaw = raw[q]; }
        }
        PhaseConfidence = bestRaw > 0 ? (bestRaw - rawMean) / bestRaw : 0;

        // Free-run (see HoldRelative) when the comb is unusually unsure about a grid we trust.
        if (!known) _typical = double.NaN;
        double thr = HoldRelative * (double.IsNaN(_typical) ? 0 : _typical);
        bool held = known && _trust >= HoldTrust && PhaseConfidence < thr;
        if (known && !held) _typical = double.IsNaN(_typical) ? PhaseConfidence : _typical + TypicalRate * (PhaseConfidence - _typical);
        // Trust grows slowly while the plain evidence agrees with the grid and drains faster while it doesn't.
        if (!known) _trust = 0;
        else if (!held)
        {
            double d = Math.Abs(rawBest * 0.25 - gridPhi); d = Math.Min(d, pf - d);
            _trust = d < reach ? Math.Min(1, _trust + TrustUp) : Math.Max(0, _trust - TrustDown);
        }
        if (held) return;   // too little evidence: free-run on the current grid
        double newAnchor = _lastTime - bestPhi * _hop;
        double period = 60 / Bpm;
        if (!_hasGrid || restart)
        {
            _anchor = newAnchor;
            _fireOffset = 0;
            _gridM = Halved ? 2 : 1;
            _lastFired = double.NegativeInfinity;
            _hasGrid = true;
            return;
        }
        // Move the existing grid toward the new estimate, keeping which beats we advance on.
        double k2 = Math.Round((newAnchor - _anchor) / period);
        double projected = _anchor + k2 * period;
        _anchor = projected + GridPull * (newAnchor - projected);
        _fireOffset = Mod(_fireOffset - (long)k2, _gridM);
    }

    /// <summary>Call as audio time advances to <paramref name="now"/> (seconds of audio heard). Returns the advance if
    /// one is due.</summary>
    public BeatAdvance? Tick(double now)
    {
        if (!Locked) return null;
        double period = 60 / Bpm;
        int m = Halved ? 2 : 1;
        if (m != _gridM) { _gridM = m; _fireOffset = 0; }
        double step = m * period, lead = _options.LeadSeconds;

        // The next grid beat that is not too close to the last advance and not already long past.
        double minTime = Math.Max(_lastFired + 0.5 * step, now + lead - 0.1 * period);
        long j = (long)Math.Ceiling((minTime - _anchor) / period);
        while (Mod(j - _fireOffset, m) != 0) j++;
        double t = _anchor + j * period;
        if (now < t - lead) return null;
        _lastFired = t;
        return new BeatAdvance(t, now);
    }

    private static long Mod(long a, int m) => ((a % m) + m) % m;
}
