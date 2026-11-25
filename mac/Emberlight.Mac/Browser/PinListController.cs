using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The pin list above the folder tree - the Mac equivalent of Windows' PinList ListBox. Shown only while something
/// is pinned (MainWindowController owns that decision and the layout around it), rows matching the tree's own
/// RowHeight, about six rows before it scrolls. No binding: <see cref="Rebuild"/> pushes labels/tooltips in
/// directly, since <see cref="PinnedFolders"/> (Core) has no change notification of its own.
/// </summary>
internal sealed class PinListController
{
    public const double RowHeight = 20;
    public const int VisibleRowCount = 6;

    public NSTableView View { get; }

    private readonly PinnedFolders _pins;
    private readonly NSTableColumn _column;
    private readonly NSMenuItem _renameItem;
    private readonly NSMenuItem _unpinItem;
    private readonly NSMenuItem _moveUpItem;
    private readonly NSMenuItem _moveDownItem;
    private IReadOnlyList<string> _labels = [];
    private Action<string>? _onOpen;
    private Action<string>? _onRename;
    private Action<string>? _onUnpin;
    private Action<string, int>? _onMove;
    private bool _suppressSelection;
    private string? _contextPath;

    /// <summary><paramref name="pins"/> is shared with MainWindowController and FolderTreeController - this
    /// controller only reads it directly; every mutation (pin/unpin/rename/move) goes back out through a callback,
    /// since MainWindowController is the one that also has to persist the change and rebuild the File menu.</summary>
    public PinListController(PinnedFolders pins)
    {
        _pins = pins;

        var table = new PinTableView
        {
            HeaderView = null,
            RowHeight = (nfloat)RowHeight,
            // Regular, not SourceList - see FolderTreeController's identical change for why (the rounded
            // "sidebar" highlight bakes in vertical padding that reads as a gap at this compact row height).
            SelectionHighlightStyle = NSTableViewSelectionHighlightStyle.Regular,
            // The modern replacement for the (deprecated) SelectionHighlightStyle above - left at its own default
            // (likely resolving to an inset/sidebar-style layout for a borderless list like this one), it was
            // reserving a fixed ~10px gap above row 0 that neither RowHeight nor IntercellSpacing accounts for,
            // confirmed via RectForRow(0) starting at y=10 instead of y=0. Plain removes that reserved padding.
            Style = NSTableViewStyle.Plain,
            // NSTableView's default IntercellSpacing adds a few px of vertical gap *between* rows on top of
            // RowHeight, so MainWindowController's PinListHeight (rowCount * RowHeight) under-counted the real
            // content height by that much per row - enough that two rows triggered a scrollbar that had no
            // content to actually scroll. Zeroing it makes RowHeight the true row pitch, matching that formula.
            IntercellSpacing = CGSize.Empty,
            ColumnAutoresizingStyle = NSTableViewColumnAutoresizingStyle.LastColumnOnly,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        table.F2Pressed = () => { if (SelectedPath() is { } path) _onRename?.Invoke(path); };
        View = table;

        _column = new NSTableColumn("pin");
        View.AddColumn(_column);
        View.DataSource = new DataSource(this);
        View.Delegate = new Delegate(this);

        // The pin list's context menu - Rename Pin/Unpin Folder/Move Up/Move Down - is the other agreed exception
        // to "right-click menus only contain items that are also in the menu bar" (see root CLAUDE.md's Pinned
        // folders section): pin management lives where the pins visually are.
        _renameItem = new NSMenuItem("Rename Pin…");
        _renameItem.Activated += (_, _) => { if (_contextPath != null) _onRename?.Invoke(_contextPath); };
        _unpinItem = new NSMenuItem("Unpin Folder");
        _unpinItem.Activated += (_, _) => { if (_contextPath != null) _onUnpin?.Invoke(_contextPath); };
        _moveUpItem = new NSMenuItem("Move Up");
        _moveUpItem.Activated += (_, _) => { if (_contextPath != null) _onMove?.Invoke(_contextPath, -1); };
        _moveDownItem = new NSMenuItem("Move Down");
        _moveDownItem.Activated += (_, _) => { if (_contextPath != null) _onMove?.Invoke(_contextPath, 1); };

        var menu = new NSMenu("Pin") { Delegate = new ContextMenuDelegate(this) };
        menu.AddItem(_renameItem);
        menu.AddItem(_unpinItem);
        menu.AddItem(NSMenuItem.SeparatorItem);
        menu.AddItem(_moveUpItem);
        menu.AddItem(_moveDownItem);
        View.Menu = menu;
    }

    public void OnOpen(Action<string> callback) => _onOpen = callback;
    public void OnRename(Action<string> callback) => _onRename = callback;
    public void OnUnpin(Action<string> callback) => _onUnpin = callback;
    public void OnMove(Action<string, int> callback) => _onMove = callback;

    /// <summary>Keeps the (single) column filling the pane - the same fix as the folder tree's own
    /// FitColumnToWidth, for the same reason (see its doc comment).</summary>
    public void FitColumnToWidth(nfloat width) => _column.Width = (nfloat)Math.Max(0, width - 16);

    /// <summary>Re-reads labels/tooltips from <see cref="PinnedFolders"/> and reloads every row. Call after any
    /// pin/unpin/rename/move.</summary>
    public void Rebuild()
    {
        _labels = _pins.Labels();
        View.ReloadData();
    }

    /// <summary>Selects (without opening) the pin for the folder on screen, matching Windows' HighlightCurrentPin -
    /// guarded so the selection-change handler below doesn't treat this as a click.</summary>
    public void HighlightCurrent(string? currentFolder)
    {
        _suppressSelection = true;
        try
        {
            int index = _pins.IndexOf(currentFolder);
            if (index >= 0) View.SelectRow(index, byExtendingSelection: false);
            else View.DeselectAll(null);
        }
        finally { _suppressSelection = false; }
    }

    private string? SelectedPath()
    {
        nint row = View.SelectedRow;
        return row >= 0 && row < _pins.Count ? _pins.Paths[(int)row] : null;
    }

    private sealed class DataSource : NSTableViewDataSource
    {
        private readonly PinListController _owner;
        public DataSource(PinListController owner) => _owner = owner;
        public override nint GetRowCount(NSTableView tableView) => _owner._pins.Count;
    }

    private sealed class Delegate : NSTableViewDelegate
    {
        private readonly PinListController _owner;
        public Delegate(PinListController owner) => _owner = owner;

        // Matches the tree's own root-level text start (FolderTreeController's NSOutlineView reserves this much
        // for the disclosure-triangle column even at the root level, measured via RectForRow/GetView - a plain
        // NSTableView like this one has no such built-in reservation, so it has to be added by hand).
        private const double LeftInset = 26;

        // Centered within the left margin reserved for text alignment (LeftInset) - the Mac equivalent of
        // Windows' pin glyph (a Segoe Fluent/MDL2 icon character) ahead of each row's label.
        private static readonly NSImage? PinIcon = NSImage.GetSystemSymbol("pin.fill", null);
        private const double IconSize = 12;

        public override NSView GetViewForItem(NSTableView tableView, NSTableColumn tableColumn, nint row)
        {
            const string identifier = "PinCell";
            var container = tableView.MakeView(identifier, this) as NSView;
            NSTextField field;
            NSImageView icon;
            if (container == null)
            {
                field = new NSTextField
                {
                    Bordered = false,
                    Editable = false,
                    DrawsBackground = false,
                    LineBreakMode = NSLineBreakMode.TruncatingTail,
                    Font = NSFont.SystemFontOfSize(12)!,
                    AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
                };
                // A template image (the default for an SF Symbol) is tinted automatically for the row's own
                // selected/unselected state, matching the label text's own color change on selection.
                icon = new NSImageView { Image = PinIcon, ImageScaling = NSImageScale.ProportionallyUpOrDown };
                container = new NSView
                {
                    Identifier = identifier,
                    AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
                };
                container.AddSubview(icon);
                container.AddSubview(field);
            }
            else
            {
                field = container.Subviews.OfType<NSTextField>().First();
                icon = container.Subviews.OfType<NSImageView>().First();
            }
            // A freshly-created container starts at CGRect.Empty (new NSView() with no frame) - giving it the
            // real row size here, rather than leaving NSTableView to resize it later from a zero-sized starting
            // point, matters because the *field*'s own WidthSizable|HeightSizable autoresizing math is computed
            // relative to its container's size at the time: starting from a 0-sized container with the field
            // already positioned at x=26 produced a negative "right margin" strut, and resizing the container up
            // to its real size from there blew the field's frame out to something like {26,0,414,40} - positioned
            // right, but far too large, which looked like gone/blank text since the row rect clips strictly to
            // its own bounds (20px tall) while the oversized field drew mostly outside that clip.
            container.Frame = new CGRect(0, 0, tableColumn.Width, RowHeight);
            icon.Frame = new CGRect((LeftInset - IconSize) / 2, (RowHeight - IconSize) / 2, IconSize, IconSize);
            // tableColumn.Width (not container.Frame.Width) since a reused container's frame still reflects
            // whatever row it was displaying before NSTableView repositions it for this one.
            field.Frame = new CGRect(LeftInset, 0, Math.Max(0, tableColumn.Width - LeftInset), RowHeight);
            field.StringValue = row >= 0 && row < _owner._labels.Count ? _owner._labels[(int)row] : "";
            field.ToolTip = row >= 0 && row < _owner._pins.Count ? _owner._pins.ToolTip((int)row, "⌘") : null;
            return container;
        }

        public override void SelectionDidChange(NSNotification notification)
        {
            if (_owner._suppressSelection) return;
            // A right-click landing on a row outside the current selection moves the selection there before the
            // context menu opens (AppKit's own default row-click handling) - that must not also open the pin,
            // matching Windows' PreviewMouseRightButtonDown interception of the same case.
            if (NSApplication.SharedApplication.CurrentEvent?.Type == NSEventType.RightMouseDown) return;
            if (_owner.SelectedPath() is { } path) _owner._onOpen?.Invoke(path);
        }
    }

    /// <summary>Sets up the context menu for whichever row was right-clicked (AppKit sets ClickedRow itself before
    /// this runs) - null, and every item disabled, for a right-click on empty space below the last pin.</summary>
    private sealed class ContextMenuDelegate : NSMenuDelegate
    {
        private readonly PinListController _owner;
        public ContextMenuDelegate(PinListController owner) => _owner = owner;

        public override void MenuWillOpen(NSMenu menu)
        {
            nint row = _owner.View.ClickedRow;
            _owner._contextPath = row >= 0 && row < _owner._pins.Count ? _owner._pins.Paths[(int)row] : null;
            bool has = _owner._contextPath != null;
            _owner._renameItem.Enabled = has;
            _owner._unpinItem.Enabled = has;
            _owner._moveUpItem.Enabled = has && _owner._pins.CanMove(_owner._contextPath!, -1);
            _owner._moveDownItem.Enabled = has && _owner._pins.CanMove(_owner._contextPath!, 1);
        }
    }

    /// <summary>F2 renames the highlighted pin - the Mac equivalent of Windows' PinList.PreviewKeyDown, and the
    /// same "ignore other modifiers" guard as MainWindowController's plain-Return monitor.</summary>
    private sealed class PinTableView : NSTableView
    {
        private const ushort KeyF2 = 120;
        private const NSEventModifierMask RelevantMods = NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ControlKeyMask
            | NSEventModifierMask.AlternateKeyMask | NSEventModifierMask.ShiftKeyMask;

        public Action? F2Pressed;

        public override void KeyDown(NSEvent theEvent)
        {
            if (theEvent.KeyCode == KeyF2 && (theEvent.ModifierFlags & RelevantMods) == 0 && SelectedRow >= 0)
                F2Pressed?.Invoke();
            else
                base.KeyDown(theEvent);
        }
    }
}
