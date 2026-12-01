using Emberlight.Mac;

namespace Emberlight.Mac.Tests;

/// <summary>Beat detection on synthetic audio with a known tempo and beat positions (the first beat is at 0.3 s).</summary>
internal static class BeatTests
{
    private const int Rate = 48000;
    private const double FirstBeat = 0.3;

    // ---- synthetic sounds ----
    private static void Kick(float[] d, double t, double amp = 0.8)
    {
        int start = (int)(t * Rate);
        for (int j = 0; j < (int)(0.15 * Rate) && start + j < d.Length; j++)
            d[start + j] += (float)(amp * Math.Sin(2 * Math.PI * 60 * j / Rate) * Math.Exp(-j / (0.03 * Rate)));
    }

    private static void Ping(float[] d, double t, double hz, double amp, double decaySeconds)
    {
        int start = (int)(t * Rate);
        for (int j = 0; j < (int)(decaySeconds * 6 * Rate) && start + j < d.Length; j++)
            d[start + j] += (float)(amp * Math.Sin(2 * Math.PI * hz * j / Rate) * Math.Exp(-j / (decaySeconds * Rate)));
    }

    /// <summary>Loud high-frequency bursts (differenced noise: almost nothing below 1 kHz) at random times that repeat at
    /// no tempo: hats and synth stabs, as heard under a pulse.</summary>
    private static void HighBursts(float[] d, Random rng, double perSecond, double amp)
    {
        for (int i = 0; i < d.Length / (double)Rate * perSecond; i++)
        {
            var burst = new float[(int)(0.4 * Rate)];
            Burst(burst, 0, amp, 0.03, rng);
            int start = (int)(rng.NextDouble() * (d.Length - burst.Length - 1));
            for (int j = 1; j < burst.Length; j++) d[start + j] += burst[j] - burst[j - 1];   // differencing = high-pass
        }
    }

    private static void Burst(float[] d, double t, double amp, double decaySeconds, Random rng)
    {
        int start = (int)(t * Rate);
        for (int j = 0; j < (int)(decaySeconds * 5 * Rate) && start + j < d.Length; j++)
            d[start + j] += (float)((rng.NextDouble() * 2 - 1) * amp * Math.Exp(-j / (decaySeconds * Rate)));
    }

    private static float[] Silence(double seconds) => new float[(int)(seconds * Rate)];

    /// <summary>A kick on every beat.</summary>
    private static float[] KickTrack(double bpm, double seconds, double noiseAmp = 0, int seed = 1)
    {
        var d = noiseAmp > 0 ? Noise(seconds, noiseAmp, seed) : Silence(seconds);
        for (double t = FirstBeat; t < seconds; t += 60 / bpm) Kick(d, t);
        return d;
    }

    /// <summary>No kick at all: a snare-like noise burst on every beat and quiet hi-hats on every 8th note.</summary>
    private static float[] HatSnareTrack(double bpm, double seconds)
    {
        var d = Silence(seconds);
        var rng = new Random(5);
        double beat = 60 / bpm;
        for (double t = FirstBeat; t < seconds; t += beat)
        {
            Burst(d, t, 0.5, 0.05, rng);
            Burst(d, t + beat / 2, 0.12, 0.015, rng);
        }
        return d;
    }

    /// <summary>Syncopated: kicks at 0, 0.75, 2 and 2.75 beats of each 4-beat bar, a snare on beats 1 and 3, hi-hats
    /// on 8th notes. Hits 3/4 of a beat apart make a shortcut-looking "faster tempo" (133 BPM at 100).</summary>
    private static float[] SyncopatedTrack(double bpm, double seconds)
    {
        var d = Silence(seconds);
        var rng = new Random(9);
        double beat = 60 / bpm;
        for (double bar = FirstBeat; bar < seconds; bar += 4 * beat)
        {
            foreach (double b in new[] { 0, 0.75, 2, 2.75 }) Kick(d, bar + b * beat);
            foreach (double b in new[] { 1.0, 3.0 }) Burst(d, bar + b * beat, 0.4, 0.05, rng);
            for (int i = 0; i < 8; i++) Burst(d, bar + i * beat / 2, 0.08, 0.012, rng);
        }
        return d;
    }

