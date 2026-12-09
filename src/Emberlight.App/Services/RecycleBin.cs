using System.IO;
using Emberlight.Core;
using Microsoft.VisualBasic.FileIO;

namespace Emberlight.App.Services;

/// <summary>Moves files to the Windows Recycle Bin. <see cref="TryDelete"/> must only get files for which
/// <see cref="CanRecycle"/> is true; <c>FileDeletion.Run</c> takes care of that.</summary>
public sealed class RecycleBin : IRecycleBin
{
    public static readonly RecycleBin Instance = new();

    private RecycleBin() { }

    /// <summary>Only local fixed drives have a Recycle Bin. UNC shares, mapped network drives and removable drives (USB
    /// sticks) don't: the shell deletes there for good, without a word. Unknown means no (asking too often is the safe side).</summary>
    public bool CanRecycle(string path)
    {
        try
        {
            string root = Path.GetPathRoot(path) ?? "";
            if (root.StartsWith(@"\\?\") && !root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) root = root[4..];
            if (root.StartsWith(@"\\") || root.Length < 2 || root[1] != ':') return false;   // a UNC share
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool TryDelete(string path, out string? error)
    {
        try
        {
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin,
                UICancelOption.ThrowException);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
