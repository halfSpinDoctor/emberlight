using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// Rename Pin dialog (a pin's "Rename Pin…" or F2 in the pin list) - the Mac equivalent of Windows' PinNameWindow.
/// Starts with the pin's currently shown label, pre-selected; OK always returns whatever text is typed, including
/// blank - turning that back into the automatic label is <see cref="PinnedFolders.Rename"/>'s job, not this
/// dialog's (it has no validation of its own, matching Windows).
/// </summary>
internal static class PinNameWindow
{
    private const double Width = 360, Height = 160, Margin = 16;

    /// <summary>Shows the dialog modally over <paramref name="owner"/>; returns the typed name, or null if cancelled.</summary>
    public static string? Show(NSWindow owner, string path, string shown)
    {
        var nameLabel = new NSTextField(new CGRect(Margin, Height - 34, 60, 17))
        {
            StringValue = "Name:",
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
        };
        var nameBox = new NSTextField(new CGRect(Margin, Height - 58, Width - Margin * 2, 24)) { StringValue = shown };
        var pathText = new NSTextField(new CGRect(Margin, Height - 80, Width - Margin * 2, 16))
        {
            StringValue = path,
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            Font = NSFont.SystemFontOfSize(11)!,
            TextColor = NSColor.SecondaryLabel,
            LineBreakMode = NSLineBreakMode.TruncatingMiddle,
        };
        var hintText = new NSTextField(new CGRect(Margin, Height - 112, Width - Margin * 2, 30))
        {
            StringValue = PinnedFolders.RenameHint,
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            Font = NSFont.SystemFontOfSize(11)!,
            TextColor = NSColor.SecondaryLabel,
            LineBreakMode = NSLineBreakMode.ByWordWrapping,
        };

        var window = new NSWindow(new CGRect(0, 0, Width, Height),
            NSWindowStyle.Titled | NSWindowStyle.Closable, NSBackingStore.Buffered, false)
        {
            Title = "Rename Pin",
        };
        var ownerFrame = owner.Frame;
        window.SetFrameOrigin(new CGPoint(
            ownerFrame.X + (ownerFrame.Width - Width) / 2, ownerFrame.Y + (ownerFrame.Height - Height) / 2));

        string? result = null;
        string escapeKey = ((char)27).ToString();
        var cancel = new NSButton(new CGRect(Width - Margin - 164, 14, 76, 28)) { Title = "Cancel", KeyEquivalent = escapeKey };
        cancel.Activated += (_, _) => NSApplication.SharedApplication.StopModalWithCode((nint)NSModalResponse.Cancel);
        var ok = new NSButton(new CGRect(Width - Margin - 76, 14, 76, 28)) { Title = "OK", KeyEquivalent = "\r" };
        ok.Activated += (_, _) =>
        {
            result = nameBox.StringValue;
            NSApplication.SharedApplication.StopModalWithCode((nint)NSModalResponse.OK);
        };

        var content = new NSView(new CGRect(0, 0, Width, Height));
        content.AddSubview(nameLabel);
        content.AddSubview(nameBox);
        content.AddSubview(pathText);
        content.AddSubview(hintText);
        content.AddSubview(cancel);
        content.AddSubview(ok);
        window.ContentView = content;

        window.MakeKeyAndOrderFront(null);
        window.MakeFirstResponder(nameBox);
        nameBox.SelectText(null);
        NSApplication.SharedApplication.RunModalForWindow(window);
        window.Close();
        return result;
    }
}
