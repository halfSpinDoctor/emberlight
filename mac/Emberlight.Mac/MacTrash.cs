using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>Moves files to the macOS Trash (Core's <see cref="IRecycleBin"/>, as Windows' Recycle Bin does). Not every
/// volume has a Trash (network shares often don't): <see cref="TrashOrDelete"/> then does what Finder does and offers to
/// delete the files immediately instead. One instance per delete command, since it remembers what it couldn't trash.</summary>
internal sealed class MacTrash : IRecycleBin
{
    /// <summary>The files <see cref="TryDelete"/> couldn't move to the Trash.</summary>
    public List<string> Untrashable { get; } = new();

    /// <summary>The system's reason for the first of them.</summary>
    public string? FirstError { get; private set; }

    public bool TryDelete(string path, out string? error)
    {
        try
        {
            if (NSFileManager.DefaultManager.TrashItem(NSUrl.FromFilename(path), out _, out NSError? nsError))
            {
                error = null;
                return true;
            }
            error = nsError?.LocalizedDescription ?? "The file could not be moved to the Trash.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
        }
        Untrashable.Add(path);
        FirstError ??= error;
        return false;
    }

    /// <summary>
    /// Moves each file to the Trash. Those the Trash can't take (no Trash on their volume, or the system refused) are
    /// listed in one Finder-style warning: "Delete Immediately" removes them for good, Cancel (the default) leaves them.
    /// <paramref name="removed"/> runs for every file that is gone. <paramref name="beforeAsk"/>/<paramref name="afterAsk"/>
    /// bracket the warning (the slideshow lowers its window so the alert isn't hidden behind it).
    /// </summary>
    public static DeleteResult TrashOrDelete(IReadOnlyList<string> paths, Action<string> removed,
        Action? beforeAsk = null, Action? afterAsk = null)
    {
        var bin = new MacTrash();
        var done = new List<string>();
        var trashed = FileDeletion.Delete(paths, bin, path => { done.Add(path); removed(path); });
        if (bin.Untrashable.Count == 0) return trashed;

        beforeAsk?.Invoke();
        bool delete;
        try { delete = ConfirmDeleteImmediately(bin.Untrashable, bin.FirstError); }
        finally { afterAsk?.Invoke(); }
        if (!delete) return new DeleteResult(done, 0, null);

        int failed = 0;
        string? firstError = null;
        foreach (string path in bin.Untrashable)
        {
            try
            {
                File.Delete(path);
                done.Add(path);
                removed(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                firstError ??= ex.Message;
            }
        }
        return new DeleteResult(done, failed, firstError);
    }

    private static bool ConfirmDeleteImmediately(IReadOnlyList<string> paths, string? reason)
    {
        string what = paths.Count == 1 ? $"\"{Path.GetFileName(paths[0])}\"" : $"{paths.Count} files";
        var alert = new NSAlert
        {
            AlertStyle = NSAlertStyle.Warning,
            MessageText = $"{what} can't be moved to the Trash. Do you want to delete {(paths.Count == 1 ? "it" : "them")} immediately?",
            InformativeText = (string.IsNullOrEmpty(reason) ? "" : reason + "\n\n") + "You can't undo this action.",
        };
        alert.AddButton("Cancel");               // the default button: deleting for good has to be chosen on purpose
        alert.AddButton("Delete Immediately");
        return alert.RunModal() == (nint)NSAlertButtonReturn.Second;
    }
}
