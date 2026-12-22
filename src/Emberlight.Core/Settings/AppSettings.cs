using System.Text.Json;
using System.Text.Json.Serialization;

namespace Emberlight.Core;

public enum StartupFolder
{
    LastFolder = 0,
    PicturesFolder = 1,
}

/// <summary>What happens to "Include subfolders" when the browser moves to another folder.</summary>
public enum SubfolderMode
{
    /// <summary>Switch it off on leaving the folder tree where it was switched on (moving deeper keeps it on).</summary>
    ResetOnNewTree = 0,
    /// <summary>Leave it on until the user switches it off.</summary>
    Always = 1,
}

/// <summary>User preferences. Defaults mirror the original app's registered NSUserDefaults.</summary>
public sealed class AppSettings
{
    public const double MinThumbCellWidth = 40;     // MIN_CELL_WIDTH in the original
    public const double MaxThumbCellWidth = 400;
    public const double MinInfoPanelWidth = 160;

    public string PicturesFolderPath { get; set; } = "";
    public string LastFolderPath { get; set; } = "";
    public StartupFolder StartupOption { get; set; } = StartupFolder.LastFolder;

    public double ThumbCellWidth { get; set; } = 120;
    public bool ShowFilenames { get; set; } = true;
    public int SortBy { get; set; } = 1;                        // legacy signed encoding: 1 = name ascending
    public int MaxThumbsToLoad { get; set; } = 100;
    public bool AutoRotateByOrientationTag { get; set; } = true;
    public bool InfoPanelVisible { get; set; }
    public bool PreserveModifiedDateOnEdit { get; set; }

    public bool SlideshowAutoAdvance { get; set; }
    public double SlideshowAutoAdvanceSeconds { get; set; } = 5.5;
    public bool SlideshowLoop { get; set; }
    public bool SlideshowRandom { get; set; }
    public bool SlideshowScaleUp { get; set; }
    public bool SlideshowActualSize { get; set; }
    public bool SlideshowWindowFitToImage { get; set; }
    public bool RerandomizeOnLoop { get; set; } = true;
    public bool SlideshowPlayGifs { get; set; } = true;          // animate GIFs in the slideshow (else first frame)
    public bool SlideshowGifsFinish { get; set; } = true;        // auto-advance waits for one full play of a GIF
    public bool SuppressLoopIndicator { get; set; }

    /// <summary>Beat-synced slideshow (B key): a detected tempo above this is halved, so slides change on every
    /// second beat instead of every one (a slide per beat at 140 BPM is frantic).</summary>
    public double BeatHalveAboveBpm { get; set; } = 120;
    /// <summary>Beat-synced slideshow: how many seconds of music the tempo estimate averages over.</summary>
    public double BeatWindowSeconds { get; set; } = 15;
    /// <summary>Beat-synced slideshow: while no beat is being tracked (silence, speech, not enough music heard yet)
    /// slides change at this interval, in seconds.</summary>
    public double BeatFallbackSeconds { get; set; } = 0.5;
    /// <summary>Beat-synced slideshow: the tracker locks onto the music when its confidence (0-1) reaches this...</summary>
    public double BeatLockConfidence { get; set; } = 0.10;
    /// <summary>...and lets go when it drops below this (never above the lock value).</summary>
    public double BeatReleaseConfidence { get; set; } = 0.05;
    /// <summary>Beat-synced slideshow: change slides this many milliseconds before the beat (negative: after it).</summary>
    public double BeatLeadMs { get; set; } = 100;
    /// <summary>Beat-synced slideshow: show the beat lines (BPM, lock, confidence, level) in the info overlay (I).</summary>
    public bool BeatShowDebug { get; set; } = true;

