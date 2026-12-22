namespace Emberlight.Core;

/// <summary>What a scan had to leave out of archives, for the status bar.</summary>
public sealed class ScanNotes
{
    public int ProtectedFiles { get; private set; }
    public int UnreadableArchives { get; private set; }

    public int ProtectedArchives { get; private set; }
    public int SlowArchives { get; private set; }

    /// <summary>Told while a compressed TAR is read, which can take a while: its name and how far it has got.</summary>
    public Action<string, int>? Reading { get; init; }

    public void Protected() => ProtectedFiles++;
    public void ProtectedArchive() => ProtectedArchives++;
    public void Slow() => SlowArchives++;
    public void Unreadable() => UnreadableArchives++;

    /// <summary>For example "3 password-protected files skipped"; null when nothing was left out.</summary>
    public string? Summary
    {
        get
        {
            var parts = new List<string>();
            if (ProtectedFiles > 0)
                parts.Add($"{ProtectedFiles} password-protected {(ProtectedFiles == 1 ? "file" : "files")} skipped");
            if (ProtectedArchives > 0)
                parts.Add($"{ProtectedArchives} password-protected {(ProtectedArchives == 1 ? "archive" : "archives")} skipped");
            if (SlowArchives > 0)
                parts.Add($"{SlowArchives} slow {(SlowArchives == 1 ? "archive" : "archives")} skipped (see Preferences > View)");
            if (UnreadableArchives > 0)
                parts.Add($"{UnreadableArchives} damaged or unreadable {(UnreadableArchives == 1 ? "archive" : "archives")}");
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
    }
}
