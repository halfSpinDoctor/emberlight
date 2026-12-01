namespace Emberlight.Core;

/// <summary>
/// "Group by Folder" for the browser with Include subfolders on: the images are kept together by the folder they belong
/// to, one level deep. The folder on screen's own images come first, then each of its subfolders' images (everything
/// inside <c>Sub\Deeper\</c> belongs to <c>Sub</c>), the subfolders in natural name order, and the chosen sort order
/// applies inside each group. The grid marks the first image of each subfolder's group.
/// </summary>
public static class FolderGroups
{
    /// <summary>
    /// The group <paramref name="path"/> belongs to: null for the images directly in <paramref name="root"/>, else the
    /// name of the subfolder of <paramref name="root"/> it is inside.
    /// </summary>
    public static string? GroupOf(string path, string root)
    {
        string prefix = PathUtil.TrimSeparators(root);
        if (path.Length <= prefix.Length + 1 || !path.StartsWith(prefix, PathUtil.Comparison)) return null;
        if (path[prefix.Length] is not ('\\' or '/')) return null;
        int start = prefix.Length + 1;
        int end = path.IndexOfAny(['\\', '/'], start);
        return end < 0 ? null : path.Substring(start, end - start);   // no further separator: a file directly in root
    }

    /// <summary>
    /// The label for the marker on <paramref name="path"/> when it is the first image of a subfolder's group: the
    /// subfolder's name. Null if it continues the group of <paramref name="previousPath"/>, or is in the folder itself
    /// (the folder on screen needs no label). Nothing before it (<c>previousPath</c> null) counts as the folder itself.
    /// </summary>
    public static string? StartLabel(string? previousPath, string path, string root)
    {
        string? group = GroupOf(path, root);
        if (group == null) return null;
        string? before = previousPath == null ? null : GroupOf(previousPath, root);
        return PathUtil.Comparer.Equals(group, before) ? null : group;
    }

    /// <summary>Orders by group (the folder itself first, then subfolders in natural order), then by <paramref name="inner"/>.</summary>
    public static IComparer<string> Comparer(IComparer<string> inner, string root)
        => System.Collections.Generic.Comparer<string>.Create((a, b) =>
        {
            string? ga = GroupOf(a, root), gb = GroupOf(b, root);
            if (ga != null || gb != null)
            {
                if (ga == null) return -1;
                if (gb == null) return 1;
                int c = NaturalStringComparer.Instance.Compare(ga, gb);
                if (c != 0) return c;
            }
            return inner.Compare(a, b);
        });
}
