using Emberlight.Core;

namespace Emberlight.Mac;

[Register("AppDelegate")]
public sealed class AppDelegate : NSApplicationDelegate
{
    private AppSettings _settings = new();

    /// <summary>The Mac-only settings (<see cref="MacSettings"/>); shared by the preferences window and slideshow.</summary>
    internal static MacSettings MacSettings { get; private set; } = new();
    private MainWindowController? _mainWindow;

    /// <summary>Files/folders from "Open With" or a double-click, if <see cref="OpenUrls"/> fires before
    /// <see cref="DidFinishLaunching"/> builds the window - macOS doesn't guarantee the order, unlike Windows
    /// where the command line is just read directly in Program.cs before anything else exists.</summary>
    private IReadOnlyList<string> _pendingOpenPaths = [];

    public override void DidFinishLaunching(NSNotification notification)
    {
        // AppKit otherwise auto-injects "Show Tab Bar"/"Show All Tabs" into a menu - this is a single-window
        // app with no use for native window tabbing. Must be set before any window is created.
        NSWindow.AllowsAutomaticWindowTabbing = false;

        _settings = SettingsStore.Load(AppPaths.SettingsPath);
        MacSettings = MacSettings.Load(AppPaths.MacSettingsPath);

        _mainWindow = new MainWindowController(_settings);

        var mainMenu = AppMenu.Build(_mainWindow.ShowSettings);
        mainMenu.AddItem(_mainWindow.BuildFileMenu());
        mainMenu.AddItem(_mainWindow.BuildImageMenu());
        mainMenu.AddItem(_mainWindow.BuildViewMenu());
        mainMenu.AddItem(_mainWindow.BuildSlideshowMenu());
        NSApplication.SharedApplication.MainMenu = mainMenu;

        _mainWindow.ShowWindow(_pendingOpenPaths);
        UpscaleService.WarmUpIfEnabled();
    }

    public override void WillTerminate(NSNotification notification)
    {
        _mainWindow?.PrepareForQuit();
        SettingsStore.Save(_settings, AppPaths.SettingsPath);
        MacSettings.Save(MacSettings, AppPaths.MacSettingsPath);
        UpscaleService.ShutdownIfCreated();   // deletes the temporary upscale cache
        ArchiveStore.Clear();                 // and what was unpacked from archives (.NET's ProcessExit may not run here)
    }

    /// <summary>"Open With", a double-click, or dragging files onto the Dock icon - the Mac equivalent of Windows'
    /// command-line args (StartupArgs.Plan). Also fires for a second file opened while already running.</summary>
    public override void OpenUrls(NSApplication application, NSUrl[] urls)
    {
        var paths = urls.Select(u => u.Path).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        if (_mainWindow == null) _pendingOpenPaths = paths;
        else
        {
            _mainWindow.Reopen();   // the window may have been closed; don't load into it unseen
            _mainWindow.OpenStartupPaths(paths);
        }
    }

    /// <summary>A click on the Dock icon (or opening the app again) while it is running: bring back a closed main
    /// window, as Mac apps do.</summary>
    public override bool ApplicationShouldHandleReopen(NSApplication sender, bool hasVisibleWindows)
    {
        if (!hasVisibleWindows) _mainWindow?.Reopen();
        return true;
    }
}