    // ---- AI upscaling of small slides (Real-ESRGAN x2 through DirectML; see Imaging/UpscalePlan.cs). Needs the model file in
    // %APPDATA%\Emberlight\Models; without it the feature is simply unavailable. Same meanings and defaults as on the Mac.
    /// <summary>AI upscaling switched on.</summary>
    public bool UpscaleEnabled { get; set; } = true;
    /// <summary>Shows the small "AI" indicator in the slideshow's lower-left corner (Y toggles it).</summary>
    public bool UpscaleIndicator { get; set; } = true;
    /// <summary>How an upscaled slide is shown.</summary>
    public UpscaleMode UpscaleMode { get; set; } = UpscaleMode.FadeIn;
    /// <summary>A picture is only upscaled if the slideshow would enlarge it by at least this factor.</summary>
    public double UpscaleMinGain { get; set; } = UpscalePlan.DefaultMinGain;
    /// <summary>Pictures with more megapixels than this are not upscaled (it would take too long).</summary>
    public double UpscaleMaxMegapixels { get; set; } = 2.5;
    /// <summary>How many slides ahead of the one on screen get upscaled in the background.</summary>
    public int UpscaleAhead { get; set; } = 3;
    /// <summary>Size limit (MB) of the temporary folder the upscaled pictures are cached in (deleted when the app quits).</summary>
    public int UpscaleCacheMegabytes { get; set; } = 1024;
    /// <summary>Length (ms) of the cross-fade from the ordinary picture to the upscaled one.</summary>
    public int UpscaleFadeMs { get; set; } = 400;
    /// <summary>In <see cref="UpscaleMode.WaitForIt"/>: the longest (ms) a slide is held back for its upscale.</summary>
    public int UpscaleWaitMs { get; set; } = 2000;
    public string SlideshowBackgroundColor { get; set; } = "#000000";
    public string TransparentImageBackgroundColor { get; set; } = "#FFFFFF";   // white behind transparent areas

    public bool OpenFilesDoSlideshow { get; set; } = true;
    public bool OpenFilesIgnoreAutoAdvance { get; set; }
    public bool StartupSlideshowFromFolder { get; set; }
    public bool StartupSlideshowSubfolders { get; set; }

    public bool SlideshowDefaultFullScreen { get; set; } = true;
    /// <summary>The slideshow's file info overlay (toggled with the "i" key).</summary>
    public bool SlideshowShowInfo { get; set; }
    /// <summary>The slideshow's EXIF overlay (toggled with the "e" key), independent of the file info.</summary>
    public bool SlideshowShowExif { get; set; }
    public bool SlideshowShowPath { get; set; }

    public double MainWindowWidth { get; set; } = 1100;
    public double MainWindowHeight { get; set; } = 720;
    public double FolderTreeWidth { get; set; } = 240;
    public double InfoPanelWidth { get; set; } = 280;
    public bool IncludeSubfolders { get; set; }
    public SubfolderMode IncludeSubfoldersMode { get; set; } = SubfolderMode.ResetOnNewTree;
    public bool InfoPanelMoreExif { get; set; }
    /// <summary>With Include subfolders on, keep each subfolder's images together and mark where each begins
    /// (View &gt; Group by Folder; see <see cref="FolderGroups"/>).</summary>
    public bool GroupByFolder { get; set; }
    /// <summary>Show the pictures in archives, treating an archive as a folder.</summary>
    public bool Archives { get; set; }
    /// <summary>Also read big archives that have to be unpacked from the start when not opened on purpose.</summary>
    public bool SlowArchives { get; set; }

    public List<string> IgnoredFileTypes { get; set; } = new();
    /// <summary>Folder-tree roots to hide (<see cref="FolderTreeRoots.FilterIgnored"/>), e.g. a Mac's hidden
    /// system/Time Machine volumes; empty by default (today's Windows behaviour - nothing is hidden there).</summary>
    public List<string> IgnoredTreeRootPatterns { get; set; } = new();
    /// <summary>The folders pinned above the folder tree, top to bottom (see <see cref="PinnedFolders"/>).</summary>
    public List<string> PinnedFolders { get; set; } = new();
    /// <summary>The names the user gave pinned folders (Rename Pin), keyed by path; pins not listed use their folder's name.</summary>
    public Dictionary<string, string> PinnedFolderNames { get; set; } = new();

    [JsonIgnore]
    public SortOrder SortOrder
    {
        get => SortOrder.FromLegacy(SortBy);
        set => SortBy = value.ToLegacy();
    }

