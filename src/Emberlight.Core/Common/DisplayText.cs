using System.Text;

namespace Emberlight.Core;

/// <summary>The text the browser and the slideshow show about pictures: status bar, tooltips, info panel and overlays.</summary>
public static class DisplayText
{
    private const string Dot = "  ·  ";
    private const string Times = " × ";
    private const string AppName = "Emberlight";

    // ---- loading a folder (status bar) --------------------------------------------------------------

    public const string ScanStarted = "Scanning folder…";
    public const string Resorting = "Sorting…";

    public static string Scanning(int found) => $"Scanning… {found:N0} images found";

    /// <summary>After scanning: "Sorting…" when the order needs every file opened (dates, size), else "Preparing…".</summary>
    public static string Sorting(int count, SortOrder order)
        => order.NeedsFileInspection ? $"Sorting {count:N0} images…" : $"Preparing {count:N0} images…";

    public static string Loading(int count) => $"Loading {count:N0} images…";

    /// <summary>Shown while File &gt; Open or a drop finds out whether the path exists (a dead network share can take a while).</summary>
    public static string OpeningPath(string path) => $"Opening \"{path}\"…";

    /// <summary>The status bar line when File &gt; Open or a drop can't find what was chosen.</summary>
    public static string PathNotFound(string path)
        => $"Can't find \"{path}\". It may be on a drive or network share that isn't connected.";

    // ---- archives ------------------------------------------------------------------------------------

    public const string ArchiveReadOnly = "Files inside archives can't be changed (Copy To takes a copy out)";

    public const string ArchivesOff = "Turn on Archives to open archive files";

    public static string ReadingArchive(string name, int percent) => $"Reading {name}… {percent}%";

    // ---- window titles -------------------------------------------------------------------------------

    public static string BrowserTitle(string folder) => $"{new DirectoryInfo(folder).Name} — {AppName}";

    public static string SlideshowTitle(string path) => $"{Path.GetFileName(path)} — {AppName}";

    // ---- slideshow messages -----------------------------------------------------------------------

    /// <summary>Shown after the last slide (every remaining file was deleted), or for an empty slideshow.</summary>
    public static string PastEnd(int slideCount) => slideCount == 0 ? "No images" : "No more images\n(press ← or Esc)";

    public static string CouldNotOpen(string path) => "Could not open\n" + Path.GetFileName(path);

    /// <summary>Ctrl+Up / Ctrl+Down in the browser with "Include subfolders" off.</summary>
    public const string SubfolderJumpNeedsSubfolders = "Turn on Include subfolders (Ctrl+F) to jump between subfolders";

    /// <summary>D: that the random order was reshuffled, or (random order off) that it jumped to a random image.</summary>
    public static string Reshuffled(bool reshuffled)
        => reshuffled ? "Random order: reshuffled" : "Jumped to a random image  (continuing in sort order)";

    public static string RandomToggled(bool on)
        => on ? "Random order: ON  (reshuffled)" : "Random order: OFF  (continuing in sort order)";

    public static string RecycleFailed(string? error, string trashName = FileDeletion.RecycleBin)
        => $"Couldn't move to the {trashName}:\n" + error;

    // ---- preferences ---------------------------------------------------------------------------------

    public const string PreferencesSaved = "Preferences saved";

    public static string PreferencesNotSaved(string settingsPath)
        => "Your preferences were applied, but they couldn't be saved to disk.\n\n" + settingsPath;

    /// <summary>Browser status bar: how many images, then what is selected.</summary>
    /// <param name="selectedName">The selected file's name when exactly one is selected.</param>
    /// <param name="selectedInfo">Its decoded details, once its thumbnail has loaded.</param>
    public static string BrowserStatus(int imageCount, int selectedCount, string? selectedName, ImageInfo? selectedInfo)
    {
        var sb = new StringBuilder();
        sb.Append(imageCount == 1 ? "1 image" : $"{imageCount} images");
        if (selectedCount > 1) sb.Append(Dot).Append(selectedCount).Append(" selected");
        else if (selectedCount == 1)
        {
            sb.Append(Dot).Append(selectedName);
            if (selectedInfo != null)
                sb.Append(Dot).Append(selectedInfo.PixelWidth).Append(Times).Append(selectedInfo.PixelHeight)
                  .Append(Dot).Append(FileSizeFormatter.Format((ulong)selectedInfo.FileSize));
        }
        return sb.ToString();
    }

    public static string ThumbnailToolTip(string fileName, ImageInfo? info)
        => info == null ? fileName
            : $"{fileName}\n{info.PixelWidth}{Times}{info.PixelHeight}   {FileSizeFormatter.Format((ulong)info.FileSize)}";

    public static string InfoPanelHeader(int selectedCount, string? fileName) => selectedCount switch
    {
        0 => "No selection",
        1 => fileName ?? "",
        _ => $"{selectedCount} files selected",
    };

