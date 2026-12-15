using System.Text;

namespace Emberlight.Core;

/// <summary>One line of key help: the keys (as the platform names them) and what they do.</summary>
public readonly record struct HelpLine(string Keys, string Description);

public static class KeyHelp
{
    /// <summary>
    /// Lays out key help as two columns (the keys padded to the widest, plus two spaces), for a fixed-width font:
    /// the title, then each non-empty section after a blank line, then the footer after a blank line.
    /// </summary>
    public static string Format(string title, IEnumerable<IReadOnlyList<HelpLine>> sections, string? footer = null)
    {
        var nonEmpty = sections.Where(s => s.Count > 0).ToList();
        int width = nonEmpty.SelectMany(s => s).Select(l => l.Keys.Length).DefaultIfEmpty(0).Max() + 2;
        var sb = new StringBuilder(title);
        foreach (var section in nonEmpty)
        {
            sb.Append('\n');
            foreach (var line in section) sb.Append('\n').Append(line.Keys.PadRight(width)).Append(line.Description);
        }
        if (footer != null) sb.Append("\n\n").Append(footer);
        return sb.ToString();
    }
}

/// <summary>The slideshow help screen's topics, in the order shown. Each platform supplies the key names.</summary>
public enum SlideshowHelpTopic
{
    Next, Previous, InOrder, FirstLast, Folders, Subfolders, Pages,
    Timer, StopTimer, QuickTimer, Pause,
    Zoom, ActualSize, ResetView, Rotate, Flip, Pan,
    Info, Exif, MoreExif, Path, Delete, Random, Reshuffle, BeatSync, BeatVisualizer, FastMode, Upscale, UpscaleIndicator, Help, Quit,
}

/// <param name="Commands">The commands this line documents (so a test can check that every command is documented).</param>
public sealed record SlideshowHelpEntry(SlideshowHelpTopic Topic, string Description, IReadOnlyList<SlideshowCommand> Commands);

/// <summary>
/// What the slideshow help screen says. The descriptions and their order live here; the key names are the
/// platform's, so the same help can show Windows or Mac keys.
/// </summary>
public static class SlideshowHelp
{
    public const string Title = "Slideshow keys";

    /// <summary>The help's sections, naming Windows' Recycle Bin.</summary>
    public static IReadOnlyList<IReadOnlyList<SlideshowHelpEntry>> Sections { get; } = SectionsFor(FileDeletion.RecycleBin);

