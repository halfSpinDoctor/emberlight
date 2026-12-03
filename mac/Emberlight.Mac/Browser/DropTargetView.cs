namespace Emberlight.Mac;

/// <summary>The main window's content view, made a drop target for files and folders dragged in from Finder (or
/// anywhere): the Mac equivalent of Windows' AllowDrop window. The grid, tree and the other views don't register for
/// drags themselves, so AppKit hands a drop on any of them to this ancestor.</summary>
internal sealed class DropTargetView : NSView
{
    /// <summary>The paths dropped (always at least one).</summary>
    public Action<IReadOnlyList<string>>? Dropped;

    public DropTargetView(CGRect frame) : base(frame)
    {
        RegisterForDraggedTypes(["public.file-url"]);
    }

    public override NSDragOperation DraggingEntered(INSDraggingInfo sender)
        => PathsOf(sender).Count > 0 ? NSDragOperation.Link : NSDragOperation.None;

    public override NSDragOperation DraggingUpdated(INSDraggingInfo sender) => DraggingEntered(sender);

    public override bool PerformDragOperation(INSDraggingInfo sender)
    {
        var paths = PathsOf(sender);
        if (paths.Count == 0) return false;
        Dropped?.Invoke(paths);
        return true;
    }

    private static List<string> PathsOf(INSDraggingInfo info)
    {
        var paths = new List<string>();
        foreach (var item in info.DraggingPasteboard.PasteboardItems ?? [])
            if (item.GetStringForType("public.file-url") is { } url && NSUrl.FromString(url)?.Path is { } path)
                paths.Add(path);
        return paths;
    }
}
