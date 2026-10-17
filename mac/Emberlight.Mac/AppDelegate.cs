using Emberlight.Core;

namespace Emberlight.Mac;

[Register("AppDelegate")]
public sealed class AppDelegate : NSApplicationDelegate
{
    private AppSettings _settings = new();
    private MainWindowController? _mainWindow;

    public override void DidFinishLaunching(NSNotification notification)
    {
        // AppKit otherwise auto-injects "Show Tab Bar"/"Show All Tabs" into a menu - this is a single-window
        // app with no use for native window tabbing. Must be set before any window is created.
        NSWindow.AllowsAutomaticWindowTabbing = false;

        _settings = SettingsStore.Load(AppPaths.SettingsPath);

        _mainWindow = new MainWindowController(_settings);

        var mainMenu = AppMenu.Build(_mainWindow.ShowSettings);
        mainMenu.AddItem(_mainWindow.BuildFileMenu());
        mainMenu.AddItem(_mainWindow.BuildViewMenu());
        mainMenu.AddItem(_mainWindow.BuildSlideshowMenu());
        NSApplication.SharedApplication.MainMenu = mainMenu;

        _mainWindow.ShowWindow();
    }

    public override void WillTerminate(NSNotification notification)
    {
        _mainWindow?.PrepareForQuit();
        SettingsStore.Save(_settings, AppPaths.SettingsPath);
    }
}
