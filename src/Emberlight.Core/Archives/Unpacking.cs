using System.Diagnostics;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.Readers;

namespace Emberlight.Core;

/// <summary>
/// The pictures of an archive that can only be read from one end to the other (a compressed TAR, or a solid 7z or
/// RAR), written to a temporary folder in one pass. The folder belongs to this process: it is deleted on exit, and
/// folders left by a crashed run are removed next time. Files get generated names, never the archive's.
/// </summary>
internal sealed class Unpacking
{
    /// <summary>Total kept on disk before older archives' files are deleted.</summary>
    private const long Budget = 4L * 1024 * 1024 * 1024;
    /// <summary>One archive's pictures may not take more than this (a guard against decompression bombs).</summary>
    private const long MaxPerArchive = 8L * 1024 * 1024 * 1024;
    private const long FreeSpaceToLeave = 1L * 1024 * 1024 * 1024;

    private static readonly ImageFileTypes Pictures = new();
    private static readonly List<Unpacking> All = new();
    private static readonly Lazy<string> Root = new(CreateRoot);
    private static int _folderNumber;

    private readonly object _sync = new();
    private readonly Dictionary<string, string> _done = new(StringComparer.Ordinal);   // entry key -> file
    private readonly string _folder;
    private CancellationTokenSource? _running;
    private bool _complete;
    private string? _failure;
    private long _bytes;
    private DateTime _lastUsedUtc = DateTime.UtcNow;

    private readonly string _archive;
    private readonly long _length, _ticks;

    private Unpacking(string archive, long length, long ticks)
    {
        _archive = archive;
        _length = length;
        _ticks = ticks;
        _folder = Path.Combine(Root.Value, Interlocked.Increment(ref _folderNumber).ToString());
    }

