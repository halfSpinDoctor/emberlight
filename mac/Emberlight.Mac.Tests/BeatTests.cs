using Emberlight.Mac;

namespace Emberlight.Mac.Tests;

/// <summary>Beat detection on synthetic audio: kick-like bursts (60 Hz, fast decay) at a known tempo.</summary>
internal static class BeatTests
{
    private const int Rate = 48000;

    private static float[] KickTrack(double bpm, double seconds, double noiseAmp = 0, int seed = 1)
    {
        var data = new float[(int)(seconds * Rate)];
        var rng = new Random(seed);
        if (noiseAmp > 0)
            for (int i = 0; i < data.Length; i++) data[i] = (float)((rng.NextDouble() * 2 - 1) * noiseAmp);
        double period = 60 / bpm;
        for (double t = 0.3; t < seconds; t += period)
        {
            int start = (int)(t * Rate);
            for (int j = 0; j < (int)(0.15 * Rate) && start + j < data.Length; j++)
                data[start + j] += (float)(0.8 * Math.Sin(2 * Math.PI * 60 * j / Rate) * Math.Exp(-j / (0.03 * Rate)));
        }
        return data;
    }

    private static (BeatAnalyzer analyzer, int advances) Run(float[] audio, BeatOptions options, int block = 960)
    {
        var a = new BeatAnalyzer(Rate, options);
        int advances = 0;
        a.AdvanceDue += () => advances++;
        for (int i = 0; i < audio.Length; i += block)
            a.Process(audio.AsSpan(i, Math.Min(block, audio.Length - i)));
        return (a, advances);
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

        T.Group("Beat detection");
        T.Run("100 BPM is found, not halved, and advances about once per beat", () =>
        {
            var (a, advances) = Run(KickTrack(100, 20), new BeatOptions(120, 15));
            var s = a.Snapshot();
            T.True(Math.Abs(s.RawBpm - 100) < 2.5, $"raw BPM {s.RawBpm}");
            T.True(!s.Halved);
            T.True(s.Locked, "locked");
            T.True(advances is >= 20 and <= 36, $"advances {advances}");
        });
        T.Run("140 BPM is halved to 70 and advances every other beat", () =>
        {
            var (a, advances) = Run(KickTrack(140, 20), new BeatOptions(120, 15));
            var s = a.Snapshot();
            T.True(Math.Abs(s.RawBpm - 140) < 3, $"raw BPM {s.RawBpm}");
            T.True(s.Halved);
            T.True(Math.Abs(s.EffectiveBpm - 70) < 1.5, $"effective {s.EffectiveBpm}");
            T.True(advances is >= 14 and <= 26, $"advances {advances}");
        });
        T.Run("raising the halving threshold stops the halving", () =>
        {
            var (a, advances) = Run(KickTrack(140, 20), new BeatOptions(160, 15));
            T.True(!a.Snapshot().Halved);
            T.True(advances > 26, $"advances {advances}");
        });
        T.Run("70 BPM folds up to 140 and still advances once per beat", () =>
        {
            var (a, advances) = Run(KickTrack(70, 24), new BeatOptions(120, 15));
            var s = a.Snapshot();
            T.True(Math.Abs(s.EffectiveBpm - 70) < 2, $"effective {s.EffectiveBpm}");
            T.True(advances is >= 15 and <= 26, $"advances {advances}");
        });
        T.Run("the result does not depend on the audio block size", () =>
        {
            var audio = KickTrack(110, 15);
            var (_, small) = Run(audio, new BeatOptions(), block: 480);
            var (_, big) = Run(audio, new BeatOptions(), block: 4096);
            T.Eq(small, big);
        });
        T.Run("silence never locks or advances", () =>
        {
            var (a, advances) = Run(new float[Rate * 10], new BeatOptions());
            T.Eq(0, advances);
            T.True(!a.Snapshot().Locked);
            T.True(a.Snapshot().LevelDb <= -90, $"level {a.Snapshot().LevelDb}");
        });
        T.Run("faint noise never advances", () =>
        {
            var (a, advances) = Run(MakeNoise(15, 0.01), new BeatOptions());
            T.True(advances <= 2, $"advances {advances} (locked: {a.Snapshot().Locked})");
        });
        T.Run("a kick track under steady noise is still found", () =>
        {
            var (a, _) = Run(KickTrack(120, 20, noiseAmp: 0.05, seed: 7), new BeatOptions(200, 15));
            T.True(Math.Abs(a.Snapshot().RawBpm - 120) < 3, $"raw BPM {a.Snapshot().RawBpm}");
        });
        T.Run("the lock is lost when the beat stops", () =>
        {
            var audio = KickTrack(100, 12).Concat(new float[Rate * 6]).ToArray();
            var (a, _) = Run(audio, new BeatOptions());
            T.True(!a.Snapshot().Locked);
        });
        T.Run("a long window keeps the tempo through a short drop-out", () =>
        {
            var part = KickTrack(100, 12);
            var audio = part.Concat(new float[Rate * 2]).Concat(KickTrack(100, 6)).ToArray();
            var (a, _) = Run(audio, new BeatOptions(120, 20));
            T.True(Math.Abs(a.Snapshot().RawBpm - 100) < 3, $"raw BPM {a.Snapshot().RawBpm}");
        });
    }

    private static float[] MakeNoise(double seconds, double amp)
    {
        var rng = new Random(3);
        var data = new float[(int)(seconds * Rate)];
        for (int i = 0; i < data.Length; i++) data[i] = (float)((rng.NextDouble() * 2 - 1) * amp);
        return data;
    }
}
