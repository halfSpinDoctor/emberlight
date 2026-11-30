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
