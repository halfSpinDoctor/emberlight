using Emberlight.Core;
using Foundation;
using ImageIO;

namespace Emberlight.Mac;

/// <summary>
/// Decodes an animated GIF's frames into a <see cref="GifAnimation"/> - the Mac equivalent of Windows'
/// ImageService.LoadGifAnimation, but simpler: WIC hands back each GIF frame as its own small rectangle plus a
/// disposal method, needing <see cref="GifCompositor"/> to actually composite them; ImageIO's CGImageSource hands
/// back each frame *already fully composited* at the canvas size (confirmed by its GIF property dictionary having
/// no left/top/disposal keys at all, unlike WIC's - matching mac/PLAN.md's "check whether its frames are already
/// composed; if so, skip the compositor"). So every frame here is added as a full-canvas "Keep" frame - the
/// compositor still runs (reusing its existing, already-tested memory-limit/duration/looping logic for free), it
/// just never actually needs to do any disposal/clipping work since each frame already covers the whole canvas.
/// </summary>
internal static class GifLoader
{
    /// <summary>Null for anything that isn't a real animation: fewer than two frames (a single-frame GIF is just a
    /// still picture), a decode failure, or more frame data than <see cref="GifAnimationBuilder.DefaultMaxBytes"/>.</summary>
    public static GifAnimation? Load(string path)
    {
        using var source = CGImageSource.FromUrl(NSUrl.FromFilename(path));
        if (source == null) return null;
        int count = (int)source.ImageCount;
        if (count < 2) return null;
        if (!ImageIOHelpers.TryReadSize(source, out int width, out int height)) return null;

        var builder = new GifAnimationBuilder();
        for (int i = 0; i < count; i++)
        {
            if (!builder.TryReserve(width, height)) return null;
            using var frame = source.CreateImage(i, new CGImageOptions());
            if (frame == null) return null;
            byte[]? bgra = GifPixelConversion.ToBgra32(frame, width, height);
            if (bgra == null) return null;
            // disposalCode 1 = Keep: correct for an already-composited frame regardless of what the file's own
            // disposal byte says, since there's nothing left for a disposal method to do - the frame already *is*
            // the fully disposed-and-redrawn canvas.
            builder.Add(0, 0, width, height, ReadDelayCentiseconds(source, i), disposalCode: 1, bgra);
        }
        return builder.Build(width, height);
    }

    private static int ReadDelayCentiseconds(CGImageSource source, int index)
    {
        using var props = source.CopyProperties((NSDictionary?)null, index);
        if (props?.ObjectForKey(ImageIO.CGImageProperties.GIFDictionary) is not NSDictionary gif) return 10;
        // Unclamped first: the raw, un-rounded delay (matches WIC's /grctlext/Delay, which GifFrame.Delay itself
        // already fixes up for 0/1 - no need to apply ImageIO's own "never faster than browsers allow" rounding
        // on top of that).
        double? seconds = (gif.ObjectForKey(ImageIO.CGImageProperties.GIFUnclampedDelayTime) as NSNumber)?.DoubleValue
            ?? (gif.ObjectForKey(ImageIO.CGImageProperties.GIFDelayTime) as NSNumber)?.DoubleValue;
        return seconds is { } s ? (int)Math.Round(s * 100) : 10;
    }
}
