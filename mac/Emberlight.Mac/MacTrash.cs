using Emberlight.Core;

namespace Emberlight.Mac;

/// <summary>Moves files to the macOS Trash (Core's <see cref="IRecycleBin"/>, as Windows' Recycle Bin does). A file on
/// a volume with no Trash (some network shares) fails with the system's message, which the browser shows.</summary>
internal sealed class MacTrash : IRecycleBin
{
    public static MacTrash Instance { get; } = new();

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
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            return false;
        }
    }
}
