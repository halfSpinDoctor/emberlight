using ImageIO;

namespace Emberlight.Mac;

/// <summary>Bits shared between <see cref="ThumbnailDecoder"/> and <see cref="SlideDecoder"/>.</summary>
internal static class ImageIOHelpers
{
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
