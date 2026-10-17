using CoreGraphics;

namespace Emberlight.Mac;

/// <summary>
/// Converts between a <see cref="CGImage"/> and the raw 32-bit BGRA byte layout <see cref="Emberlight.Core.GifFrame"/>/
/// <see cref="Emberlight.Core.GifCompositor"/> work in (ported from WPF's <c>PixelFormats.Bgra32</c>, which Core's
/// GIF compositing was originally written against). PremultipliedFirst + ByteOrder32Little is the standard Core
/// Graphics combination for BGRA byte order: with ByteOrder32Little, a 32-bit word's bytes are stored
/// least-significant-byte-first, so the conceptually-ARGB word (alpha in the high byte) lands in memory as B,G,R,A.
/// </summary>
internal static class GifPixelConversion
{
    private const CGBitmapFlags BgraFlags = CGBitmapFlags.PremultipliedFirst | CGBitmapFlags.ByteOrder32Little;

    /// <summary>Renders <paramref name="image"/> into a canvasWidth x canvasHeight BGRA32 buffer - used to turn
    /// one already-composited GIF frame (ImageIO hands back full-canvas frames, not WIC's raw per-frame rects;
    /// see GifLoader) into the byte array <see cref="Emberlight.Core.GifAnimationBuilder.Add"/> expects.</summary>
    public static byte[]? ToBgra32(CGImage image, int width, int height)
    {
        byte[] buffer = new byte[width * height * 4];
        using var colorSpace = CGColorSpace.CreateDeviceRGB();
        using var context = new CGBitmapContext(buffer, width, height, 8, width * 4, colorSpace, BgraFlags);
        if (context == null) return null;
        context.DrawImage(new CGRect(0, 0, width, height), image);
        return buffer;
    }

    /// <summary>The reverse conversion - builds a displayable CGImage from a composited canvas (<see
    /// cref="Emberlight.Core.GifCompositor.Canvas"/>), for <see cref="GifPlayer"/> to hand to SlideImageView.SwapBitmap
    /// on every tick.</summary>
    public static CGImage ToCGImage(byte[] bgra, int width, int height)
    {
        using var colorSpace = CGColorSpace.CreateDeviceRGB();
        using var provider = new CGDataProvider(bgra);
        return new CGImage(width, height, 8, 32, width * 4, colorSpace, BgraFlags, provider, null, false, CGColorRenderingIntent.Default);
    }
}
