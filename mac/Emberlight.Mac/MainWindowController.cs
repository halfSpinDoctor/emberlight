using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// The browser window: folder tree | thumbnail grid | info panel (still a placeholder) above a status bar (still a
/// placeholder - both arrive with the rest of Phase 2). Size and position are handed to AppKit's own frame-autosave
/// mechanism, so after the first launch macOS remembers both without any help from <see cref="AppSettings"/>.
/// </summary>
internal sealed class MainWindowController : NSWindowController
{
    private const string AutosaveName = "MainWindow";
    private const double StatusBarHeight = 36;

    private readonly AppSettings _settings;
    private readonly FolderTreeController _tree;
    private readonly ThumbnailGridController _grid;
    private readonly DirectoryScanner _scanner;
    private readonly FileListing<ThumbnailItem> _listing;

    private string? _currentFolder;
    private CancellationTokenSource? _scanCts;

    public MainWindowController(AppSettings settings) : this(settings, new FolderTreeController(), new ThumbnailGridController(settings))
    {
    }

    private MainWindowController(AppSettings settings, FolderTreeController tree, ThumbnailGridController grid)
        : base(CreateWindow(settings, tree, grid))
    {
        _settings = settings;
        _tree = tree;
        _grid = grid;
        _scanner = new DirectoryScanner(new ImageFileTypes());
        _listing = new FileListing<ThumbnailItem>(_grid.Items, path => new ThumbnailItem(path), i => i.Path,
            settings.SortOrder, _grid.ReplaceAll);

        WindowFrameAutosaveName = AutosaveName;

        _tree.OnFolderSelected(path => _ = NavigateAsync(path));
    }

    public void ShowWindow()
    {
        Window!.MakeKeyAndOrderFront(null);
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

        List<string> files;
        try
        {
            files = await Task.Run(() => _scanner.Scan(path, _settings.IncludeSubfolders, cts.Token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested) return;
        files.Sort(_listing.Comparer);
        if (cts.IsCancellationRequested) return;
        _listing.Populate(files);
    }

    private static NSWindow CreateWindow(AppSettings settings, FolderTreeController tree, ThumbnailGridController grid)
    {
        var contentRect = new CGRect(0, 0, settings.MainWindowWidth, settings.MainWindowHeight);
        var window = new NSWindow(contentRect,
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable,
            NSBackingStore.Buffered, false)
        {
            Title = "Emberlight",
            ContentView = BuildContent(contentRect, settings, tree, grid),
        };
        return window;
    }

    private static NSView BuildContent(CGRect contentRect, AppSettings settings, FolderTreeController tree, ThumbnailGridController grid)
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
        split.AddSubview(PlaceholderPane("Info", new CGRect(0, 0, infoWidth, splitHeight)));

        var status = PlaceholderPane("Status bar", new CGRect(0, 0, contentRect.Width, StatusBarHeight));
        status.AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.MaxYMargin;

        root.AddSubview(split);
        root.AddSubview(status);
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
        scroll.DocumentView = documentView;

        // Autoresizing masks on the document view are unreliable for keeping it in sync with the clip view's
        // width as the pane resizes; pin it explicitly instead (height is left to the view's own intrinsic
        // content size, so it can still be taller than the viewport and scroll).
        documentView.TranslatesAutoresizingMaskIntoConstraints = false;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            documentView.LeadingAnchor.ConstraintEqualTo(scroll.ContentView.LeadingAnchor),
            documentView.TrailingAnchor.ConstraintEqualTo(scroll.ContentView.TrailingAnchor),
            documentView.TopAnchor.ConstraintEqualTo(scroll.ContentView.TopAnchor),
        });
        return scroll;
    }

    private static NSBox PlaceholderPane(string label, CGRect frame) => new(frame)
    {
        Title = label,
        TitlePosition = NSTitlePosition.AtTop,
        BoxType = NSBoxType.NSBoxPrimary,
        AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
    };
}
