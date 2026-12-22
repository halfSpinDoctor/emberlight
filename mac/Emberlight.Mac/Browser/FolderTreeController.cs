using System.Runtime.InteropServices;
using CoreFoundation;
using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The folder tree: shortcuts and drives at the top, lazily-loaded subfolders below. AppKit code only - the actual
/// decisions (what the roots are, how a folder's children diff against what's shown, when a drive should be
/// added/removed) come from Core (<see cref="FolderTreeRoots"/>, <see cref="TreeChildren"/>).
/// </summary>
internal sealed class FolderTreeController
{
    public NSOutlineView View { get; }

    private readonly NSTableColumn _column;
    private readonly List<FolderNode> _roots = new();
    private readonly Dictionary<string, FolderNode> _rootByPath = new(PathUtil.Comparer);
    private readonly Dictionary<string, Task> _childLoadsInFlight = new(PathUtil.Comparer);
    private readonly AppSettings _settings;
    private readonly PinnedFolders _pins;
    private readonly NSMenuItem _pinToggleItem;
    private NSTimer? _drivePoll;
    private Action<string>? _onFolderSelected;
    private Action<string>? _onTogglePin;
    private bool _suppressSelectionCallback;
    private int _selectVersion;
    private string? _contextPath;
    private readonly ClickExpandTracker<FolderNode> _clickExpanded = new();   // folders opened by clicking their name

