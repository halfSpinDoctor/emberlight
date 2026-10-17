namespace Emberlight.Mac;

/// <summary>The Emberlight application menu (About, Settings, Quit). Other top-level menus (File, View, Window...)
/// are added as the commands behind them land in later phases.</summary>
internal static class AppMenu
{
    public static NSMenu Build(Action showSettings)
    {
        var mainMenu = new NSMenu();

        var appMenuItem = new NSMenuItem();
        mainMenu.AddItem(appMenuItem);

        var appMenu = new NSMenu("Emberlight");
        appMenuItem.Submenu = appMenu;

        var about = new NSMenuItem("About Emberlight");
        about.Activated += (_, _) => NSApplication.SharedApplication.OrderFrontStandardAboutPanel(null);
        appMenu.AddItem(about);

        appMenu.AddItem(NSMenuItem.SeparatorItem);

        var settings = new NSMenuItem("Settings…") { KeyEquivalent = "," };
        settings.Activated += (_, _) => showSettings();
        appMenu.AddItem(settings);

        appMenu.AddItem(NSMenuItem.SeparatorItem);

        var quit = new NSMenuItem("Quit Emberlight") { KeyEquivalent = "q" };
        quit.Activated += (_, _) => NSApplication.SharedApplication.Terminate(NSApplication.SharedApplication);
        appMenu.AddItem(quit);

        return mainMenu;
    }
}
