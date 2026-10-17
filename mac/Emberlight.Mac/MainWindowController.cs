using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The browser window: folder tree | thumbnail grid | info panel above a status bar. Sorting and the folder watcher
/// (in-place rescans) are still the rest of Phase 2. Size and position are handed to AppKit's own frame-autosave
/// mechanism, so after the first launch macOS remembers both without any help from <see cref="AppSettings"/>.
/// </summary>
internal sealed class MainWindowController : NSWindowController
{
    private const string AutosaveName = "MainWindow";
    private const double StatusBarHeight = 36;

    private readonly AppSettings _settings;
    private readonly FolderTreeController _tree;
    private readonly ThumbnailGridController _grid;
    private readonly StatusBarController _statusBar;
    private readonly InfoPanelController _infoPanel;
    private readonly DirectoryScanner _scanner;
    private readonly FileListing<ThumbnailItem> _listing;

    private string? _currentFolder;
    private CancellationTokenSource? _scanCts;

    public MainWindowController(AppSettings settings)
        : this(settings, new FolderTreeController(), new ThumbnailGridController(settings),
            new StatusBarController(new CGRect(0, 0, settings.MainWindowWidth, StatusBarHeight), settings),
            new InfoPanelController(new CGRect(0, 0, settings.InfoPanelWidth, settings.MainWindowHeight - StatusBarHeight)))
    {
    }

    private MainWindowController(AppSettings settings, FolderTreeController tree, ThumbnailGridController grid,
        StatusBarController statusBar, InfoPanelController infoPanel)
        : base(CreateWindow(settings, tree, grid, statusBar, infoPanel))
    {
        _settings = settings;
        _tree = tree;
        _grid = grid;
        _statusBar = statusBar;
        _infoPanel = infoPanel;
        _scanner = new DirectoryScanner(new ImageFileTypes());
        _listing = new FileListing<ThumbnailItem>(_grid.Items, path => new ThumbnailItem(path), i => i.Path,
            settings.SortOrder, _grid.ReplaceAll);

        WindowFrameAutosaveName = AutosaveName;

        _tree.OnFolderSelected(path => _ = NavigateAsync(path));
        _grid.OnSelectionChanged(() =>
        {
            UpdateStatus();
            UpdateInfoPanel();
        });
        _statusBar.OnSubfoldersToggled(on =>
        {
            _settings.IncludeSubfolders = on;
            if (_currentFolder != null) _ = NavigateAsync(_currentFolder);
        });
        _statusBar.OnSizeChanged(width =>
        {
            _settings.ThumbCellWidth = ThumbnailGridMath.ClampCellWidth(width);
            _grid.CellWidthChanged();
        });
    }

    public void ShowWindow()
    {
        Window!.MakeKeyAndOrderFront(null);
        UpdateStatus();
        UpdateInfoPanel();
        _ = _tree.LoadRootsAsync();
    }

    private async Task NavigateAsync(string path)
    {
        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        _currentFolder = path;
        _listing.ResetMetadata();
        Window!.Title = DisplayText.BrowserTitle(path);
        _listing.Clear();
        _statusBar.BeginBusy(DisplayText.ScanStarted);

        var progress = new Progress<int>(n =>
        {
            if (!cts.IsCancellationRequested) _statusBar.SetBusyMessage(DisplayText.Scanning(n));
        });

        List<string> files;
        try
        {
            files = await Task.Run(() => _scanner.Scan(path, _settings.IncludeSubfolders, cts.Token, progress));
            if (cts.IsCancellationRequested) return;
            if (_listing.Order.NeedsFileInspection)
                _statusBar.SetBusyMessage(DisplayText.Sorting(files.Count, _listing.Order));
            await Task.Run(() => files.Sort(_listing.Comparer));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested) return;

        _listing.Populate(files);
        _statusBar.EndBusy();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var selected = _grid.SelectedItems().ToList();
        string? name = selected.Count == 1 ? System.IO.Path.GetFileName(selected[0].Path) : null;
        var info = selected.Count == 1 ? selected[0].Loaded?.Info : null;
        _statusBar.SetStatusText(DisplayText.BrowserStatus(_grid.Items.Count, selected.Count, name, info));
    }

