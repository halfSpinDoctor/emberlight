using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Emberlight.App.Services;

/// <summary>Show in Explorer: opens a folder window with the files highlighted (the Mac's Show in Finder).</summary>
public static class ExplorerShell
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folderPidl, uint count, IntPtr[]? itemPidls, uint flags);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    /// <summary>One Explorer window per folder, with that folder's files selected. Call it on the UI thread (the shell wants an STA).</summary>
    public static void Reveal(IEnumerable<string> paths)
    {
        foreach (var group in paths.GroupBy(p => Path.GetDirectoryName(p) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var files = group.ToList();
            if (!TryReveal(group.Key, files)) Fallback(files[0]);
        }
    }

    private static bool TryReveal(string folder, List<string> files)
    {
        var pidls = new List<IntPtr>();
        IntPtr folderPidl = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(folder, IntPtr.Zero, out folderPidl, 0, out _) != 0) return false;
            foreach (string file in files)
                if (SHParseDisplayName(file, IntPtr.Zero, out IntPtr pidl, 0, out _) == 0) pidls.Add(pidl);
            if (pidls.Count == 0) return false;
            // The children are the last ID of each full item ID (they are relative to the folder).
            var relative = pidls.Select(ILFindLastID).ToArray();
            return SHOpenFolderAndSelectItems(folderPidl, (uint)relative.Length, relative, 0) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            return false;
        }
        finally
        {
            foreach (var pidl in pidls) ILFree(pidl);
            if (folderPidl != IntPtr.Zero) ILFree(folderPidl);
        }
    }

    private static void Fallback(string file)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
