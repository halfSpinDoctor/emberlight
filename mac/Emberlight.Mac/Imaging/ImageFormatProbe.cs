using Emberlight.Core;
using ImageIO;
using UniformTypeIdentifiers;

namespace Emberlight.Mac;

/// <summary>
/// Registers every format ImageIO can decode into an <see cref="ImageFileTypes"/> - the Mac equivalent of Windows
/// staying at <see cref="ImageFileTypes.BuiltIn"/> (WIC's own fixed list), except macOS's decoder is extensible and
/// built from the OS at startup rather than hard-coded, per mac/PLAN.md: "everything ImageIO decodes that is easy
/// to support: on top of JPEG/PNG/TIFF/GIF/BMP, at least HEIC/HEIF, WebP, AVIF, JPEG 2000, camera RAW (incl. DNG),
/// PSD." Registering the full list rather than a curated subset is deliberate - the Preferences File Types tab
/// already builds its checkboxes from <see cref="ImageFileTypes.AllExtensions"/> dynamically, so anything
/// unwanted is just a checkbox away from being turned off, the same mechanism already used for the built-in types.
/// </summary>
internal static class ImageFormatProbe
{
    public static void RegisterSupportedExtensions(ImageFileTypes types)
    {
        foreach (string? uti in CGImageSource.TypeIdentifiers ?? [])
        {
            if (uti == null) continue;
            using var type = UTType.CreateFromIdentifier(uti);
            if (!string.IsNullOrEmpty(type?.PreferredFilenameExtension)) types.Register(type.PreferredFilenameExtension);
        }
    }
}