    /// <summary>
    /// The info panel for one file: folder, size, modified date, the picture's size (if the decoder could read it),
    /// then the EXIF tags after a blank line.
    /// </summary>
    public static string InfoPanelBody(string path, (int Width, int Height)? pixelSize, bool moreExif)
    {
        var sb = new StringBuilder();
        if (ImageFiles.TryGetDetails(path, out var file))   // a file that has gone adds no lines
        {
            sb.AppendLine($"Folder: {Path.GetDirectoryName(Path.GetFullPath(path))}");
            sb.AppendLine($"Size: {FileSizeFormatter.Format((ulong)file.Length)}");
            sb.AppendLine($"Modified: {file.LastWriteTimeUtc.ToLocalTime():g}");
        }
        if (pixelSize is var (w, h)) sb.AppendLine($"Dimensions: {w}{Times}{h}");
        var exif = ExifReader.Read(path);
        if (exif != null)
        {
            string text = exif.ToDisplayString(moreExif);
            if (text.Length > 0) sb.AppendLine().AppendLine(text);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The slideshow's info overlay: position and file name (or path); the picture's size, file size, zoom and any
    /// rotation the user applied; then the random/loop/auto-advance flags.
    /// </summary>
    /// <param name="image">The slide on screen, or null if it couldn't be opened.</param>
    /// <param name="scale">Screen pixels per picture pixel.</param>
    /// <param name="orientation">How the slide is shown, if the user rotated or flipped it.</param>
    public static string SlideshowInfo(SlideshowState state, bool showPath, ImageInfo? image, double scale, ImageOrientation orientation)
    {
        if (state.CurrentFile is not { } path) return "No images";

        var sb = new StringBuilder();
        sb.Append(state.CurrentIndex + 1).Append('/').Append(state.Files.Count).Append("   ")
          .Append(showPath ? path : Path.GetFileName(path)).Append('\n');

        if (image != null)
        {
            sb.Append(image.PixelWidth).Append(Times).Append(image.PixelHeight)
              .Append("   ").Append(FileSizeFormatter.Format((ulong)image.FileSize))
              .Append("   ").Append((scale * 100).ToString("0.#")).Append('%');
            if (orientation != ImageOrientation.Identity)
                sb.Append("   rotated ").Append(orientation.RotationCw).Append('°').Append(orientation.Flipped ? ", flipped" : "");
            sb.Append('\n');
        }

        var flags = new List<string>();
        if (state.RandomMode) flags.Add("random");
        if (state.Loop) flags.Add("loop");
        if (state.AutoAdvanceSeconds > 0)
            flags.Add($"auto {state.AutoAdvanceSeconds:0.#}s" + (state.Paused ? " (paused)" : ""));
        if (flags.Count > 0) sb.Append('[').Append(string.Join("] [", flags)).Append(']');
        return sb.ToString().TrimEnd();
    }

    /// <summary>The slideshow's EXIF overlay for a file.</summary>
    public static string ExifOverlay(string path, bool moreExif)
    {
        string text = ExifReader.Read(path)?.ToDisplayString(moreExif) ?? "";
        return text.Length > 0 ? text : "(no EXIF data)";
    }
}

/// <summary>
/// Which slideshow overlays are showing, each on or off by itself: the file info (<see cref="AppSettings.SlideshowShowInfo"/>)
/// and the EXIF data (<see cref="AppSettings.SlideshowShowExif"/>), plus <see cref="AppSettings.SlideshowShowPath"/>,
/// and whether the EXIF overlay shows the extra tags (this slideshow only).
/// </summary>
public sealed class SlideshowOverlay
{
    private readonly AppSettings _settings;

    public SlideshowOverlay(AppSettings settings) => _settings = settings;

    public bool MoreExif { get; private set; }
    public bool ShowsInfo => _settings.SlideshowShowInfo;
    public bool ShowsExif => _settings.SlideshowShowExif;
    /// <summary>Whether either overlay is showing (the panel they share is visible).</summary>
    public bool ShowsAny => ShowsInfo || ShowsExif;

    /// <summary>I: file info on / off. The EXIF overlay is not affected.</summary>
    public void ToggleInfo() => _settings.SlideshowShowInfo = !_settings.SlideshowShowInfo;

    /// <summary>E: EXIF data on / off. The file info is not affected.</summary>
    public void ToggleExif() => _settings.SlideshowShowExif = !_settings.SlideshowShowExif;

    /// <summary>Shift+I: shows the EXIF overlay with the extra tags, or toggles the extra tags if it is showing.</summary>
    public void ToggleMoreExif()
    {
        if (!_settings.SlideshowShowExif) { _settings.SlideshowShowExif = true; MoreExif = true; }
        else MoreExif = !MoreExif;
    }

    /// <summary>P: file name or full path, showing the file info if it was off.</summary>
    public void TogglePath()
    {
        _settings.SlideshowShowPath = !_settings.SlideshowShowPath;
        _settings.SlideshowShowInfo = true;
    }
}
