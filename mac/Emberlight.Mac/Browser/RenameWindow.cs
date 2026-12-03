using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>
/// Asks for a file's new name - the Mac equivalent of Windows' RenameWindow. The name is checked as it is typed
/// (<see cref="FileRename.Problem"/> with <see cref="Rules"/>) and Rename is greyed out while it is invalid; a changed
/// extension is confirmed before the dialog closes. The rename itself is left to the caller.
/// </summary>
internal static class RenameWindow
{
    /// <summary>What macOS (APFS/HFS+) allows in a name: no "/" (the path separator) or ":" (Finder shows "/" as ":"),
    /// no reserved names, a trailing dot is fine, 255 UTF-8 bytes.</summary>
    public static readonly FileNameRules Rules = new("/:", [], NoTrailingDot: false, MaxNameLength: 255,
        NameLengthUnit.Utf8Bytes, "macOS");

    private const double Width = 400, Height = 150, Margin = 16;

    /// <param name="isShown">Whether the browser shows files with a given name (by its extension).</param>
    /// <returns>The cleaned new name, or null if cancelled.</returns>
    public static string? Show(NSWindow owner, string path, Func<string, bool> isShown)
    {
        string name = System.IO.Path.GetFileName(path);

        var label = new NSTextField(new CGRect(Margin, Height - 34, 200, 17))
        {
            StringValue = "New name:",
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
        };
        var nameBox = new NSTextField(new CGRect(Margin, Height - 58, Width - Margin * 2, 24)) { StringValue = name };
        var problemText = new NSTextField(new CGRect(Margin, Height - 98, Width - Margin * 2, 34))
        {
            StringValue = "",
            Bordered = false,
            Editable = false,
            DrawsBackground = false,
            Font = NSFont.SystemFontOfSize(11)!,
            TextColor = NSColor.SystemRed,
            LineBreakMode = NSLineBreakMode.ByWordWrapping,
        };

        var window = new NSWindow(new CGRect(0, 0, Width, Height),
            NSWindowStyle.Titled | NSWindowStyle.Closable, NSBackingStore.Buffered, false)
        {
            Title = "Rename",
        };
        var ownerFrame = owner.Frame;
        window.SetFrameOrigin(new CGPoint(
            ownerFrame.X + (ownerFrame.Width - Width) / 2, ownerFrame.Y + (ownerFrame.Height - Height) / 2));

        string? result = null;
        string escapeKey = ((char)27).ToString();
        var cancel = new NSButton(new CGRect(Width - Margin - 176, 14, 88, 28)) { Title = "Cancel", KeyEquivalent = escapeKey };
        cancel.Activated += (_, _) => NSApplication.SharedApplication.StopModalWithCode((nint)NSModalResponse.Cancel);
        var rename = new NSButton(new CGRect(Width - Margin - 88, 14, 88, 28)) { Title = "Rename", KeyEquivalent = "\r" };
        rename.Activated += (_, _) =>
        {
            string typed = nameBox.StringValue;
            if (FileRename.Problem(path, typed, Rules) is { } problem)    // the folder may have changed since the last keystroke
            {
                problemText.StringValue = problem;
                return;
            }
            if (FileRename.ExtensionChangeQuestion(path, typed, isShown(FileRename.Clean(typed))) is { } question)
            {
                var alert = new NSAlert { AlertStyle = NSAlertStyle.Warning, MessageText = question };
                alert.AddButton("Yes");
                alert.AddButton("No");
                if (alert.RunModal() != (nint)NSAlertButtonReturn.First)
                {
                    window.MakeFirstResponder(nameBox);
                    return;
                }
            }
            result = FileRename.Clean(typed);
            NSApplication.SharedApplication.StopModalWithCode((nint)NSModalResponse.OK);
        };

        void Validate()
        {
            string? problem = FileRename.Problem(path, nameBox.StringValue, Rules);
            problemText.StringValue = problem ?? "";
            rename.Enabled = problem == null;
        }
        nameBox.Changed += (_, _) => Validate();

        var content = new NSView(new CGRect(0, 0, Width, Height));
        content.AddSubview(label);
        content.AddSubview(nameBox);
        content.AddSubview(problemText);
        content.AddSubview(cancel);
        content.AddSubview(rename);
        window.ContentView = content;

        window.MakeKeyAndOrderFront(null);
        window.MakeFirstResponder(nameBox);
        // Select the name without its extension, so typing replaces the name and keeps the extension.
        var (start, length) = FileRename.StemSelection(name);
        if (nameBox.CurrentEditor is { } editor) editor.SelectedRange = new NSRange(start, length);
        NSApplication.SharedApplication.RunModalForWindow(window);
        window.Close();
        return result;
    }
}