    /// <summary>The unpacking of this version of the archive, new or already under way.</summary>
    public static Unpacking For(string archive, long length, long ticks)
    {
        lock (All)
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                var u = All[i];
                if (!PathUtil.SamePath(u._archive, archive)) continue;
                if (u._length == length && u._ticks == ticks) return u;
                All.RemoveAt(i);                  // the archive has changed: these files are out of date
                u.Discard();
            }
            Trim();
            var made = new Unpacking(archive, length, ticks);
            All.Add(made);
            return made;
        }
    }

    private static void Trim()
    {
        long total = All.Sum(u => Interlocked.Read(ref u._bytes));
        foreach (var old in All.OrderBy(u => u._lastUsedUtc).ToList())
        {
            if (total <= Budget) return;
            if (old._running != null) continue;
            total -= old._bytes;
            All.Remove(old);
            old.Discard();
        }
    }

    /// <summary>The temporary file holding an entry, waiting for the pass to reach it (and starting one if needed).</summary>
    public string FileFor(string key)
    {
        lock (_sync)
        {
            _lastUsedUtc = DateTime.UtcNow;
            if (_done.TryGetValue(key, out var ready)) return ready;
            ThrowIfOver();
            if (_running == null || _running.IsCancellationRequested)
            {
                var cancel = _running = new CancellationTokenSource();
                new Thread(() => RunInBackground(cancel)) { IsBackground = true, Name = "Unpack archive" }.Start();
            }
            var mine = _running;
            while (true)
            {
                if (_done.TryGetValue(key, out var file)) return file;
                ThrowIfOver();
                if (!ReferenceEquals(_running, mine) || mine.IsCancellationRequested) throw new IOException("Unpacking was stopped.");
                Monitor.Wait(_sync, 200);
            }
        }
    }

    private void ThrowIfOver()
    {
        if (_failure != null) throw new IOException(_failure);
        if (_complete) throw new FileNotFoundException("The file couldn't be unpacked from the archive.");
    }

    private void RunInBackground(CancellationTokenSource cancel)
    {
        try { Pass(cancel.Token, null, null); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_sync) if (!cancel.IsCancellationRequested) _failure = ex.Message;
        }
        finally { Finished(cancel); }
    }

    /// <summary>Runs the pass on this thread, telling <paramref name="found"/> about every file met on the way. Used to
    /// list a compressed TAR, which has to be unpacked to be listed at all.</summary>
    public void ListWhileUnpacking(Action<IEntry> found, Action<int>? percent, CancellationToken ct)
    {
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_sync)
        {
            _running?.Cancel();
            _running = cancel;
        }
        try { Pass(cancel.Token, found, percent); }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // By the caller or by Stop. A decoder may wrap the cancellation in its own exception.
            throw new OperationCanceledException(cancel.Token);
        }
        finally { Finished(cancel); }
    }

    private void Finished(CancellationTokenSource cancel)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_running, cancel)) _running = null;
            Monitor.PulseAll(_sync);
        }
    }

    private void Pass(CancellationToken ct, Action<IEntry>? found, Action<int>? percent)
    {
        Directory.CreateDirectory(_folder);
        using var file = new WatchedStream(DiskImageFileSource.Instance.OpenRead(_archive, sequential: true), ct, percent);
        var kind = ArchiveKinds.Of(file);
        using IArchive? archive = kind switch
        {
            ArchiveKind.SevenZip => SevenZipArchive.OpenArchive(file),
            ArchiveKind.Rar => RarArchive.OpenArchive(file),
            _ => null,
        };
        // The decoders read a byte at a time, which mustn't go to the disk (and the checks below) each time.
        using Stream? tar = archive == null ? Decompress(new BufferedStream(file, 64 * 1024)) : null;
        using IReader reader = archive?.ExtractAllEntries() ?? ReaderFactory.OpenReader(tar!);

        int number = 0;
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || entry.Key is not { } key) continue;
            found?.Invoke(entry);
            if (entry.IsEncrypted || entry.Size > ArchiveStore.MaxEntryBytes || !Pictures.IsSupportedFile(key)) continue;
            lock (_sync) if (_done.ContainsKey(key)) continue;       // written by an earlier pass, or a repeated name

            if (Interlocked.Read(ref _bytes) + entry.Size > MaxPerArchive) throw new IOException("The archive unpacks to too much to open.");
            if (FreeSpace(_folder) - entry.Size < FreeSpaceToLeave) throw new IOException("There isn't enough disk space to unpack the archive.");

            string target = Path.Combine(_folder, $"{number++}-{Guid.NewGuid():N}");
            using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                reader.WriteEntryTo(to);
            lock (_sync)
            {
                _done[key] = target;
                Interlocked.Add(ref _bytes, new FileInfo(target).Length);
                Monitor.PulseAll(_sync);
            }
        }
        lock (_sync) _complete = true;
    }

    /// <summary>The TAR inside a compressed file. Unwrapped here rather than left to SharpCompress's format detection,
    /// which fails on bzip2 files of more than one block (900,000 bytes).</summary>
    private static Stream Decompress(Stream file)
    {
        int first = file.ReadByte();
        file.Position = 0;
        return first switch
        {
            0x1F => new GZipStream(file, CompressionMode.Decompress, leaveOpen: true),
            'B' => BZip2Stream.Create(file, SharpCompress.Compressors.CompressionMode.Decompress, true),
            0xFD => new XZStream(file),
            _ => new DecompressionStream(file),
        };
    }

    private static long FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return long.MaxValue; }
    }

    /// <summary>Stops the passes over archives that <paramref name="keep"/> doesn't want.</summary>
    public static void Stop(Func<string, bool> keep)
    {
        lock (All)
            foreach (var u in All)
                lock (u._sync)
                    if (!keep(u._archive)) u._running?.Cancel();
    }

    private void Discard()
    {
        lock (_sync)
        {
            _running?.Cancel();
            _failure = "The archive has changed.";
            Monitor.PulseAll(_sync);
        }
        TryDelete(_folder);
    }

    public static void DiscardAll()
    {
        lock (All)
        {
            foreach (var u in All) u.Discard();
            All.Clear();
        }
    }

    private static string CreateRoot()
    {
        string parent = Path.Combine(Path.GetTempPath(), "Emberlight-archives");
        RemoveOrphans(parent);
        string mine = Path.Combine(parent, "pid-" + Environment.ProcessId);
        TryDelete(mine);
        Directory.CreateDirectory(mine);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { DiscardAll(); TryDelete(mine); };
        return mine;
    }

    private static void RemoveOrphans(string parent)
    {
        try
        {
            if (!Directory.Exists(parent)) return;
            foreach (string folder in Directory.GetDirectories(parent, "pid-*"))
            {
                if (!int.TryParse(Path.GetFileName(folder).AsSpan(4), out int pid)) continue;
                try { using var running = Process.GetProcessById(pid); }
                catch (ArgumentException) { TryDelete(folder); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // a file still open: next run gets it
    }

    /// <summary>The archive file, stopping the decoder reading it when cancelled and reporting how far it has got.</summary>
    private sealed class WatchedStream(Stream file, CancellationToken ct, Action<int>? percent) : Stream
    {
        private readonly long _length = file.Length;     // asking a FileStream each time is a call to the system
        private int _reported = -1;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ct.ThrowIfCancellationRequested();
            int read = file.Read(buffer);
            if (percent != null && _length > 0 && (int)(file.Position * 100 / _length) is var now && now != _reported)
                percent(_reported = now);
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => file.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) file.Dispose();
            base.Dispose(disposing);
        }
    }
}
