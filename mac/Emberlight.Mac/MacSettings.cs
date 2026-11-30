using System.Text.Json;
using System.Text.Json.Serialization;

namespace Emberlight.Mac;

/// <summary>How the full-screen slideshow window stacks against other apps' windows.</summary>
public enum SlideshowStacking
{
    /// <summary>Screen-saver level: above everything, including other apps' "always on top" windows such as a
    /// browser's Picture in Picture video. The original behaviour.</summary>
    AboveEverything = 0,
    /// <summary>An ordinary window level: always-on-top windows from other apps (Picture in Picture, floating
    /// palettes) stay visible on top of the slideshow.</summary>
    Normal = 1,
}

/// <summary>Settings that only make sense on macOS, kept out of Core's <c>AppSettings</c> (Mac-specific code never
/// goes in Core). Stored in <c>mac-settings.json</c> beside <c>settings.json</c>; a missing or unreadable file gives
/// the defaults, and unknown values are clamped back to them.</summary>
public sealed class MacSettings
{
    /// <summary>Where the full-screen slideshow sits relative to other apps' windows. Ignored when
    /// <see cref="SlideshowInOwnSpace"/> is on (macOS manages the stacking of a full-screen Space itself).</summary>
    public SlideshowStacking SlideshowStacking { get; set; } = SlideshowStacking.AboveEverything;

    /// <summary>Present the full-screen slideshow like a standard macOS full-screen app: in its own desktop Space,
    /// with the usual swipe/Mission Control behaviour.</summary>
    public bool SlideshowInOwnSpace { get; set; }

    /// <summary>Beat-synced slideshow (B key): a detected tempo above this is halved, so slides change on every
    /// second beat instead of every one (a slide per beat at 140 BPM is frantic).</summary>
    public double BeatHalveAboveBpm { get; set; } = 120;

    /// <summary>Beat-synced slideshow: how many seconds of music the tempo estimate averages over.</summary>
    public double BeatWindowSeconds { get; set; } = 15;

    /// <summary>Beat-synced slideshow: while no beat is being tracked (silence, speech, not enough music heard
    /// yet), slides advance on this timer instead.</summary>
    public double BeatFallbackSeconds { get; set; } = 0.5;

    /// <summary>Beat-synced slideshow: the tracker locks onto the music (slides change on beats instead of the fallback
    /// timer) when its confidence (0-1, shown in the info overlay) reaches this...</summary>
    public double BeatLockConfidence { get; set; } = 0.10;

    /// <summary>...and lets go again only when the confidence drops below this (at most the lock value), so a score
    /// hovering near one value doesn't flip back and forth.</summary>
    public double BeatReleaseConfidence { get; set; } = 0.05;

    /// <summary>Beat-synced slideshow: change slides this many milliseconds before the beat (negative: after it).
    /// Makes up for the time the next slide takes to appear, and for speakers that delay the sound (Bluetooth).</summary>
    public double BeatLeadMs { get; set; } = 0;

    /// <summary>Beat-synced slideshow: show the beat lines (BPM, lock, confidence, level...) in the info overlay (I).</summary>
    public bool BeatShowDebug { get; set; } = true;

    public void Sanitize()
    {
        if (!Enum.IsDefined(SlideshowStacking)) SlideshowStacking = SlideshowStacking.AboveEverything;
        if (!(BeatHalveAboveBpm is >= 60 and <= 300)) BeatHalveAboveBpm = 120;
        if (!(BeatWindowSeconds is >= 5 and <= 30)) BeatWindowSeconds = 15;
        if (!(BeatFallbackSeconds is >= 0.1 and <= 30)) BeatFallbackSeconds = 0.5;
        if (!(BeatLeadMs is >= -500 and <= 500)) BeatLeadMs = 0;
        if (!(BeatLockConfidence is > 0 and <= 1)) BeatLockConfidence = 0.10;
        if (!(BeatReleaseConfidence > 0 && BeatReleaseConfidence <= BeatLockConfidence))
            BeatReleaseConfidence = Math.Min(0.05, BeatLockConfidence);
    }

    public static MacSettings Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), MacSettingsJsonContext.Default.MacSettings) is { } s)
            {
                s.Sanitize();
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // fall through to defaults
        }
        return new MacSettings();
    }

    public static bool Save(MacSettings settings, string path)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, MacSettingsJsonContext.Default.MacSettings));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Source-generated JSON for <see cref="MacSettings"/> (no reflection, so no trimming warnings). The output is
/// the same indented JSON as before.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(MacSettings))]
internal sealed partial class MacSettingsJsonContext : JsonSerializerContext
{
}
