using Emberlight.Core;

namespace Emberlight.Tests;

/// <summary>Sample-format helpers behind system-audio capture.</summary>
internal static class AudioTests
{
    sealed class FakeSource : ISystemAudioSource
    {
        public int SampleRate => 48000;
        public event Action<float[]>? SamplesAvailable;
        public bool Started, Disposed;
        public void Start() { Started = true; }
        public void Dispose() { Disposed = true; }
        public void Feed(float[] block) => SamplesAvailable?.Invoke(block);
    }

    sealed class BrokenSource : ISystemAudioSource
    {
        public int SampleRate => 48000;
        public event Action<float[]>? SamplesAvailable { add { } remove { } }
        public bool Disposed;
        public void Start() => throw new InvalidOperationException("No audio output device was found.");
        public void Dispose() { Disposed = true; }
    }

    public static void RunAll()
    {
        T.Group("AudioConvert");
        T.Run("stereo frames are averaged to mono", () =>
            T.SeqEq(new[] { 0.5f, -0.25f }, AudioConvert.ToMono(new[] { 1f, 0f, -0.5f, 0f }, 2)));
        T.Run("one channel passes through; a partial trailing frame is dropped", () =>
        {
            T.SeqEq(new[] { 1f, 2f }, AudioConvert.ToMono(new[] { 1f, 2f }, 1));
            T.SeqEq(new[] { 2f }, AudioConvert.ToMono(new[] { 1f, 3f, 9f }, 2));
        });
        T.Run("empty input gives empty output", () => T.Eq(0, AudioConvert.ToMono(ReadOnlySpan<float>.Empty, 2).Length));

        T.Group("StreamResampler");
        T.Run("same rate returns the input", () =>
        {
            var r = new StreamResampler(48000, 48000);
            var input = new[] { 0f, 1f, 2f, 3f, 4f };
            var all = r.Process(input).Concat(r.Process(new[] { 5f })).ToArray();
            T.SeqEq(new[] { 0f, 1f, 2f, 3f, 4f }, all);
        });
        T.Run("a ramp stays a ramp at another rate, across block boundaries", () =>
        {
            // 44.1 kHz to 22.05 kHz: every output sample sits on an even input index of the ramp value = index.
            var r = new StreamResampler(44100, 22050);
            var ramp = Enumerable.Range(0, 1000).Select(i => (float)i).ToArray();
            var output = new List<float>();
            for (int at = 0; at < ramp.Length; at += 37) output.AddRange(r.Process(ramp.AsSpan(at, Math.Min(37, ramp.Length - at))));
            T.True(output.Count is >= 498 and <= 500, $"count {output.Count}");
            for (int i = 0; i < output.Count; i++) T.True(Math.Abs(output[i] - 2 * i) < 1e-3, $"sample {i} = {output[i]}");
        });
        T.Run("block size does not change the result", () =>
        {
            var rnd = new Random(3);
            var input = Enumerable.Range(0, 5000).Select(_ => (float)rnd.NextDouble()).ToArray();
            float[] Run(int block)
            {
                var r = new StreamResampler(48000, 16000);
                var o = new List<float>();
                for (int at = 0; at < input.Length; at += block) o.AddRange(r.Process(input.AsSpan(at, Math.Min(block, input.Length - at))));
                return o.ToArray();
            }
            var whole = Run(5000);
            foreach (int block in new[] { 1, 7, 480, 1001 })
            {
                var parts = Run(block);
                int n = Math.Min(whole.Length, parts.Length);
                T.True(Math.Abs(whole.Length - parts.Length) <= 1, $"length {whole.Length} vs {parts.Length}");
                for (int i = 0; i < n; i++) T.True(Math.Abs(whole[i] - parts[i]) < 1e-5, $"block {block}, sample {i}");
            }
        });

        T.Group("BeatEngine");
        T.Run("audio from the source reaches the tracker: kicks give a tempo, a lock and advances", () =>
        {
            var source = new FakeSource();
            var engine = BeatEngine.TryStart(() => source, new BeatOptions(), out var error);
            T.True(engine != null && error == null, "started");
            T.True(source.Started, "source started");
            int advances = 0;
            engine!.AdvanceDue += () => Interlocked.Increment(ref advances);
            int rate = source.SampleRate;
            var audio = new float[rate * 20];
            for (double t = 0.3; t < 20; t += 0.6)      // 100 BPM
                for (int j = 0, start = (int)(t * rate); j < (int)(0.15 * rate) && start + j < audio.Length; j++)
                    audio[start + j] += (float)(0.8 * Math.Sin(2 * Math.PI * 60 * j / rate) * Math.Exp(-j / (0.03 * rate)));
            for (int at = 0; at < audio.Length; at += 480) source.Feed(audio.AsSpan(at, 480).ToArray());
            for (int i = 0; i < 100 && Volatile.Read(ref advances) < 10; i++) Thread.Sleep(50);   // the worker thread catches up
            var snapshot = engine.Snapshot();
            T.True(Math.Abs(snapshot.RawBpm - 100) < 1.5, $"tempo {snapshot.RawBpm}");
            T.True(snapshot.Locked, "locked");
            T.True(Volatile.Read(ref advances) >= 10, $"advances {advances}");
            engine.Dispose();
            T.True(source.Disposed, "source disposed with the engine");
        });
        T.Run("a source that cannot start gives a message, not an exception, and is disposed", () =>
        {
            var source = new BrokenSource();
            var engine = BeatEngine.TryStart(() => source, new BeatOptions(), out var error);
            T.True(engine == null, "no engine");
            T.Eq("No audio output device was found.", error);
            T.True(source.Disposed, "disposed");
        });

        T.Group("Beat settings and text");
        T.Run("beat settings out of range fall back to the defaults; release never exceeds lock", () =>
        {
            var s = new AppSettings
            {
                BeatHalveAboveBpm = 5, BeatWindowSeconds = 500, BeatFallbackSeconds = -1, BeatLeadMs = double.NaN,
                BeatLockConfidence = 0.3, BeatReleaseConfidence = 0.9,
            };
            s.Sanitize();
            T.Eq(120.0, s.BeatHalveAboveBpm); T.Eq(15.0, s.BeatWindowSeconds); T.Eq(0.5, s.BeatFallbackSeconds); T.Eq(100.0, s.BeatLeadMs);
            T.Eq(0.3, s.BeatLockConfidence); T.Eq(0.05, s.BeatReleaseConfidence);
            var kept = new AppSettings { BeatHalveAboveBpm = 140, BeatLeadMs = -80, BeatLockConfidence = 0.2, BeatReleaseConfidence = 0.1 };
            kept.Sanitize();
            T.Eq(140.0, kept.BeatHalveAboveBpm); T.Eq(-80.0, kept.BeatLeadMs); T.Eq(0.1, kept.BeatReleaseConfidence);
        });
        T.Run("tracker options come from the settings, with the lead in seconds", () =>
        {
            var o = BeatText.OptionsFrom(new AppSettings { BeatHalveAboveBpm = 130, BeatWindowSeconds = 10, BeatLeadMs = 120 });
            T.Eq(130.0, o.HalveAboveBpm); T.Eq(10.0, o.WindowSeconds); T.Eq(0.12, o.LeadSeconds);
        });
        T.Run("the info lines say listening, then the tempo and whether it is locked", () =>
        {
            var settings = new AppSettings();
            var listening = new BeatSnapshot(0, 0, false, 0, 0, Array.Empty<TempoCandidate>(), -99, false);
            string a = BeatText.DebugLines(listening, settings);
            T.True(a.StartsWith("\nbeat: listening...") &&a.Contains("no beat: timer"), a);
            var locked = new BeatSnapshot(140, 70, true, 0.7, 0.6, new[] { new TempoCandidate(140, 0.7) }, -20, true);
            string b = BeatText.DebugLines(locked, settings);
            T.True(b.Contains("70") && b.Contains("halved from 140") && b.Contains("locked") && b.Contains("candidates: 140"), b);
        });
        T.Run("preference numbers must be in range, in the user's number format", () =>
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var de = new System.Globalization.CultureInfo("de-DE");
            T.True(PreferencesInput.TryParseInRange("120", inv, 60, 300, out double v) && v == 120, "inside");
            T.True(PreferencesInput.TryParseInRange("60", inv, 60, 300, out _) && PreferencesInput.TryParseInRange("300", inv, 60, 300, out _), "ends allowed");
            T.True(!PreferencesInput.TryParseInRange("59.9", inv, 60, 300, out _), "below");
            T.True(!PreferencesInput.TryParseInRange("abc", inv, 60, 300, out _) && !PreferencesInput.TryParseInRange("NaN", inv, 60, 300, out _), "not a number");
            T.True(PreferencesInput.TryParseInRange("0,5", de, 0.1, 30, out double half) && half == 0.5, "comma decimal");
            T.True(PreferencesInput.RangeError("Lead", -500, 500, inv).Contains("-500") && PreferencesInput.RangeError("Lead", -500, 500, inv).Contains("500"));
        });
    }
}
