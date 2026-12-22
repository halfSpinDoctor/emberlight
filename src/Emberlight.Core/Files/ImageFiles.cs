namespace Emberlight.Core;

/// <summary>What is known about an image file without reading it.</summary>
public readonly record struct FileDetails(long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc);

/// <summary>Where the contents and details of image files come from.</summary>
public interface IImageFileSource
{
    /// <summary>False if there is no such file (a folder is not a file) or it can't be examined.</summary>
    bool TryGetDetails(string path, out FileDetails details);

    /// <summary>Opens the file for reading. The stream can seek. Throws like <see cref="FileStream"/> does.</summary>
    /// <param name="sequential">True if the whole file is about to be read from the start (a decode), false for
    /// hopping about in it (reading EXIF).</param>
    Stream OpenRead(string path, bool sequential);
}

/// <summary>Ordinary files on disk.</summary>
public sealed class DiskImageFileSource : IImageFileSource
{
    public static readonly DiskImageFileSource Instance = new();

    public bool TryGetDetails(string path, out FileDetails details)
    {
        details = default;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return false;
            details = new FileDetails(fi.Length, fi.LastWriteTimeUtc, fi.CreationTimeUtc);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // Sharing delete and write access: looking at a picture must never stop the user renaming or removing it.
    public Stream OpenRead(string path, bool sequential)
        => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            sequential ? 64 * 1024 : 4096, sequential ? FileOptions.SequentialScan : FileOptions.RandomAccess);
}

/// <summary>
/// The one way to read an image file's contents or details, so that pictures which aren't files on disk (inside an
/// archive, see <see cref="ArchivePath"/>) are handled in one place. Listing folders and changing files still go to the file system directly.
/// </summary>
public static class ImageFiles
{
    private static volatile IImageFileSource _source = new ArchiveImageFileSource(DiskImageFileSource.Instance);

    /// <summary>Where files are read from. Set once at startup (or by a test); it is used from worker threads.</summary>
    public static IImageFileSource Source { get => _source; set => _source = value; }

    public static bool TryGetDetails(string path, out FileDetails details) => Source.TryGetDetails(path, out details);

    public static Stream OpenRead(string path, bool sequential = false) => Source.OpenRead(path, sequential);
}
