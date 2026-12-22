using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace Emberlight.Core;

/// <summary>
/// Reads archives: lists what is in them (remembered until the archive changes) and reads single files out into
/// memory. Only archives that must be unpacked from the start (<see cref="ArchiveIndex.Sequential"/>) have their
/// pictures written to temporary files (<see cref="Unpacking"/>). All members may be used from any thread.
/// </summary>
public static class ArchiveStore
{
    /// <summary>Entries bigger than this aren't read (a guard against decompression bombs).</summary>
    public const long MaxEntryBytes = 512L * 1024 * 1024;

    private const long ByteBudget = 96L * 1024 * 1024;
    private static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(3);

    /// <summary>A slow archive at least this big is left out of automatic reading unless the user asks for them.</summary>
    public static long SlowArchiveBytes { get; set; } = 100L * 1024 * 1024;   // settable for the tests

    /// <summary>Which files are pictures, for the archives whose pictures are unpacked before they can be read
    /// (<see cref="Unpacking"/>). A front end that decodes more than the built-in types sets this at startup, with
    /// every type it knows, ignored or not.</summary>
    public static ImageFileTypes PictureTypes { get; set; } = new();

    private readonly record struct Stamp(long Length, long Ticks);

    private sealed class Listing
    {
        public required Stamp Stamp;
        public ArchiveIndex? Index;          // null until listed (or if listing was cancelled)
        public volatile int Percent;         // how far listing a compressed TAR has got
    }

    private static readonly LruCache<string, Listing> Listings = new(64, comparer: PathUtil.Comparer);
    private static readonly object ListingLock = new();

    static ArchiveStore()
    {
        // The defaults (64 MB) refuse 7-Zip's and WinRAR's stronger settings; these are the user's own files.
        const int limit = 256 * 1024 * 1024;
        DictionarySizeLimits.Lzma = limit;
        DictionarySizeLimits.Lzma2 = limit;
        DictionarySizeLimits.Rar5 = limit;
    }

    // ---- listing ----------------------------------------------------------------------------------

    /// <summary>What is in the archive, or null if there is no such file. A file that can't be read gives an index
    /// with <see cref="ArchiveIndex.Error"/> set. A compressed TAR is unpacked to be listed, which can be slow:
    /// <paramref name="percent"/> follows it and <paramref name="ct"/> stops it.</summary>
    public static ArchiveIndex? Index(string archive, CancellationToken ct = default, Action<int>? percent = null)
        => Index(archive, out _, ct, percent);

    private static ArchiveIndex? Index(string archive, out Stamp stamp, CancellationToken ct = default, Action<int>? percent = null)
    {
        stamp = default;
        if (!DiskImageFileSource.Instance.TryGetDetails(archive, out var details)) return null;
        var current = stamp = new Stamp(details.Length, details.LastWriteTimeUtc.Ticks);

        Listing? listing;
        lock (ListingLock)
        {
            if (!Listings.TryGet(archive, out listing) || listing.Stamp != current)
                Listings.Set(archive, listing = new Listing { Stamp = current });
        }

        // Outside that lock: listing one archive mustn't hold up the others.
        int reported = 0;
        while (!Monitor.TryEnter(listing, 100))
        {
            ct.ThrowIfCancellationRequested();
            if (percent != null && listing.Percent != reported) percent(reported = listing.Percent);   // someone else is at it
        }
        try
        {
            return listing.Index ??= ReadIndex(archive, current, ct, p =>
            {
                listing.Percent = p;
                percent?.Invoke(p);
            });
        }
        finally { Monitor.Exit(listing); }
    }

