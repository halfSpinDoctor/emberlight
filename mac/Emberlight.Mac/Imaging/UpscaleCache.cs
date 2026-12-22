using CoreGraphics;
using Emberlight.Core;
using ImageIO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Emberlight.Mac;

/// <summary>
/// Disk cache of upscaled pictures, as PNG files in a temporary folder of its own (<c>Emberlight-upscale/pid-N</c> under
/// the system temp folder) that is deleted when the app quits (<see cref="Delete"/>) - folders left by a crashed run
/// are removed the next time. Keeps memory use flat: an upscaled picture is several times the size of the original, so
/// it is read back from disk when its slide is shown. The total size is limited (<see cref="SizeBudgetLru"/>); the
/// least recently used files go first. A picture is identified by path, modified date and size, so an edited file isn't
/// shown with its old upscale.
/// </summary>
internal sealed class UpscaleCache
{
    private const string ParentName = "Emberlight-upscale";
    private readonly string _dir;
    private readonly SizeBudgetLru _lru;
    private readonly object _lock = new();

    public UpscaleCache(long limitBytes)
    {
        string parent = Path.Combine(Path.GetTempPath(), ParentName);
        RemoveOrphans(parent);
        _dir = Path.Combine(parent, "pid-" + Environment.ProcessId);
        Directory.CreateDirectory(_dir);
        _lru = new SizeBudgetLru(limitBytes);
    }

    public long TotalBytes { get { lock (_lock) return _lru.TotalBytes; } }
    public int Count { get { lock (_lock) return _lru.Count; } }

    private static string? KeyFor(string path, string variant)
    {
        try
        {
            if (!ImageFiles.TryGetDetails(path, out var file)) return null;
            string id = $"{Path.GetFullPath(path)}|{file.LastWriteTimeUtc.Ticks}|{file.Length}|x2|{variant}";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private string FileOf(string key) => Path.Combine(_dir, key + ".png");

    /// <summary>The cached file for <paramref name="path"/>'s upscale made as <paramref name="variant"/> (the model and colour setting, see <see cref="UpscaleService"/>), or null (each variant has its own entries).</summary>
    public string? TryGetFile(string path, string variant)
    {
        string? key = KeyFor(path, variant);
        if (key == null) return null;
        lock (_lock)
        {
            if (!_lru.Contains(key)) return null;
            string f = FileOf(key);
            if (!File.Exists(f)) { _lru.Remove(key); return null; }
            _lru.Touch(key);
            return f;
        }
    }

    /// <summary>Writes the upscaled picture and makes room if the cache is over its limit. Returns the file, or null on failure.</summary>
    public string? Store(string path, CGImage image, string variant)
    {
        string? key = KeyFor(path, variant);
        if (key == null) return null;
        string file = FileOf(key), tmp = file + ".tmp";
        try
        {
            using (var dest = CGImageDestination.Create(NSUrl.FromFilename(tmp), "public.png", 1))
            {
                if (dest == null) return null;
                dest.AddImage(image);
                if (!dest.Close()) return null;
            }
            File.Move(tmp, file, overwrite: true);
            long size = new FileInfo(file).Length;
            List<string> evicted;
            lock (_lock) evicted = _lru.Add(key, size);
            foreach (string k in evicted) TryDelete(FileOf(k));
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            return null;
        }
    }

    /// <summary>Reads a cached file back as a picture.</summary>
    public static CGImage? Read(string file)
    {
        using var source = CGImageSource.FromUrl(NSUrl.FromFilename(file));
        return source?.CreateImage(0, new CGImageOptions());
    }

    /// <summary>Deletes this run's cache folder (the app is quitting).</summary>
    public void Delete()
    {
        try { Directory.Delete(_dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Removes the cache folders of runs that are no longer alive (they crashed or were killed).</summary>
    private static void RemoveOrphans(string parent)
    {
        try
        {
            if (!Directory.Exists(parent)) return;
            foreach (string d in Directory.GetDirectories(parent, "pid-*"))
            {
                if (!int.TryParse(Path.GetFileName(d).AsSpan(4), out int pid) || pid == Environment.ProcessId) continue;
                bool alive;
                try { using var p = Process.GetProcessById(pid); alive = !p.HasExited; }
                catch (ArgumentException) { alive = false; }
                if (!alive) Directory.Delete(d, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
