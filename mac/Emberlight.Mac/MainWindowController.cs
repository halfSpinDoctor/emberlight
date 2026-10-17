using CoreFoundation;
using Emberlight.Core;
using UniformTypeIdentifiers;

namespace Emberlight.Mac;

/// <summary>
/// The browser window: folder tree | thumbnail grid | info panel above a status bar, with a folder watcher keeping
/// the grid live. Size and position are handed to AppKit's own frame-autosave mechanism, so after the first launch
/// macOS remembers both without any help from <see cref="AppSettings"/>.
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
    private readonly SubfolderScope _subfolders;
    private readonly FolderWatcher _watcher;
    private readonly SlideshowFollow _follow = new();

    /// <summary>Shared with any slideshow this window starts (<see cref="StartSlideshow"/>), and warmed up here
    /// as soon as there's a selection to start one from, so the first few slides are often already decoded by
    /// the time "Start Slideshow" is actually pressed.</summary>
    private readonly SlidePreloadCache _preloadCache = new(SlidePreloadCache.Capacity);

    private readonly Dictionary<SortField, NSMenuItem> _sortMenuItems = new();

    private string? _currentFolder;
    private CancellationTokenSource? _scanCts;
    private SlideshowWindowController? _slideshow;
    private NSObject? _returnKeyMonitor;
    private AliasAwareFolderPanelDelegate? _openPanelDelegate;
    private NSTimer? _followTimer;
    private string? _pendingSelectPath;
    private bool _isLoading;
    private NSMenuItem? _infoPanelMenuItem;
    private int _infoPanelVersion;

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
        // The Mac port's own default is ascending Full Path (the user's preference for this build) rather
        // than Core's Name-ascending default (which matches the original app, for Windows) - only when
        // nothing's been customized yet, so picking any order later (even Name again) is remembered from
        // then on, the same way Core's own "untouched" convention already works.
        var sortOrder = settings.SortOrder == SortOrder.Default
            ? new SortOrder(SortField.FilePath, Descending: false)
            : settings.SortOrder;
        settings.SortOrder = sortOrder;
        _listing = new FileListing<ThumbnailItem>(_grid.Items, path => new ThumbnailItem(path), i => i.Path,
            sortOrder, _grid.ReplaceAll);
        _subfolders = new SubfolderScope(settings);
        _watcher = new FolderWatcher(_scanner.ShouldShowFile);

        WindowFrameAutosaveName = AutosaveName;

        _tree.OnFolderSelected(path => _ = NavigateAsync(path));
        _grid.OnSelectionChanged(() =>
        {
            UpdateStatus();
            UpdateInfoPanel();
            PreloadFromSelection();
        });
        _grid.OnDoubleClicked(StartSlideshow);
        _statusBar.OnSlideshowClicked(StartSlideshow);
        _statusBar.OnSubfoldersToggled(on =>
        {
            _subfolders.Set(on, _currentFolder);
            if (_currentFolder != null) _ = NavigateAsync(_currentFolder, inPlace: true);
        });
        _statusBar.OnRandomToggled(on => _settings.SlideshowRandom = on);

        // FolderWatcher raises events on a thread-pool thread; every handler marshals to the main thread itself
        // (Core deliberately doesn't do this for you - see FolderWatcher's doc comment).
        _watcher.FilesChanged += (changed, deleted) =>
            DispatchQueue.MainQueue.DispatchAsync(() => OnWatcherChanged(changed, deleted));
        _watcher.RootChanged += () => DispatchQueue.MainQueue.DispatchAsync(OnWatcherRootChanged);
        _watcher.RescanNeeded += () => DispatchQueue.MainQueue.DispatchAsync(() =>
        {
            if (_currentFolder != null) _ = NavigateAsync(_currentFolder, inPlace: true);
        });
        _watcher.FoldersChanged += folders => DispatchQueue.MainQueue.DispatchAsync(() => RefreshTreeFolders(folders));
        _statusBar.OnSizeChanged(width =>
        {
            _settings.ThumbCellWidth = ThumbnailGridMath.ClampCellWidth(width);
            _grid.CellWidthChanged();
        });

        // Plain Return starts the slideshow (File menu's key equivalent alone doesn't reach this reliably -
        // NSOutlineView/NSCollectionView, as first responder, apparently claim the key before the menu system's
        // own key-equivalent dispatch sees it). A local monitor intercepts it before AppKit routes it anywhere.
        // The returned token must be kept (here, as a field) or AddLocalMonitorForEventsMatchingMask's handler
        // can be garbage collected almost immediately, silently ending the monitor.
        const ushort keyReturn = 36;
        const NSEventModifierMask relevantMods = NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ControlKeyMask
            | NSEventModifierMask.AlternateKeyMask | NSEventModifierMask.ShiftKeyMask;
        _returnKeyMonitor = NSEvent.AddLocalMonitorForEventsMatchingMask(NSEventMask.KeyDown, evt =>
        {
            if (evt.KeyCode == keyReturn && (evt.ModifierFlags & relevantMods) == 0)
            {
                StartSlideshow();
                return null!;
            }
            return evt;
        });
    }

    public void ShowWindow()
    {
        Window!.MakeKeyAndOrderFront(null);
        UpdateStatus();
        UpdateInfoPanel();
        _ = _tree.LoadRootsAsync();
    }

    /// <summary>The File menu: Open Folder and Start Slideshow. Copy To/Move To/Rename/Trash are deliberately
    /// not planned for this port unless the user asks again (see mac/CLAUDE.md).</summary>
    public NSMenuItem BuildFileMenu()
    {
        var menu = new NSMenu("File");
        var open = new NSMenuItem("Open Folder…") { KeyEquivalent = "o" };
        open.Activated += (_, _) => ShowOpenFolderPanel();
        menu.AddItem(open);
        menu.AddItem(NSMenuItem.SeparatorItem);
        // NSMenuItem.KeyEquivalentModifierMask defaults to Command when not set explicitly, so without this
        // the shortcut would actually be Cmd+Return, not the plain Return Windows uses.
        var start = new NSMenuItem("Start Slideshow") { KeyEquivalent = "\r", KeyEquivalentModifierMask = 0 };
        start.Activated += (_, _) => StartSlideshow();
        menu.AddItem(start);
        return new NSMenuItem("File") { Submenu = menu };
    }

    /// <summary>File > Open Folder (Cmd+O) - matches Windows' OnOpenFolder: a native folder picker, defaulting
    /// to the folder on screen, that opens whatever was chosen.</summary>
    private void ShowOpenFolderPanel()
    {
        var panel = NSOpenPanel.OpenPanel;
        panel.Title = "Choose a folder of images";
        panel.CanChooseDirectories = true;
        // CanChooseFiles=true, not false: with it false the panel excludes every non-directory item from the
        // browsable list outright (confirmed by logging ShouldEnableUrl - a Finder alias, itself a regular file
        // on disk, never appeared as a candidate at all). AllowedContentTypes below does the real filtering
        // instead - restricting what the panel even shows to folders and aliases, by type rather than per-row -
        // so this being true doesn't actually mean "show every file": it means "let AllowedContentTypes decide".
        panel.CanChooseFiles = true;
        // Only folders and alias files are shown at all - the panel's own native type filter, applied while it
        // enumerates rather than per-row, so a folder full of thousands of photos doesn't hang the panel while
        // ShouldEnableUrl below runs on every single one of them.
        panel.AllowedContentTypes = [UTTypes.Folder, UTTypes.AliasFile];
        panel.AllowsMultipleSelection = false;
        panel.ResolvesAliases = true;   // resolves an alias to its target in the *result* once chosen
        if (_currentFolder != null) panel.DirectoryUrl = NSUrl.FromFilename(_currentFolder);

        // Still needed: AllowedContentTypes lets any alias through regardless of its target, so this disables
        // one pointing at a plain file rather than a folder (rare, but AllowedContentTypes alone can't tell).
        _openPanelDelegate = new AliasAwareFolderPanelDelegate();
        panel.Delegate = _openPanelDelegate;

        if (panel.RunModal() == (nint)NSModalResponse.OK && panel.Urls.FirstOrDefault()?.Path is { } path)
            OpenFolder(path);
    }

    /// <summary>Enables a row in the Open Folder panel if it is a folder, or a classic Finder alias (not a
    /// symlink - those already resolve transparently) pointing at one. AllowedContentTypes (see
    /// ShowOpenFolderPanel) already keeps this from running on ordinary files, but it lets any alias through
    /// regardless of its target - the common case, a real folder, is still checked first so an alias pointing
    /// at a plain file is the only thing that ever pays for the resource lookup below.</summary>
    private sealed class AliasAwareFolderPanelDelegate : NSOpenSavePanelDelegate
    {
        public override bool ShouldEnableUrl(NSSavePanel panel, NSUrl url)
        {
            if (url.Path is { } path && Directory.Exists(path)) return true;

            var values = url.GetResourceValues([NSUrl.IsAliasFileKey], out _);
            if (values?.ObjectForKey(NSUrl.IsAliasFileKey) is not NSNumber { BoolValue: true }) return false;
            string? resolvedPath = NSUrl.ResolveAlias(url, NSUrlBookmarkResolutionOptions.WithoutUI, out _)?.Path;
            return resolvedPath != null && Directory.Exists(resolvedPath);
        }
    }

    /// <summary>Navigates the browser to <paramref name="path"/> and brings the tree along (expanding and
    /// selecting it there too) - matches Windows' OpenFolder(path), shared by File > Open Folder and the
    /// browser following a slideshow's folder jumps (<see cref="FlushFolderFollow"/>).</summary>
    private void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        _ = _tree.SelectPathAsync(path);
        _ = NavigateAsync(path);
    }

    /// <summary>All images currently in the grid, starting from the first selected one (or the first image if
    /// nothing's selected), or just the selection when several images are selected - a slideshow iterates the
    /// whole folder listing only when that doesn't apply (StartupTarget.FromSelection, Core). Opens a slideshow
    /// that reports back to this browser: it follows folder jumps (<see cref="OnSlideshowFolderJumped"/>), and
    /// selects the last image shown once it closes (matching Windows' MainWindow.ShowSlideshow).</summary>
    private void StartSlideshow()
    {
        if (_grid.Items.Count == 0 || _slideshow != null) return;
        var target = SlideshowTarget();

        var show = new SlideshowWindowController(_settings, target.Files, target.StartIndex, _settings.SlideshowRandom,
            _scanner, _listing.Order, _settings.IncludeSubfolders, target.Folder, _preloadCache);
        _slideshow = show;
        show.FolderJumped += OnSlideshowFolderJumped;
        show.Closed += () =>
        {
            FlushFolderFollow();   // if the browser hasn't caught up with the last jump yet, do it now
            string? last = show.LastShownPath;
            ThumbnailItem? item = null;
            switch (SlideshowFollow.AfterClose(last, last != null && _listing.TryGet(last, out item), _isLoading))
            {
                case CloseSelection.Select:
                    _grid.Select([item!]);
                    _grid.ScrollIntoView(item!);
                    break;
                case CloseSelection.SelectWhenLoaded:
                    _pendingSelectPath = last;   // the folder is still loading; select the slide when it arrives
                    break;
            }
            _slideshow = null;
            Window!.MakeKeyAndOrderFront(null);
        };
        show.Show();
    }

    /// <summary>What a slideshow would show if started from the grid as it stands now - shared by
    /// <see cref="StartSlideshow"/> and the anticipatory preload below, so the preload always warms up what a
    /// slideshow would actually show first.</summary>
    private StartupTarget SlideshowTarget()
        => StartupTarget.FromSelection(_grid.Items.Select(i => i.Path).ToList(),
            _grid.SelectedItems().Select(i => i.Path).ToList(), _currentFolder);

    /// <summary>Starts decoding what a slideshow would show first if started from the grid as it stands right
    /// now - the browser's own anticipatory use of <see cref="_preloadCache"/>, shared with the slideshow itself
    /// once one actually starts, so the first few slides are often already warmed up by then.</summary>
    private void PreloadFromSelection()
    {
        if (_grid.Items.Count == 0) return;
        var target = SlideshowTarget();
        var frame = NSScreen.MainScreen?.Frame ?? new CGRect(0, 0, 1024, 768);
        int decodeTarget = DecodePolicy.SlideDecodeTarget(_settings.SlideshowActualSize, frame.Width, frame.Height);
        _preloadCache.Preload(target.Files, target.StartIndex, decodeTarget, SlidePreloadCache.Ahead, SlidePreloadCache.Behind);
    }

    /// <summary>The slideshow jumped to another folder (Cmd+Right/Cmd+Left). Bring the browser along quietly in
    /// the background, after a short pause so holding the key down doesn't reload the browser for every folder.</summary>
    private void OnSlideshowFolderJumped(string folder)
    {
        _follow.Jumped(folder);
        _followTimer?.Invalidate();
        _followTimer = NSTimer.CreateScheduledTimer(SlideshowFollow.Delay, _ => FlushFolderFollow());
    }

    private void FlushFolderFollow()
    {
        _followTimer?.Invalidate();
        _followTimer = null;
        if (_follow.TakeFolderToOpen(_currentFolder, Directory.Exists) is not { } path) return;

        // The slideshow just showed this folder (with its subfolders if that option is on), so the browser
        // should too: make it the new root of the "include subfolders" tree rather than switching the option off.
        _subfolders.FollowedSlideshowTo(path);
        OpenFolder(path);
    }

    /// <summary>The View menu: Sort By, Show Filenames, Refresh. Built here (rather than a standalone menu
    /// class) since every command needs this window's own state - the Core decisions (what "select this sort
    /// field" does, the fixed list of sort fields) still live in SortOrder; this is just wiring.</summary>
    public NSMenuItem BuildViewMenu()
    {
        var sortMenu = new NSMenu("Sort By");
        foreach (var (field, label) in SortOrder.Choices)
        {
            var item = new NSMenuItem(label);
            item.Activated += (_, _) => _ = ApplySortAsync(field);
            sortMenu.AddItem(item);
            _sortMenuItems[field] = item;
        }

        var menu = new NSMenu("View");
        menu.AddItem(new NSMenuItem("Sort By") { Submenu = sortMenu });
        menu.AddItem(NSMenuItem.SeparatorItem);

        var showFilenames = new NSMenuItem("Show Filenames")
        {
            State = _settings.ShowFilenames ? NSCellStateValue.On : NSCellStateValue.Off,
        };
        showFilenames.Activated += (_, _) =>
        {
            _settings.ShowFilenames = !_settings.ShowFilenames;
            showFilenames.State = _settings.ShowFilenames ? NSCellStateValue.On : NSCellStateValue.Off;
            _grid.ShowFilenamesChanged();
        };
        menu.AddItem(showFilenames);
        menu.AddItem(NSMenuItem.SeparatorItem);

        var infoPanelItem = new NSMenuItem("Info Panel") { KeyEquivalent = "i" };
        infoPanelItem.Activated += (_, _) => ToggleInfoPanel();
        menu.AddItem(infoPanelItem);
        _infoPanelMenuItem = infoPanelItem;
        menu.AddItem(NSMenuItem.SeparatorItem);

        // Cmd+Shift+R: mac/PLAN.md's proposed-pending-confirmation shortcut (Cmd+R alone is Random, matching
        // the status bar/Slideshow menu checkbox once that exists).
        var refresh = new NSMenuItem("Refresh")
        {
            KeyEquivalent = "r",
            KeyEquivalentModifierMask = NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ShiftKeyMask,
        };
        // Explicitly inPlace:false - unlike a watcher-driven or subfolders-toggle rescan, F5/Refresh is a true
        // "start over" (also the one that catches a watcher overflow the rest would miss).
        refresh.Activated += (_, _) => { if (_currentFolder != null) _ = NavigateAsync(_currentFolder, inPlace: false); };
        menu.AddItem(refresh);

        SyncViewMenu();
        return new NSMenuItem("View") { Submenu = menu };
    }

    /// <summary><paramref name="inPlace"/> only actually behaves differently if <paramref name="path"/> is the
    /// folder already on screen; otherwise it silently falls back to a full load, same as Windows' NavigateToAsync.</summary>
    private async Task NavigateAsync(string path, bool inPlace = false)
    {
        inPlace &= _currentFolder != null && PathUtil.SamePath(path, _currentFolder);
        _subfolders.BeforeNavigate(_currentFolder, path);
        _statusBar.SetSubfoldersChecked(_settings.IncludeSubfolders);

        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        _currentFolder = path;
        _watcher.Stop();
        _listing.ResetMetadata();

        if (!inPlace)
        {
            Window!.Title = DisplayText.BrowserTitle(path);
            _listing.Clear();
        }
        _statusBar.BeginBusy(DisplayText.ScanStarted);
        _isLoading = true;

        bool recurse = _settings.IncludeSubfolders;
        var progress = new Progress<int>(n =>
        {
            if (!cts.IsCancellationRequested) _statusBar.SetBusyMessage(DisplayText.Scanning(n));
        });

        List<string> files;
        try
        {
            files = await Task.Run(() => _scanner.Scan(path, recurse, cts.Token, progress));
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

        if (inPlace) ApplyRescan(files); else _listing.Populate(files);

        _watcher.Watch(path, recurse);
        if (_pendingSelectPath != null && _listing.TryGet(_pendingSelectPath, out var wanted))
        {
            _grid.Select([wanted]);
            _grid.ScrollIntoView(wanted);
        }
        _pendingSelectPath = null;
        _isLoading = false;
        _statusBar.EndBusy();
        UpdateStatus();
        UpdateInfoPanel();
        PreloadFromSelection();
    }

    /// <summary>Reconciles the grid with a fresh scan without starting over - files that survive keep their
    /// ThumbnailItem (and so their decoded thumbnail), and the previous selection is restored where it still
    /// applies (reconciling can change index paths, so the collection view's own selection doesn't survive it).</summary>
    private void ApplyRescan(List<string> files)
    {
        var selected = _grid.SelectedItems().ToList();
        _listing.Reconcile(files);
        _grid.View.ReloadData();
        var stillPresent = selected.Where(item => _listing.TryGet(item.Path, out var same) && ReferenceEquals(same, item)).ToList();
        if (stillPresent.Count > 0) _grid.Select(stillPresent);
    }

    private void OnWatcherChanged(IReadOnlyList<string> changed, IReadOnlyList<string> deleted)
    {
        foreach (string path in deleted)
        {
            _grid.Invalidate(path);
            _listing.Remove(path);
        }
        foreach (string path in changed)
        {
            _grid.Invalidate(path);
            var result = _listing.Upsert(path, out var item);
            if (result != UpsertResult.Added) item.ResetThumbnail();
        }
        _grid.View.ReloadData();
        UpdateStatus();
    }

    private void OnWatcherRootChanged()
    {
        // The folder on screen was deleted or renamed out from under us - fall back to the nearest ancestor
        // that still exists, as a full navigate (not in-place; there's nothing sensible to reconcile against).
        if (PathUtil.NearestExistingFolder(_currentFolder) is { } nearest) _ = NavigateAsync(nearest);
    }

    private void RefreshTreeFolders(IReadOnlyList<string> folders)
    {
        foreach (var node in folders.SelectMany(f => _tree.LoadedNodesFor(f)).Distinct())
            _ = _tree.RefreshChildrenAsync(node);
    }

    private void UpdateStatus()
    {
        var selected = _grid.SelectedItems().ToList();
        string? name = selected.Count == 1 ? System.IO.Path.GetFileName(selected[0].Path) : null;
        var info = selected.Count == 1 ? selected[0].Loaded?.Info : null;
        _statusBar.SetStatusText(DisplayText.BrowserStatus(_grid.Items.Count, selected.Count, name, info));
        _statusBar.SetSlideshowEnabled(_grid.Items.Count > 0);
    }

    /// <summary>Reading a file's size/dimensions/EXIF (InfoPanelBody) is real disk I/O - on a slow or network
    /// drive this was running synchronously on the main thread on every single click, blocking the click's own
    /// selection highlight and info-panel update from ever reaching the screen until it finished (a double-click
    /// doesn't go through this at all, which is why it felt instant by comparison). The body now loads in the
    /// background; the header (just the filename) is cheap and still shows immediately.</summary>
    private void UpdateInfoPanel()
    {
        var selected = _grid.SelectedItems().ToList();
        int version = ++_infoPanelVersion;
        if (selected.Count == 1)
        {
            string path = selected[0].Path;
            string header = DisplayText.InfoPanelHeader(1, System.IO.Path.GetFileName(path));
            Task.Run(() =>
            {
                (int Width, int Height)? size = ThumbnailDecoder.TryReadSize(path, out int w, out int h) ? (w, h) : null;
                string body = DisplayText.InfoPanelBody(path, size, _settings.InfoPanelMoreExif);
                DispatchQueue.MainQueue.DispatchAsync(() =>
                {
                    if (version == _infoPanelVersion) _infoPanel.Show(header, body);
                });
            });
        }
        else
        {
            _infoPanel.Show(DisplayText.InfoPanelHeader(selected.Count, null), "");
        }
    }

    /// <summary>Picking the active field again reverses it; a different field starts at SortOrder.Select's
    /// default direction. Re-sorts the existing list in place (FileListing.SortAsync) rather than rescanning.</summary>
    private async Task ApplySortAsync(SortField field)
    {
        _listing.SetOrder(_listing.Order.Select(field));
        _settings.SortOrder = _listing.Order;
        SyncViewMenu();
        if (_grid.Items.Count > 0) await _listing.SortAsync();
    }

    private void SyncViewMenu()
    {
        foreach (var (field, item) in _sortMenuItems)
        {
            bool active = field == _listing.Order.Key;
            item.State = active ? NSCellStateValue.On : NSCellStateValue.Off;
            item.Title = active ? $"{SortOrder.LabelFor(field)} {(_listing.Order.Descending ? "▼" : "▲")}" : SortOrder.LabelFor(field);
        }
        if (_infoPanelMenuItem != null)
            _infoPanelMenuItem.State = _settings.InfoPanelVisible ? NSCellStateValue.On : NSCellStateValue.Off;
    }

    /// <summary>View > Info Panel (Cmd+I) - matches Windows' MenuInfoPanel/SetInfoPanelVisible, including the
    /// default: Windows' own XAML starts InfoColumn at Width="0" (hidden until the user turns it on), which
    /// AppSettings.InfoPanelVisible already defaults to false for, so this needs no extra "first run" handling.</summary>
    private void ToggleInfoPanel() => SetInfoPanelVisible(!_settings.InfoPanelVisible);

    private void SetInfoPanelVisible(bool visible)
    {
        if (_infoPanel.View.Superview is not NSSplitView split) return;
        var frame = _infoPanel.View.Frame;
        if (!visible && frame.Width > 0) _settings.InfoPanelWidth = frame.Width;   // remember before collapsing
        _infoPanel.View.Frame = new CGRect(frame.X, frame.Y, visible ? _settings.InfoPanelWidth : 0, frame.Height);
        split.AdjustSubviews();
        _settings.InfoPanelVisible = visible;
        SyncViewMenu();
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
        // Matches Windows' InfoColumn Width="0" default: hidden until View > Info Panel turns it on.
        double infoWidth = settings.InfoPanelVisible ? settings.InfoPanelWidth : 0;
        double gridWidth = Math.Max(100, contentRect.Width - treeWidth - infoWidth);

        var treeScroll = Scrollable(tree.View, new CGRect(0, 0, treeWidth, splitHeight));
        treeScroll.ContentView.PostsFrameChangedNotifications = true;
        NSNotificationCenter.DefaultCenter.AddObserver(NSView.FrameChangedNotification,
            _ => tree.FitColumnToWidth(treeScroll.ContentView.Bounds.Width), treeScroll.ContentView);
        tree.FitColumnToWidth(treeScroll.ContentView.Bounds.Width);
        split.AddSubview(treeScroll);
        split.AddSubview(Scrollable(grid.View, new CGRect(0, 0, gridWidth, splitHeight)));
        // InfoPanelController's own constructor sizes it to settings.InfoPanelWidth regardless of visibility;
        // override that here so the split view lays out with it actually collapsed when starting hidden.
        infoPanel.View.Frame = new CGRect(0, 0, infoWidth, splitHeight);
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
