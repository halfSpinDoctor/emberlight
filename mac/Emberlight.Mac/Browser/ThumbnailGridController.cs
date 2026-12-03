using CoreFoundation;
using System.Runtime.InteropServices;
using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The thumbnail grid. <see cref="NSCollectionView"/> already virtualizes and recycles cells, so unlike Windows'
/// VirtualizingGridPanel there's no custom panel here - just a uniform-size flow layout sized by
/// <see cref="ThumbnailGridMath"/>, and <see cref="ThumbnailScheduler{TItem,TImage}"/> driven from the
/// will-display/did-end-displaying delegate callbacks instead of polling scroll position.
/// </summary>
internal sealed class ThumbnailGridController
{
    private const string ItemIdentifier = "ThumbnailCell";

    public NSCollectionView View { get; }

    /// <summary>The right-click menu for a thumbnail (null for none). It only appears over a thumbnail: right-clicking
    /// an unselected one selects just it first, inside a selection the selection is kept (as in Finder and on Windows).</summary>
    public NSMenu? ContextMenu
    {
        get => View.Menu;
        set => View.Menu = value;
    }
    public IList<ThumbnailItem> Items { get; } = new List<ThumbnailItem>();

    /// <summary>Group by Folder: gives the marker label for the item at an index (the subfolder's name on the first
    /// image of each group), or null for none. Null while grouping is off. It is read each time a cell is configured,
    /// so reload the grid after changing what it reads.</summary>
    public Func<int, string?>? GroupLabeler { get; set; }

    private readonly NSCollectionViewFlowLayout _layout;
    private readonly ThumbnailScheduler<ThumbnailItem, LoadedImage> _loader;
    private readonly AppSettings _settings;
    private readonly Delegate _delegate;
    private Action? _onSelectionChanged;
    private Action? _onDoubleClicked;

