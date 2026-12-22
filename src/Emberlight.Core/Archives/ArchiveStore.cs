using System.Formats.Tar;
using System.IO.Compression;

namespace Emberlight.Core;

/// <summary>
/// Reads archives: lists what is in them (remembered until the archive changes) and reads single files out into
/// memory. Nothing is written to disk. All members may be used from any thread.
/// </summary>
public static class ArchiveStore
{
    /// <summary>Entries bigger than this aren't read (a guard against decompression bombs).</summary>
    public const long MaxEntryBytes = 512L * 1024 * 1024;

    private const long ByteBudget = 96L * 1024 * 1024;
    private static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(3);

    private readonly record struct Stamp(long Length, long Ticks);

    private static readonly LruCache<string, (Stamp Stamp, Lazy<ArchiveIndex> Index)> Indexes = new(64, comparer: PathUtil.Comparer);
    private static readonly object IndexLock = new();

    // ---- listing ----------------------------------------------------------------------------------

    /// <summary>What is in the archive, or null if there is no such file. A file that can't be read gives an index
    /// with <see cref="ArchiveIndex.Error"/> set.</summary>
    public static ArchiveIndex? Index(string archive) => Index(archive, out _);

    private static ArchiveIndex? Index(string archive, out Stamp stamp)
    {
        stamp = default;
        if (!DiskImageFileSource.Instance.TryGetDetails(archive, out var details)) return null;
        var current = stamp = new Stamp(details.Length, details.LastWriteTimeUtc.Ticks);

        Lazy<ArchiveIndex> index;
        lock (IndexLock)
        {
            if (Indexes.TryGet(archive, out var known) && known.Stamp == current) index = known.Index;
            else
            {
                index = new Lazy<ArchiveIndex>(() => ReadIndex(archive));
                Indexes.Set(archive, (current, index));
            }
        }
        return index.Value;          // outside the lock: listing one archive mustn't hold up the others
    }

