using System.Text.Json;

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

    public void Sanitize()
    {
        if (!Enum.IsDefined(SlideshowStacking)) SlideshowStacking = SlideshowStacking.AboveEverything;
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static MacSettings Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<MacSettings>(File.ReadAllText(path), Options) is { } s)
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
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
