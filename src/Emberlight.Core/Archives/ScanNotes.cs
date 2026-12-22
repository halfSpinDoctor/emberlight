namespace Emberlight.Core;

/// <summary>What a scan had to leave out of archives, for the status bar.</summary>
public sealed class ScanNotes
{
    public int ProtectedFiles { get; private set; }
    public int UnreadableArchives { get; private set; }

    public void Protected() => ProtectedFiles++;
    public void Unreadable() => UnreadableArchives++;

    /// <summary>For example "3 password-protected files skipped"; null when nothing was left out.</summary>
    public string? Summary
    {
        get
        {
            var parts = new List<string>();
            if (ProtectedFiles > 0)
                parts.Add($"{ProtectedFiles} password-protected {(ProtectedFiles == 1 ? "file" : "files")} skipped");
            if (UnreadableArchives > 0)
                parts.Add($"{UnreadableArchives} damaged or unreadable {(UnreadableArchives == 1 ? "archive" : "archives")}");
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
    }
}
