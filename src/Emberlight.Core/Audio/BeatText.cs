using System.Globalization;

namespace Emberlight.Core;

/// <summary>The beat lines the slideshow's info overlay (I) shows while beat sync is on.</summary>
public static class BeatText
{
    /// <summary>Starts with a newline, so it can be appended to the info text.</summary>
    public static string DebugLines(BeatSnapshot s, AppSettings settings)
    {
        var c = CultureInfo.CurrentCulture;
        string tempo = s.RawBpm <= 0
            ? "listening..."
            : s.Halved
                ? $"{s.EffectiveBpm.ToString("0.#", c)} BPM (halved from {s.RawBpm.ToString("0.#", c)}, limit {settings.BeatHalveAboveBpm.ToString("0.#", c)})"
                : $"{s.EffectiveBpm.ToString("0.#", c)} BPM";
        string state = s.Locked ? "locked" : $"no beat: timer {settings.BeatFallbackSeconds.ToString("0.##", c)}s";
        string candidates = string.Join("  ", s.Tempos.Select(t => $"{t.Bpm.ToString("0", c)} ({t.Score.ToString("0.00", c)})"));
        return $"\nbeat: {tempo}   {state}" +
               $"\nconfidence {s.Confidence.ToString("0.00", c)}   phase {s.PhaseConfidence.ToString("0.00", c)}" +
               $"   lead {settings.BeatLeadMs.ToString("0", c)} ms   level {s.LevelDb.ToString("0", c)} dB" +
               (candidates.Length > 0 ? $"\ncandidates: {candidates}" : "");
    }

    /// <summary>Options for the tracker from the saved settings.</summary>
    public static BeatOptions OptionsFrom(AppSettings s)
        => new(s.BeatHalveAboveBpm, s.BeatWindowSeconds, s.BeatLeadMs / 1000, s.BeatLockConfidence, s.BeatReleaseConfidence);
}
