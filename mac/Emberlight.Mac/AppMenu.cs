using System.Reflection;
using Emberlight.Core;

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
        about.Activated += (_, _) => ShowAbout();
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

    /// <summary>The standard About panel shows "Version <ApplicationVersion> (<Version>)". By default those come from
    /// Info.plist (a fixed "0.1" and build number "1"), so pass the real values: the app version and the git commit
    /// the build was made from (the same split Windows' About box uses, via Core's BuildVersion).</summary>
    private static void ShowAbout()
    {
        var info = typeof(AppMenu).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        var build = BuildVersion.Parse(info?.InformationalVersion);
        var options = new NSMutableDictionary();
        options["ApplicationVersion"] = new NSString(build.Version);
        // An empty string hides the parenthesised part when the commit is unknown (e.g. built outside git).
        options["Version"] = new NSString(build.ShortCommit ?? "");
        NSApplication.SharedApplication.OrderFrontStandardAboutPanelWithOptions(options);
    }
}