    /// <summary>Clamps values that a hand-edited or corrupt settings file could make unusable.</summary>
    public void Sanitize()
    {
        ThumbCellWidth = double.IsFinite(ThumbCellWidth)
            ? Math.Clamp(ThumbCellWidth, MinThumbCellWidth, MaxThumbCellWidth) : 120;
        MaxThumbsToLoad = Math.Clamp(MaxThumbsToLoad, 1, 100_000);
        if (!double.IsFinite(SlideshowAutoAdvanceSeconds) || SlideshowAutoAdvanceSeconds <= 0)
            SlideshowAutoAdvanceSeconds = 5.5;
        if (SortBy == 0 || Math.Abs(SortBy) > 7) SortBy = 1;
        if (!double.IsFinite(MainWindowWidth) || MainWindowWidth < 400) MainWindowWidth = 1100;
        if (!double.IsFinite(MainWindowHeight) || MainWindowHeight < 300) MainWindowHeight = 720;
        if (!double.IsFinite(FolderTreeWidth)) FolderTreeWidth = 240;
        FolderTreeWidth = Math.Clamp(FolderTreeWidth, 120, 600);
        InfoPanelWidth = double.IsFinite(InfoPanelWidth) ? Math.Clamp(InfoPanelWidth, MinInfoPanelWidth, 800) : 280;
        if (!Enum.IsDefined(IncludeSubfoldersMode)) IncludeSubfoldersMode = SubfolderMode.ResetOnNewTree;
        IgnoredFileTypes ??= new();
        IgnoredTreeRootPatterns ??= new();
        // Drops nulls, blanks and repeats, and names of folders that aren't pinned (or blank names).
        var pins = new PinnedFolders(PinnedFolders, PinnedFolderNames);
        PinnedFolders = pins.Paths.ToList();
        PinnedFolderNames = pins.Names.ToDictionary();
        PicturesFolderPath ??= "";
        LastFolderPath ??= "";
        if (!(BeatHalveAboveBpm is >= 60 and <= 300)) BeatHalveAboveBpm = 120;
        if (!(BeatWindowSeconds is >= 5 and <= 30)) BeatWindowSeconds = 15;
        if (!(BeatFallbackSeconds is >= 0.1 and <= 30)) BeatFallbackSeconds = 0.5;
        if (!(BeatLeadMs is >= -500 and <= 500)) BeatLeadMs = 100;
        if (!(BeatLockConfidence is > 0 and <= 1)) BeatLockConfidence = 0.10;
        if (!(BeatReleaseConfidence > 0 && BeatReleaseConfidence <= BeatLockConfidence))
            BeatReleaseConfidence = Math.Min(0.05, BeatLockConfidence);
        if (!Enum.IsDefined(UpscaleMode)) UpscaleMode = UpscaleMode.FadeIn;
        if (!(UpscaleMinGain is >= 1 and <= 4)) UpscaleMinGain = UpscalePlan.DefaultMinGain;
        if (!(UpscaleMaxMegapixels is >= 0.25 and <= 50)) UpscaleMaxMegapixels = 2.5;
        if (!(UpscaleAhead is >= 0 and <= 30)) UpscaleAhead = 3;
        if (!(UpscaleCacheMegabytes is >= 50 and <= 20000)) UpscaleCacheMegabytes = 1024;
        if (!(UpscaleFadeMs is >= 0 and <= 3000)) UpscaleFadeMs = 400;
        if (!(UpscaleWaitMs is >= 0 and <= 30000)) UpscaleWaitMs = 2000;
        SlideshowBackgroundColor ??= "#000000";
        TransparentImageBackgroundColor ??= "#FFFFFF";
    }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Emberlight", "settings.json");

    /// <summary>Loads settings; a missing or unreadable file silently yields defaults.</summary>
    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options);
                if (s != null) { s.Sanitize(); return s; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            // fall through to defaults
        }
        var d = new AppSettings();
        d.Sanitize();
        return d;
    }

    /// <summary>Saves atomically (write temp file, then replace) so a crash can't leave a half-written file.</summary>
    public static bool Save(AppSettings settings, string? path = null)
    {
        path ??= DefaultPath;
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