    /// <summary><paramref name="pins"/> is shared with MainWindowController and PinListController - this
    /// controller only reads it, to label its own right-click "Pin Folder"/"Unpin Folder" item. Drive polling
    /// reads <paramref name="settings"/>.IgnoredTreeRootPatterns live, so a future settings UI change takes
    /// effect on the next poll without needing to rebuild the tree.</summary>
    public FolderTreeController(AppSettings settings, PinnedFolders pins)
    {
        _settings = settings;
        _pins = pins;
        View = new ClickOutlineView(this)
        {
            HeaderView = null,
            // Regular, not SourceList: SourceList draws its selection as a rounded "sidebar" pill with built-in
            // vertical padding baked into the highlight itself, independent of RowHeight - at this compact row
            // height that padding reads as a gap above and below the selected row that the unselected rows don't
            // have. Regular draws a plain rectangle that exactly fills the row.
            SelectionHighlightStyle = NSTableViewSelectionHighlightStyle.Regular,
            // The modern replacement for the (deprecated) SelectionHighlightStyle above, left at its own default
            // otherwise - confirmed on the pin list (PinListController, same NSTableView base class) to reserve a
            // fixed top inset independent of RowHeight/IntercellSpacing (RectForRow(0) started at y=10, not y=0).
            // Not visibly wrong here only because the tree always has enough rows to already exceed its viewport;
            // Plain removes that reserved padding so a near-top row isn't silently offset by it regardless.
            Style = NSTableViewStyle.Plain,
            // Without an explicit RowHeight/font, NSOutlineView falls back to its own (noticeably taller) default
            // sizing - the same problem Windows hit and fixed the same way (its default TreeView rows were 31px
            // at 14px text; CLAUDE.md "Gotchas" documents hardcoding 12px/22px there). 20 here is tighter still,
            // per the user's own pixel-by-pixel call after seeing 22 on screen.
            RowHeight = 20,
            // A single column that always fills the pane - without this it keeps NSTableColumn's fixed
            // default width regardless of how wide the pane actually is.
            ColumnAutoresizingStyle = NSTableViewColumnAutoresizingStyle.LastColumnOnly,
            // The document view itself also needs to track the clip view's width as the pane resizes -
            // ColumnAutoresizingStyle alone only reacts once this view's own frame actually changes.
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        _column = new NSTableColumn("folder");
        View.AddColumn(_column);
        View.OutlineTableColumn = _column;
        View.DataSource = new DataSource(this);
        View.Delegate = new Delegate(this);

        // The folder tree's only context menu item, and (with the pin list's own menu) one of only two
        // exceptions to "right-click menus only contain items that are also in the menu bar" - this one works
        // on the folder clicked rather than the folder on screen, so pinning doesn't require opening it first
        // (see root CLAUDE.md's Pinned folders section).
        _pinToggleItem = new NSMenuItem("Pin Folder");
        _pinToggleItem.Activated += (_, _) => { if (_contextPath != null) _onTogglePin?.Invoke(_contextPath); };
        var menu = new NSMenu("Folder") { Delegate = new ContextMenuDelegate(this) };
        menu.AddItem(_pinToggleItem);
        View.Menu = menu;
    }

    /// <summary>Called with the chosen folder's path whenever the user picks a different row.</summary>
    public void OnFolderSelected(Action<string> callback) => _onFolderSelected = callback;

    /// <summary>Called with the right-clicked folder's path when "Pin Folder"/"Unpin Folder" is chosen.</summary>
    public void OnTogglePin(Action<string> callback) => _onTogglePin = callback;

    /// <summary>
    /// Expands the tree down to <paramref name="path"/>, selects it and expands it too, without navigating (the caller does
    /// that itself, e.g. File &gt; Open Folder) - the Mac equivalent of Windows' SelectPathInTreeAsync. Each
    /// level's subfolders are read in the background, so this can take a while on a slow or network drive; it
    /// gives up if another folder gets selected in the meantime.
    /// </summary>
    public async Task SelectPathAsync(string path)
    {
        int version = ++_selectVersion;
        var current = FindStartingPoint(path);
        if (current == null) return;

        while (!PathUtil.SamePath(current.Path, path))
        {
            OpenAsIfClicked(current);
            await LoadChildrenAsync(current);
            if (version != _selectVersion) return;   // the user picked another folder while this one loaded
            var child = current.Children.FirstOrDefault(c => PathUtil.IsSameOrDescendant(path, c.Path));
            if (child == null) break;
            current = child;
        }

        OpenAsIfClicked(current);   // the folder itself too, as a click would

        nint row = View.RowForItem(current);
        if (row < 0) return;
        _suppressSelectionCallback = true;
        try { View.SelectRow(row, byExtendingSelection: false); }
        finally { _suppressSelectionCallback = false; }
        // The rows above it were only just expanded and haven't been laid out, so scrolling now would use
        // stale positions; wait a tick for layout first (mirrors ReloadData's own deferred scroll-bounds fix).
        DispatchQueue.MainQueue.DispatchAsync(() => View.ScrollRowToVisible(row));
    }

    /// <summary>
    /// Opens a folder the way clicking its name does: expands it and closes the folders earlier clicks opened,
    /// except this one's parents (<see cref="ClickExpandTracker{TNode}"/>). Also used for each level when the app
    /// opens a folder itself, so those folders close again when the user clicks elsewhere. Folders opened with the
    /// arrow or the keyboard are never closed this way.
    /// </summary>
    private void OpenAsIfClicked(FolderNode node)
    {
        bool expandable = !node.ChildrenLoaded || node.Children.Count > 0;
        var others = _clickExpanded.Click(node, node.SelfAndAncestors(), expandable && !View.IsItemExpanded(node));
        // Collapsing shifts rows, which mustn't be taken for the user picking another folder.
        bool suppressed = _suppressSelectionCallback;
        _suppressSelectionCallback = true;
        try { foreach (var other in others) View.CollapseItem(other); }
        finally { _suppressSelectionCallback = suppressed; }
        if (expandable) View.ExpandItem(node);                  // reads the children on first expand
        if (others.Count > 0) RefreshScrollBounds();
    }

    /// <summary>The best root to start <see cref="SelectPathAsync"/>'s walk from: the drive whose path is the
    /// longest match for <paramref name="path"/> - never a shortcut, matching Windows' SelectPathInTreeAsync
    /// (always walks from the drive letter, even past a shortcut that's a shorter prefix). Unlike Windows' drive
    /// letters, macOS has a single filesystem root ("/") for every volume, so a mounted drive other than the
    /// startup disk needs its own dedicated tree root found here (e.g. "/Volumes/Backup") rather than walking
    /// down from "/" through "Volumes" as if it were an ordinary subfolder.</summary>
    private FolderNode? FindStartingPoint(string path)
        => _roots.Where(r => !FolderTreeRoots.IsShortcut(r.Label) && PathUtil.IsSameOrDescendant(path, r.Path))
            .OrderByDescending(r => r.Path.Length).FirstOrDefault();

    /// <summary>Keeps the (single) column filling the pane. AppKit's own column-autoresize-on-layout doesn't
    /// reliably fire here, so this is driven explicitly from the enclosing scroll view's clip view - see
    /// MainWindowController.Scrollable, which calls this on every real frame change, including the first one
    /// at window-show time.</summary>
    public void FitColumnToWidth(nfloat width) => _column.Width = (nfloat)Math.Max(0, width - 16);

    // NSOutlineView.ReloadData()/ReloadItem() change the document view's content size, but the enclosing
    // NSScrollView doesn't reliably notice on its own here (same class of issue as the column width) - the
    // scroller stays stuck at whatever range it had, and the wheel/scrollbar do nothing until something else
    // forces a relayout (e.g. a manual resize). Reflecting the clip view explicitly fixes it.
    private void ReloadData()
    {
        View.ReloadData();
        RefreshScrollBounds();
    }

    private void ReloadItem(FolderNode node)
    {
        View.ReloadItem(node, true);
        RefreshScrollBounds();
    }

    private void RefreshScrollBounds()
    {
        // ReloadData()/ReloadItem() don't synchronously resize anything - the outline view's real content
        // size is only known after the next AppKit layout pass, so reflecting immediately has nothing new
        // to pick up. Deferring to the next run-loop tick lets that layout pass happen first.
        DispatchQueue.MainQueue.DispatchAsync(() =>
        {
            if (View.EnclosingScrollView is { } scroll) scroll.ReflectScrolledClipView(scroll.ContentView);
        });
    }

    /// <summary>Builds the top-level shortcuts and drives. Safe to call once, early (e.g. from DidFinishLaunching).</summary>
    public async Task LoadRootsAsync()
    {
        _roots.Clear();
        _rootByPath.Clear();
        _clickExpanded.Clear();
        ReloadData();

        var shortcuts = await Task.Run(() => FolderTreeRoots.Shortcuts());
        foreach (var (path, label) in shortcuts) AddRoot(new FolderNode(path, label, null));
        ReloadData();

        await PollDrivesAsync();
        _drivePoll = NSTimer.CreateRepeatingScheduledTimer(FolderTreeRoots.DrivePollInterval, timer => { _ = PollDrivesAsync(); });
    }

    private void AddRoot(FolderNode node, int? index = null)
    {
        if (index is { } i) _roots.Insert(i, node); else _roots.Add(node);
        _rootByPath[node.Path] = node;
    }

    private async Task PollDrivesAsync()
    {
        var present = await Task.Run(() =>
        {
            try { return DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName).ToList(); }
            catch (IOException) { return new List<string>(); }
        });
        // Hides noise DriveInfo reports as real mounts but that's never useful to browse: hidden Time Machine
        // snapshot volumes, /dev, /System's internal volumes, the Recovery partition. User-editable (AppSettings.
        // IgnoredTreeRootPatterns); MainWindowController seeds the default list on first run.
        present = FolderTreeRoots.FilterIgnored(present, _settings.IgnoredTreeRootPatterns).ToList();

        var driveRootsInTree = _roots.Where(r => !FolderTreeRoots.IsShortcut(r.Label)).Select(r => r.Path);
        var update = FolderTreeRoots.CompareDrives(driveRootsInTree, Enumerable.Empty<string>(), present);

        foreach (string gone in update.Removed)
            if (_rootByPath.Remove(gone, out var node))
            {
                _roots.Remove(node);
                _clickExpanded.Forget(node);
            }

        foreach (string path in update.ToCheck)
        {
            string label = await Task.Run(() => DriveLabel(path));
            int index = FolderTreeRoots.DriveInsertIndex(
                _roots.Where(r => !FolderTreeRoots.IsShortcut(r.Label)).Select(r => r.Path).ToList(), path);
            // Shortcuts occupy the first rows; drives start right after them.
            int shortcutCount = _roots.Count(r => FolderTreeRoots.IsShortcut(r.Label));
            AddRoot(new FolderNode(path, label, null), shortcutCount + index);
        }

        if (update.Removed.Count > 0 || update.ToCheck.Count > 0) ReloadData();
    }