    /// <summary>Only kicks at 0, 0.75, 2 and 2.75 beats of each bar: nothing lands on a beat spacing of one, so only the
    /// 2- and 4-beat repeats show the real pulse.</summary>
    private static float[] SyncopatedKicksOnly(double bpm, double seconds)
    {
        var d = Silence(seconds);
        double beat = 60 / bpm;
        for (double bar = FirstBeat; bar < seconds; bar += 4 * beat)
            foreach (double b in new[] { 0, 0.75, 2, 2.75 }) Kick(d, bar + b * beat);
        return d;
    }

    /// <summary>A kick on every beat plus loud high-frequency bursts (hats and synth stabs: differenced noise, so almost
    /// nothing below 1 kHz) at random times, 8 a second, repeating at no tempo. Added up with the bass, that busy
    /// content drowns the pulse; each band judged on its own spread, the bass still stands out.</summary>
    private static float[] KickUnderBursts(double bpm, double seconds, double burstAmp, int seed = 11)
    {
        var d = Silence(seconds);
        for (double t = FirstBeat; t < seconds; t += 60 / bpm) Kick(d, t, 0.5);
        HighBursts(d, new Random(seed), 8, burstAmp);
        return d;
    }

    /// <summary>A kick on every beat, each up to 18 ms off the grid (the timing wobble of real playing and of the analysis).</summary>
    private static float[] JitteredKicks(double bpm, double seconds, int seed)
    {
        var d = Silence(seconds);
        var rng = new Random(seed);
        for (double t = FirstBeat; t < seconds; t += 60 / bpm) Kick(d, t + (rng.NextDouble() * 2 - 1) * 0.018, 0.6);
        return d;
    }

    /// <summary>No bass at all: a quiet 1 kHz ping on every beat under loud irregular high-frequency bursts.</summary>
    private static float[] MidPingUnderBursts(double bpm, double seconds, int seed)
    {
        var d = Silence(seconds);
        for (double t = FirstBeat; t < seconds; t += 60 / bpm) Ping(d, t, 1000, 0.15, 0.02);
        HighBursts(d, new Random(seed), 8, 0.6);
        return d;
    }

    private static float[] Noise(double seconds, double amp, int seed = 3)
    {
        var rng = new Random(seed);
        var data = new float[(int)(seconds * Rate)];
        for (int i = 0; i < data.Length; i++) data[i] = (float)((rng.NextDouble() * 2 - 1) * amp);
        return data;
    }

    // ---- running and checking ----
    private static (BeatAnalyzer analyzer, List<BeatAdvance> advances) Run(float[] audio, BeatOptions options, int block = 960)
    {
        var a = new BeatAnalyzer(Rate, options);
        var advances = new List<BeatAdvance>();
        a.AdvanceDue += advances.Add;
        for (int i = 0; i < audio.Length; i += block)
            a.Process(audio.AsSpan(i, Math.Min(block, audio.Length - i)));
        return (a, advances);
    }

    /// <summary>Beat times (after the first few, while the grid settles) all land within <paramref name="tolerance"/>
    /// seconds of the true beats.</summary>
    private static void AssertOnBeat(List<BeatAdvance> advances, double bpm, double tolerance = 0.04, int skip = 3)
    {
        T.True(advances.Count > skip + 3, $"only {advances.Count} advances");
        double period = 60 / bpm, worst = 0;
        foreach (var adv in advances.Skip(skip))
        {
            double e = adv.BeatTime - FirstBeat;
            worst = Math.Max(worst, Math.Abs(e - Math.Round(e / period) * period));
        }
        T.True(worst <= tolerance, $"worst beat error {worst * 1000:0} ms (limit {tolerance * 1000:0} ms)");
    }

