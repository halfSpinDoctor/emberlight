namespace Emberlight.Mac;

/// <summary>
/// A text panel for the slideshow's on-screen overlays - the Mac equivalent of Windows' Border+TextBlock
/// overlays (SlideshowWindow.xaml): info/EXIF top-left, help and status messages centred. Frame-based like the
/// rest of this app (no Auto Layout): sizes itself to its text via NSCell.CellSizeForBounds, the reliable way to
/// measure a wrapping NSTextField's natural size without Auto Layout's intrinsic-size machinery (mac/CLAUDE.md's
/// AppKit lessons flag this codebase has been burned before by relying on AppKit's automatic layout for sizing).
/// A second, smaller text field (the EXIF block under the file info) is optional per instance.
/// </summary>
internal sealed class OverlayPanel : NSView
{
    public enum Anchor { TopLeft, Center, BottomCenter }

    private readonly Anchor _anchor;
    private readonly double _maxWidth, _padding, _margin;
    private readonly NSTextField _primary;
    private readonly NSTextField? _secondary;

    public OverlayPanel(Anchor anchor, double maxWidth, double padding, double margin,
        NSColor? background, nfloat cornerRadius, NSTextAlignment alignment,
        NSFont primaryFont, NSColor primaryColor, NSFont? secondaryFont = null, NSColor? secondaryColor = null)
        : base(CGRect.Empty)
    {
        _anchor = anchor;
        _maxWidth = maxWidth;
        _padding = padding;
        _margin = margin;

        if (background != null)
        {
            WantsLayer = true;
            Layer!.BackgroundColor = background.CGColor;
            Layer!.CornerRadius = cornerRadius;
        }
        Hidden = true;

        _primary = MakeField(primaryFont, primaryColor, alignment);
        AddSubview(_primary);
        if (secondaryFont != null)
        {
            _secondary = MakeField(secondaryFont, secondaryColor!, alignment);
            AddSubview(_secondary);
        }
    }

    private static NSTextField MakeField(NSFont font, NSColor color, NSTextAlignment alignment)
    {
        var field = new NSTextField
        {
            Bezeled = false,
            Editable = false,
            Selectable = false,
            DrawsBackground = false,
            Font = font,
            TextColor = color,
        };
        field.Cell!.Wraps = true;
        field.Cell!.UsesSingleLineMode = false;
        field.Cell!.LineBreakMode = NSLineBreakMode.ByWordWrapping;
        field.Cell!.Alignment = alignment;
        return field;
    }

    /// <summary>Shows the panel with this text (hides it instead if both texts are null/empty; the secondary
    /// text can show without the primary, as the slideshow's EXIF overlay can without the file info),
    /// sized to fit and positioned against <paramref name="containerBounds"/> (the content view's own bounds -
    /// not flipped, unlike SlideImageView, so this positions in plain Y-up AppKit coordinates).</summary>
    public void Show(string? primary, string? secondary, CGRect containerBounds)
    {
        bool hasPrimary = !string.IsNullOrEmpty(primary);
        bool hasSecondary = _secondary != null && !string.IsNullOrEmpty(secondary);
        if (!hasPrimary && !hasSecondary) { Hidden = true; return; }

        double innerWidth = _maxWidth - _padding * 2;
        var bounds = new CGRect(0, 0, innerWidth, float.MaxValue);

        double contentHeight = 0;
        double primaryY = _padding;
        CGSize primarySize = default;

        if (hasPrimary)
        {
            _primary.Hidden = false;
            _primary.StringValue = primary!;
            primarySize = _primary.Cell!.CellSizeForBounds(bounds);
            contentHeight = primarySize.Height;
        }
        else
        {
            _primary.Hidden = true;
        }

        if (hasSecondary)
        {
            _secondary!.Hidden = false;
            _secondary.StringValue = secondary!;
            var secondarySize = _secondary.Cell!.CellSizeForBounds(bounds);
            double gap = hasPrimary ? 8 : 0;
            _secondary.Frame = new CGRect(_padding, _padding, innerWidth, secondarySize.Height);
            primaryY = _padding + secondarySize.Height + gap;
            contentHeight += secondarySize.Height + gap;
        }
        else if (_secondary != null)
        {
            _secondary.Hidden = true;
        }

        if (hasPrimary) _primary.Frame = new CGRect(_padding, primaryY, innerWidth, primarySize.Height);

        double width = innerWidth + _padding * 2, height = contentHeight + _padding * 2;
        Frame = _anchor switch
        {
            Anchor.TopLeft => new CGRect(_margin, containerBounds.Height - _margin - height, width, height),
            Anchor.BottomCenter => new CGRect((containerBounds.Width - width) / 2, _margin, width, height),
            _ => new CGRect((containerBounds.Width - width) / 2, (containerBounds.Height - height) / 2, width, height),
        };
        Hidden = false;
    }
}
