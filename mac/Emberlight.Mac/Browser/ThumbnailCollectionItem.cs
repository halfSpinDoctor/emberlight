using Emberlight.Core;
using ObjCRuntime;

namespace Emberlight.Mac;

/// <summary>One recycled grid cell: an image on top, an optional filename caption below. No binding on AppKit, so
/// <see cref="Configure"/> pushes the current state in directly, both when the cell is reused and when a thumbnail
/// finishes decoding while the cell is still on screen.</summary>
internal sealed class ThumbnailCollectionItem : NSCollectionViewItem
{
    private readonly NSImageView _imageView = new() { ImageScaling = NSImageScale.ProportionallyUpOrDown };
    private readonly NSTextField _caption = new()
    {
        Bordered = false,
        Editable = false,
        DrawsBackground = false,
        Alignment = NSTextAlignment.Center,
        Font = NSFont.SystemFontOfSize(11)!,
        LineBreakMode = NSLineBreakMode.TruncatingMiddle,
    };

    // Group by Folder: the first image of each subfolder gets a gray bar down its left edge and the folder's name in a
    // small dark label (same look as Windows). Both are hidden unless Configure is given a label.
    private readonly NSView _groupBar = new() { WantsLayer = true, Hidden = true };
    private readonly NSTextField _groupLabel = new()
    {
        Bordered = false,
        Editable = false,
        Selectable = false,
        DrawsBackground = false,
        WantsLayer = true,
        Hidden = true,
        Font = NSFont.SystemFontOfSize(10)!,
        TextColor = NSColor.FromRgb(0xDD, 0xDD, 0xDD),
        LineBreakMode = NSLineBreakMode.TruncatingTail,
    };
    private const double GroupBarWidth = 3, GroupLabelInsetX = 6, GroupLabelInsetY = 3, GroupLabelPadX = 4, GroupLabelPadY = 1;

    // RegisterClassForItem lets NSCollectionView create cells natively (beyond the reuse pool); any class it
    // instantiates that way needs this constructor so the runtime can bridge the native object back to managed code.
    public ThumbnailCollectionItem(NativeHandle handle) : base(handle)
    {
    }

    private bool _showFilenames;

    /// <summary>Set by ThumbnailGridController each time a cell is configured (construction, via
    /// RegisterClassForItem, happens before that's known) - fires on a double-click anywhere on the cell.</summary>
    public Action? DoubleClicked;

    public override void LoadView()
    {
        var container = new NSView { WantsLayer = true };
        container.AddSubview(_imageView);
        container.AddSubview(_caption);
        container.AddSubview(_groupBar);
        container.AddSubview(_groupLabel);
        _groupLabel.Layer!.BackgroundColor = NSColor.FromRgba(0, 0, 0, 0xB3).CGColor;   // #B3000000, as on Windows
        _groupLabel.Layer.CornerRadius = 3;
        // A gesture recognizer rather than overriding MouseDown: the collection view's own click-to-select
        // handling needs the first click of the pair to still reach it normally, which intercepting mouseDown
        // directly on the cell's view would risk swallowing. DelaysPrimaryMouseButtonEvents = false matters here
        // for the same reason: by default a gesture recognizer waiting to see if a second click arrives holds
        // back the underlying view's own mouse handling until it decides - which broke shift-click range
        // selection (NSCollectionView builds a range from the *previous* click's anchor, delayed past the point
        // where the next click needed it) and made every click feel laggy even when it wasn't a double-click.
        container.AddGestureRecognizer(new NSClickGestureRecognizer(() => DoubleClicked?.Invoke())
        {
            NumberOfClicksRequired = 2,
            DelaysPrimaryMouseButtonEvents = false,
        });
        View = container;
    }

    public override bool Selected
    {
        get => base.Selected;
        set
        {
            base.Selected = value;
            View.Layer!.BackgroundColor = value ? NSColor.SelectedContentBackground.CGColor : NSColor.Clear.CGColor;
        }
    }

    public override void ViewDidLayout()
    {
        base.ViewDidLayout();
        Relayout();
    }

    /// <param name="groupLabel">Group by Folder: the subfolder name to mark this cell with (it is the first image of
    /// that subfolder's group), or null for no marker.</param>
    public void Configure(ThumbnailItem item, bool showFilenames, string? groupLabel = null)
    {
        _showFilenames = showFilenames;
        _groupLabel.StringValue = groupLabel ?? "";
        _groupLabel.Hidden = _groupBar.Hidden = groupLabel == null;
        _groupBar.Layer!.BackgroundColor = NSColor.SecondaryLabel.CGColor;
        _caption.Hidden = !showFilenames;
        _caption.StringValue = System.IO.Path.GetFileName(item.Path);
        _imageView.Image = item.Loaded is { } loaded
            ? new NSImage(loaded.Bitmap, new CGSize(loaded.Bitmap.Width, loaded.Bitmap.Height))
            : null;
        Relayout();
    }

    private void Relayout()
    {
        var bounds = View.Bounds;
        double captionHeight = _showFilenames ? ThumbnailGridMath.CaptionHeight : 0;
        _caption.Frame = new CGRect(0, 0, bounds.Width, captionHeight);
        _imageView.Frame = new CGRect(0, captionHeight, bounds.Width, Math.Max(0, bounds.Height - captionHeight));
        _groupBar.Frame = new CGRect(0, 0, GroupBarWidth, bounds.Height);
        if (!_groupLabel.Hidden)
        {
            double maxWidth = Math.Max(0, bounds.Width - GroupLabelInsetX);
            var text = _groupLabel.IntrinsicContentSize;
            double width = Math.Min(maxWidth, text.Width + 2 * GroupLabelPadX);
            double height = text.Height + 2 * GroupLabelPadY;
            _groupLabel.Frame = new CGRect(GroupLabelInsetX, bounds.Height - GroupLabelInsetY - height, width, height);
        }
    }
}