    public static void Run()
    {
        T.Group("Fft");
        T.Run("a sine on bin 8 peaks at bin 8", () =>
        {
            var fft = new Fft(256);
            var re = new float[256]; var im = new float[256];
            for (int i = 0; i < 256; i++) re[i] = (float)Math.Sin(2 * Math.PI * 8 * i / 256);
            fft.Transform(re, im);
            int peak = 0; float best = 0;
            for (int k = 0; k < 128; k++)
            {
                float m = MathF.Sqrt(re[k] * re[k] + im[k] * im[k]);
                if (m > best) { best = m; peak = k; }
            }
            T.Eq(8, peak);
            T.True(Math.Abs(best - 128) < 1, $"magnitude {best}");
        });
        T.Run("non power of two is rejected", () => T.Throws<ArgumentException>(() => new Fft(100)));

        T.Group("Visualiser maths");
        T.Run("frequency axis is logarithmic from 20 Hz to 20 kHz", () =>
        {
            T.Eq(0.0, VizMath.FreqToFraction(20));
            T.Eq(1.0, VizMath.FreqToFraction(20000));
            T.True(Math.Abs(VizMath.FreqToFraction(Math.Sqrt(20 * 20000.0)) - 0.5) < 1e-9, "the geometric mean sits in the middle");
            T.Eq(0.0, VizMath.FreqToFraction(1));
            T.Eq(1.0, VizMath.FreqToFraction(96000));
            T.Eq(0.0, VizMath.SpectrumFraction(30));
            T.Eq(1.0, VizMath.SpectrumFraction(12000));
            // A tone in one FFT bin lights the bar around it and no bar a long way off.
            var mags = new float[513]; mags[43] = 1f;   // 43 * 48000/1024 = 2016 Hz
            var barsDb = VizMath.SpectrumBarsDb(mags, 48000, 1024, 48);
            int loudest = Array.IndexOf(barsDb, barsDb.Max());
            double loudestHz = 30 * Math.Pow(12000 / 30.0, (loudest + 0.5) / 48);
            T.True(Math.Abs(loudestHz - 2016) < 300, "the loudest bar is at the tone");
            T.True(barsDb[0] <= -99 && barsDb[^1] <= -99, "bars far from the tone are silent");
            // Narrower than a bin (bass): interpolates, so bars between two loud bins are not all equal.
            var bass = new float[513]; bass[1] = 1f; bass[2] = 0.5f;
            var bassDb = VizMath.SpectrumBarsDb(bass, 48000, 1024, 48);
            T.True(bassDb.Take(8).Distinct().Count() > 3, "bass bars ramp between FFT bins");
        });
        T.Run("tempo, dB and time axes", () =>
        {
            T.Eq(0.0, VizMath.BpmToFraction(60, 60, 190));
            T.Eq(1.0, VizMath.BpmToFraction(190, 60, 190));
            T.True(Math.Abs(VizMath.BpmToFraction(125, 60, 190) - 0.5) < 1e-9);
            T.True(Math.Abs(VizMath.MagnitudeDb(0.1f) - -20) < 0.01, "0.1 is -20 dB");
            T.Eq(-100.0, VizMath.MagnitudeDb(0));
            T.Eq(0.0, VizMath.DbToFraction(-100));
            T.Eq(1.0, VizMath.DbToFraction(0));
            T.True(Math.Abs(VizMath.TimeToFraction(10, 10) - 5.5 / 6.0) < 1e-9, "newest frame is where the past ends");
            T.Eq(0.0, VizMath.TimeToFraction(4.5, 10));
        });
        T.Run("NiceMax picks a steady 1-2-5 ceiling", () =>
        {
            T.Eq(0.5, VizMath.NiceMax(0.3));
            T.Eq(1.0, VizMath.NiceMax(1.0));
            T.Eq(2.0, VizMath.NiceMax(1.01));
            T.Eq(5.0, VizMath.NiceMax(4.2));
            T.Eq(10.0, VizMath.NiceMax(7));
            T.Eq(1.0, VizMath.NiceMax(0));
        });
        T.Run("the tempo graph's axis grows at once and shrinks only when the scores fall well below it", () =>
        {
            T.Eq(1.0, VizMath.AutoScaleMax(0, 0.9));
            T.Eq(0.5, VizMath.AutoScaleMax(0, 0.4));
            T.Eq(0.1, VizMath.AutoScaleMax(0, 0.08));
            T.Eq(0.05, VizMath.AutoScaleMax(0, 0));
            T.Eq(1.0, VizMath.AutoScaleMax(0.5, 0.6), "a score past the top raises it immediately");
            T.Eq(1.0, VizMath.AutoScaleMax(1.0, 0.45), "a drop to 45% of the top keeps the scale (no flicker)");
            T.Eq(0.5, VizMath.AutoScaleMax(1.0, 0.35), "below 40% of the top it shrinks");
            T.Eq(0.5, VizMath.AutoScaleMax(0.5, 0.47), "a score with its 5% headroom still under the top keeps it");
            T.Eq(1.0, VizMath.AutoScaleMax(0.5, 0.49), "0.49 plus headroom no longer fits under 0.5");
            T.Eq(1.0, VizMath.AutoScaleMax(1.0, 0.49), "and it then stays up until the scores fall below 40% of the top");
        });
        T.Run("grid beats are listed with the ones that advance a slide flagged", () =>
        {
            var beats = VizMath.GridBeats(0.3, 0.5, 0, 2, 0, 2.1).ToList();
            T.SeqEq(new[] { 0.3, 0.8, 1.3, 1.8 }, beats.Select(b => Math.Round(b.Time, 6)));
            T.SeqEq(new[] { true, false, true, false }, beats.Select(b => b.Advances));
            T.SeqEq(new[] { false, true, false, true }, VizMath.GridBeats(0.3, 0.5, 1, 2, 0, 2.1).Select(b => b.Advances));
            T.SeqEq(new[] { true, true, true, true }, VizMath.GridBeats(0.3, 0.5, 0, 1, 0, 2.1).Select(b => b.Advances));
            T.Eq(0, VizMath.GridBeats(0.3, 0, 0, 1, 0, 2).Count());
        });

        T.Group("Beat detection: diagnostics");
        T.Run("the spectrum of a kick has its energy at low frequencies", () =>
        {
            var (a, _) = Run(KickTrack(100, 0.42), new BeatOptions());
            var d = a.Diagnostics();
            T.Eq(OnsetEnvelope.FrameSize / 2 + 1, d.Magnitudes.Length);
            int peak = Array.IndexOf(d.Magnitudes, d.Magnitudes.Max());
            T.True(peak * (double)d.SampleRate / d.FrameSize < 200, $"peak at bin {peak}");
            T.Eq(OnsetEnvelope.EdgesHz.Length - 1, d.BandFlux.Length);
            T.Eq(d.BandFlux.Length, d.BandLevels.Length);
        });
        T.Run("a locked track reports its tempo curve, grid, thresholds and a scrolling envelope", () =>
        {
            var (a, _) = Run(KickTrack(100, 24), new BeatOptions(120, 15, 0, 0.12, 0.06));
            var d = a.Diagnostics();
            var s = a.Snapshot();
            T.True(d.Locked && d.HasGrid, "locked with a grid");
            T.True(d.CurveBpm.Length > 100 && d.CurveBpm.Length == d.CurveScore.Length && d.CurveScore.Length == d.CurveWeighted.Length, "curve arrays");
            T.True(Math.Abs(d.Candidates[0].Bpm - 100) < 3, $"top candidate {d.Candidates[0].Bpm}");
            T.True(Math.Abs(d.GridPeriod - 0.6) < 0.02, $"grid period {d.GridPeriod}");
            T.Eq(s.Confidence, d.Confidence);
            T.Eq(0.12, d.LockConfidence);
            T.Eq(0.06, d.ReleaseConfidence);
            T.Eq(1, d.GridM);
            T.True(d.Envelope.Length > 400 && d.Envelope.Length <= 600, $"envelope frames {d.Envelope.Length}");
            T.True(d.NewestTime > 23.5, $"newest {d.NewestTime}");
            T.True(d.WindowMax > BeatTracker.ActivityFloor && !d.Silent);
        });
        T.Run("a halved tempo reports a grid that advances on every second beat", () =>
        {
            var (a, _) = Run(KickTrack(140, 24), new BeatOptions(120, 15));
            T.Eq(2, a.Diagnostics().GridM);
        });
        T.Run("silence is reported as silent with no grid", () =>
        {
            var (a, _) = Run(Silence(8), new BeatOptions());
            var d = a.Diagnostics();
            T.True(!d.Locked && !d.HasGrid);
            T.Eq(0, d.Candidates.Count);
        });

        T.Group("Beat detection: lock hysteresis");
        T.Run("locks at the lock value, holds down to the release value, releases below it", () =>
        {
            T.True(!BeatTracker.NextConfident(false, 0.09, 0.10, 0.05), "0.09 does not lock");
            T.True(BeatTracker.NextConfident(false, 0.10, 0.10, 0.05), "0.10 locks");
            T.True(!BeatTracker.NextConfident(false, 0.07, 0.10, 0.05), "0.07 does not lock from unlocked");
            T.True(BeatTracker.NextConfident(true, 0.07, 0.10, 0.05), "0.07 stays locked");
            T.True(BeatTracker.NextConfident(true, 0.05, 0.10, 0.05), "0.05 stays locked");
            T.True(!BeatTracker.NextConfident(true, 0.049, 0.10, 0.05), "below 0.05 releases");
            T.True(BeatTracker.NextConfident(false, 0.30, 0.30, 0.20), "the thresholds are not fixed values");
            T.True(!BeatTracker.NextConfident(false, 0.29, 0.30, 0.20), "a higher lock value locks later");
        });
        T.Run("a lock value above any real confidence never locks", () =>
        {
            var (a, adv) = Run(KickTrack(100, 24), new BeatOptions(120, 15, 0, LockConfidence: 1.0, ReleaseConfidence: 0.5));
            T.Eq(0, adv.Count);
            T.True(!a.Snapshot().Locked);
        });
        T.Run("the default options lock onto a clear beat", () =>
        {
            var (_, adv) = Run(KickTrack(100, 24), new BeatOptions());
            T.True(adv.Count > 15, $"advances {adv.Count}");
        });

        T.Group("Beat detection: tempo");
        T.Run("100 BPM kicks: tempo found, not halved, advances on the beats", () =>
        {
            var (a, adv) = Run(KickTrack(100, 24), new BeatOptions(120, 15));
            var s = a.Snapshot();
            T.True(Math.Abs(s.RawBpm - 100) < 2.5, $"raw BPM {s.RawBpm}");
            T.True(!s.Halved);
            T.True(s.Locked, "locked");
            T.True(adv.Count is >= 22 and <= 34, $"advances {adv.Count}");
            AssertOnBeat(adv, 100);
        });
        T.Run("140 BPM is halved to 70 and advances every other beat", () =>
        {
            var (a, adv) = Run(KickTrack(140, 24), new BeatOptions(120, 15));
            var s = a.Snapshot();
            T.True(Math.Abs(s.RawBpm - 140) < 3, $"raw BPM {s.RawBpm}");
            T.True(s.Halved);
            T.True(Math.Abs(s.EffectiveBpm - 70) < 1.5, $"effective {s.EffectiveBpm}");
            T.True(adv.Count is >= 12 and <= 24, $"advances {adv.Count}");
            AssertOnBeat(adv, 140);
        });
        T.Run("raising the halving threshold stops the halving", () =>
        {
            var (a, adv) = Run(KickTrack(140, 24), new BeatOptions(160, 15));
            T.True(!a.Snapshot().Halved);
            T.True(adv.Count > 24, $"advances {adv.Count}");
        });
        T.Run("70 BPM is not mistaken for 140", () =>
        {
            var (a, adv) = Run(KickTrack(70, 28), new BeatOptions(120, 15));
            T.True(Math.Abs(a.Snapshot().RawBpm - 70) < 2, $"raw BPM {a.Snapshot().RawBpm}");
            AssertOnBeat(adv, 70);
        });
        T.Run("no kick: snares and hi-hats alone give 120 BPM", () =>
        {
            var (a, adv) = Run(HatSnareTrack(120, 24), new BeatOptions(200, 15));
            T.True(Math.Abs(a.Snapshot().RawBpm - 120) < 3, $"raw BPM {a.Snapshot().RawBpm}");
            AssertOnBeat(adv, 120);
        });
        T.Run("a syncopated pattern at 100 BPM is not read as 133", () =>
        {
            var (a, adv) = Run(SyncopatedTrack(100, 30), new BeatOptions(200, 15));
            T.True(Math.Abs(a.Snapshot().RawBpm - 100) < 3, $"raw BPM {a.Snapshot().RawBpm}");
            AssertOnBeat(adv, 100, tolerance: 0.05);
        });
        T.Run("kicks that never land one beat apart still give 100 BPM, not 133", () =>
        {
            var (a, _) = Run(SyncopatedKicksOnly(100, 32), new BeatOptions(200, 15));
            T.True(Math.Abs(a.Snapshot().RawBpm - 100) < 3, $"raw BPM {a.Snapshot().RawBpm}");
        });
        T.Run("tempo is accurate to well under half a BPM (peak refinement)", () =>
        {
            foreach (double bpm in new[] { 100.0, 128.0, 140.0 })
            {
                var (a, _) = Run(KickTrack(bpm, 30), new BeatOptions(200, 15));
                T.True(Math.Abs(a.Snapshot().RawBpm - bpm) < 0.4, $"{bpm} BPM read as {a.Snapshot().RawBpm:0.00}");
            }
        });
        T.Run("timing jitter of a few milliseconds doesn't spoil the confidence (smoothing)", () =>
        {
            foreach (int seed in new[] { 1, 2, 3 })
            {
                var (a, _) = Run(JitteredKicks(120, 30, seed), new BeatOptions(200, 15));
                T.True(Math.Abs(a.Snapshot().RawBpm - 120) < 1.5, $"seed {seed}: raw BPM {a.Snapshot().RawBpm:0.0}");
                T.True(a.Snapshot().Confidence >= 0.55, $"seed {seed}: confidence {a.Snapshot().Confidence:0.00}");
            }
        });
        T.Run("a quiet pulse in one band under loud irregular bursts in another is found (bands judged separately)", () =>
        {
            foreach (int seed in new[] { 1, 2, 3 })
            {
                var (a, _) = Run(MidPingUnderBursts(120, 30, seed), new BeatOptions(200, 15));
                T.True(Math.Abs(a.Snapshot().RawBpm - 120) < 2, $"seed {seed}: raw BPM {a.Snapshot().RawBpm:0.0}");
                T.True(a.Snapshot().Confidence >= 0.2, $"seed {seed}: confidence {a.Snapshot().Confidence:0.00}");
            }
        });
        T.Run("a bass pulse under loud non-repeating bursts is found with real confidence", () =>
        {
            var (a, adv) = Run(KickUnderBursts(120, 30, burstAmp: 0.6), new BeatOptions(200, 15));
            var s = a.Snapshot();
            T.True(Math.Abs(s.RawBpm - 120) < 2, $"raw BPM {s.RawBpm}");
            T.True(s.Confidence >= 0.3, $"confidence {s.Confidence:0.00}");
            AssertOnBeat(adv, 120, tolerance: 0.05);
        });
        T.Run("a kick track under steady noise is still found", () =>
        {
            var (a, _) = Run(KickTrack(120, 24, noiseAmp: 0.05, seed: 7), new BeatOptions(200, 15));
            T.True(Math.Abs(a.Snapshot().RawBpm - 120) < 3, $"raw BPM {a.Snapshot().RawBpm}");
        });
        T.Run("a long window keeps the tempo through a short drop-out", () =>
        {
            var audio = KickTrack(100, 12).Concat(Silence(2)).Concat(KickTrack(100, 8)).ToArray();
            var (a, _) = Run(audio, new BeatOptions(120, 20));
            T.True(Math.Abs(a.Snapshot().RawBpm - 100) < 3, $"raw BPM {a.Snapshot().RawBpm}");
        });

        T.Group("Beat detection: phase, lead and silence");
        T.Run("advances are released early by the lead", () =>
        {
            var (_, adv) = Run(KickTrack(100, 24), new BeatOptions(120, 15, LeadSeconds: 0.1));
            T.True(adv.Count > 10);
            foreach (var a in adv.Skip(3))
            {
                double early = a.BeatTime - a.FireTime;
                T.True(early is > 0.085 and < 0.115, $"released {early * 1000:0} ms early");
            }
        });
        T.Run("with no lead, advances are released just after the beat", () =>
        {
            var (_, adv) = Run(KickTrack(100, 24), new BeatOptions(120, 15));
            foreach (var a in adv.Skip(3))
                T.True(a.FireTime - a.BeatTime is >= 0 and < 0.015, $"released {(a.FireTime - a.BeatTime) * 1000:0} ms late");
        });
        T.Run("the result does not depend on the audio block size", () =>
        {
            var audio = KickTrack(110, 20);
            var (_, small) = Run(audio, new BeatOptions(), block: 480);
            var (_, big) = Run(audio, new BeatOptions(), block: 4096);
            T.SeqEq(small.Select(x => x.BeatTime), big.Select(x => x.BeatTime));
        });
        T.Run("silence never locks or advances", () =>
        {
            var (a, adv) = Run(Silence(12), new BeatOptions());
            T.Eq(0, adv.Count);
            T.True(!a.Snapshot().Locked);
            T.True(a.Snapshot().LevelDb <= -90, $"level {a.Snapshot().LevelDb}");
        });
        T.Run("faint noise never advances", () =>
        {
            var (a, adv) = Run(Noise(20, 0.01), new BeatOptions());
            T.True(adv.Count <= 2, $"advances {adv.Count} (locked: {a.Snapshot().Locked}, confidence {a.Snapshot().Confidence:0.00})");
        });
        T.Run("the lock is lost when the music stops", () =>
        {
            var (a, adv) = Run(KickTrack(100, 14).Concat(Silence(6)).ToArray(), new BeatOptions());
            var snap = a.Snapshot();
            T.True(!snap.Locked, $"still locked: bpm {snap.RawBpm:0.0} conf {snap.Confidence:0.00}");
            T.True(adv.Count > 5, $"advances {adv.Count}");
            T.True(adv.Max(x => x.FireTime) < 14 + 3.5, $"last advance at {adv.Max(x => x.FireTime):0.0} s");
        });
    }
}
