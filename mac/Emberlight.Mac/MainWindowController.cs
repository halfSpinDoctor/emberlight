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

    /// <summary>Folder-tree roots hidden by default on a fresh settings file (AppSettings.IgnoredTreeRootPatterns -
    /// see FolderTreeController.PollDrivesAsync): macOS-internal mounts DriveInfo reports that are never useful to
    /// browse. The user's own list, 2026-10-17 (confirmed spelling: "com.apple", not "come.apple").</summary>
    private static readonly string[] DefaultIgnoredTreeRootPatterns =
    [
        "/dev",
        "/System/*",
        "/Volumes/.timemachine/*",
        "/Volumes/com.apple.TimeMachine.localsnapshots/*",
        "/Volumes/Recovery",
    ];

    private readonly AppSettings _settings;
    private readonly PinnedFolders _pins;
    private readonly FolderTreeController _tree;
    private readonly PinListController _pinList;
    private readonly ThumbnailGridController _grid;
    private readonly StatusBarController _statusBar;
    private readonly InfoPanelController _infoPanel;
    private readonly ImageFileTypes _types;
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
    private NSMenuItem? _infoPanelMenuItem, _archivesMenuItem;
    private NSMenuItem? _subfoldersMenuItem, _groupByFolderMenuItem, _nextSubfolderMenuItem, _previousSubfolderMenuItem;
    private int _infoPanelVersion;
    private NSMenuItem? _loopMenuItem, _randomMenuItem, _scaleUpMenuItem, _actualSizeMenuItem, _autoAdvanceMenuItem, _fullScreenMenuItem;
    private NSMenu? _pinnedMenu;
    private NSMenuItem? _pinCurrentItem;
    private NSMenuItem[] _fileItems = [];                         // the File menu's commands on the selection
    private NSScrollView? _pinScrollView;
    private NSView? _pinDivider;
    private NSScrollView? _treeScrollView;
    private int _pinOpenVersion;

    public MainWindowController(AppSettings settings)
        : this(settings, new PinnedFolders(settings.PinnedFolders, settings.PinnedFolderNames))
    {
    }

    private MainWindowController(AppSettings settings, PinnedFolders pins)
        : this(settings, pins, new FolderTreeController(settings, pins), new PinListController(pins), new ThumbnailGridController(settings),
            new StatusBarController(new CGRect(0, 0, settings.MainWindowWidth, StatusBarHeight), settings),
            new InfoPanelController(new CGRect(0, 0, settings.InfoPanelWidth, settings.MainWindowHeight - StatusBarHeight)))
    {
    }

    private MainWindowController(AppSettings settings, PinnedFolders pins, FolderTreeController tree, PinListController pinList,
        ThumbnailGridController grid, StatusBarController statusBar, InfoPanelController infoPanel)
        : base(CreateWindow(settings, pins, tree, pinList, grid, statusBar, infoPanel,
            out NSScrollView pinScrollView, out NSView pinDivider, out NSScrollView treeScrollView))
    {
        _settings = settings;
        _pins = pins;
        _tree = tree;
        _pinList = pinList;
        _grid = grid;
        _statusBar = statusBar;
        _infoPanel = infoPanel;
        _pinScrollView = pinScrollView;
        _pinDivider = pinDivider;
        _treeScrollView = treeScrollView;
        // The tree column's own autoresizing mask only keeps treeScrollView's *height* correct as the window
        // resizes (it's the one flexible child); pinScrollView and pinDivider have no Y-flexibility at all; they
        // don't need to move on a resize (their top-of-column position is fixed), but UpdatePinListLayout is the
        // single place that knows the current pin count/height, so re-running it here too keeps all three
        // explicitly consistent rather than leaving two different mechanisms (autoresizing + manual relayout)
        // to agree with each other by coincidence.
        if (_pinScrollView.Superview is { } treeColumn)
        {
            treeColumn.PostsFrameChangedNotifications = true;
            NSNotificationCenter.DefaultCenter.AddObserver(NSView.FrameChangedNotification, _ => UpdatePinListLayout(), treeColumn);
        }
        _types = new ImageFileTypes();
        ImageFormatProbe.RegisterSupportedExtensions(_types);
        _types.ApplyIgnored(settings.IgnoredFileTypes);
        _scanner = new DirectoryScanner(_types) { Archives = settings.Archives, SlowArchives = settings.SlowArchives };
        // Slow archives are unpacked before they are read: tell Core about ImageIO's extra formats too.
        var pictures = new ImageFileTypes();
        ImageFormatProbe.RegisterSupportedExtensions(pictures);
        ArchiveStore.PictureTypes = pictures;
        // The Mac port's own default is ascending Full Path (the user's preference for this build) rather
        // than Core's Name-ascending default (which matches the original app, for Windows) - only when
        // nothing's been customized yet, so picking any order later (even Name again) is remembered from
        // then on, the same way Core's own "untouched" convention already works.
        var sortOrder = settings.SortOrder == SortOrder.Default
            ? new SortOrder(SortField.FilePath, Descending: false)
            : settings.SortOrder;
        settings.SortOrder = sortOrder;
        // Same "only when untouched" convention as the sort order above: a Mac-only default (DriveInfo surfaces
        // a handful of macOS-internal mounts that are never useful to browse - hidden Time Machine snapshot
        // volumes, /dev, /System's internal volumes, Recovery), user-editable afterwards (hand-edit settings.json
        // for now; there's no settings UI yet).
        if (settings.IgnoredTreeRootPatterns.Count == 0)
            settings.IgnoredTreeRootPatterns = DefaultIgnoredTreeRootPatterns.ToList();
        _listing = new FileListing<ThumbnailItem>(_grid.Items, path => new ThumbnailItem(path), i => i.Path,
            sortOrder, _grid.ReplaceAll);
        _subfolders = new SubfolderScope(settings);
        _watcher = new FolderWatcher(_scanner.ShouldShowFile);

        WindowFrameAutosaveName = AutosaveName;
        ApplyColumnWidths();

        _tree.OnFolderSelected(path => _ = NavigateAsync(path));
        _tree.OnTogglePin(TogglePin);
        _pinList.OnOpen(OpenPinned);
        _pinList.OnUnpin(path => { _pins.Unpin(path); PinsChanged(); });
        _pinList.OnMove((path, delta) => { if (_pins.Move(path, delta)) PinsChanged(); });
        _pinList.OnRename(RenamePin);
        _grid.OnSelectionChanged(() =>
        {
            UpdateStatus();
            UpdateInfoPanel();
            PreloadFromSelection();
        });
        _grid.OnDoubleClicked(StartSlideshow);
        ((DropTargetView)Window!.ContentView!).Dropped = paths => OpenDropped(paths[0]);
        _grid.ContextMenu = BuildThumbnailContextMenu();
        _statusBar.OnSlideshowClicked(StartSlideshow);
        _statusBar.OnSubfoldersToggled(SetIncludeSubfolders);
        _statusBar.OnArchivesToggled(SetArchives);
        _statusBar.OnRandomToggled(SetRandomOrder);

        // FolderWatcher raises events on a thread-pool thread; every handler marshals to the main thread itself
        // (Core deliberately doesn't do this for you - see FolderWatcher's doc comment).
        _watcher.FilesChanged += (changed, deleted) =>
            DispatchQueue.MainQueue.DispatchAsync(() => OnWatcherChanged(changed, deleted));
        _watcher.ArchiveChanged += archive => DispatchQueue.MainQueue.DispatchAsync(() => OnArchiveChanged(archive));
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
        // can be garbage collected almost immediately, silently ending the monitor. Local monitors fire for every
        // window in the app, not just this one - without the evt.Window check below, Return in PinNameWindow (or
        // any future dialog) was stolen before the dialog's own OK button ever saw it, so renaming a pin with
        // Enter silently started a slideshow behind the still-open dialog instead.
        const ushort keyReturn = 36, keyDelete = 51, keyForwardDelete = 117;
        const NSEventModifierMask relevantMods = NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ControlKeyMask
            | NSEventModifierMask.AlternateKeyMask | NSEventModifierMask.ShiftKeyMask;
        _returnKeyMonitor = NSEvent.AddLocalMonitorForEventsMatchingMask(NSEventMask.KeyDown, evt =>
        {
            if (evt.Window != Window || (evt.ModifierFlags & relevantMods) != 0) return evt;
            if (evt.KeyCode == keyReturn)
            {
                StartSlideshow();
                return null!;
            }
            // Delete / forward Delete while the thumbnail grid has focus = Move to Trash (Windows' Del key). Cmd+Delete
            // is the menu item's own shortcut and works from anywhere, so it never gets here (it has a modifier).
            if (evt.KeyCode is keyDelete or keyForwardDelete && ReferenceEquals(Window!.FirstResponder, _grid.View))
            {
                TrashSelected();
                return null!;
            }
            // . and , (the > and < keys) = next / previous subfolder, as in the slideshow.
            if (evt.CharactersIgnoringModifiers is "." or ",")
            {
                JumpToSubfolder(evt.CharactersIgnoringModifiers == "." ? +1 : -1);
                return null!;
            }
            return evt;
        });
    }

    /// <param name="openWithPaths">Files/folders given on the command line or via "Open With" (AppDelegate.OpenUrls) -
    /// empty for a plain launch, in which case <see cref="OpenStartupPaths"/> falls back to the General tab's
    /// "When Emberlight starts" setting.</param>
    public void ShowWindow(IReadOnlyList<string> openWithPaths)
    {
        Window!.MakeKeyAndOrderFront(null);
        UpdateStatus();
        UpdateInfoPanel();
        _ = LaunchAsync(openWithPaths);
    }

    /// <summary>Shows the main window again after it was closed; it keeps its folder and selection. Does nothing
    /// if it is already on screen.</summary>
    public void Reopen()
    {
        if (!Window!.IsVisible) Window.MakeKeyAndOrderFront(null);
    }

    /// <summary>A file or folder dragged onto the window: a folder opens as is, a file opens its folder with the file
    /// selected (Windows' OnDrop). Only the first item is used.</summary>
    private void OpenDropped(string path)
    {
        if (Directory.Exists(path)) OpenFolder(path);
        else if (File.Exists(path) && ArchivePath.IsArchiveName(path))
        {
            if (_settings.Archives) OpenFolder(path);
            else _statusBar.SetStatusText(DisplayText.ArchivesOff);
        }
        else if (File.Exists(path) && System.IO.Path.GetDirectoryName(path) is { } folder)
        {
            _pendingSelectPath = path;
            OpenFolder(folder);
        }
    }

    /// <summary>Waits for the tree's roots first, so OpenFolder's SelectPathAsync has somewhere to start walking
    /// down from instead of finding no roots and silently giving up on the tree part (the grid itself doesn't
    /// depend on the tree and would have shown the folder regardless).</summary>
    private async Task LaunchAsync(IReadOnlyList<string> openWithPaths)
    {
        await _tree.LoadRootsAsync();
        OpenStartupPaths(openWithPaths);
    }

    /// <summary>"Open with" / files given on the command line - the Mac-side equivalent of Windows'
    /// StartupArgs.Plan, reimplemented here (rather than called directly) so it uses this window's own
    /// already-configured <see cref="_scanner"/> - including the Mac-specific extra formats ImageFormatProbe
    /// registers at construction - instead of the generic helper's fresh, BuiltIn-only ImageFileTypes. Also the
    /// entry point for AppDelegate.OpenUrls when the app is already running and the user opens another file.</summary>
    public void OpenStartupPaths(IReadOnlyList<string> paths)
    {
        // A big slow archive is left to the browser, which shows progress (as StartupArgs.Plan does).
        bool slow = _settings.Archives && paths.Any(p => ArchivePath.TrySplit(p, out string archive, out _) && ArchiveStore.IsSlow(archive));
        var target = paths.Count > 0 && _settings.OpenFilesDoSlideshow && !slow
            ? StartupArgs.Resolve(paths, _scanner, _listing.Comparer, _settings.StartupSlideshowSubfolders)
            : null;
        if (target is { Files.Count: > 0 })
        {
            OpenFolder(StartupArgs.BrowserFolder(target.Folder ?? target.Files[target.StartIndex], _settings, out _));
            StartSlideshowFrom(target);
        }
        else
        {
            string folder = StartupArgs.BrowserFolder(paths.Count > 0 ? paths[0] : null, _settings, out string? fileToSelect);
            _pendingSelectPath = fileToSelect;
            OpenFolder(folder);
        }
    }

    /// <summary>The File menu: Open Folder, Pinned Folders, Start Slideshow, then Copy To, Move To and Move to Trash
    /// and Rename (one file at a time).</summary>
    public NSMenuItem BuildFileMenu()
    {
        // Items are enabled by hand (the file commands follow the selection, see SyncFileMenu), not by AppKit validation.
        var menu = new NSMenu("File") { AutoEnablesItems = false };
        var open = new NSMenuItem("Open Folder…") { KeyEquivalent = "o" };
        open.Activated += (_, _) => ShowOpenFolderPanel();
        menu.AddItem(open);
        menu.AddItem(NSMenuItem.SeparatorItem);

        // Rebuilt (RebuildPinnedMenu) after every pin/unpin/rename/move; the delegate also refreshes just the
        // "Pin/Unpin Current Folder" item's title/enabled state right before the submenu opens, in case the
        // folder on screen changed since the last rebuild (matches Windows' OnFileMenuOpened).
        _pinnedMenu = new NSMenu("Pinned Folders") { Delegate = new PinnedMenuDelegate(this) };
        RebuildPinnedMenu();
        menu.AddItem(new NSMenuItem("Pinned Folders") { Submenu = _pinnedMenu });
        menu.AddItem(NSMenuItem.SeparatorItem);

        // NSMenuItem.KeyEquivalentModifierMask defaults to Command when not set explicitly, so without this
        // the shortcut would actually be Cmd+Return, not the plain Return Windows uses.
        var start = new NSMenuItem("Start Slideshow") { KeyEquivalent = "\r", KeyEquivalentModifierMask = 0 };
        start.Activated += (_, _) => StartSlideshow();
        menu.AddItem(start);
        menu.AddItem(NSMenuItem.SeparatorItem);

        _fileItems = BuildFileOperationItems();
        foreach (var item in _fileItems) menu.AddItem(item);
        SyncFileCommands(_fileItems, _grid.SelectedItems().ToList());
        return new NSMenuItem("File") { Submenu = menu };
    }

    /// <summary>Copy To, Move To, Rename, Show in Finder and Move to Trash, in that order. The File menu and the thumbnails' right-click menu each
    /// get their own set (an NSMenuItem can only be in one menu) with the same names, shortcut and handlers.</summary>
    private NSMenuItem[] BuildFileOperationItems()
    {
        var copy = new NSMenuItem("Copy To…");
        copy.Activated += (_, _) => TransferSelected(move: false);
        var move = new NSMenuItem("Move To…");
        move.Activated += (_, _) => TransferSelected(move: true);
        // F2 (the same key as on Windows; Return is taken by Start Slideshow). Needs exactly one file selected.
        var rename = new NSMenuItem("Rename…") { KeyEquivalent = ((char)0xF705).ToString(), KeyEquivalentModifierMask = 0 };
        rename.Activated += (_, _) => RenameSelected();
        // Mac only (Windows has no counterpart): reveals the selected files in a Finder window. No shortcut: Cmd+R is Random.
        var reveal = new NSMenuItem("Show in Finder");
        reveal.Activated += (_, _) => ShowSelectedInFinder();
        // Cmd+Delete, as in Finder. (A plain Delete/Backspace press while the grid has focus does the same; see the key monitor.)
        var trash = new NSMenuItem("Move to Trash") { KeyEquivalent = "\b" };
        trash.Activated += (_, _) => TrashSelected();
        return [copy, move, rename, reveal, trash];
    }

    /// <summary>The thumbnails' right-click menu: only items that are also in the File menu. It only opens over a
    /// thumbnail, so there is always a selection; what is greyed depends on what is in it.</summary>
    private NSMenu BuildThumbnailContextMenu()
    {
        var menu = new NSMenu("Thumbnail");
        var items = BuildFileOperationItems();
        menu.AutoEnablesItems = false;
        menu.AddItem(items[0]);
        menu.AddItem(items[1]);
        menu.AddItem(items[2]);
        menu.AddItem(items[3]);
        menu.AddItem(NSMenuItem.SeparatorItem);
        menu.AddItem(items[4]);
        menu.Delegate = new ThumbnailMenuDelegate(this, items);
        return menu;
    }

    /// <summary>Greys out what can't be done with the selection: everything when it is empty, Rename unless it is one
    /// file, and Move To, Rename and Move to Trash for pictures in an archive (which is read only). Called whenever the
    /// selection can have changed (UpdateStatus), not only when a menu opens, since a key equivalent is checked without
    /// it opening.</summary>
    /// <param name="items">As built by <see cref="BuildFileOperationItems"/>: copy, move, rename, reveal, trash.</param>
    private static void SyncFileCommands(NSMenuItem[] items, IReadOnlyList<ThumbnailItem> selected)
    {
        if (items.Length == 0) return;
        bool any = selected.Count > 0, writable = any && !AnyInArchive(selected);
        items[0].Enabled = items[3].Enabled = any;
        items[1].Enabled = items[4].Enabled = writable;
        items[2].Enabled = writable && selected.Count == 1;
    }

    private static bool AnyInArchive(IEnumerable<ThumbnailItem> items) => items.Any(i => ArchivePath.IsInArchive(i.Path));

    /// <summary>Archives are read only: a command that would change a file in one says so instead.</summary>
    private bool RefuseInArchive(IEnumerable<ThumbnailItem> items)
    {
        if (!AnyInArchive(items)) return false;
        AppKitFramework.NSBeep();
        _statusBar.SetStatusText(DisplayText.ArchiveReadOnly);
        return true;
    }

    private sealed class ThumbnailMenuDelegate : NSMenuDelegate
    {
        private readonly MainWindowController _owner;
        private readonly NSMenuItem[] _items;
        public ThumbnailMenuDelegate(MainWindowController owner, NSMenuItem[] items) { _owner = owner; _items = items; }
        public override void MenuWillOpen(NSMenu menu) => SyncFileCommands(_items, _owner._grid.SelectedItems().ToList());
    }

    /// <summary>File > Rename (F2): one file at a time, through <see cref="RenameWindow"/>. The renamed file goes back in
    /// the grid under its new name (in its sorted place), still selected; a name the browser doesn't show takes it out.</summary>
    private void RenameSelected()
    {
        var selected = _grid.SelectedItems().ToList();
        if (selected.Count != 1)
        {
            _statusBar.SetStatusText(FileRename.SelectOneFile);
            return;
        }
        if (RefuseInArchive(selected)) return;
        string path = selected[0].Path;
        if (RenameWindow.Show(Window!, path, name => _types.IsSupportedFile(name)) is not { } typed
            || FileRename.IsUnchanged(path, typed)) return;

        var result = FileRename.Rename(path, typed, RenameWindow.Rules);
        if (result.NewPath is not { } newPath)
        {
            _statusBar.SetStatusText(result.FailureText!);
            return;
        }
        RemoveFromGrid(path);
        ThumbnailItem? renamed = null;
        if (_types.IsSupportedFile(newPath)) _listing.Upsert(newPath, out renamed);
        _grid.View.ReloadData();
        if (renamed != null)
        {
            _grid.Select([renamed]);
            _grid.ScrollIntoView(renamed);
        }
        AfterFileChange();
    }

    /// <summary>File > Show in Finder: opens a Finder window with the selected files highlighted.</summary>
    private void ShowSelectedInFinder()
    {
        // For pictures in an archive, the archive is what Finder can show.
        var urls = _grid.SelectedItems().Select(i => ArchivePath.OnDisk(i.Path)).Distinct(PathUtil.Comparer)
            .Select(NSUrl.FromFilename).ToArray();
        if (urls.Length > 0) NSWorkspace.SharedWorkspace.ActivateFileViewer(urls);
    }

    /// <summary>File > Move to Trash: asks first, every time (Yes/No, in Core's wording), then trashes the selection and
    /// selects the file that took its place, as on Windows. Files on a volume without a Trash get Finder's "delete
    /// immediately?" warning instead (<see cref="MacTrash.TrashOrDelete"/>).</summary>
    private void TrashSelected()
    {
        var selected = _grid.SelectedItems().ToList();
        if (selected.Count == 0 || RefuseInArchive(selected)) return;
        var paths = selected.Select(i => i.Path).ToList();

        var alert = new NSAlert
        {
            AlertStyle = NSAlertStyle.Informational,
            MessageText = FileDeletion.ConfirmationText(paths, "Trash")!,
        };
        alert.AddButton("Yes");
        alert.AddButton("No");
        if (alert.RunModal() != (nint)NSAlertButtonReturn.First) return;

        int index = selected.Min(i => _grid.Items.IndexOf(i));
        var result = MacTrash.TrashOrDelete(paths, RemoveFromGrid);
        _grid.View.ReloadData();
        if (FileDeletion.SelectionAfter(index, _grid.Items.Count) is { } next) _grid.Select([_grid.Items[next]]);
        AfterFileChange();
        if (result.FailureText is { } failure) _statusBar.SetStatusText(failure);
    }

    /// <summary>File > Copy To / Move To: asks for a destination folder, then transfers the selection (never overwriting;
    /// a name already taken gets "(2)"). Moved files leave the grid; the status bar says what happened.</summary>
    private void TransferSelected(bool move)
    {
        var selected = _grid.SelectedItems().ToList();
        if (selected.Count == 0 || (move && RefuseInArchive(selected))) return;
        var paths = selected.Select(i => i.Path).ToList();

        var panel = NSOpenPanel.OpenPanel;
        panel.Message = move ? "Move selected files to…" : "Copy selected files to…";
        panel.Prompt = move ? "Move" : "Copy";
        panel.CanChooseDirectories = true;
        panel.CanChooseFiles = false;
        panel.CanCreateDirectories = true;
        panel.AllowsMultipleSelection = false;
        if (PanelStartFolder() is { } start) panel.DirectoryUrl = NSUrl.FromFilename(start);
        if (panel.RunModal() != (nint)NSModalResponse.OK || panel.Urls.FirstOrDefault()?.Path is not { } destination) return;

        var result = FileTransfer.TransferAll(paths, destination, move, RemoveFromGrid);
        _grid.View.ReloadData();
        AfterFileChange();
        _statusBar.SetStatusText(result.Summary);
    }

    /// <summary>Takes a file out of the grid's list (the caller reloads the grid once afterwards). The folder watcher
    /// reports the same file as gone a moment later, which finds nothing left to remove.</summary>
    private void RemoveFromGrid(string path)
    {
        _grid.Invalidate(path);
        _listing.Remove(path);
    }

    /// <summary>Selection changes made in code don't raise the grid's selection callback, so refresh what depends on it.</summary>
    private void AfterFileChange()
    {
        UpdateStatus();
        UpdateInfoPanel();
        PreloadFromSelection();
    }

    /// <summary>Rebuilds every per-pin item (label, Cmd+1..9 - AppKit shows and dispatches the key equivalent on
    /// its own, unlike Windows' explicit InputGestureText/MapWindowKey), the "No pinned folders" placeholder, and
    /// "Pin/Unpin Current Folder" - the Mac equivalent of Windows' RebuildPins (minus the pin list itself, which
    /// PinsChanged refreshes separately via _pinList.Rebuild).</summary>
    private void RebuildPinnedMenu()
    {
        if (_pinnedMenu == null) return;
        _pinnedMenu.RemoveAllItems();
        var labels = _pins.Labels();
        for (int i = 0; i < _pins.Count; i++)
        {
            string path = _pins.Paths[i];
            var item = new NSMenuItem(labels[i]) { ToolTip = _pins.ToolTip(i, "⌘") };
            if (PinnedFolders.ShortcutText(i, "") is { } digit) item.KeyEquivalent = digit;
            item.Activated += (_, _) => { if (!PathUtil.SamePath(path, _currentFolder)) OpenPinned(path); };
            _pinnedMenu.AddItem(item);
        }
        if (_pins.Count == 0) _pinnedMenu.AddItem(new NSMenuItem("No pinned folders") { Enabled = false });
        _pinnedMenu.AddItem(NSMenuItem.SeparatorItem);
        _pinCurrentItem = new NSMenuItem(_pins.PinCommandText(_currentFolder, "Current Folder")) { Enabled = _currentFolder != null };
        _pinCurrentItem.Activated += (_, _) => { if (_currentFolder != null) TogglePin(_currentFolder); };
        _pinnedMenu.AddItem(_pinCurrentItem);
    }

    private void RefreshPinCurrentItem()
    {
        if (_pinCurrentItem == null) return;
        _pinCurrentItem.Title = _pins.PinCommandText(_currentFolder, "Current Folder");
        _pinCurrentItem.Enabled = _currentFolder != null;
    }

    private sealed class PinnedMenuDelegate : NSMenuDelegate
    {
        private readonly MainWindowController _owner;
        public PinnedMenuDelegate(MainWindowController owner) => _owner = owner;
        public override void MenuWillOpen(NSMenu menu) => _owner.RefreshPinCurrentItem();
    }

    private void TogglePin(string path)
    {
        if (!_pins.Unpin(path)) _pins.Pin(path);
        PinsChanged();
    }

    private void RenamePin(string path)
    {
        int index = _pins.IndexOf(path);
        if (index < 0) return;
        string shown = _pins.Labels()[index];
        string? typed = PinNameWindow.Show(Window!, _pins.Paths[index], shown);
        if (typed != null && _pins.Rename(path, typed, shown)) PinsChanged();
    }

    /// <summary>Persists the pins immediately (not just at quit, matching Windows' PinsChanged) and refreshes
    /// every UI surface that shows them.</summary>
    private void PinsChanged()
    {
        _settings.PinnedFolders = _pins.Paths.ToList();
        _settings.PinnedFolderNames = _pins.Names.ToDictionary();
        _pinList.Rebuild();
        _pinList.HighlightCurrent(_currentFolder);
        UpdatePinListLayout();
        RebuildPinnedMenu();
        if (!SettingsStore.Save(_settings, AppPaths.SettingsPath)) _statusBar.SetStatusText(PinnedFolders.NotSaved);
    }

    /// <summary>Opens a pinned folder the way File &gt; Open does. Whether it exists is checked off the main
    /// thread: it may be on a drive or share that isn't connected, which can take a while to answer. A missing
    /// folder stays pinned (matches Windows' OpenPinned).</summary>
    private async void OpenPinned(string path)
    {
        int version = ++_pinOpenVersion;
        if (!_settings.Archives && ArchivePath.TrySplit(path, out _, out _))
        {
            _statusBar.SetStatusText(DisplayText.ArchivesOff);
            _pinList.HighlightCurrent(_currentFolder);
            return;
        }
        bool exists = await Task.Run(() => ImageFolders.Exists(path));
        if (version != _pinOpenVersion) return;   // another pin was picked meanwhile
        if (!exists)
        {
            _statusBar.SetStatusText(PinnedFolders.NotFound(path));
            _pinList.HighlightCurrent(_currentFolder);   // selecting the missing pin above moved it; undo that
            return;
        }
        OpenFolder(path);
    }

    /// <summary>The pin list's and tree's fixed heights/positions above the tree don't respond to the tree
    /// column's own width/height changes on their own (springs-and-struts autoresizing only reacts to the
    /// *container* resizing, not a sibling's frame changing) - called after every pin/unpin, mirroring
    /// SetInfoPanelVisible's manual frame recompute for the same reason.</summary>
    private void UpdatePinListLayout()
    {
        if (_pinScrollView?.Superview is not { } column || _pinDivider == null || _treeScrollView == null) return;
        double pinHeight = PinListHeight(_pins.Count);
        double columnHeight = column.Frame.Height, width = column.Frame.Width;

        _pinScrollView.Hidden = pinHeight <= 0;
        _pinDivider.Hidden = pinHeight <= 0;
        _pinScrollView.Frame = new CGRect(0, columnHeight - pinHeight, width, pinHeight);
        _pinDivider.Frame = new CGRect(0, columnHeight - pinHeight - DividerHeight, width, DividerHeight);
        double treeTop = pinHeight > 0 ? pinHeight + DividerHeight : 0;
        _treeScrollView.Frame = new CGRect(0, 0, width, columnHeight - treeTop);
    }

    private const double DividerHeight = 1, PinListPadding = 4;

    /// <summary>Zero while nothing is pinned (the pin list is hidden entirely, like Windows' PinList.Visibility),
    /// otherwise about six 22px rows before it scrolls (Windows' MaxHeight="142" with Padding="0,2").</summary>
    private static double PinListHeight(int pinCount)
        => pinCount > 0 ? Math.Min(pinCount, PinListController.VisibleRowCount) * PinListController.RowHeight + PinListPadding : 0;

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
        // With Archives on, archives can be chosen too. Their types go by the last extension only (".gz" for
        // .tar.gz), so the delegate below narrows that down.
        var allowed = new List<UTType> { UTTypes.Folder, UTTypes.AliasFile };
        if (_settings.Archives)
            allowed.AddRange(ArchivePath.Extensions.Select(e => UTType.CreateFromExtension(e[(e.LastIndexOf('.') + 1)..])).OfType<UTType>());
        panel.AllowedContentTypes = allowed.ToArray();
        panel.AllowsMultipleSelection = false;
        panel.ResolvesAliases = true;   // resolves an alias to its target in the *result* once chosen
        if (PanelStartFolder() is { } start) panel.DirectoryUrl = NSUrl.FromFilename(start);

        // Still needed: AllowedContentTypes lets any alias through regardless of its target, so this disables
        // one pointing at a plain file rather than a folder (rare, but AllowedContentTypes alone can't tell).
        _openPanelDelegate = new AliasAwareFolderPanelDelegate(_settings.Archives);
        panel.Delegate = _openPanelDelegate;

        if (panel.RunModal() == (nint)NSModalResponse.OK && panel.Urls.FirstOrDefault()?.Path is { } path)
            OpenFolder(path);
    }

    /// <summary>Where a folder panel starts: the folder on screen, or for a folder in an archive the folder the
    /// archive is in (a panel can't go into an archive).</summary>
    private string? PanelStartFolder()
        => _currentFolder != null && ArchivePath.TrySplit(_currentFolder, out string archive, out _)
            ? System.IO.Path.GetDirectoryName(archive) : _currentFolder;

    /// <summary>Enables a row in the Open Folder panel if it is a folder, or a classic Finder alias (not a
    /// symlink - those already resolve transparently) pointing at one. AllowedContentTypes (see
    /// ShowOpenFolderPanel) already keeps this from running on ordinary files, but it lets any alias through
    /// regardless of its target - the common case, a real folder, is still checked first so an alias pointing
    /// at a plain file is the only thing that ever pays for the resource lookup below.</summary>
    private sealed class AliasAwareFolderPanelDelegate : NSOpenSavePanelDelegate
    {
        private readonly bool _archives;
        public AliasAwareFolderPanelDelegate(bool archives) => _archives = archives;

        public override bool ShouldEnableUrl(NSSavePanel panel, NSUrl url)
        {
            if (url.Path is { } path && (Directory.Exists(path) || (_archives && ArchivePath.IsArchiveName(path)))) return true;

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
        // A path into an archive is taken on trust here: finding out more could mean unpacking it on the main thread.
        if (!Directory.Exists(path) && !(_settings.Archives && ArchivePath.TrySplit(path, out _, out _))) return;
        _ = _tree.SelectPathAsync(path);
        _ = NavigateAsync(path);
    }

    /// <summary>All images currently in the grid, starting from the first selected one (or the first image if
    /// nothing's selected), or just the selection when several images are selected - a slideshow iterates the
    /// whole folder listing only when that doesn't apply (StartupTarget.FromSelection, Core).</summary>
    private void StartSlideshow() => StartSlideshowFrom(SlideshowTarget());

    /// <summary>Opens a slideshow for an arbitrary target - shared by <see cref="StartSlideshow"/> (the grid, as
    /// it stands now) and <see cref="OpenStartupPaths"/> ("Open With"/command-line files, matching Windows'
    /// MainWindow.ShowSlideshow). Reports back to this browser: it follows folder jumps
    /// (<see cref="OnSlideshowFolderJumped"/>), and selects the last image shown once it closes.</summary>
    private void StartSlideshowFrom(StartupTarget target)
    {
        if (target.Files.Count == 0) return;
        if (_slideshow != null)
        {
            // Already running (perhaps in its own full-screen Space): show the new image/folder there and switch to it.
            _slideshow.Retarget(target.Files, target.StartIndex);
            return;
        }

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
        if (_follow.TakeFolderToOpen(_currentFolder, ImageFolders.Exists) is not { } path) return;

        // The slideshow just showed this folder (with its subfolders if that option is on), so the browser
        // should too: make it the new root of the "include subfolders" tree rather than switching the option off.
        _subfolders.FollowedSlideshowTo(path);
        OpenFolder(path);
    }

    /// <summary>The Image menu: Rotate Left / Rotate Right / Reset Orientation Tag, which rewrite the EXIF orientation tag of
    /// the selected files (lossless; the pixels are untouched), as on Windows. Files without an orientation tag are skipped.</summary>
    public NSMenuItem BuildImageMenu()
    {
        var menu = new NSMenu("Image") { AutoEnablesItems = false };
        menu.Delegate = new ImageMenuDelegate(this);
        AddRotateItem(menu, "Rotate Left (EXIF tag)", -90);
        AddRotateItem(menu, "Rotate Right (EXIF tag)", +90);
        AddRotateItem(menu, "Reset Orientation Tag", null);
        return new NSMenuItem("Image") { Submenu = menu };
    }

    private sealed class ImageMenuDelegate : NSMenuDelegate
    {
        private readonly MainWindowController _owner;
        public ImageMenuDelegate(MainWindowController owner) => _owner = owner;
        public override void MenuWillOpen(NSMenu menu)
        {
            bool writable = !AnyInArchive(_owner._grid.SelectedItems());
            foreach (var item in menu.Items) item.Enabled = writable;
        }
    }

    private void AddRotateItem(NSMenu menu, string title, int? degreesCw)
    {
        var item = new NSMenuItem(title);
        item.Activated += (_, _) => RotateSelected(degreesCw);
        menu.AddItem(item);
    }

    /// <summary>Rewrites the orientation tag (<see cref="OrientationEditor"/>), then decodes those thumbnails again. The slideshow's
    /// preload cache is cleared for them too: with "keep the modified date" on, the file would still look unchanged to it.</summary>
    private void RotateSelected(int? degreesCw)
    {
        var selected = _grid.SelectedItems().ToList();
        if (RefuseInArchive(selected)) return;
        var result = OrientationEditor.Rotate(selected.Select(i => i.Path), degreesCw, _settings.PreserveModifiedDateOnEdit);
        var updated = result.Updated.ToHashSet(PathUtil.Comparer);
        foreach (var item in selected.Where(i => updated.Contains(i.Path)))
        {
            _grid.Invalidate(item.Path);
            _listing.Invalidate(item.Path);
            _preloadCache.Remove(item.Path);
            item.ResetThumbnail();
        }
        _grid.View.ReloadData();
        _grid.Select(selected);
        AfterFileChange();
        _statusBar.SetStatusText(result.Summary);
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

        // Cmd+F: mac/PLAN.md's keyboard-mapping decision (kept from Windows' Ctrl+F despite Find).
        var subfoldersItem = new NSMenuItem("Include Subfolders")
        {
            KeyEquivalent = "f",
            State = _settings.IncludeSubfolders ? NSCellStateValue.On : NSCellStateValue.Off,
        };
        subfoldersItem.Activated += (_, _) => SetIncludeSubfolders(!_settings.IncludeSubfolders);
        menu.AddItem(subfoldersItem);
        _subfoldersMenuItem = subfoldersItem;

        _archivesMenuItem = new NSMenuItem("Archives");
        _archivesMenuItem.Activated += (_, _) => SetArchives(!_settings.Archives);
        menu.AddItem(_archivesMenuItem);

        // Keeps each subfolder's images together and marks where each begins (FolderGroups in Core); only does
        // anything while Include Subfolders is on.
        _groupByFolderMenuItem = new NSMenuItem("Group by Folder")
        {
            State = _settings.GroupByFolder ? NSCellStateValue.On : NSCellStateValue.Off,
        };
        _groupByFolderMenuItem.Activated += (_, _) => _ = SetGroupByFolderAsync(!_settings.GroupByFolder);
        menu.AddItem(_groupByFolderMenuItem);

        // . and , (handled by the key monitor in the constructor, since a menu key equivalent can't be a bare key
        // here); only available while Include Subfolders is on.
        _nextSubfolderMenuItem = new NSMenuItem("Next Subfolder  ( . )");
        _nextSubfolderMenuItem.Activated += (_, _) => JumpToSubfolder(+1);
        menu.AddItem(_nextSubfolderMenuItem);
        _previousSubfolderMenuItem = new NSMenuItem("Previous Subfolder  ( , )");
        _previousSubfolderMenuItem.Activated += (_, _) => JumpToSubfolder(-1);
        menu.AddItem(_previousSubfolderMenuItem);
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

    /// <summary>The Slideshow menu: Windows' 6 checkable slideshow-option items (its Image menu - Rotate/Reset
    /// Orientation - is a file-editing command and stays out per mac/CLAUDE.md's Phase 4 hold). Random Order and
    /// the status bar's own Random checkbox are the same setting (SlideshowRandom), kept in sync - matches
    /// Windows' MenuRandom/the status bar checkbox, both wired to OnSlideshowOption/SyncMenuState there.</summary>
    public NSMenuItem BuildSlideshowMenu()
    {
        var menu = new NSMenu("Slideshow");
        _loopMenuItem = AddSlideshowToggle(menu, "Loop", () => _settings.SlideshowLoop, v => _settings.SlideshowLoop = v);
        // Cmd+R: mac/PLAN.md's keyboard-mapping decision (Ctrl+S on Windows; Cmd+S is Save on Mac).
        _randomMenuItem = AddSlideshowToggle(menu, "Random Order", () => _settings.SlideshowRandom, SetRandomOrder, "r");
        _scaleUpMenuItem = AddSlideshowToggle(menu, "Scale Small Images Up", () => _settings.SlideshowScaleUp, v => _settings.SlideshowScaleUp = v);
        _actualSizeMenuItem = AddSlideshowToggle(menu, "Show Actual Size", () => _settings.SlideshowActualSize, v => _settings.SlideshowActualSize = v);
        _autoAdvanceMenuItem = AddSlideshowToggle(menu, "Auto-advance", () => _settings.SlideshowAutoAdvance, v => _settings.SlideshowAutoAdvance = v);
        _fullScreenMenuItem = AddSlideshowToggle(menu, "Full Screen by Default", () => _settings.SlideshowDefaultFullScreen, v => _settings.SlideshowDefaultFullScreen = v);

        // AI upscaling of pictures smaller than the display (Mac only; all its settings are in Preferences > Upscaling).
        // Takes effect from the next slide of a running slideshow.
        menu.AddItem(NSMenuItem.SeparatorItem);
        AddSlideshowToggle(menu, "AI Upscale Small Images", () => AppDelegate.MacSettings.UpscaleEnabled, v =>
        {
            AppDelegate.MacSettings.UpscaleEnabled = v;
            if (v) UpscaleService.WarmUpIfEnabled();
        });
        menu.AddItem(RadioSubmenu("Upscaled Image Appears",
            new[] { ("Right Away, Fading to the Upscale", UpscaleMode.FadeIn), ("Once the Upscale Is Ready", UpscaleMode.WaitForIt) },
            () => AppDelegate.MacSettings.UpscaleMode, v => AppDelegate.MacSettings.UpscaleMode = v));
        menu.AddItem(RadioSubmenu("Upscale Ahead",
            new[] { ("Current Slide Only", 0), ("1 Slide", 1), ("2 Slides", 2), ("3 Slides", 3), ("5 Slides", 5), ("8 Slides", 8), ("12 Slides", 12), ("20 Slides", 20) },
            () => AppDelegate.MacSettings.UpscaleAhead, v => AppDelegate.MacSettings.UpscaleAhead = v));
        return new NSMenuItem("Slideshow") { Submenu = menu };
    }

    /// <summary>A submenu of mutually exclusive choices, the current one ticked.</summary>
    private static NSMenuItem RadioSubmenu<T>(string title, (string Title, T Value)[] choices, Func<T> get, Action<T> set) where T : notnull
    {
        var sub = new NSMenu(title);
        var items = new List<NSMenuItem>();
        foreach (var (name, value) in choices)
        {
            var item = new NSMenuItem(name) { State = EqualityComparer<T>.Default.Equals(get(), value) ? NSCellStateValue.On : NSCellStateValue.Off };
            item.Activated += (_, _) =>
            {
                set(value);
                foreach (var other in items) other.State = NSCellStateValue.Off;
                item.State = NSCellStateValue.On;
            };
            items.Add(item);
            sub.AddItem(item);
        }
        return new NSMenuItem(title) { Submenu = sub };
    }

    private static NSMenuItem AddSlideshowToggle(NSMenu menu, string title, Func<bool> get, Action<bool> set, string keyEquivalent = "")
    {
        var item = new NSMenuItem(title) { KeyEquivalent = keyEquivalent, State = get() ? NSCellStateValue.On : NSCellStateValue.Off };
        item.Activated += (_, _) =>
        {
            bool value = item.State != NSCellStateValue.On;
            set(value);
            item.State = value ? NSCellStateValue.On : NSCellStateValue.Off;
        };
        menu.AddItem(item);
        return item;
    }

    /// <summary>Shared by the Slideshow menu's own Random Order item and the status bar's Random checkbox, so
    /// whichever one the user didn't just click still updates to match.</summary>
    private void SetRandomOrder(bool on)
    {
        _settings.SlideshowRandom = on;
        _statusBar.SetRandomChecked(on);
        if (_randomMenuItem != null) _randomMenuItem.State = on ? NSCellStateValue.On : NSCellStateValue.Off;
    }

    /// <summary>Shared by the status bar's Subfolders checkbox and the View menu's Include Subfolders item (Cmd+F),
    /// so whichever one the user didn't just use still updates to match - the same pattern as SetRandomOrder.</summary>
    private void SetIncludeSubfolders(bool on)
    {
        _subfolders.Set(on, _currentFolder);
        _statusBar.SetSubfoldersChecked(on);
        SyncViewMenu();
        if (_currentFolder != null) _ = NavigateAsync(_currentFolder, inPlace: true);
    }

    /// <summary>Shared by the status bar's Archives checkbox and View > Archives.</summary>
    private void SetArchives(bool on)
    {
        _settings.Archives = on;
        ApplyArchives();
    }

    /// <summary>An archive setting changed: the tree and the grid gain or lose the archives.</summary>
    private void ApplyArchives()
    {
        _scanner.Archives = _settings.Archives;
        _scanner.SlowArchives = _settings.SlowArchives;
        _statusBar.SetArchivesChecked(_settings.Archives);
        SyncViewMenu();
        // Switched off while looking inside an archive: step out to the folder it is in.
        if (!_settings.Archives && _currentFolder != null && ArchivePath.TrySplit(_currentFolder, out string archive, out _)
            && System.IO.Path.GetDirectoryName(archive) is { } folder)
            OpenFolder(folder);
        else if (_currentFolder != null) _ = NavigateAsync(_currentFolder, inPlace: true);
        _tree.RefreshAllLoaded();
    }

    /// <summary>An archive was written to or replaced: the same names may now be other pictures. (The watcher asks for
    /// a rescan right after, which reloads the grid.)</summary>
    private void OnArchiveChanged(string archive)
    {
        foreach (var item in _grid.Items.Where(i => i.Path.StartsWith(archive + System.IO.Path.DirectorySeparatorChar, PathUtil.Comparison)))
        {
            _grid.Invalidate(item.Path);
            _listing.Invalidate(item.Path);
            _preloadCache.Remove(item.Path);
            item.ResetThumbnail();
        }
    }

    /// <summary>View > Group by Folder: re-sorts what is on screen with or without the grouping (no rescan).</summary>
    private async Task SetGroupByFolderAsync(bool on)
    {
        _settings.GroupByFolder = on;
        ApplyGrouping();
        SyncViewMenu();
        if (_grid.Items.Count > 0) await _listing.SortAsync();
    }

    /// <summary>Points the listing's order and the grid's markers at the folder on screen, or switches grouping off
    /// (it needs Include Subfolders). Mirrors Windows' ApplyGrouping.</summary>
    private void ApplyGrouping()
    {
        string? root = _settings.GroupByFolder && _settings.IncludeSubfolders ? _currentFolder : null;
        _listing.SetGrouping(root);
        _grid.GroupLabeler = root == null ? null : index => index >= 0 && index < _grid.Items.Count
            ? FolderGroups.StartLabel(index > 0 ? _grid.Items[index - 1].Path : null, _grid.Items[index].Path, root)
            : null;
    }

    private void SyncSlideshowMenu()
    {
        if (_loopMenuItem == null) return;
        _loopMenuItem.State = _settings.SlideshowLoop ? NSCellStateValue.On : NSCellStateValue.Off;
        _randomMenuItem!.State = _settings.SlideshowRandom ? NSCellStateValue.On : NSCellStateValue.Off;
        _scaleUpMenuItem!.State = _settings.SlideshowScaleUp ? NSCellStateValue.On : NSCellStateValue.Off;
        _actualSizeMenuItem!.State = _settings.SlideshowActualSize ? NSCellStateValue.On : NSCellStateValue.Off;
        _autoAdvanceMenuItem!.State = _settings.SlideshowAutoAdvance ? NSCellStateValue.On : NSCellStateValue.Off;
        _fullScreenMenuItem!.State = _settings.SlideshowDefaultFullScreen ? NSCellStateValue.On : NSCellStateValue.Off;
        _statusBar.SetRandomChecked(_settings.SlideshowRandom);
    }

    /// <summary><paramref name="inPlace"/> only actually behaves differently if <paramref name="path"/> is the
    /// folder already on screen; otherwise it silently falls back to a full load, same as Windows' NavigateToAsync.</summary>
    private async Task NavigateAsync(string path, bool inPlace = false)
    {
        inPlace &= _currentFolder != null && PathUtil.SamePath(path, _currentFolder);
        _subfolders.BeforeNavigate(_currentFolder, path);
        _statusBar.SetSubfoldersChecked(_settings.IncludeSubfolders);
        SyncViewMenu();

        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        _currentFolder = path;
        _pinList.HighlightCurrent(path);
        _watcher.Stop();
        ApplyGrouping();                // before the comparer below is read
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

        var reading = new Progress<(string Name, int Percent)>(r =>
        {
            if (!cts.IsCancellationRequested && _isLoading) _statusBar.SetBusyMessage(DisplayText.ReadingArchive(r.Name, r.Percent));
        });
        var notes = new ScanNotes { Reading = (name, percent) => ((IProgress<(string, int)>)reading).Report((name, percent)) };
        // The browser has moved on: stop unpacking archives elsewhere (a slideshow may still be showing one).
        if (_slideshow == null)
        {
            string onDisk = ArchivePath.OnDisk(path);
            ArchiveStore.StopUnpacking(a => PathUtil.SamePath(a, onDisk) || PathUtil.IsSameOrDescendant(a, path));
        }

        List<string> files;
        try
        {
            files = await Task.Run(() => _scanner.Scan(path, recurse, cts.Token, progress, notes));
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

        _watcher.Archives = _settings.Archives;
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
        if (notes.Summary is { } left) _statusBar.AppendStatusText(left);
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

    /// <summary>. / , (View menu): selects the first image of the next or previous subfolder.
    /// <see cref="SubfolderJumper"/> decides which, and what to say.</summary>
    private void JumpToSubfolder(int direction)
    {
        if (!_settings.IncludeSubfolders)
        {
            AppKitFramework.NSBeep();
            _statusBar.SetStatusText(DisplayText.SubfolderJumpNeedsSubfolders);
            return;
        }
        var items = _grid.Items;
        if (items.Count == 0) return;
        var selected = _grid.SelectedItems().FirstOrDefault();
        int current = selected == null ? 0 : Math.Max(0, items.IndexOf(selected));
        var result = SubfolderJumper.Jump(items.Select(i => i.Path).ToList(), current, direction);
        if (result.ShouldBeep) AppKitFramework.NSBeep();
        else
        {
            _grid.Select([items[result.Index]]);
            _grid.ScrollIntoView(items[result.Index]);
        }
        _statusBar.SetStatusText(result.Message);   // after the selection, which refreshes the status text
    }

    private void UpdateStatus()
    {
        var selected = _grid.SelectedItems().ToList();
        string? name = selected.Count == 1 ? System.IO.Path.GetFileName(selected[0].Path) : null;
        var info = selected.Count == 1 ? selected[0].Loaded?.Info : null;
        _statusBar.SetStatusText(DisplayText.BrowserStatus(_grid.Items.Count, selected.Count, name, info));
        _statusBar.SetSlideshowEnabled(_grid.Items.Count > 0);
        SyncFileCommands(_fileItems, selected);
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
        if (_archivesMenuItem != null)
            _archivesMenuItem.State = _settings.Archives ? NSCellStateValue.On : NSCellStateValue.Off;
        if (_subfoldersMenuItem != null)
            _subfoldersMenuItem.State = _settings.IncludeSubfolders ? NSCellStateValue.On : NSCellStateValue.Off;
        if (_groupByFolderMenuItem != null)
        {
            _groupByFolderMenuItem.State = _settings.GroupByFolder ? NSCellStateValue.On : NSCellStateValue.Off;
            _groupByFolderMenuItem.Enabled = _settings.IncludeSubfolders;
        }
        if (_nextSubfolderMenuItem != null) _nextSubfolderMenuItem.Enabled = _settings.IncludeSubfolders;
        if (_previousSubfolderMenuItem != null) _previousSubfolderMenuItem.Enabled = _settings.IncludeSubfolders;
    }

    /// <summary>Cmd+, (AppMenu already wires the shortcut to this) - matches Windows' OnPreferences: nothing in
    /// <see cref="_settings"/>/<see cref="_types"/> changes unless the dialog returns accepted, since
    /// PreferencesWindow itself only commits on OK. Async so the file-types rescan/resort can be awaited rather
    /// than fired-and-forgotten, like Windows' own awaited resort task.</summary>
    public async void ShowSettings()
    {
        SortOrder oldSort = _listing.Order;
        bool oldSubfolders = _settings.IncludeSubfolders;
        SubfolderMode oldMode = _settings.IncludeSubfoldersMode;
        bool oldArchives = _settings.Archives, oldSlow = _settings.SlowArchives;

        var result = PreferencesWindow.Show(Window!, _settings, _types);
        if (!result.Accepted) return;

        _grid.ShowFilenamesChanged();
        SetInfoPanelVisible(_settings.InfoPanelVisible);
        UpdateInfoPanel();
        _statusBar.SetSubfoldersChecked(_settings.IncludeSubfolders);

        bool subfoldersChanged = _subfolders.AfterPreferences(oldSubfolders, oldMode, _currentFolder);
        var followUp = PreferencesFollowUp.From(result.FileTypesChanged, subfoldersChanged, oldSort, _settings.SortOrder);
        if (followUp.Sort == SortFollowUp.SetOrder) _listing.SetOrder(_settings.SortOrder);
        else if (followUp.Sort == SortFollowUp.Resort) await _listing.SortAsync();
        SyncViewMenu();
        SyncSlideshowMenu();

        CaptureSessionState();
        if (!SettingsStore.Save(_settings, AppPaths.SettingsPath))
            _statusBar.SetStatusText(DisplayText.PreferencesNotSaved(AppPaths.SettingsPath));
        MacSettings.Save(AppDelegate.MacSettings, AppPaths.MacSettingsPath);

        // A changed file-type list or subfolders setting actually changes which files are in the grid - a real
        // rescan, not just a re-sort of what's already there (matches Windows' OnPreferences).
        if (_settings.Archives != oldArchives || _settings.SlowArchives != oldSlow) ApplyArchives();   // rescans, so it covers the case below
        else if (followUp.Rescan && _currentFolder != null) _ = NavigateAsync(_currentFolder, inPlace: false);
        else _statusBar.SetStatusText(DisplayText.PreferencesSaved);
    }

    /// <summary>Settings that aren't shown anywhere in Preferences and so would otherwise only ever reflect
    /// whatever they were at launch: the folder on screen (General tab's "last folder" startup option needs it)
    /// and the tree/info-panel column widths (dragging the split view's dividers doesn't write to AppSettings as
    /// it happens, unlike the thumbnail-size slider or sort order, which already save themselves immediately).
    /// Call before any save, matching Windows' CaptureSessionState.</summary>
    private void CaptureSessionState()
    {
        if (_currentFolder != null) _settings.LastFolderPath = _currentFolder;
        if (_pinScrollView?.Superview is { } treeColumn) _settings.FolderTreeWidth = treeColumn.Frame.Width;
        if (_settings.InfoPanelVisible && _infoPanel.View.Frame.Width > 0) _settings.InfoPanelWidth = _infoPanel.View.Frame.Width;
    }

    private ColumnSplitDelegate? _splitDelegate;

    /// <summary>Restoring the autosaved window frame (just above) resizes the split view after BuildContent laid it
    /// out, and NSSplitView spreads that change over every column proportionally - so the tree column no longer had
    /// FolderTreeWidth when the window appeared. Re-apply the saved widths now, and from then on let only the grid
    /// absorb window resizes (as Windows' star-sized grid column does).</summary>
    private void ApplyColumnWidths()
    {
        if (_infoPanel.View.Superview is not NSSplitView split) return;
        _splitDelegate = new ColumnSplitDelegate(_infoPanel.View, _pinScrollView?.Superview);
        split.Delegate = _splitDelegate;
        split.SetPositionOfDivider((nfloat)_settings.FolderTreeWidth, 0);
        if (_settings.InfoPanelVisible)
            split.SetPositionOfDivider((nfloat)(split.Frame.Width - _settings.InfoPanelWidth - split.DividerThickness), 1);
    }

    private sealed class ColumnSplitDelegate : NSSplitViewDelegate
    {
        private readonly NSView _info;
        private readonly NSView? _tree;
        public ColumnSplitDelegate(NSView info, NSView? tree) { _info = info; _tree = tree; }
        public override bool ShouldAdjustSize(NSSplitView splitView, NSView view) => view != _info && view != _tree;
    }

    /// <summary>Called by AppDelegate.WillTerminate just before it saves - without this, LastFolderPath/
    /// FolderTreeWidth/InfoPanelWidth would only ever get as fresh as the last time Preferences happened to be
    /// opened (or never, for a session that never opens it).</summary>
    public void PrepareForQuit() => CaptureSessionState();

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

    private static NSWindow CreateWindow(AppSettings settings, PinnedFolders pins, FolderTreeController tree, PinListController pinList,
        ThumbnailGridController grid, StatusBarController statusBar, InfoPanelController infoPanel,
        out NSScrollView pinScrollView, out NSView pinDivider, out NSScrollView treeScrollView)
    {
        var contentRect = new CGRect(0, 0, settings.MainWindowWidth, settings.MainWindowHeight);
        var window = new NSWindow(contentRect,
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable,
            NSBackingStore.Buffered, false)
        {
            Title = "Emberlight",
            ContentView = BuildContent(contentRect, settings, pins, tree, pinList, grid, statusBar, infoPanel,
                out pinScrollView, out pinDivider, out treeScrollView),
        };
        return window;
    }

    private static NSView BuildContent(CGRect contentRect, AppSettings settings, PinnedFolders pins, FolderTreeController tree,
        PinListController pinList, ThumbnailGridController grid, StatusBarController statusBar, InfoPanelController infoPanel,
        out NSScrollView pinScrollView, out NSView pinDivider, out NSScrollView treeScrollView)
    {
        var root = new DropTargetView(contentRect);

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

        // The tree column: the pin list (collapsed to zero height until something is pinned) above a 1px divider
        // above the folder tree, which fills the rest - matches Windows' PinList/divider/TreeView stack. The
        // height only needs the pin *count* (already known from settings), not the labels - Rebuild() itself
        // waits until the column has its real width (below), or the cell text field's initial frame is computed
        // from the column's placeholder width and never recovers (confirmed: blank pin text until the next
        // Rebuild - e.g. a rename - by which point the column width is already correct).
        double pinHeight = PinListHeight(pins.Count);
        var treeColumn = new NSView(new CGRect(0, 0, treeWidth, splitHeight))
        {
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };

        // Captured into locals before use in the closures below - an out parameter (needed so the caller can
        // keep these for later resizing; see UpdatePinListLayout) can't be referenced inside a lambda.
        var pinScroll = Scrollable(pinList.View, new CGRect(0, splitHeight - pinHeight, treeWidth, pinHeight));
        pinScrollView = pinScroll;
        pinScroll.AutoresizingMask = NSViewResizingMask.WidthSizable;   // fixed to the top, fixed height
        // Scrollable() doesn't set these (tree/grid never need pixel-exact sizing), but PinListHeight below sizes
        // this scroll view to *exactly* fit a given row count with no slack to spare - the classic bezel border
        // NSScrollView otherwise draws by default eats a couple of px off each edge, which was just enough on its
        // own to make the content taller than the visible area and trigger a scrollbar with nothing to scroll.
        pinScroll.BorderType = NSBorderType.NoBorder;
        pinScroll.AutomaticallyAdjustsContentInsets = false;
        pinScroll.ContentInsets = new NSEdgeInsets(0, 0, 0, 0);
        pinScroll.Hidden = pinHeight <= 0;
        pinScroll.ContentView.PostsFrameChangedNotifications = true;
        NSNotificationCenter.DefaultCenter.AddObserver(NSView.FrameChangedNotification,
            _ => pinList.FitColumnToWidth(pinScroll.ContentView.Bounds.Width), pinScroll.ContentView);
        pinList.FitColumnToWidth(pinScroll.ContentView.Bounds.Width);
        pinList.Rebuild();   // only now does the column have its real width - see the comment above pinHeight

        pinDivider = new NSBox(new CGRect(0, splitHeight - pinHeight - DividerHeight, treeWidth, DividerHeight))
        {
            BoxType = NSBoxType.NSBoxSeparator,
            AutoresizingMask = NSViewResizingMask.WidthSizable,
            Hidden = pinHeight <= 0,
        };

        double treeTop = pinHeight > 0 ? pinHeight + DividerHeight : 0;
        var treeScroll = Scrollable(tree.View, new CGRect(0, 0, treeWidth, splitHeight - treeTop));
        treeScrollView = treeScroll;
        treeScroll.ContentView.PostsFrameChangedNotifications = true;
        NSNotificationCenter.DefaultCenter.AddObserver(NSView.FrameChangedNotification,
            _ => tree.FitColumnToWidth(treeScroll.ContentView.Bounds.Width), treeScroll.ContentView);
        tree.FitColumnToWidth(treeScroll.ContentView.Bounds.Width);

        treeColumn.AddSubview(pinScroll);
        treeColumn.AddSubview(pinDivider);
        treeColumn.AddSubview(treeScroll);
        split.AddSubview(treeColumn);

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