    private static string DriveLabel(string rootPath)
    {
        try
        {
            var drive = new DriveInfo(rootPath);
            return !string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.VolumeLabel : rootPath;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return rootPath;
        }
    }

    /// <summary>Loads a folder's children (once); a second call for the same node while one is already in
    /// flight shares and awaits that same task, rather than returning as if already done - that gap let
    /// SelectPathAsync's own explicit call race View.ExpandItem's delegate-triggered one (ItemDidExpand fires
    /// before ExpandItem even returns), losing the race and moving on with an empty, not-yet-loaded node.</summary>
    private Task LoadChildrenAsync(FolderNode node)
    {
        if (node.ChildrenLoaded) return Task.CompletedTask;
        if (_childLoadsInFlight.TryGetValue(node.Path, out var running)) return running;
        var load = LoadChildrenCoreAsync(node);
        if (!load.IsCompleted) _childLoadsInFlight[node.Path] = load;
        return load;
    }

    private async Task LoadChildrenCoreAsync(FolderNode node)
    {
        try
        {
            bool archives = _settings.Archives;
            var dirs = await Task.Run(() => FolderNavigator.GetSubfolders(node.Path, archives));
            node.Children.Clear();
            foreach (string dir in dirs)
                node.Children.Add(new FolderNode(dir, System.IO.Path.GetFileName(dir), node));
            node.ChildrenLoaded = true;
            ReloadItem(node);
        }
        finally
        {
            _childLoadsInFlight.Remove(node.Path);
        }
    }

