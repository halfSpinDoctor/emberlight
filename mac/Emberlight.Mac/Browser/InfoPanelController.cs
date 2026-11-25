using System.Runtime.InteropServices;

namespace Emberlight.Mac;

/// <summary>The info panel: a bold header line (filename, or "N files selected") above a scrollable, read-only
/// body (folder/size/modified/dimensions/EXIF, from DisplayText.InfoPanelBody) - the Mac equivalent of Windows'
/// InfoHeader/InfoBody pair.</summary>
internal sealed class InfoPanelController
{
    public NSView View { get; }

    private readonly NSTextField _header;
    private readonly NSTextView _body;

    // The body's own left text inset (TextContainerInset.Width + LineFragmentPadding, both pinned to known
    // values below rather than left at AppKit's defaults) - the header sits just to the left of this, matching
    // Windows' InfoHeader/InfoBody relationship.
    private const double BodyTextInset = 5;

    public InfoPanelController(CGRect frame)
    {
        _header = new NSTextField(new CGRect(BodyTextInset - 3, frame.Height - 24, Math.Max(0, frame.Width - 16), 17))
        {
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            Font = NSFont.BoldSystemFontOfSize(12)!,
            LineBreakMode = NSLineBreakMode.TruncatingTail,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.MinYMargin,
        };

        double bodyWidth = Math.Max(0, frame.Width - 16);
        _body = new NSTextView(new CGRect(0, 0, bodyWidth, 0))
        {
            Editable = false,
            Selectable = true,
            DrawsBackground = false,
            Font = NSFont.SystemFontOfSize(11)!,
            // Wrap to the scroll view's width rather than growing sideways; only grow vertically.
            HorizontallyResizable = false,
            VerticallyResizable = true,
            AutoresizingMask = NSViewResizingMask.WidthSizable,
            TextContainerInset = CGSize.Empty,
            // The default MaxSize is tiny (matching the near-zero initial frame) and caps how wide the text
            // container can ever grow, regardless of WidthTracksTextView - without this the text wraps at
            // whatever narrow width the view happened to start at, never actually reaching the pane's width.
            MaxSize = new CGSize(float.MaxValue, float.MaxValue),
        };
        _body.TextContainer!.WidthTracksTextView = true;
        _body.TextContainer.Size = new CGSize(bodyWidth, float.MaxValue);
        _body.TextContainer.LineFragmentPadding = (NFloat)BodyTextInset;

        var bodyScroll = new NSScrollView(new CGRect(0, 0, frame.Width, Math.Max(0, frame.Height - 32)))
        {
            HasVerticalScroller = true,
            HasHorizontalScroller = false,
            AutohidesScrollers = true,
            BorderType = NSBorderType.NoBorder,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        bodyScroll.DocumentView = _body;

        View = new NSView(frame);
        View.AddSubview(_header);
        View.AddSubview(bodyScroll);
    }

    public void Show(string header, string body)
    {
        _header.StringValue = header;
        _body.Value = body;
    }
}
