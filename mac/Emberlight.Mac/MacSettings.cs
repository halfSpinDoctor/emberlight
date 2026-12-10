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

    /// <summary>AI upscaling of small slides (Core ML Real-ESRGAN x2 on the Neural Engine) switched on. Needs the model in
    /// ~/Library/Application Support/Emberlight/Models/RealESRGANx2.mlpackage; without it nothing happens.</summary>
    public bool UpscaleEnabled { get; set; } = true;

    /// <summary>Which network upscales (Preferences > Upscaling > Model).</summary>
    public UpscaleModel UpscaleModel { get; set; } = UpscaleModel.RealEsrgan;

    /// <summary>Address of the model list on the user's own server (Preferences > Upscaling > Model > Download). Empty by default: the
    /// button then says "Set a download URL…" and asks for it in a dialog (which saves it); it can also be edited in mac-settings.json by hand. https only (http for this machine).
    /// See <see cref="ModelManifest"/> for the file it points to.</summary>
    public string ModelDownloadUrl { get; set; } = "";

    /// <summary>Puts the original's broad colours back into a Real-ESRGAN upscale (<see cref="ColourMatch"/>): the network drifts a little
    /// (less saturated, shifted away from yellow).</summary>
    public bool UpscaleMatchColour { get; set; } = true;

    /// <summary>Shows the small "AI" badge with the upscale queue pie in the slideshow's lower-left corner (Y toggles it; it only appears while
    /// upscaling is on).</summary>
    public bool UpscaleIndicator { get; set; } = true;

    /// <summary>How an upscaled slide is shown; see <see cref="UpscaleMode"/>.</summary>
    public UpscaleMode UpscaleMode { get; set; } = UpscaleMode.FadeIn;

    /// <summary>A picture is only upscaled if the slideshow would enlarge it by at least this factor (display pixels per picture pixel).</summary>
    public double UpscaleMinGain { get; set; } = UpscalePlan.DefaultMinGain;

    /// <summary>Pictures with more megapixels than this are not upscaled: it would take too long (about 0.8 s per megapixel on an M4).
    /// 2.5 lets a 1920x1200 picture through.</summary>
    public double UpscaleMaxMegapixels { get; set; } = 2.5;

    /// <summary>How many slides ahead of the one on screen get upscaled in the background (the next one first).</summary>
    public int UpscaleAhead { get; set; } = 3;

    /// <summary>Size limit (MB) of the temporary folder the upscaled pictures are cached in; it is deleted when the app quits.
    /// Read when the app starts.</summary>
    public int UpscaleCacheMegabytes { get; set; } = 1024;

    /// <summary>Length (ms) of the cross-fade from the ordinary picture to the upscaled one.</summary>
    public int UpscaleFadeMs { get; set; } = 400;

    /// <summary>In <see cref="UpscaleMode.WaitForIt"/>: the longest (ms) a slide is held back for its upscale.</summary>
    public int UpscaleWaitMs { get; set; } = 2000;

    public void Sanitize()
    {
        ModelDownloadUrl = (ModelDownloadUrl ?? "").Trim();
        if (!Enum.IsDefined(UpscaleModel)) UpscaleModel = UpscaleModel.RealEsrgan;
        if ((int)UpscaleMode == 0) UpscaleEnabled = false;   // the first version had an "Off" mode; it became the UpscaleEnabled switch
        if (!Enum.IsDefined(UpscaleMode) || (int)UpscaleMode == 0) UpscaleMode = UpscaleMode.FadeIn;
        if (!(UpscaleMinGain is >= 1 and <= 4)) UpscaleMinGain = UpscalePlan.DefaultMinGain;
        if (!(UpscaleAhead is >= 0 and <= 30)) UpscaleAhead = 3;
        if (!(UpscaleCacheMegabytes is >= 50 and <= 20000)) UpscaleCacheMegabytes = 1024;
        if (!(UpscaleFadeMs is >= 0 and <= 3000)) UpscaleFadeMs = 400;
        if (!(UpscaleWaitMs is >= 0 and <= 30000)) UpscaleWaitMs = 2000;
        if (!(UpscaleMaxMegapixels is >= 0.25 and <= 50)) UpscaleMaxMegapixels = 2.5;
        if (!Enum.IsDefined(SlideshowStacking)) SlideshowStacking = SlideshowStacking.AboveEverything;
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