    /// <summary>Re-reads an already-loaded folder's children and applies the minimal diff, keeping unchanged
    /// subfolders' tree identity (and so their expand state). Called from the folder watcher.</summary>
    public async Task RefreshChildrenAsync(FolderNode node)
    {
        if (!node.ChildrenLoaded) { await LoadChildrenAsync(node); return; }
        bool archives = _settings.Archives;
        var dirs = await Task.Run(() => FolderNavigator.GetSubfolders(node.Path, archives));
        var shown = node.Children.Select(c => c.Path).ToList();
        var update = TreeChildren.Compare(shown, dirs);
        if (update.IsEmpty) return;

        foreach (string removedPath in update.Removed)
            foreach (var child in node.Children.Where(c => PathUtil.SamePath(c.Path, removedPath)))
                _clickExpanded.Forget(child);
        foreach (string removedPath in update.Removed)
            node.Children.RemoveAll(c => PathUtil.SamePath(c.Path, removedPath));
        foreach (var (index, path) in update.Inserted)
            node.Children.Insert(Math.Min(index, node.Children.Count), new FolderNode(path, System.IO.Path.GetFileName(path), node));
        ReloadItem(node);
    }

    /// <summary>Re-reads every folder whose subfolders have been read (the Archives setting changed, so archives
    /// appear in or leave the tree).</summary>
    public void RefreshAllLoaded()
    {
        var pending = new Stack<FolderNode>(_roots);
        var loaded = new List<FolderNode>();
        while (pending.TryPop(out var node))
        {
            if (!node.ChildrenLoaded) continue;
            loaded.Add(node);
            foreach (var child in node.Children) pending.Push(child);
        }
        foreach (var node in loaded) _ = RefreshChildrenAsync(node);
    }

    /// <summary>Every root-level route down to <paramref name="folder"/> that is already loaded - mirrors Windows'
    /// LoadedNodesFor, for the watcher to refresh. Stops descending at a node whose children aren't loaded yet
    /// (nothing to refresh there; it reads fresh when opened).</summary>
    public IEnumerable<FolderNode> LoadedNodesFor(string folder)
    {
        foreach (var root in _roots)
        {
            if (!PathUtil.IsSameOrDescendant(folder, root.Path)) continue;
            var current = root;
            while (true)
            {
                if (PathUtil.SamePath(current.Path, folder)) { yield return current; break; }
                if (!current.ChildrenLoaded) yield break;
                var next = current.Children.FirstOrDefault(c => PathUtil.IsSameOrDescendant(folder, c.Path));
                if (next == null) yield break;
                current = next;
            }
        }
    }

    private void OnItemExpanded(FolderNode node) => _ = LoadChildrenAsync(node);

    private void OnSelectionChanged()
    {
        if (_suppressSelectionCallback) return;
        nint row = View.SelectedRow;
        if (row < 0) return;
        if (View.ItemAtRow(row) is FolderNode node) _onFolderSelected?.Invoke(node.Path);
    }

