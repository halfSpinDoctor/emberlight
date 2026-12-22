using Emberlight.Core;

namespace Emberlight.Tests;

/// <summary>Tests for <see cref="ImageFiles"/>: the disk source, and that readers go through whatever source is set.</summary>
internal static class ImageFilesTests
{
    /// <summary>Files that exist only in memory, as pictures inside an archive will.</summary>
    private sealed class MemorySource : IImageFileSource
    {
        public readonly Dictionary<string, (byte[] Bytes, FileDetails Details)> Files = new(PathUtil.Comparer);

        public void Add(string path, byte[] bytes, DateTime writtenUtc, long? length = null)
            => Files[path] = (bytes, new FileDetails(length ?? bytes.Length, writtenUtc, writtenUtc));

        public bool TryGetDetails(string path, out FileDetails details)
        {
            bool found = Files.TryGetValue(path, out var file);
            details = file.Details;
            return found;
        }

        public Stream OpenRead(string path, bool sequential)
            => Files.TryGetValue(path, out var file)
                ? new MemoryStream(file.Bytes, writable: false)
                : throw new FileNotFoundException(path);
    }

    private static void With(MemorySource source, Action body)
    {
        var before = ImageFiles.Source;
        ImageFiles.Source = source;
        try { body(); }
        finally { ImageFiles.Source = before; }
    }

    public static void RunAll()
    {
        T.Group("ImageFiles");

        T.Run("disk: details match the file; a folder or a missing file has none", () =>
        {
            using var tmp = new TempDir();
            string p = tmp.Write("a.jpg", new byte[] { 1, 2, 3 });
            T.True(ImageFiles.TryGetDetails(p, out var d));
            var fi = new FileInfo(p);
            T.Eq(3L, d.Length);
            T.Eq(fi.LastWriteTimeUtc, d.LastWriteTimeUtc);
            T.Eq(fi.CreationTimeUtc, d.CreationTimeUtc);
            T.True(!ImageFiles.TryGetDetails(tmp.Path, out _), "a folder");
            T.True(!ImageFiles.TryGetDetails(tmp.File("gone.jpg"), out _), "missing");
            T.True(!ImageFiles.TryGetDetails("", out _), "no path at all");
        });

        T.Run("disk: a file open for reading can seek, and can still be renamed and deleted", () =>
        {
            using var tmp = new TempDir();
            string p = tmp.Write("a.jpg", new byte[] { 1, 2, 3 });
            foreach (bool sequential in new[] { false, true })
            {
                using var s = ImageFiles.OpenRead(p, sequential);
                T.True(s.CanSeek);
                s.Position = 2;
                T.Eq(3, s.ReadByte());
            }
            using var open = ImageFiles.OpenRead(p);
            File.Move(p, tmp.File("b.jpg"));
            File.Delete(tmp.File("b.jpg"));
            T.Throws<FileNotFoundException>(() => ImageFiles.OpenRead(p).Dispose());
        });

        // A path that is on no disk, so anything that goes round the source finds nothing.
        string root = Path.Combine(Path.GetTempPath(), "emberlight-no-such-folder");
        string small = Path.Combine(root, "small.jpg"), big = Path.Combine(root, "big.jpg");
        var older = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var newer = older.AddDays(1);
        byte[] jpeg = ExifTestBuilder.WrapInJpeg(new ExifTestBuilder(false).BuildSample());

        MemorySource Sample()
        {
            var source = new MemorySource();
            source.Add(small, jpeg, newer);
            source.Add(big, new byte[] { 0 }, older, length: 5_000_000);
            return source;
        }

        T.Run("EXIF is read through the source", () => With(Sample(), () =>
        {
            var exif = ExifReader.Read(small);
            T.True(exif != null);
            T.Eq(exif!.Orientation, ExifReader.GetOrientation(small));
            T.True(ExifReader.Read(Path.Combine(root, "gone.jpg")) == null, "a file the source doesn't have");
        }));

        T.Run("sorting reads dates, sizes and EXIF dates through the source", () => With(Sample(), () =>
        {
            var meta = new FileMetadataCache();
            T.True(meta.TryGetLength(big, out long length));
            T.Eq(5_000_000L, length);
            T.True(meta.TryGetLastWrite(small, out var written));
            T.Eq(newer, written);
            T.True(meta.TryGetCreated(big, out var created));
            T.Eq(older.ToLocalTime(), created);
            T.True(meta.TryGetSortDate(small, out var taken));
            T.Eq(ExifReader.GetDateTaken(small)!.Value, taken);

            var bySize = new List<string> { big, small };
            bySize.Sort(FileComparers.For(new SortOrder(SortField.Size, false), meta));
            T.SeqEq(new[] { small, big }, bySize);
            var byDate = new List<string> { small, big };
            byDate.Sort(FileComparers.For(new SortOrder(SortField.DateModified, false), meta));
            T.SeqEq(new[] { big, small }, byDate);
        }));

        T.Run("a decode is matched against the source's size and time", () => With(Sample(), () =>
        {
            T.True(ImageFiles.TryGetDetails(small, out var d));
            var info = ImageInfo.ForFile(d, 8, 6, ImageOrientation.Identity, true);
            T.True(info.MatchesFile(small));
            T.True(!info.MatchesFile(big), "another file");
            T.True(!info.MatchesFile(Path.Combine(root, "gone.jpg")), "gone");
        }));

        T.Run("the info panel and EXIF overlay describe a file from the source", () => With(Sample(), () =>
        {
            string body = DisplayText.InfoPanelBody(small, null, false);
            string head = $"Folder: {root}{Environment.NewLine}Size: {FileSizeFormatter.Format((ulong)jpeg.Length)}"
                + $"{Environment.NewLine}Modified: {newer.ToLocalTime():g}{Environment.NewLine}";
            T.True(body.StartsWith(head, StringComparison.Ordinal), body);
            T.True(body.Length > head.Length, "EXIF tags follow");
            T.True(DisplayText.ExifOverlay(small, false).Length > 0);
        }));
    }
}
