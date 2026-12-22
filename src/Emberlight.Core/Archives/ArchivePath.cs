namespace Emberlight.Core;

/// <summary>
/// Paths that go into an archive, written as if the archive were a folder: <c>C:\Photos\trip.zip\day1\a.jpg</c>.
/// That can't be mistaken for anything on disk, since a part of a path is either a folder or a file, and it lets
/// sorting, grouping, pins and folder jumps treat an archive as one more folder.
/// </summary>
public static class ArchivePath
{
    /// <summary>The kinds of archive that can be opened (lower-case, with leading dot).</summary>
    public static readonly IReadOnlyList<string> Extensions =
    [
        ".zip", ".cbz", ".tar", ".cbt", ".7z", ".cb7", ".rar", ".cbr",
        ".tar.gz", ".tgz", ".tar.bz2", ".tbz", ".tbz2", ".tar.xz", ".txz", ".tar.zst", ".tzst",
    ];

    /// <summary>Whether the name is that of an archive (it need not exist).</summary>
    public static bool IsArchiveName(string path)
    {
        var name = Path.GetFileName(path.AsSpan());
        foreach (string known in Extensions)
            if (name.Length > known.Length && name.EndsWith(known, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// Splits a path at the archive file it goes through. True for an archive itself (<paramref name="inner"/> is
    /// empty) and for anything inside one (<paramref name="inner"/> uses '/'). Only asks the disk about parts of the
    /// path that are named like archives, so ordinary paths cost nothing.
    /// </summary>
    public static bool TrySplit(string path, out string archive, out string inner)
    {
        archive = inner = "";
        if (string.IsNullOrEmpty(path) || !MightContainArchive(path)) return false;

        for (int end = 1; end <= path.Length; end++)
        {
            if (end < path.Length && !IsSeparator(path[end])) continue;
            string prefix = path[..end];
            if (!IsArchiveName(prefix) || !File.Exists(prefix)) continue;
            archive = prefix;
            inner = string.Join('/', path[end..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries));
            return true;
        }
        return false;
    }

    /// <summary>Whether the path names something inside an archive (not the archive itself).</summary>
    public static bool IsInArchive(string path) => TrySplit(path, out _, out string inner) && inner.Length > 0;

    /// <summary>The file or folder on disk the path stands for: the archive, for anything in or of an archive.</summary>
    public static string OnDisk(string path) => TrySplit(path, out string archive, out _) ? archive : path;

    /// <summary>The path of <paramref name="inner"/> (using '/') in <paramref name="archive"/>.</summary>
    public static string Join(string archive, string inner)
        => inner.Length == 0 ? archive : archive + Path.DirectorySeparatorChar + inner.Replace('/', Path.DirectorySeparatorChar);

    private static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

    private static bool MightContainArchive(string path)
    {
        foreach (string known in Extensions)
            if (path.Contains(known, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