    /// <summary>Adds click-to-expand to the outline view; the keyboard and the arrows behave as usual.</summary>
    private sealed class ClickOutlineView : NSOutlineView
    {
        private readonly FolderTreeController _owner;
        public ClickOutlineView(FolderTreeController owner) => _owner = owner;

        public override void MouseDown(NSEvent theEvent)
        {
            var point = ConvertPointFromView(theEvent.LocationInWindow, null);
            nint row = GetRow(point);
            var node = row >= 0 ? ItemAtRow(row) as FolderNode : null;
            bool onArrow = node != null && FrameOfOutlineCellAtRow(row).Contains(point);
            base.MouseDown(theEvent);   // selects the row (or works the arrow); returns once the button is up

            // Acting only now keeps the rows still under the pointer while AppKit is tracking the click.
            const NSEventModifierMask modifiers = NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ControlKeyMask;
            if (node == null || (theEvent.ModifierFlags & modifiers) != 0) return;
            if (onArrow) { _owner._clickExpanded.Forget(node); return; }   // that folder is now under manual control
            if (SelectedRow < 0 || !ReferenceEquals(ItemAtRow(SelectedRow), node)) return;   // dragged off it
            _owner.OpenAsIfClicked(node);
            DispatchQueue.MainQueue.DispatchAsync(() => ScrollRowToVisible(RowForItem(node)));
        }
    }

    private sealed class DataSource : NSOutlineViewDataSource
    {
        private readonly FolderTreeController _owner;
        public DataSource(FolderTreeController owner) => _owner = owner;

        public override nint GetChildrenCount(NSOutlineView outlineView, NSObject? item)
        {
            if (item == null) return _owner._roots.Count;
            var node = (FolderNode)item;
            return node.ChildrenLoaded ? node.Children.Count : 0;
        }

        public override NSObject GetChild(NSOutlineView outlineView, nint childIndex, NSObject? item)
        {
            if (item == null) return _owner._roots[(int)childIndex];
            var node = (FolderNode)item;
            return node.Children[(int)childIndex];
        }

        public override bool ItemExpandable(NSOutlineView outlineView, NSObject item)
        {
            var node = (FolderNode)item;
            return !node.ChildrenLoaded || node.Children.Count > 0;
        }
    }

    private sealed class Delegate : NSOutlineViewDelegate
    {
        private readonly FolderTreeController _owner;
        public Delegate(FolderTreeController owner) => _owner = owner;

        public override NSView GetView(NSOutlineView outlineView, NSTableColumn? tableColumn, NSObject item)
        {
            const string identifier = "FolderCell";
            var node = (FolderNode)item;
            var field = outlineView.MakeView(identifier, this) as NSTextField;
            if (field == null)
            {
                field = new NSTextField
                {
                    Identifier = identifier,
                    Bordered = false,
                    Editable = false,
                    DrawsBackground = false,
                    LineBreakMode = NSLineBreakMode.TruncatingTail,
                    Font = NSFont.SystemFontOfSize(12)!,
                };
            }
            field.StringValue = node.Label;
            return field;
        }

        public override void ItemDidExpand(NSNotification notification)
        {
            if (notification.UserInfo?.ObjectForKey(new NSString("NSObject")) is FolderNode node)
                _owner.OnItemExpanded(node);
        }

        public override void SelectionDidChange(NSNotification notification) => _owner.OnSelectionChanged();
    }

    /// <summary>Sets up "Pin Folder"/"Unpin Folder" for whichever row was right-clicked (AppKit sets ClickedRow
    /// itself before this runs) - null, and the item disabled, for a right-click that landed on no row at all.</summary>
    private sealed class ContextMenuDelegate : NSMenuDelegate
    {
        private readonly FolderTreeController _owner;
        public ContextMenuDelegate(FolderTreeController owner) => _owner = owner;

        public override void MenuWillOpen(NSMenu menu)
        {
            nint row = _owner.View.ClickedRow;
            _owner._contextPath = row >= 0 && _owner.View.ItemAtRow(row) is FolderNode node ? node.Path : null;
            _owner._pinToggleItem.Title = _owner._pins.PinCommandText(_owner._contextPath, "Folder");
            _owner._pinToggleItem.Enabled = _owner._contextPath != null;
        }
    }
}
