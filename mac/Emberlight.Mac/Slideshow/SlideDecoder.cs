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
        using var source = CGImageSource.FromUrl(NSUrl.FromFilename(path));
        if (source == null) return null;
        if (!ImageIOHelpers.TryReadSize(source, out int pixelWidth, out int pixelHeight)) return null;

        bool scaled = DecodePolicy.ShouldScale(pixelWidth, pixelHeight, maxDecodeDimension);
        CGImage? cgImage = scaled
            ? source.CreateThumbnail(0, new CGImageThumbnailOptions
            {
                MaxPixelSize = maxDecodeDimension,
                CreateThumbnailFromImageIfAbsent = true,
                CreateThumbnailWithTransform = false,
            })
            : source.CreateImage(0, new CGImageOptions());
        if (cgImage == null) return null;

        var orientation = ImageOrientation.FromExif(ExifReader.GetOrientation(path));
        var fi = new FileInfo(path);
        var info = ImageInfo.ForFile(fi, pixelWidth, pixelHeight, orientation, isFullResolution: !scaled);
        return new LoadedImage(cgImage, info);
    }
}
