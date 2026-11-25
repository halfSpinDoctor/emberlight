using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>Converts between Core's ARGB colors (<see cref="ColorText"/>) and <see cref="NSColor"/> - used wherever
/// a setting stored as a color string needs to become something AppKit can draw with, or vice versa (an
/// NSColorWell's picked color needs to go back into the text box beside it).</summary>
internal static class ColorConversion
{
    public static NSColor ToNSColor(uint argb)
    {
        var (a, r, g, b) = ColorText.Split(argb);
        return NSColor.FromRgba(r, g, b, a);
    }

    /// <summary>Null for text that doesn't parse (see <see cref="ColorText.TryParse"/>) - callers that need a
    /// guaranteed color should check with <see cref="ColorText.IsValid"/> first or fall back to a default.</summary>
    public static NSColor? ToNSColor(string? text) => ColorText.TryParse(text, out uint argb) ? ToNSColor(argb) : null;

    public static uint ToArgb(NSColor color)
    {
        var rgb = color.UsingColorSpace(NSColorSpace.DeviceRGBColorSpace) ?? color;
        byte Byte(nfloat f) => (byte)Math.Round(Math.Clamp((double)f, 0, 1) * 255);
        return ColorText.Join(Byte(rgb.AlphaComponent), Byte(rgb.RedComponent), Byte(rgb.GreenComponent), Byte(rgb.BlueComponent));
    }
}
