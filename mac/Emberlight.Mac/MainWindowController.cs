using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>The browser window skeleton: a split view (folder tree | thumbnail grid | info panel, all placeholders
/// until Phase 2) above a status bar placeholder. Size and position are handed to AppKit's own frame-autosave
/// mechanism, so after the first launch macOS remembers both without any help from <see cref="AppSettings"/>.</summary>
internal sealed class MainWindowController : NSWindowController
{
    private const string AutosaveName = "MainWindow";
    private const double StatusBarHeight = 36;

    public MainWindowController(AppSettings settings) : base(CreateWindow(settings))
    {
        WindowFrameAutosaveName = AutosaveName;
    }

    public void ShowWindow() => Window!.MakeKeyAndOrderFront(null);

    private static NSWindow CreateWindow(AppSettings settings)
    {
        var contentRect = new CGRect(0, 0, settings.MainWindowWidth, settings.MainWindowHeight);
        var window = new NSWindow(contentRect,
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable,
            NSBackingStore.Buffered, false)
        {
            Title = "Emberlight",
            ContentView = BuildContent(contentRect, settings),
        };
        return window;
    }

    private static NSView BuildContent(CGRect contentRect, AppSettings settings)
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

        split.AddSubview(PlaceholderPane("Folders", new CGRect(0, 0, treeWidth, splitHeight)));
        split.AddSubview(PlaceholderPane("Thumbnails", new CGRect(0, 0, gridWidth, splitHeight)));
        split.AddSubview(PlaceholderPane("Info", new CGRect(0, 0, infoWidth, splitHeight)));

        var status = PlaceholderPane("Status bar", new CGRect(0, 0, contentRect.Width, StatusBarHeight));
        status.AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.MaxYMargin;

        root.AddSubview(split);
        root.AddSubview(status);
        return root;
    }

    private static NSBox PlaceholderPane(string label, CGRect frame) => new(frame)
    {
        Title = label,
        TitlePosition = NSTitlePosition.AtTop,
        BoxType = NSBoxType.NSBoxPrimary,
        AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
    };
}
