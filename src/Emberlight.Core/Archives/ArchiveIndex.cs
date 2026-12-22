using System.Text;

namespace Emberlight.Core;

/// <summary>One file in an archive.</summary>
/// <param name="Name">Where it is in the archive, using '/', made safe to use as a path.</param>
/// <param name="Position">Its place in the archive's own list (ZIP), since names can repeat; -1 for TAR.</param>
/// <param name="Offset">Where its bytes start in the file (TAR).</param>
/// <param name="Key">The name exactly as the archive gives it.</param>
public sealed record ArchiveEntry(string Name, long Length, DateTime ModifiedUtc, bool Encrypted, int Position, long Offset, string Key);

/// <summary>
/// What is in an archive, arranged as folders. Hidden entries (macOS's <c>__MACOSX</c> and <c>._</c> files, names
/// starting with a dot) and names that try to climb out of the archive are left out. Names are only ever used to
/// identify entries, never to write to disk.
/// </summary>
public sealed class ArchiveIndex
{
    /// <summary>More entries than this are ignored.</summary>
    public const int MaxEntries = 200_000;

    private sealed class Folder(string path)
    {
        public readonly string Path = path;
        public readonly Dictionary<string, Folder> Folders = new(PathUtil.Comparer);
        public readonly List<ArchiveEntry> Files = new();
    }

    private readonly Folder _root = new("");
    private readonly Dictionary<string, ArchiveEntry> _files = new(PathUtil.Comparer);

    /// <summary>Why the archive couldn't be read, or could only be read in part; null if all went well.</summary>
    public string? Error { get; set; }

    public ArchiveKind Kind { get; set; }

    /// <summary>A 7z or RAR whose files are compressed together, so one can't be had without those before it.</summary>
    public bool Solid { get; set; }

    /// <summary>Even the list of files needs a password.</summary>
    public bool Protected { get; set; }

    /// <summary>Whether files can only be had by unpacking from the start.</summary>
    public bool Sequential => Kind == ArchiveKind.CompressedTar || Solid;

    /// <summary>Adds an entry under the name the archive gives it. False if it is one that isn't shown.</summary>
    public bool Add(string rawName, long length, DateTime modifiedUtc, bool encrypted, int position = 0, long offset = 0)
    {
        if (_files.Count >= MaxEntries) return false;
        string[] parts = rawName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || rawName.EndsWith('/') || rawName.EndsWith('\\')) return false;   // a folder's own entry

        var names = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (part == ".") continue;
            if (part == ".." || part.StartsWith('.') || part.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) return false;
            names.Add(Safe(part));
        }
        if (names.Count == 0) return false;

        var folder = _root;
        for (int i = 0; i < names.Count - 1; i++)
        {
            if (!folder.Folders.TryGetValue(names[i], out var next))
                folder.Folders[names[i]] = next = new Folder(Child(folder.Path, names[i]));
            folder = next;
        }

        // Two entries can differ only by case, or repeat a name; the first one wins.
        string name = Child(folder.Path, names[^1]);
        var entry = new ArchiveEntry(name, length, modifiedUtc, encrypted, position, offset, rawName);
        if (!_files.TryAdd(name, entry)) return false;
        folder.Files.Add(entry);
        return true;
    }

    public bool TryGetFile(string inner, out ArchiveEntry entry) => _files.TryGetValue(inner, out entry!);

    public bool FolderExists(string inner) => Find(inner) != null;

    /// <summary>The folders directly in a folder ("" is the top), as inner paths.</summary>
    public IEnumerable<string> Folders(string inner) => Find(inner)?.Folders.Values.Select(f => f.Path) ?? [];

    /// <summary>The files in a folder, and with <paramref name="recursive"/> in everything below it.</summary>
    public IEnumerable<ArchiveEntry> Files(string inner, bool recursive)
    {
        if (Find(inner) is not { } start) yield break;
        var pending = new Stack<Folder>([start]);
        while (pending.TryPop(out var folder))
        {
            foreach (var file in folder.Files) yield return file;
            if (!recursive) yield break;
            foreach (var child in folder.Folders.Values) pending.Push(child);
        }
    }

    private Folder? Find(string inner)
    {
        var folder = _root;
        foreach (string part in inner.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (!folder.Folders.TryGetValue(part, out folder)) return null;
        return folder;
    }

    private static string Child(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    /// <summary>Characters Windows can't have in a file name become '_', so the name works in a path and when copied out.</summary>
    private static string Safe(string name)
    {
        StringBuilder? fixedName = null;
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] >= ' ' && "<>:\"|?*".IndexOf(name[i]) < 0) continue;
            fixedName ??= new StringBuilder(name);
            fixedName[i] = '_';
        }
        return fixedName?.ToString() ?? name;
    }
}
