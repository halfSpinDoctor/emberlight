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
    private readonly HashSet<string> _childLoadsInFlight = new(PathUtil.Comparer);
    private NSTimer? _drivePoll;
    private Action<string>? _onFolderSelected;
    private bool _suppressSelectionCallback;

    public FolderTreeController()
    {
        View = new NSOutlineView
        {
            HeaderView = null,
            SelectionHighlightStyle = NSTableViewSelectionHighlightStyle.SourceList,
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
    }

    /// <summary>Called with the chosen folder's path whenever the user picks a different row.</summary>
    public void OnFolderSelected(Action<string> callback) => _onFolderSelected = callback;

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

        var driveRootsInTree = _roots.Where(r => !FolderTreeRoots.IsShortcut(r.Label)).Select(r => r.Path);
        var update = FolderTreeRoots.CompareDrives(driveRootsInTree, Enumerable.Empty<string>(), present);

        foreach (string gone in update.Removed)
            if (_rootByPath.Remove(gone, out var node))
                _roots.Remove(node);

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

    private async Task LoadChildrenAsync(FolderNode node)
    {
        if (node.ChildrenLoaded || !_childLoadsInFlight.Add(node.Path)) return;
        try
        {
            var dirs = await Task.Run(() => FolderNavigator.GetSubfolders(node.Path));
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
        var dirs = await Task.Run(() => FolderNavigator.GetSubfolders(node.Path));
        var shown = node.Children.Select(c => c.Path).ToList();
        var update = TreeChildren.Compare(shown, dirs);
        if (update.IsEmpty) return;

        foreach (string removedPath in update.Removed)
            node.Children.RemoveAll(c => PathUtil.SamePath(c.Path, removedPath));
        foreach (var (index, path) in update.Inserted)
            node.Children.Insert(Math.Min(index, node.Children.Count), new FolderNode(path, System.IO.Path.GetFileName(path), node));
        ReloadItem(node);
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

        public override NSView GetView(NSOutlineView outlineView, NSTableColumn tableColumn, NSObject item)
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
}
