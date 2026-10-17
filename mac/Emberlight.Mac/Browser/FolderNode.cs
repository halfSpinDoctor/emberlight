namespace Emberlight.Mac;

/// <summary>One row of the folder tree. <see cref="NSOutlineView"/> needs its items as objects (for identity -
/// expand state, selection - across reloads), so this wraps a path the way Windows' TreeViewItem.Tag does.</summary>
internal sealed class FolderNode : NSObject
{
    public string Path { get; }
    public string Label { get; }
    public FolderNode? Parent { get; }
    public List<FolderNode> Children { get; } = new();
    public bool ChildrenLoaded { get; set; }

    public FolderNode(string path, string label, FolderNode? parent)
    {
        Path = path;
        Label = label;
        Parent = parent;
    }

    /// <summary>This node and every node above it, for <see cref="ClickExpandTracker{TNode}.Click"/>.</summary>
    public IEnumerable<FolderNode> SelfAndAncestors()
    {
        for (var n = this; n != null; n = n.Parent) yield return n;
    }
}