    /// <summary>Whether reading the archive means unpacking a lot: it is big and has to be unpacked from the start.
    /// Cheap to ask: a compressed TAR is known by its first bytes, a 7z or RAR by its list of files.</summary>
    public static bool IsSlow(string archive)
    {
        if (!DiskImageFileSource.Instance.TryGetDetails(archive, out var details) || details.Length < SlowArchiveBytes) return false;
        try
        {
            ArchiveKind kind;
            using (var file = DiskImageFileSource.Instance.OpenRead(archive, sequential: false)) kind = ArchiveKinds.Of(file);
            return kind == ArchiveKind.CompressedTar
                   || (kind is ArchiveKind.SevenZip or ArchiveKind.Rar && Index(archive) is { Solid: true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static ArchiveIndex ReadIndex(string archive, Stamp stamp, CancellationToken ct, Action<int> percent)
    {
        var index = new ArchiveIndex();
        try
        {
            using var file = DiskImageFileSource.Instance.OpenRead(archive, sequential: false);
            index.Kind = ArchiveKinds.Of(file);
            switch (index.Kind)
            {
                case ArchiveKind.Zip: ListZip(file, index); break;
                case ArchiveKind.Tar: ListTar(file, index); break;
                case ArchiveKind.CompressedTar:
                    Unpacking.For(archive, stamp.Length, stamp.Ticks).ListWhileUnpacking(e => AddEntry(index, e, 0, ct), percent, ct);
                    break;
                default:
                {
                    using IArchive other = index.Kind == ArchiveKind.Rar ? RarArchive.OpenArchive(file) : SevenZipArchive.OpenArchive(file);
                    int position = 0;
                    foreach (var e in other.Entries) AddEntry(index, e, position++, ct);
                    index.Solid = other.IsSolid;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Decoders meeting damaged data can throw nearly anything.
            if (ex is CryptographicException) index.Protected = true;
            else index.Error = ex.Message;
        }
        return index;
    }

    private static void AddEntry(ArchiveIndex index, IEntry e, int position, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (e.IsDirectory || e.Key is not { } key) return;
        index.Add(key, e.Size, e.LastModifiedTime?.ToUniversalTime() ?? DateTime.UnixEpoch, e.IsEncrypted, position);
    }

    private static void ListZip(Stream file, ArchiveIndex index)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        for (int i = 0; i < zip.Entries.Count; i++)
        {
            var e = zip.Entries[i];
            index.Add(e.FullName, e.Length, e.LastWriteTime.UtcDateTime, e.IsEncrypted, position: i);
        }
    }

    /// <summary>Reading the headers only: the reader seeks past each file's bytes to the next one.</summary>
    private static void ListTar(Stream file, ArchiveIndex index)
    {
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
        try
        {
            bytes = index.Sequential ? File.ReadAllBytes(Unpacking.For(archive, stamp.Length, stamp.Ticks).FileFor(entry.Key))
                : index.Kind == ArchiveKind.Tar ? ReadTar(archive, entry)
                : ReadOpen(archive, stamp, index.Kind, entry);
        }
        catch (Exception ex) when (ex is not IOException and not OutOfMemoryException)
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

    /// <summary>Stops unpacking the archives <paramref name="keep"/> doesn't want (the browser has moved on).</summary>
    public static void StopUnpacking(Func<string, bool> keep) => Unpacking.Stop(keep);

    // ---- archives held open -----------------------------------------------------------------------

    // Reading a big archive's list again for every thumbnail would be wasteful, so it stays open while it is in use.
    private sealed class OpenFile
    {
        public required Stamp Stamp;
        public Func<int, Stream>? Entry;       // the file at a position; null until opened and once closed
        public IDisposable[] Held = [];
        public DateTime LastUsedUtc;
    }

    private static readonly Dictionary<string, OpenFile> Open = new(PathUtil.Comparer);
    private static Timer? _closer;

    private static byte[] ReadOpen(string archive, Stamp stamp, ArchiveKind kind, ArchiveEntry entry)
    {
        while (true)
        {
            OpenFile open;
            lock (Open)
            {
                if (!Open.TryGetValue(archive, out open!) || open.Stamp != stamp)
                    Open[archive] = open = new OpenFile { Stamp = stamp };
                open.LastUsedUtc = DateTime.UtcNow;
                _closer ??= new Timer(_ => CloseIdle(IdleClose), null, IdleClose, IdleClose);
            }
            lock (open)                        // none of these readers can be used by two threads at once
            {
                lock (Open)
                    if (!Open.TryGetValue(archive, out var now) || !ReferenceEquals(now, open)) continue;   // closed meanwhile
                if (open.Entry == null) OpenArchive(open, archive, kind);
                using var from = open.Entry!(entry.Position);
                var bytes = new byte[entry.Length];
                from.ReadExactly(bytes);
                open.LastUsedUtc = DateTime.UtcNow;
                return bytes;
            }
        }
    }

    private static void OpenArchive(OpenFile open, string archive, ArchiveKind kind)
    {
        var file = DiskImageFileSource.Instance.OpenRead(archive, sequential: false);
        try
        {
            if (kind == ArchiveKind.Zip)
            {
                var zip = new ZipArchive(file, ZipArchiveMode.Read);
                open.Held = [zip];
                open.Entry = i => zip.Entries[i].Open();
            }
            else
            {
                IArchive other = kind == ArchiveKind.Rar ? RarArchive.OpenArchive(file) : SevenZipArchive.OpenArchive(file);
                var entries = other.Entries.ToList();
                open.Held = [other, file];
                open.Entry = i => entries[i].OpenEntryStream();
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static void CloseIdle(TimeSpan idle)
    {
        List<KeyValuePair<string, OpenFile>> old;
        lock (Open) old = Open.Where(kv => DateTime.UtcNow - kv.Value.LastUsedUtc >= idle).ToList();
        foreach (var (path, open) in old)
        {
            lock (open)
            {
                lock (Open)
                {
                    if (!Open.TryGetValue(path, out var now) || !ReferenceEquals(now, open)) continue;
                    Open.Remove(path);
                }
                foreach (var held in open.Held) held.Dispose();
                open.Held = [];
                open.Entry = null;
            }
        }
        lock (Open)
        {
            if (Open.Count > 0) return;
            _closer?.Dispose();
            _closer = null;
        }
    }

    /// <summary>Closes every archive held open, deletes what was unpacked and forgets what has been read.</summary>
    public static void Clear()
    {
        CloseIdle(TimeSpan.Zero);
        Unpacking.DiscardAll();
        lock (ListingLock) Listings.Clear();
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
               && (inner.Length == 0 || ArchiveStore.Index(archive)?.FolderExists(inner) == true));
}