    private static ArchiveIndex ReadIndex(string archive)
    {
        var index = new ArchiveIndex();
        try
        {
            using var file = DiskImageFileSource.Instance.OpenRead(archive, sequential: false);
            if (IsZip(file))
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                for (int i = 0; i < zip.Entries.Count; i++)
                {
                    var e = zip.Entries[i];
                    index.Add(e.FullName, e.Length, e.LastWriteTime.UtcDateTime, e.IsEncrypted, position: i);
                }
            }
            else
            {
                // Reading the headers only: the reader seeks past each file's bytes to the next one.
                using var tar = new TarReader(file);
                while (tar.GetNextEntry() is { } e)
                {
                    if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile)) continue;
                    // Where the bytes start isn't exposed, but reading one of them leaves the file just past it.
                    long offset = e.Length > 0 && e.DataStream?.ReadByte() >= 0 ? file.Position - 1 : 0;
                    if (e.Length > 0 && offset + e.Length > file.Length) { index.Error = "The archive is cut short."; break; }
                    index.Add(e.Name, e.Length, e.ModificationTime.UtcDateTime, false, position: -1, offset: offset);
                }
            }
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            index.Error = ex.Message;
        }
        return index;
    }

    /// <summary>By the file's first bytes, not its name: .cbz and .cbt files are often the other kind inside.</summary>
    private static bool IsZip(Stream file)
    {
        Span<byte> head = stackalloc byte[2];
        int read = file.ReadAtLeast(head, 2, throwOnEndOfStream: false);
        file.Position = 0;
        return read == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
    }

    private static bool IsReadFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
            or ArgumentException or FormatException or OverflowException;

    // ---- reading ----------------------------------------------------------------------------------

    /// <summary>The details of a file in an archive; false if there is none.</summary>
    public static bool TryGetEntry(string archive, string inner, out ArchiveEntry entry)
    {
        entry = null!;
        return Index(archive) is { } index && index.TryGetFile(inner, out entry);
    }

    /// <summary>The bytes of a file in an archive. Throws <see cref="IOException"/> if it can't be had.</summary>
    public static byte[] Read(string archive, string inner)
    {
        if (Index(archive, out var stamp) is not { } index || !index.TryGetFile(inner, out var entry))
            throw new FileNotFoundException($"\"{inner}\" is not in the archive.");
        if (entry.Encrypted) throw new IOException($"\"{inner}\" is password-protected.");
        if (entry.Length > MaxEntryBytes) throw new IOException($"\"{inner}\" is too big to open from an archive.");

        // One picture is asked for several times in a row (its size, its EXIF data, its pixels).
        var key = (archive.ToUpperInvariant(), stamp, entry.Name);
        if (Cached(key) is { } cached) return cached;

        byte[] bytes;
        try { bytes = entry.Position < 0 ? ReadTar(archive, entry) : ReadZip(archive, stamp, entry); }
        catch (Exception ex) when (ex is not IOException && IsReadFailure(ex))
        {
            throw new IOException(ex.Message, ex);
        }
        Remember(key, bytes);
        return bytes;
    }

    private static byte[] ReadTar(string archive, ArchiveEntry entry)
    {
        using var file = DiskImageFileSource.Instance.OpenRead(archive, sequential: true);
        file.Position = entry.Offset;
        var bytes = new byte[entry.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    // ---- open ZIP files ---------------------------------------------------------------------------

    // Reading a big ZIP's list again for every thumbnail would be wasteful, so it stays open while it is being used.
    private sealed class OpenZip
    {
        public required Stamp Stamp;
        public ZipArchive? Archive;            // null once closed
        public DateTime LastUsedUtc;
    }

    private static readonly Dictionary<string, OpenZip> Open = new(PathUtil.Comparer);
    private static Timer? _closer;

    private static byte[] ReadZip(string archive, Stamp stamp, ArchiveEntry entry)
    {
        while (true)
        {
            OpenZip zip;
            lock (Open)
            {
                if (!Open.TryGetValue(archive, out zip!) || zip.Stamp != stamp)
                    Open[archive] = zip = new OpenZip { Stamp = stamp };
                zip.LastUsedUtc = DateTime.UtcNow;
                _closer ??= new Timer(_ => CloseIdle(IdleClose), null, IdleClose, IdleClose);
            }
            lock (zip)                        // a ZipArchive can't be used by two threads at once
            {
                lock (Open)
                    if (!Open.TryGetValue(archive, out var now) || !ReferenceEquals(now, zip)) continue;   // closed meanwhile
                zip.Archive ??= new ZipArchive(DiskImageFileSource.Instance.OpenRead(archive, sequential: false), ZipArchiveMode.Read);
                using var from = zip.Archive.Entries[entry.Position].Open();
                var bytes = new byte[entry.Length];
                from.ReadExactly(bytes);
                zip.LastUsedUtc = DateTime.UtcNow;
                return bytes;
            }
        }
    }

    private static void CloseIdle(TimeSpan idle)
    {
        List<KeyValuePair<string, OpenZip>> old;
        lock (Open) old = Open.Where(kv => DateTime.UtcNow - kv.Value.LastUsedUtc >= idle).ToList();
        foreach (var (path, zip) in old)
        {
            lock (zip)
            {
                lock (Open)
                {
                    if (!Open.TryGetValue(path, out var now) || !ReferenceEquals(now, zip)) continue;
                    Open.Remove(path);
                }
                zip.Archive?.Dispose();
                zip.Archive = null;
            }
        }
        lock (Open)
        {
            if (Open.Count > 0) return;
            _closer?.Dispose();
            _closer = null;
        }
    }

    /// <summary>Closes every archive held open and forgets what has been read (for tests, and on leaving).</summary>
    public static void Clear()
    {
        CloseIdle(TimeSpan.Zero);
        lock (IndexLock) Indexes.Clear();
        lock (Recent) { Recent.Clear(); _recentBytes = 0; }
    }

    // ---- recently read files ----------------------------------------------------------------------

    private static readonly LinkedList<((string, Stamp, string) Key, byte[] Bytes)> Recent = new();
    private static long _recentBytes;

    private static byte[]? Cached((string, Stamp, string) key)
    {
        lock (Recent)
        {
            for (var node = Recent.First; node != null; node = node.Next)
            {
                if (!node.Value.Key.Equals(key)) continue;
                Recent.Remove(node);
                Recent.AddFirst(node);
                return node.Value.Bytes;
            }
        }
        return null;
    }

    private static void Remember((string, Stamp, string) key, byte[] bytes)
    {
        if (bytes.Length > ByteBudget / 2) return;
        lock (Recent)
        {
            Recent.AddFirst((key, bytes));
            _recentBytes += bytes.Length;
            while ((_recentBytes > ByteBudget || Recent.Count > 64) && Recent.Last is { } last)
            {
                _recentBytes -= last.Value.Bytes.Length;
                Recent.RemoveLast();
            }
        }
    }
}

/// <summary>Image files on disk and in archives (<see cref="ArchivePath"/>).</summary>
public sealed class ArchiveImageFileSource(IImageFileSource disk) : IImageFileSource
{
    public bool TryGetDetails(string path, out FileDetails details)
    {
        if (!ArchivePath.TrySplit(path, out string archive, out string inner) || inner.Length == 0)
            return disk.TryGetDetails(path, out details);
        details = default;
        if (!ArchiveStore.TryGetEntry(archive, inner, out var entry)) return false;
        details = new FileDetails(entry.Length, entry.ModifiedUtc, entry.ModifiedUtc);   // archives keep one date
        return true;
    }

    public Stream OpenRead(string path, bool sequential)
        => ArchivePath.TrySplit(path, out string archive, out string inner) && inner.Length > 0
            ? new MemoryStream(ArchiveStore.Read(archive, inner), writable: false)
            : disk.OpenRead(path, sequential);
}

/// <summary>Folders, counting archives and the folders in them.</summary>
public static class ImageFolders
{
    public static bool Exists(string path)
        => Directory.Exists(path)
           || (ArchivePath.TrySplit(path, out string archive, out string inner)
               && ArchiveStore.Index(archive)?.FolderExists(inner) == true);
}
