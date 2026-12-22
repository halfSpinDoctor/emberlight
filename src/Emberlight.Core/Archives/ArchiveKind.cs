namespace Emberlight.Core;

/// <summary>What an archive really is, told by its first bytes (.cbz, .cbr and .cbt files are often another kind).</summary>
public enum ArchiveKind
{
    Zip,
    Tar,
    /// <summary>A TAR inside gzip, bzip2, xz or Zstandard: nothing is known without unpacking all of it.</summary>
    CompressedTar,
    SevenZip,
    Rar,
}

internal static class ArchiveKinds
{
    public static ArchiveKind Of(Stream file)
    {
        Span<byte> head = stackalloc byte[6];
        int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        file.Position = 0;
        ReadOnlySpan<byte> h = head[..read];
        if (h.StartsWith("PK"u8)) return ArchiveKind.Zip;
        if (h.StartsWith((ReadOnlySpan<byte>)[(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C])) return ArchiveKind.SevenZip;
        if (h.StartsWith("Rar!"u8)) return ArchiveKind.Rar;
        if (h.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]) || h.StartsWith("BZh"u8)
            || h.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00])
            || h.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD]))
            return ArchiveKind.CompressedTar;
        return ArchiveKind.Tar;
    }
}
