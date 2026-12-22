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
        using var source = ImageIOHelpers.OpenSource(path);
        if (source == null) return false;
        return ImageIOHelpers.TryReadSize(source, out width, out height);
    }

    /// <summary>Decodes a thumbnail no larger than <paramref name="maxDimension"/> on its longest side, with EXIF
    /// orientation already applied to the pixels (so <see cref="ImageInfo.ExifOrientation"/> is left at Identity).
    /// Thumbnails are never rotated live (unlike slides - see SlideDecoder), so baking it in at decode time is fine.</summary>
    public static LoadedImage? LoadThumbnail(string path, int maxDimension)
    {
        using var source = ImageIOHelpers.OpenSource(path);
        if (source == null) return null;

        if (!ImageIOHelpers.TryReadSize(source, out int pixelWidth, out int pixelHeight)) return null;

        var options = new CGImageThumbnailOptions
        {
            CreateThumbnailWithTransform = true,
            CreateThumbnailFromImageAlways = true,
            MaxPixelSize = maxDimension,
        };
        var cgImage = source.CreateThumbnail(0, options);
        if (cgImage == null) return null;

        if (!ImageFiles.TryGetDetails(path, out var file)) return null;
        var info = ImageInfo.ForFile(file, pixelWidth, pixelHeight, ImageOrientation.Identity, isFullResolution: false);
        return new LoadedImage(cgImage, info);
    }
}