    private void UpdateInfoPanel()
    {
        var selected = _grid.SelectedItems().ToList();
        if (selected.Count == 1)
        {
            string path = selected[0].Path;
            (int Width, int Height)? size = ThumbnailDecoder.TryReadSize(path, out int w, out int h) ? (w, h) : null;
            _infoPanel.Show(DisplayText.InfoPanelHeader(1, System.IO.Path.GetFileName(path)),
                DisplayText.InfoPanelBody(path, size, _settings.InfoPanelMoreExif));
        }
        else
        {
            _infoPanel.Show(DisplayText.InfoPanelHeader(selected.Count, null), "");
        }
    }

    private static NSWindow CreateWindow(AppSettings settings, FolderTreeController tree, ThumbnailGridController grid,
        StatusBarController statusBar, InfoPanelController infoPanel)
    {
        var contentRect = new CGRect(0, 0, settings.MainWindowWidth, settings.MainWindowHeight);
        var window = new NSWindow(contentRect,
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable,
            NSBackingStore.Buffered, false)
        {
            Title = "Emberlight",
            ContentView = BuildContent(contentRect, settings, tree, grid, statusBar, infoPanel),
        };
        return window;
    }

    private static NSView BuildContent(CGRect contentRect, AppSettings settings, FolderTreeController tree,
        ThumbnailGridController grid, StatusBarController statusBar, InfoPanelController infoPanel)
    {
        var root = new NSView(contentRect);

        double splitHeight = contentRect.Height - StatusBarHeight;
        var split = new NSSplitView(new CGRect(0, StatusBarHeight, contentRect.Width, splitHeight))
        {
            IsVertical = true,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };

        double treeWidth = settings.FolderTreeWidth;
        double infoWidth = settings.InfoPanelWidth;
        double gridWidth = Math.Max(100, contentRect.Width - treeWidth - infoWidth);

        var treeScroll = Scrollable(tree.View, new CGRect(0, 0, treeWidth, splitHeight));
        treeScroll.ContentView.PostsFrameChangedNotifications = true;
        NSNotificationCenter.DefaultCenter.AddObserver(NSView.FrameChangedNotification,
            _ => tree.FitColumnToWidth(treeScroll.ContentView.Bounds.Width), treeScroll.ContentView);
        tree.FitColumnToWidth(treeScroll.ContentView.Bounds.Width);
        split.AddSubview(treeScroll);
        split.AddSubview(Scrollable(grid.View, new CGRect(0, 0, gridWidth, splitHeight)));
        infoPanel.View.AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable;
        split.AddSubview(infoPanel.View);

        statusBar.View.AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.MaxYMargin;

        root.AddSubview(split);
        root.AddSubview(statusBar.View);
        return root;
    }

    private static NSScrollView Scrollable(NSView documentView, CGRect frame)
    {
        var scroll = new NSScrollView(frame)
        {
            HasVerticalScroller = true,
            HasHorizontalScroller = false,
            AutohidesScrollers = true,
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        // Width-only autoresizing, not Auto Layout: NSOutlineView/NSCollectionView size their own frame
        // natively from row/item count (like NSTableView always has, predating Auto Layout), and don't
        // reliably report a usable intrinsic *height* to Auto Layout - pinning them via constraints with no
        // explicit height left the clip view's scrollable range stuck at zero (wheel/scrollbar did nothing,
        // even though the view visually grew). Width still needs to track the pane, so WidthSizable stays;
        // HeightSizable must NOT be set, or it would force-match the clip view's height and the view could
        // never be taller than the viewport, i.e. never scrollable.
        documentView.AutoresizingMask = NSViewResizingMask.WidthSizable;
        scroll.DocumentView = documentView;
        return scroll;
    }
}
