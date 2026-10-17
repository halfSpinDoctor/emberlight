using Emberlight.Core;

namespace Emberlight.Mac;

[Register("AppDelegate")]
public sealed class AppDelegate : NSApplicationDelegate
{
    private AppSettings _settings = new();
    private MainWindowController? _mainWindow;

    public override void DidFinishLaunching(NSNotification notification)
    {
        _settings = SettingsStore.Load(AppPaths.SettingsPath);

        NSApplication.SharedApplication.MainMenu = AppMenu.Build(ShowSettings);

        _mainWindow = new MainWindowController(_settings);
        _mainWindow.ShowWindow();
    }

    public override void WillTerminate(NSNotification notification)
    {
        SettingsStore.Save(_settings, AppPaths.SettingsPath);
    }

    private static void ShowSettings()
    {
        // The settings window arrives in a later phase.
    }
}