    public ThumbnailGridController(AppSettings settings)
    {
        _settings = settings;

        _layout = new NSCollectionViewFlowLayout
        {
            MinimumInteritemSpacing = 0,
            MinimumLineSpacing = 0,
            SectionInset = new NSEdgeInsets((NFloat)ThumbnailGridMath.CellMargin, (NFloat)ThumbnailGridMath.CellMargin,
                (NFloat)ThumbnailGridMath.CellMargin, (NFloat)ThumbnailGridMath.CellMargin),
        };
        UpdateItemSize();

        View = new ThumbnailCollectionView
        {
            CollectionViewLayout = _layout,
            Selectable = true,
            AllowsMultipleSelection = true,
            // Without this the document view doesn't track the clip view's width as the pane resizes, so the
            // flow layout never re-wraps columns (see the same fix on FolderTreeController's NSOutlineView).
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        View.RegisterClassForItem(typeof(ThumbnailCollectionItem), ItemIdentifier);
        View.DataSource = new DataSource(this);
        _delegate = new Delegate(this);
        View.Delegate = _delegate;

        _loader = new ThumbnailScheduler<ThumbnailItem, LoadedImage>(
            decode: (path, size) => ThumbnailDecoder.LoadThumbnail(path, size),
            isCurrent: (path, image) => image.Info.MatchesFile(path),
            show: Show,
            post: action => DispatchQueue.MainQueue.DispatchAsync(action),
            decodeSize: CurrentDecodeSize(),
            workerCount: ThumbnailScheduler<ThumbnailItem, LoadedImage>.DefaultWorkerCount);
    }

    public void OnSelectionChanged(Action callback)
    {
        _onSelectionChanged = callback;
        ((ThumbnailCollectionView)View).SelectionChangedByRightClick = callback;
    }

    /// <summary>Double-clicking a thumbnail (its first click already selects it, same as Finder, collapsing
    /// any larger existing selection first) - the Mac equivalent of Windows' OnThumbDoubleClick.</summary>
    public void OnDoubleClicked(Action callback) => _onDoubleClicked = callback;

    public IEnumerable<ThumbnailItem> SelectedItems()
        => View.SelectionIndexPaths.Cast<NSIndexPath>().Select(p => Items[(int)p.Item]);

    /// <summary>Re-selects items after a rescan reconciled the list - a watcher/subfolders-toggle rescan
    /// reuses existing ThumbnailItem instances for paths that survive, but the collection view's own selection
    /// is keyed by index path, which can shift under a reconcile, so it has to be restored explicitly.</summary>
    public void Select(IEnumerable<ThumbnailItem> items)
    {
        var indexPaths = items.Select(item => Items.IndexOf(item)).Where(i => i >= 0)
            .Select(i => (NSObject)NSIndexPath.FromItemSection(i, 0)).ToArray();
        View.SelectionIndexPaths = new NSSet(indexPaths);
    }

    /// <summary>Scrolls an item into view (e.g. the slide a slideshow was showing when it closed).</summary>
    public void ScrollIntoView(ThumbnailItem item)
    {
        int index = Items.IndexOf(item);
        if (index < 0) return;
        var indexPaths = new NSSet<NSIndexPath>(NSIndexPath.FromItemSection(index, 0));
        View.ScrollToItems(indexPaths, NSCollectionViewScrollPosition.CenteredVertically);
    }

    /// <summary>Replaces every item in one step - the Mac equivalent of a single Reset notification.</summary>
    public void ReplaceAll(IEnumerable<ThumbnailItem> items)
    {
        _loader.Reset();
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        View.ReloadData();
        _delegate.ResetRangeAnchor();   // indices just changed completely; a stale anchor could range nowhere sensible
    }

    /// <summary>Call when the cell-width preference changes; re-buckets the decode size and, if the bucket actually
    /// changed, forces every thumbnail to be decoded again (matches Windows' OnViewSettingsChanged).</summary>
    public void CellWidthChanged()
    {
        UpdateItemSize();
        if (_loader.Configure(CurrentDecodeSize()))
            foreach (var item in Items) item.ResetThumbnail();
        View.ReloadData();
    }

    private string? LabelFor(int index) => GroupLabeler?.Invoke(index);

    public void ShowFilenamesChanged()
    {
        // Cell height depends on whether a caption is shown (ThumbnailGridMath.CellHeight) - not just the
        // image, so this needs the same item-size recompute as a cell-width change.
        UpdateItemSize();
        View.ReloadData();
    }

    public void Invalidate(string path) => _loader.Invalidate(path);

    private int CurrentDecodeSize() => DecodePolicy.ThumbnailDecodeSize(_settings.ThumbCellWidth, 1.0);

    private void UpdateItemSize()
    {
        double width = ThumbnailGridMath.ClampCellWidth(_settings.ThumbCellWidth);
        double height = ThumbnailGridMath.CellHeight(width, _settings.ShowFilenames);
        _layout.ItemSize = new CGSize(width, height);
    }

    private void Show(ThumbnailItem item, LoadedImage? image)
    {
        item.SetLoaded(image);
        int index = Items.IndexOf(item);
        if (index < 0) return;
        var indexPath = NSIndexPath.FromItemSection(index, 0);
        if (View.GetItem(indexPath) is ThumbnailCollectionItem cell) cell.Configure(item, _settings.ShowFilenames, LabelFor(index));
    }

    // A cache hit inside Request() calls Show() synchronously, before WillDisplayItem below returns - at that
    // exact point in the display cycle, View.GetItem(indexPath) can't reliably find the cell AppKit is in the
    // middle of installing (confirmed by testing: thumbnails went blank on every resize, since
    // CellWidthChanged/ShowFilenamesChanged's ReloadData() tears down and recreates every visible cell, each
    // one hitting this exact path). Configuring the cell we were actually handed, directly and unconditionally
    // after requesting, sidesteps that lookup for the synchronous case; Show() below still has to fall back to
    // the indirect lookup for a genuinely async decode delivered after this cell may have scrolled away.
    private void PrepareForDisplay(ThumbnailCollectionItem cell, NSIndexPath indexPath)
    {
        int index = (int)indexPath.Item;
        if (index < 0 || index >= Items.Count) return;
        var item = Items[index];
        _loader.Request(item);
        cell.DoubleClicked = _onDoubleClicked;
        cell.Configure(item, _settings.ShowFilenames, LabelFor(index));
    }

    private void ReleaseThumbnail(NSIndexPath indexPath)
    {
        int index = (int)indexPath.Item;
        if (index >= 0 && index < Items.Count) Items[index].ResetThumbnail();
    }

    /// <summary>NSCollectionView doesn't select on a right-click and shows its menu anywhere, so this decides per click:
    /// no menu over empty space, and an unselected thumbnail is selected (alone) before its menu opens.</summary>
    private sealed class ThumbnailCollectionView : NSCollectionView
    {
        public Action? SelectionChangedByRightClick;

        public override NSMenu? MenuForEvent(NSEvent theEvent)
        {
            var point = ConvertPointFromView(theEvent.LocationInWindow, null);
            if (GetIndexPath(point) is not { } indexPath) return null;
            if (!SelectionIndexPaths.Contains(indexPath))
            {
                SelectionIndexPaths = new NSSet(indexPath);
                SelectionChangedByRightClick?.Invoke();
            }
            return base.MenuForEvent(theEvent);
        }
    }

    private sealed class DataSource : NSCollectionViewDataSource
    {
        private readonly ThumbnailGridController _owner;
        public DataSource(ThumbnailGridController owner) => _owner = owner;

        // The SDK's replacement, GetNumberOfItems, is not virtual, so overriding the obsolete (same selector) one is the
        // only way to supply the count.
#pragma warning disable CS0672
        public override nint GetNumberofItems(NSCollectionView collectionView, nint section) => _owner.Items.Count;
#pragma warning restore CS0672

        public override NSCollectionViewItem GetItem(NSCollectionView collectionView, NSIndexPath indexPath)
        {
            var cell = (ThumbnailCollectionItem)collectionView.MakeItem(ItemIdentifier, indexPath);
            cell.DoubleClicked = _owner._onDoubleClicked;
            int index = (int)indexPath.Item;
            cell.Configure(_owner.Items[index], _owner._settings.ShowFilenames, _owner.LabelFor(index));
            return cell;
        }
    }

    private sealed class Delegate : NSCollectionViewDelegateFlowLayout
    {
        private readonly ThumbnailGridController _owner;
        private int? _rangeAnchor;
        public Delegate(ThumbnailGridController owner) => _owner = owner;

        public void ResetRangeAnchor() => _rangeAnchor = null;

        /// <summary>
        /// NSCollectionView, unlike NSTableView, doesn't implement shift-click range selection on its own -
        /// confirmed by logging an actual shift-click: it proposed only the single newly-clicked item added to
        /// the existing selection, identical to what a plain Cmd-click proposes. This is the documented way to
        /// add it: return a different index-path set than what was proposed, expanding a shift-click into the
        /// full range from the last plain/Cmd click (_rangeAnchor) to the newly-clicked item.
        /// </summary>
        public override NSSet ShouldSelectItems(NSCollectionView collectionView, NSSet proposedIndexPaths)
        {
            bool shift = (NSApplication.SharedApplication.CurrentEvent?.ModifierFlags ?? 0)
                .HasFlag(NSEventModifierMask.ShiftKeyMask);
            var proposed = proposedIndexPaths.Cast<NSIndexPath>().Select(p => (int)p.Item).ToHashSet();
            var current = collectionView.SelectionIndexPaths.Cast<NSIndexPath>().Select(p => (int)p.Item).ToHashSet();
            var added = proposed.Except(current).ToList();

            if (shift && _rangeAnchor is { } anchor && added.Count == 1)
            {
                int lo = Math.Min(anchor, added[0]), hi = Math.Max(anchor, added[0]);
                var range = Enumerable.Range(lo, hi - lo + 1).Select(i => (NSObject)NSIndexPath.FromItemSection(i, 0));
                return new NSSet(range.ToArray());
            }

            // A plain or Cmd-click becomes the anchor the next shift-click ranges from; a shift-click itself
            // (whether or not it took the branch above) leaves the anchor where it was, so repeated shift-clicks
            // keep extending/shrinking the same range instead of re-anchoring from wherever was clicked last.
            if (!shift && added.Count > 0) _rangeAnchor = added[^1];
            return proposedIndexPaths;
        }

        public override void ItemsSelected(NSCollectionView collectionView, NSSet indexPaths)
            => _owner._onSelectionChanged?.Invoke();

        public override void ItemsDeselected(NSCollectionView collectionView, NSSet indexPaths)
            => _owner._onSelectionChanged?.Invoke();

        public override void WillDisplayItem(NSCollectionView collectionView, NSCollectionViewItem item, NSIndexPath indexPath)
            => _owner.PrepareForDisplay((ThumbnailCollectionItem)item, indexPath);

        public override void DisplayingItemEnded(NSCollectionView collectionView, NSCollectionViewItem item, NSIndexPath indexPath)
            => _owner.ReleaseThumbnail(indexPath);
    }
}