    /// <summary>The help's sections, with <paramref name="trashName"/> as the place deleted files go.</summary>
    public static IReadOnlyList<IReadOnlyList<SlideshowHelpEntry>> SectionsFor(string trashName) =>
    [
        [
            Entry(SlideshowHelpTopic.Next, "next slide", SlideshowCommand.Next, SlideshowCommand.PauseOrNext),
            Entry(SlideshowHelpTopic.Previous, "previous slide", SlideshowCommand.Previous),
            Entry(SlideshowHelpTopic.InOrder, "next / previous in original order (shuffled show)", SlideshowCommand.Next, SlideshowCommand.Previous),
            Entry(SlideshowHelpTopic.FirstLast, "first / last slide", SlideshowCommand.First, SlideshowCommand.Last),
            Entry(SlideshowHelpTopic.Folders, "next / previous folder (same level; skips empty folders)", SlideshowCommand.NextFolder, SlideshowCommand.PreviousFolder),
            Entry(SlideshowHelpTopic.Subfolders, "first slide of next / previous subfolder (top folder first)", SlideshowCommand.NextSubfolder, SlideshowCommand.PreviousSubfolder),
            Entry(SlideshowHelpTopic.Pages, $"back / forward {SlideshowCommands.PageSize} slides", SlideshowCommand.BackPage, SlideshowCommand.ForwardPage),
        ],
        [
            Entry(SlideshowHelpTopic.Timer, "auto-advance every N seconds", SlideshowCommand.StartAutoAdvance),
            Entry(SlideshowHelpTopic.StopTimer, "stop auto-advance", SlideshowCommand.SetAutoAdvance),
            Entry(SlideshowHelpTopic.QuickTimer, "auto-advance every 0.5 / 1.5 seconds", SlideshowCommand.SetAutoAdvance),
            Entry(SlideshowHelpTopic.Pause, "pause auto-advance", SlideshowCommand.PauseOrNext),
        ],
        [
            Entry(SlideshowHelpTopic.Zoom, "zoom in / out", SlideshowCommand.ZoomIn, SlideshowCommand.ZoomOut),
            Entry(SlideshowHelpTopic.ActualSize, "actual size", SlideshowCommand.ActualSize),
            Entry(SlideshowHelpTopic.ResetView, "reset zoom and rotation", SlideshowCommand.ResetView),
            Entry(SlideshowHelpTopic.Rotate, "rotate left / right", SlideshowCommand.RotateLeft, SlideshowCommand.RotateRight),
            Entry(SlideshowHelpTopic.Flip, "flip", SlideshowCommand.Flip),
            Entry(SlideshowHelpTopic.Pan, "pan around when zoomed in", SlideshowCommand.KeypadPan),
        ],
        [
            Entry(SlideshowHelpTopic.Info, "file info on / off", SlideshowCommand.ToggleInfo),
            Entry(SlideshowHelpTopic.Exif, "EXIF data on / off", SlideshowCommand.ToggleExif),
            Entry(SlideshowHelpTopic.MoreExif, "more EXIF", SlideshowCommand.MoreExif),
            Entry(SlideshowHelpTopic.Path, "show full path", SlideshowCommand.TogglePath),
            Entry(SlideshowHelpTopic.Delete, $"move current file to the {trashName}", SlideshowCommand.Delete),
            Entry(SlideshowHelpTopic.Random, "random order on / off (reshuffles when turned on)", SlideshowCommand.ToggleRandom),
            Entry(SlideshowHelpTopic.Reshuffle, "reshuffle (random order off: jump to a random image)", SlideshowCommand.Reshuffle),
            Entry(SlideshowHelpTopic.BeatSync, "beat sync: change slides to the music playing on this computer (again, or a timer key, turns it off)", SlideshowCommand.ToggleBeatSync),
            Entry(SlideshowHelpTopic.BeatVisualizer, "beat debug graph on / off (while beat sync is on)", SlideshowCommand.ToggleBeatVisualizer),
            Entry(SlideshowHelpTopic.FastMode, "fast as possible: auto-advance paced by how long slides take to load (again, or a timer key, turns it off)", SlideshowCommand.ToggleFastMode),
            Entry(SlideshowHelpTopic.Upscale, "AI upscaling of small pictures on / off", SlideshowCommand.ToggleUpscale),
            Entry(SlideshowHelpTopic.UpscaleIndicator, "AI indicator on / off (lit = this slide is upscaled; the pie fills as the upscale queue empties)", SlideshowCommand.ToggleUpscaleIndicator),
            Entry(SlideshowHelpTopic.Help, "this help", SlideshowCommand.Help),
            Entry(SlideshowHelpTopic.Quit, "quit", SlideshowCommand.Quit),
        ],
    ];

    /// <summary>
    /// The help text with the platform's key names. A topic missing from <paramref name="keys"/> shows "?" rather than
    /// failing, so a forgotten entry is visible on screen instead of breaking the slideshow.
    /// </summary>
    /// <param name="footer">Mouse help and the like, after the keys.</param>
    /// <param name="trashName">What the system calls the place deleted files go.</param>
    public static string Build(IReadOnlyDictionary<SlideshowHelpTopic, string> keys, string? footer,
        string trashName = FileDeletion.RecycleBin)
        => KeyHelp.Format(Title,
            SectionsFor(trashName).Select(section => (IReadOnlyList<HelpLine>)section
                .Select(e => new HelpLine(keys.TryGetValue(e.Topic, out var k) ? k : "?", e.Description)).ToList()),
            footer);

    private static SlideshowHelpEntry Entry(SlideshowHelpTopic topic, string description, params SlideshowCommand[] commands)
        => new(topic, description, commands);
}
