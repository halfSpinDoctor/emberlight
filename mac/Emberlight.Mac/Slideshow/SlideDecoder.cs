using Emberlight.Core;
using ImageIO;

namespace Emberlight.Mac;

/// <summary>
/// Decodes a slide for display - the Mac equivalent of Windows' ImageService.LoadDisplay. Unlike thumbnails, EXIF
/// orientation is deliberately *not* baked into the decoded pixels (<c>CreateThumbnailWithTransform = false</c> /
/// plain <c>CreateImage</c>): the slideshow lets the user rotate/flip a slide for the session without re-decoding,
/// and that only works if orientation stays a separate, swappable display transform - see
/// <see cref="ImageInfo.ExifOrientation"/> and SlideshowWindowController's per-slide orientation handling.
/// </summary>
internal static class SlideDecoder
{
    /// <param name="maxDecodeDimension">0 decodes at full resolution.</param>
    public static LoadedImage? Load(string path, int maxDecodeDimension)
    {
        using var source = ImageIOHelpers.OpenSource(path);
        if (source == null) return null;
        if (!ImageIOHelpers.TryReadSize(source, out int pixelWidth, out int pixelHeight)) return null;

        bool scaled = DecodePolicy.ShouldScale(pixelWidth, pixelHeight, maxDecodeDimension);
        CGImage? cgImage = scaled
            ? source.CreateThumbnail(0, new CGImageThumbnailOptions
            {
                MaxPixelSize = maxDecodeDimension,
                CreateThumbnailFromImageAlways = true,
                CreateThumbnailWithTransform = false,
            })
            : source.CreateImage(0, new CGImageOptions());
        if (cgImage == null) return null;

        // Always attempted for a GIF, independent of AppSettings.SlideshowPlayGifs - that preference only decides
        // whether SlideshowWindowController actually starts a GifPlayer with it, not whether it's decoded. GIFs
        // are small enough that decoding frames unconditionally is cheap, and it sidesteps a real consistency
        // problem: this same decode is shared with the browser's own preload cache (SlidePreloadCache), so an
        // entry decoded while the preference was off would otherwise need to be force-refreshed the moment the
        // user turns it on mid-session, rather than just working already.
        GifAnimation? animation = ImageFileTypes.IsGif(path) ? GifLoader.Load(path) : null;

        var orientation = ImageOrientation.FromExif(ExifReader.GetOrientation(path));
        if (!ImageFiles.TryGetDetails(path, out var file)) return null;
        var info = ImageInfo.ForFile(file, pixelWidth, pixelHeight, orientation, isFullResolution: !scaled, animation);
        return new LoadedImage(cgImage, info);
    }
}
