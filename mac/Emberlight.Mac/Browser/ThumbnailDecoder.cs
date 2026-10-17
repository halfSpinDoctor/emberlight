using Emberlight.Core;
using ImageIO;

namespace Emberlight.Mac;

/// <summary>ImageIO-based decoding - the Mac equivalent of Windows' ImageService (which uses WIC).</summary>
internal static class ThumbnailDecoder
{
    /// <summary>Reads just the picture's pixel size, without decoding it.</summary>
    public static bool TryReadSize(string path, out int width, out int height)
    {
        width = height = 0;
        using var source = CGImageSource.FromUrl(NSUrl.FromFilename(path));
        if (source == null) return false;
        return TryReadSize(source, out width, out height);
    }

    private static bool TryReadSize(CGImageSource source, out int width, out int height)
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

    /// <summary>Decodes a thumbnail no larger than <paramref name="maxDimension"/> on its longest side, with EXIF
    /// orientation already applied to the pixels (so <see cref="ImageInfo.ExifOrientation"/> is left at Identity).</summary>
    public static LoadedImage? LoadThumbnail(string path, int maxDimension)
    {
        using var source = CGImageSource.FromUrl(NSUrl.FromFilename(path));
        if (source == null) return null;

        if (!TryReadSize(source, out int pixelWidth, out int pixelHeight)) return null;

        var options = new CGImageThumbnailOptions
        {
            CreateThumbnailWithTransform = true,
            CreateThumbnailFromImageIfAbsent = true,
            MaxPixelSize = maxDimension,
        };
        var cgImage = source.CreateThumbnail(0, options);
        if (cgImage == null) return null;

        var fi = new FileInfo(path);
        var info = ImageInfo.ForFile(fi, pixelWidth, pixelHeight, ImageOrientation.Identity, isFullResolution: false);
        return new LoadedImage(cgImage, info);
    }
}
