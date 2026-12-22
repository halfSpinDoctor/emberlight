using Emberlight.Core;
using ImageIO;
using UniformTypeIdentifiers;

namespace Emberlight.Mac;

/// <summary>ImageIO bits shared by the decoders.</summary>
internal static class ImageIOHelpers
{
    /// <summary>Opens a picture for ImageIO, or null if it can't be. A file on disk is handed over by name, so ImageIO
    /// reads only what it needs; a picture inside an archive (<see cref="ArchivePath"/>) is read into memory, with its
    /// extension as a hint to its type. Never throws for an unreadable file: the thumbnail workers must not die.</summary>
    public static CGImageSource? OpenSource(string path)
    {
        if (!ArchivePath.IsInArchive(path)) return CGImageSource.FromUrl(NSUrl.FromFilename(path));
        try
        {
            using var stream = ImageFiles.OpenRead(path, sequential: true);
            using var data = NSData.FromStream(stream);
            if (data == null) return null;
            using var type = UTType.CreateFromExtension(Path.GetExtension(path).TrimStart('.'));
            return CGImageSource.FromData(data, new CGImageOptions { BestGuessTypeIdentifier = type?.Identifier });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads just the picture's pixel size from an already-open source, without decoding it.</summary>
    public static bool TryReadSize(CGImageSource source, out int width, out int height)
    {
        width = height = 0;
        var dict = source.CopyProperties((NSDictionary?)null, 0);
        if (dict == null) return false;
        if (dict.ObjectForKey(ImageIO.CGImageProperties.PixelWidth) is not NSNumber w) return false;
        if (dict.ObjectForKey(ImageIO.CGImageProperties.PixelHeight) is not NSNumber h) return false;
        width = w.Int32Value;
        height = h.Int32Value;
        return true;
    }
}
