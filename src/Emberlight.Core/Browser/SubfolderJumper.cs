namespace Emberlight.Core;

public enum SubfolderJumpOutcome
{
    /// <summary>Found the first image of the next or previous folder.</summary>
    Jumped,
    /// <summary>Everything listed is in one folder, so there is nowhere to jump.</summary>
    OnlyOneFolder,
    /// <summary>Already in the last (or first) folder.</summary>
    AtEnd,
}

/// <param name="Index">For <see cref="SubfolderJumpOutcome.Jumped"/>: where the target image is in the list searched.</param>
/// <param name="Message">What to tell the user (always set).</param>
public sealed record SubfolderJumpResult(SubfolderJumpOutcome Outcome, int Index, string Message)
{
    /// <summary>Whether to beep, as for the slideshow's folder jumps that can't happen.</summary>
    public bool ShouldBeep => Outcome != SubfolderJumpOutcome.Jumped;
}

/// <summary>
/// Jumping between the folders of a list of images from several folders (the browser with "Include subfolders" on, and
/// the slideshow that was started that way). The images are grouped by their folder; the groups are ordered as a
/// depth-first walk of the folder tree, each folder's own images before its subfolders (so the top folder comes first,
/// then its subfolders in natural name order, each followed by its own subfolders), and a jump lands on the first image
/// of the neighbouring group in the order of the list given. Folders with no images have no group, so they are skipped.
/// </summary>
public static class SubfolderJumper
{
    /// <summary>
    /// Finds where Ctrl+Down (<paramref name="direction"/> &gt; 0) or Ctrl+Up (&lt; 0) goes from the image at
    /// <paramref name="current"/> in <paramref name="paths"/>. Which image counts as "first" in a folder is decided by
    /// the order of <paramref name="paths"/> (the grid's sort order, or the slideshow's unshuffled order).
    /// </summary>
    public static SubfolderJumpResult Jump(IReadOnlyList<string> paths, int current, int direction)
    {
        if (paths.Count == 0 || current < 0 || current >= paths.Count)
            return new(SubfolderJumpOutcome.OnlyOneFolder, -1, "No subfolders");

        // One pass: each folder and the first place its images appear.
        var firstIn = new Dictionary<string, int>(PathUtil.Comparer);
        for (int i = 0; i < paths.Count; i++)
            firstIn.TryAdd(FolderOf(paths[i]), i);
        if (firstIn.Count < 2) return new(SubfolderJumpOutcome.OnlyOneFolder, -1, "No subfolders");

        var folders = firstIn.Keys.ToList();
        folders.Sort(CompareFolders);
        int at = folders.FindIndex(f => PathUtil.SamePath(f, FolderOf(paths[current])));
        int to = at + (direction > 0 ? 1 : -1);
        if (to < 0 || to >= folders.Count)
            return new(SubfolderJumpOutcome.AtEnd, -1, direction > 0 ? "No next subfolder" : "No previous subfolder");

        string folder = folders[to];
        return new(SubfolderJumpOutcome.Jumped, firstIn[folder],
            $"{FolderName(folder)}   ({to + 1} of {folders.Count})");
    }

    private static string FolderOf(string path) => PathUtil.TrimSeparators(Path.GetDirectoryName(path) ?? "");

    private static string FolderName(string folder)
    {
        string name = Path.GetFileName(folder);
        return name.Length > 0 ? name : folder;   // a drive root has no name
    }

    /// <summary>Folder tree order: compares folder by folder from the top, so a folder precedes its own subfolders
    /// (and "A\z" sorts before "A 2", which a plain comparison of the whole path would get wrong).</summary>
    private static int CompareFolders(string a, string b)
    {
        var x = a.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var y = b.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            int c = NaturalStringComparer.Instance.Compare(x[i], y[i]);
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }
}
