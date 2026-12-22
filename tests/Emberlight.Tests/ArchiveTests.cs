using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Emberlight.Core;
using SharpCompress.Compressors.BZip2;

namespace Emberlight.Tests;

/// <summary>Archives shown as folders. ZIPs and TARs are made here; 7z and some compressed TARs are in Fixtures.</summary>
internal static class ArchiveTests
{
    private static readonly byte[] Jpeg = ExifTestBuilder.WrapInJpeg(new ExifTestBuilder(false).BuildSample());
    private static readonly DateTime Written = new(2021, 3, 4, 5, 6, 8, DateTimeKind.Local);

    private static string Zip(TempDir dir, string name, params (string Entry, byte[] Bytes)[] files)
    {
        string path = dir.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, bytes) in files)
        {
            var e = zip.CreateEntry(entry);
            e.LastWriteTime = Written;
            using var s = e.Open();
            s.Write(bytes);
        }
        return path;
    }

    private static string Tar(TempDir dir, string name, TarEntryFormat format, params (string Entry, byte[] Bytes)[] files)
    {
        string path = dir.File(name);
        using var file = File.Create(path);
        using var tar = new TarWriter(file, format);
        foreach (var (entry, bytes) in files)
        {
            TarEntry e = format == TarEntryFormat.Gnu
                ? new GnuTarEntry(TarEntryType.RegularFile, entry)
                : new PaxTarEntry(TarEntryType.RegularFile, entry);
            e.DataStream = new MemoryStream(bytes);
            tar.WriteEntry(e);
        }
        return path;
    }

    /// <summary>Marks every entry of a ZIP as encrypted (bit 0 of the flags in both of its headers).</summary>
    private static void MarkEncrypted(string zip)
    {
        byte[] bytes = File.ReadAllBytes(zip);
        for (int i = 0; i + 10 < bytes.Length; i++)
        {
            if (bytes[i] != 'P' || bytes[i + 1] != 'K') continue;
            if (bytes[i + 2] == 3 && bytes[i + 3] == 4) bytes[i + 6] |= 1;
            else if (bytes[i + 2] == 1 && bytes[i + 3] == 2) bytes[i + 8] |= 1;
        }
        File.WriteAllBytes(zip, bytes);
    }

    private static byte[] ReadAll(string path)
    {
        using var s = ImageFiles.OpenRead(path);
        var copy = new MemoryStream();
        s.CopyTo(copy);
        return copy.ToArray();
    }

    private static DirectoryScanner Scanner(bool archives = true) => new(new ImageFileTypes()) { Archives = archives };

    private static List<string> Relative(TempDir dir, IEnumerable<string> paths)
        => paths.Select(p => Path.GetRelativePath(dir.Path, p).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    /// <summary>What the fixture archives hold, besides a text file.</summary>
    private static readonly byte[] FixtureA = Enumerable.Range(1, 200).Select(i => (byte)i).ToArray();
    private static readonly byte[] FixtureB = Enumerable.Range(0, 3000).Select(i => (byte)(i % 251)).ToArray();

    private static string Fixture(TempDir dir, string name, string? newName = null)
    {
        string path = dir.File(newName ?? name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), path);
        return path;
    }

    private static string GzippedTar(TempDir dir, string name, params (string Entry, byte[] Bytes)[] files)
    {
        string tar = Tar(dir, "plain.tmp", TarEntryFormat.Pax, files), path = dir.File(name);
        using (var to = new GZipStream(File.Create(path), CompressionLevel.Fastest))
            to.Write(File.ReadAllBytes(tar));
        File.Delete(tar);
        return path;
    }

    private static int UnpackedFiles()
    {
        string mine = Path.Combine(Path.GetTempPath(), "Emberlight-archives", "pid-" + Environment.ProcessId);
        return Directory.Exists(mine) ? Directory.EnumerateFiles(mine, "*", SearchOption.AllDirectories).Count() : 0;
    }

    private static bool WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 100 && !done(); i++) Thread.Sleep(50);
        return done();
    }

    public static void RunAll()
    {
        T.Group("Archives: paths and contents");

        T.Run("a path is split at the archive file it goes through", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "trip.ZIP", ("a.jpg", Jpeg));
            Directory.CreateDirectory(dir.File("folder.zip"));
            string inside = Path.Combine(zip, "day 1", "a.jpg");

            T.True(ArchivePath.TrySplit(inside, out string archive, out string inner));
            T.Eq(zip, archive);
            T.Eq("day 1/a.jpg", inner);
            T.Eq(inside, ArchivePath.Join(archive, inner));
            T.True(ArchivePath.TrySplit(zip + Path.DirectorySeparatorChar, out _, out inner) && inner == "", "the archive itself");
            T.True(ArchivePath.IsInArchive(inside));
            T.True(!ArchivePath.IsInArchive(zip));
            T.Eq(zip, ArchivePath.OnDisk(inside));
            T.True(!ArchivePath.TrySplit(Path.Combine(dir.File("folder.zip"), "a.jpg"), out _, out _), "a folder named like one");
            T.True(!ArchivePath.TrySplit(Path.Combine(dir.File("gone.zip"), "a.jpg"), out _, out _), "no such file");
            T.True(!ArchivePath.TrySplit(dir.File("a.jpg"), out _, out _), "an ordinary file");
            foreach (string yes in new[] { "x.cbz", "x.cbt", "x.7z", "x.CB7", "x.rar", "x.cbr", "x.tar.gz", "x.TGZ", "x.tar.bz2", "x.tar.xz", "x.tar.zst" })
                T.True(ArchivePath.IsArchiveName(yes), yes);
            foreach (string no in new[] { "x.gz", "x.bz2", "x.iso", ".zip", "xzip" })
                T.True(!ArchivePath.IsArchiveName(no), no);
        });

        T.Run("hidden entries and names that climb out are left out; odd names are made safe", () =>
        {
            var index = new ArchiveIndex();
            foreach (string hidden in new[] { "__MACOSX/a.jpg", "x/._a.jpg", ".thumbs/a.jpg", "../a.jpg", "x/../../a.jpg", "folder/" })
                T.True(!index.Add(hidden, 1, Written, false), hidden);
            T.True(index.Add("Day/a.jpg", 1, Written, false));
            T.True(!index.Add("day/A.jpg", 2, Written, false), "differs only by case");
            T.True(index.Add("day\\b.jpg", 1, Written, false));
            T.True(index.Add("/abs/c:d?.jpg", 1, Written, false));
            T.SeqEq(new[] { "Day/a.jpg", "Day/b.jpg", "abs/c_d_.jpg" }, index.Files("", true).Select(f => f.Name).Order(StringComparer.Ordinal));
            T.SeqEq(new[] { "Day", "abs" }, index.Folders("").Order(StringComparer.Ordinal));
            T.Eq(0, index.Files("", false).Count());
            T.True(index.FolderExists("day") && !index.FolderExists("nope"));
        });

        T.Run("ZIP: a file's bytes, size, date and EXIF are read through ImageFiles", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "a.zip", ("one/p.jpg", Jpeg), ("q.jpg", new byte[] { 1, 2, 3 }));
            string p = Path.Combine(zip, "one", "p.jpg");
            T.SeqEq(Jpeg, ReadAll(p));
            T.SeqEq(new byte[] { 1, 2, 3 }, ReadAll(Path.Combine(zip, "q.jpg")));
            T.True(ImageFiles.TryGetDetails(p, out var d));
            T.Eq((long)Jpeg.Length, d.Length);
            T.Eq(Written.ToUniversalTime(), d.LastWriteTimeUtc);
            T.True(ExifReader.GetDateTaken(p) != null);
            T.True(!ImageFiles.TryGetDetails(Path.Combine(zip, "nope.jpg"), out _));
            T.Throws<FileNotFoundException>(() => ReadAll(Path.Combine(zip, "nope.jpg")));
            T.True(ImageFiles.TryGetDetails(zip, out var whole) && whole.Length == new FileInfo(zip).Length, "the archive is a file");
        });

        T.Run("TAR: files are found by position, with long names, in both common formats", () =>
        {
            using var dir = new TempDir();
            string longName = new string('n', 150) + ".jpg";
            foreach (var (name, format) in new[] { ("pax.tar", TarEntryFormat.Pax), ("gnu.cbt", TarEntryFormat.Gnu) })
            {
                string tar = Tar(dir, name, format, ("a.jpg", new byte[] { 1 }), ("in/" + longName, Jpeg), ("in/b.jpg", new byte[1000]));
                T.SeqEq(new byte[] { 1 }, ReadAll(Path.Combine(tar, "a.jpg")));
                T.SeqEq(Jpeg, ReadAll(Path.Combine(tar, "in", longName)));
                T.Eq(1000, ReadAll(Path.Combine(tar, "in", "b.jpg")).Length);
                T.Eq(3, ArchiveStore.Index(tar)!.Files("", true).Count());
            }
        });

        T.Run("the kind of archive is told by its contents, not its name", () =>
        {
            using var dir = new TempDir();
            string tar = Tar(dir, "really-tar.cbz", TarEntryFormat.Pax, ("a.jpg", new byte[] { 7 }));
            string zip = Zip(dir, "really-zip.cbt", ("a.jpg", new byte[] { 8 }));
            T.SeqEq(new byte[] { 7 }, ReadAll(Path.Combine(tar, "a.jpg")));
            T.SeqEq(new byte[] { 8 }, ReadAll(Path.Combine(zip, "a.jpg")));
        });

        T.Run("a rewritten archive is listed again, and reading doesn't lock it", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "sub/a.zip", ("a.jpg", new byte[] { 1 }));
            T.SeqEq(new byte[] { 1 }, ReadAll(Path.Combine(zip, "a.jpg")));
            File.Delete(zip);
            Zip(dir, "sub/a.zip", ("a.jpg", new byte[] { 2, 2 }), ("b.jpg", new byte[] { 3 }));
            T.SeqEq(new byte[] { 2, 2 }, ReadAll(Path.Combine(zip, "a.jpg")));
            T.Eq(2, ArchiveStore.Index(zip)!.Files("", true).Count());
            ArchiveStore.Clear();
            Directory.Move(dir.File("sub"), dir.File("moved"));
        });

        T.Run("password-protected entries are counted and never read", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "locked.zip", ("a.jpg", Jpeg), ("b.jpg", Jpeg), ("notes.txt", new byte[] { 1 }));
            MarkEncrypted(zip);
            var notes = new ScanNotes();
            T.Eq(0, Scanner().Scan(zip, true, notes: notes).Count);
            T.Eq(2, notes.ProtectedFiles);
            T.Eq("2 password-protected files skipped", notes.Summary);
            T.Throws<IOException>(() => ReadAll(Path.Combine(zip, "a.jpg")));
            T.True(ExifReader.Read(Path.Combine(zip, "a.jpg")) == null);
        });

        T.Run("a damaged archive gives nothing and says so, without throwing", () =>
        {
            using var dir = new TempDir();
            var junk = new byte[3000];
            new Random(5).NextBytes(junk);
            dir.Write("bad.zip", Encoding.ASCII.GetBytes("PK and then nonsense"));
            dir.Write("bad.cbt", junk);
            var notes = new ScanNotes();
            T.Eq(0, Scanner().Scan(dir.Path, true, notes: notes).Count);
            T.Eq(2, notes.UnreadableArchives);
            T.Eq("2 damaged or unreadable archives", notes.Summary);
            T.True(new ScanNotes().Summary == null);
        });

        T.Group("Archives: browsing");

        T.Run("an archive is a subfolder to the scanner, and ignored with Archives off", () =>
        {
            using var dir = new TempDir();
            dir.Write("top.jpg", Jpeg);
            string zip = Zip(dir, "a.zip", ("z.jpg", Jpeg), ("in/y.jpg", Jpeg), ("readme.txt", new byte[] { 1 }));

            T.SeqEq(new[] { "top.jpg" }, Relative(dir, Scanner().Scan(dir.Path, false)));
            T.SeqEq(new[] { "a.zip/in/y.jpg", "a.zip/z.jpg", "top.jpg" }, Relative(dir, Scanner().Scan(dir.Path, true)));
            T.SeqEq(new[] { "top.jpg" }, Relative(dir, Scanner(false).Scan(dir.Path, true)));
            T.SeqEq(new[] { "a.zip/z.jpg" }, Relative(dir, Scanner().Scan(zip, false)));
            T.SeqEq(new[] { "a.zip/in/y.jpg" }, Relative(dir, Scanner().Scan(Path.Combine(zip, "in"), false)));
            T.Eq(0, Scanner(false).Scan(zip, true).Count);
            T.True(Scanner().HasAnyImage(zip, false));
            T.True(!Scanner(false).HasAnyImage(zip, true));
            T.True(Scanner().ShouldShowFile(Path.Combine(zip, "z.jpg")));
            T.True(!Scanner(false).ShouldShowFile(Path.Combine(zip, "z.jpg")));
            T.True(!Scanner().ShouldShowFile(Path.Combine(zip, "gone.jpg")));
        });

        T.Run("folders and archives are listed together and jumped between in name order", () =>
        {
            using var dir = new TempDir();
            dir.Write("v1/a.jpg", Jpeg);
            string v2 = Zip(dir, "v2.cbz", ("p/a.jpg", Jpeg), ("q/b.jpg", Jpeg));
            dir.Write("v10/a.jpg", Jpeg);

            T.SeqEq(new[] { "v1", "v2.cbz", "v10" }, FolderNavigator.GetSubfolders(dir.Path, true).Select(Path.GetFileName));
            T.SeqEq(new[] { "v1", "v10" }, FolderNavigator.GetSubfolders(dir.Path).Select(Path.GetFileName));
            T.SeqEq(new[] { "p", "q" }, FolderNavigator.GetSubfolders(v2, true).Select(Path.GetFileName).Order());

            var order = FileComparers.For(new SortOrder(SortField.Name, false));
            var next = FolderNavigator.FindSibling(dir.File("v1"), +1, Scanner(), order, true)!;
            T.Eq(v2, next.Path);
            T.Eq(2, next.Files.Count);
            T.Eq(dir.File("v10"), FolderNavigator.FindSibling(v2, +1, Scanner(), order, false)!.Path);
            T.Eq(Path.Combine(v2, "q"), FolderNavigator.FindSibling(Path.Combine(v2, "p"), +1, Scanner(), order, false)!.Path);
            T.True(ImageFolders.Exists(v2) && ImageFolders.Exists(Path.Combine(v2, "p")));
            T.True(!ImageFolders.Exists(Path.Combine(v2, "nope")));
            T.Eq(v2, PathUtil.NearestExistingFolder(Path.Combine(v2, "nope")));
        });

        T.Run("startup opens inside an archive only with Archives on", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "a.zip", ("in/y.jpg", Jpeg));
            var settings = new AppSettings { StartupOption = StartupFolder.LastFolder, LastFolderPath = Path.Combine(zip, "in"), Archives = true };
            T.Eq(Path.Combine(zip, "in"), StartupArgs.BrowserFolder(null, settings, out _));
            var target = StartupArgs.Plan([zip], new AppSettings { Archives = true, OpenFilesDoSlideshow = true, StartupSlideshowSubfolders = true }).Slideshow!;
            T.Eq(Path.Combine(zip, "in", "y.jpg"), target.Files.Single());
            T.Eq(zip, target.Folder);
            settings.Archives = false;
            T.Eq(dir.Path, StartupArgs.BrowserFolder(null, settings, out _));
        });

        T.Run("Copy To takes a file out of an archive; it can't be moved", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "a.zip", ("in/y.jpg", Jpeg), ("CON.jpg", Jpeg));
            string inside = Path.Combine(zip, "in", "y.jpg"), to = dir.File("out");

            T.Eq(1, FileTransfer.TransferAll([inside], to, move: false).Done);
            T.Eq(1, FileTransfer.TransferAll([inside], to, move: false).Done);
            T.SeqEq(Jpeg, File.ReadAllBytes(Path.Combine(to, "y.jpg")));
            T.True(File.Exists(Path.Combine(to, "y (2).jpg")), "never overwrites");
            T.Eq(Written.ToUniversalTime(), File.GetLastWriteTimeUtc(Path.Combine(to, "y.jpg")));
            T.Eq(1, FileTransfer.TransferAll([Path.Combine(zip, "CON.jpg")], to, move: false).Done);
            T.True(File.Exists(Path.Combine(to, "_CON.jpg")), "a device name");

            var moved = FileTransfer.TransferAll([inside], to, move: true);
            T.Eq(1, moved.Failed);
            T.Eq(DisplayText.ArchiveReadOnly, moved.FirstError);
        });

        T.Run("watching inside an archive reports it rewritten, then gone", () =>
        {
            using var dir = new TempDir();
            string zip = Zip(dir, "a.zip", ("in/y.jpg", Jpeg));
            using var watcher = new FolderWatcher(_ => true, TimeSpan.FromMilliseconds(250)) { Archives = true };
            int rescans = 0, changed = 0, gone = 0;
            watcher.RescanNeeded += () => Interlocked.Increment(ref rescans);
            watcher.ArchiveChanged += _ => Interlocked.Increment(ref changed);
            watcher.RootChanged += () => Interlocked.Increment(ref gone);
            T.True(watcher.Watch(Path.Combine(zip, "in"), true));

            dir.Write("other.jpg", Jpeg);
            Thread.Sleep(600);
            T.Eq(0, rescans, "another file in the folder");
            File.Delete(zip);
            Zip(dir, "a.zip", ("in/z.jpg", Jpeg));
            T.True(WaitFor(() => rescans > 0 && changed > 0), "rewritten");
            File.Delete(zip);
            T.True(WaitFor(() => gone > 0), "deleted");
        });

        T.Run("an archive appearing in a watched folder changes the tree and the grid", () =>
        {
            using var dir = new TempDir();
            using var watcher = new FolderWatcher(_ => false, TimeSpan.FromMilliseconds(250)) { Archives = true };
            int rescans = 0;
            var folders = new List<string>();
            watcher.RescanNeeded += () => Interlocked.Increment(ref rescans);
            watcher.FoldersChanged += f => { lock (folders) folders.AddRange(f); };
            T.True(watcher.Watch(dir.Path, true));
            Zip(dir, "new.zip", ("y.jpg", Jpeg));
            T.True(WaitFor(() => rescans > 0));
            lock (folders) T.True(folders.Contains(dir.Path, PathUtil.Comparer));
        });

        T.Group("Archives: 7z and compressed TAR");

        T.Run("compressed TARs of all four kinds are listed and read", () =>
        {
            using var dir = new TempDir();
            var paths = new List<string>
            {
                GzippedTar(dir, "t.tgz", ("a.jpg", FixtureA), ("in/b.jpg", FixtureB), ("readme.txt", new byte[] { 1 })),
                Fixture(dir, "t.tar.bz2"),
                Fixture(dir, "t.tar.xz"),
                Fixture(dir, "t.tar.zst"),
            };
            foreach (string path in paths)
            {
                T.SeqEq(new[] { "a.jpg", "in/b.jpg" }, Scanner().Scan(path, true).Select(p => Path.GetRelativePath(path, p).Replace('\\', '/')).Order(StringComparer.Ordinal));
                T.SeqEq(FixtureB, ReadAll(Path.Combine(path, "in", "b.jpg")));
                T.SeqEq(FixtureA, ReadAll(Path.Combine(path, "a.jpg")));
                T.True(ArchiveStore.Index(path)!.Kind == ArchiveKind.CompressedTar);
            }
        });

        T.Run("a bzip2 TAR bigger than one compression block is read", () =>
        {
            using var dir = new TempDir();
            var noise = new byte[2_000_000];
            new Random(2).NextBytes(noise);
            string tar = Tar(dir, "plain.tmp", TarEntryFormat.Pax, ("a.jpg", noise), ("b.jpg", FixtureA));
            string path = dir.File("big.tar.bz2");
            using (var to = BZip2Stream.Create(File.Create(path), SharpCompress.Compressors.CompressionMode.Compress, false))
                to.Write(File.ReadAllBytes(tar));
            T.SeqEq(FixtureA, ReadAll(Path.Combine(path, "b.jpg")));
            T.SeqEq(noise, ReadAll(Path.Combine(path, "a.jpg")));
        });

        T.Run("7z, solid or not, is read in any order", () =>
        {
            using var dir = new TempDir();
            foreach (var (name, solid) in new[] { ("solid.7z", true), ("plain.7z", false) })
            {
                string path = Fixture(dir, name, name == "plain.7z" ? "plain.cb7" : null);
                var index = ArchiveStore.Index(path)!;
                T.Eq(solid, index.Solid);
                T.SeqEq(FixtureB, ReadAll(Path.Combine(path, "in", "b.jpg")));
                T.SeqEq(FixtureA, ReadAll(Path.Combine(path, "a.jpg")));
                T.Eq(2, Scanner().Scan(path, true).Count);
            }
        });

        T.Run("password-protected 7z files are skipped and counted", () =>
        {
            using var dir = new TempDir();
            string locked = Fixture(dir, "locked.7z"), hidden = Fixture(dir, "hidden.7z");
            var notes = new ScanNotes();
            T.Eq(0, Scanner().Scan(locked, true, notes: notes).Count);
            T.Eq(2, notes.ProtectedFiles);
            T.Throws<IOException>(() => ReadAll(Path.Combine(locked, "a.jpg")));

            notes = new ScanNotes();
            T.Eq(0, Scanner().Scan(hidden, true, notes: notes).Count);
            T.Eq("1 password-protected archive skipped", notes.Summary);
        });

        T.Run("unpacked files have made-up names, and Clear deletes them", () =>
        {
            using var dir = new TempDir();
            ArchiveStore.Clear();
            T.Eq(0, UnpackedFiles());
            string path = GzippedTar(dir, "t.tar.gz", ("in/b.jpg", FixtureB), ("../out.jpg", FixtureA), ("notes.txt", new byte[] { 1 }));
            T.SeqEq(FixtureB, ReadAll(Path.Combine(path, "in", "b.jpg")));
            T.True(!File.Exists(dir.File("out.jpg")));
            T.True(UnpackedFiles() > 0);
            ArchiveStore.Clear();
            T.Eq(0, UnpackedFiles());
            T.SeqEq(FixtureB, ReadAll(Path.Combine(path, "in", "b.jpg")));
        });

        T.Run("unpacking follows the front end's picture types", () =>
        {
            using var dir = new TempDir();
            string path = GzippedTar(dir, "t.tar.gz", ("a.heic", FixtureA));
            var usual = ArchiveStore.PictureTypes;
            try
            {
                T.Throws<IOException>(() => ReadAll(Path.Combine(path, "a.heic")));   // not one of the built-in types
                var more = new ImageFileTypes();
                more.Register(".heic");
                ArchiveStore.PictureTypes = more;
                ArchiveStore.Clear();
                T.SeqEq(FixtureA, ReadAll(Path.Combine(path, "a.heic")));
            }
            finally { ArchiveStore.PictureTypes = usual; }
        });

        T.Run("a rewritten compressed TAR is unpacked again", () =>
        {
            using var dir = new TempDir();
            string path = GzippedTar(dir, "t.tar.gz", ("a.jpg", FixtureA));
            T.SeqEq(FixtureA, ReadAll(Path.Combine(path, "a.jpg")));
            File.Delete(path);
            GzippedTar(dir, "t.tar.gz", ("a.jpg", FixtureB));
            T.SeqEq(FixtureB, ReadAll(Path.Combine(path, "a.jpg")));
        });

        T.Run("listing a compressed TAR reports progress and can be stopped", () =>
        {
            using var dir = new TempDir();
            var noise = new byte[400_000];
            new Random(1).NextBytes(noise);
            string path = GzippedTar(dir, "t.tar.gz", ("a.jpg", noise), ("b.jpg", noise), ("c.jpg", noise));

            using var cancel = new CancellationTokenSource();
            var stopping = new ScanNotes { Reading = (_, _) => cancel.Cancel() };
            T.Throws<OperationCanceledException>(() => Scanner().Scan(path, true, cancel.Token, notes: stopping));

            var percents = new List<int>();
            var notes = new ScanNotes { Reading = (name, percent) => { T.Eq("t.tar.gz", name); percents.Add(percent); } };
            T.Eq(3, Scanner().Scan(path, true, notes: notes).Count);
            T.True(percents.Count > 1 && percents[^1] == 100, "progress");
            T.SeqEq(noise, ReadAll(Path.Combine(path, "c.jpg")));
        });

        T.Run("big slow archives are only read when asked for", () =>
        {
            using var dir = new TempDir();
            Fixture(dir, "solid.7z");
            Fixture(dir, "plain.7z");
            string tgz = GzippedTar(dir, "t.tgz", ("a.jpg", FixtureA));
            long usual = ArchiveStore.SlowArchiveBytes;
            try
            {
                T.True(!ArchiveStore.IsSlow(tgz), "under the size");
                ArchiveStore.SlowArchiveBytes = 1;
                T.True(ArchiveStore.IsSlow(tgz) && ArchiveStore.IsSlow(dir.File("solid.7z")));
                T.True(!ArchiveStore.IsSlow(dir.File("plain.7z")), "not solid");

                var notes = new ScanNotes();
                T.SeqEq(new[] { "plain.7z/a.jpg", "plain.7z/in/b.jpg" }, Relative(dir, Scanner().Scan(dir.Path, true, notes: notes)));
                T.Eq("2 slow archives skipped (see Preferences > View)", notes.Summary);
                T.True(!Scanner().HasAnyImage(tgz, false), "folder jumps pass it by");
                T.Eq(1, Scanner().Scan(tgz, false).Count);                       // opened on purpose

                var settings = new AppSettings { Archives = true, OpenFilesDoSlideshow = true };
                T.True(StartupArgs.Plan([tgz], settings) is { Slideshow: null, BrowserPath: not null }, "no slideshow to wait for");
                settings.StartupOption = StartupFolder.LastFolder;
                settings.LastFolderPath = Path.Combine(tgz, "any");
                T.Eq(settings.LastFolderPath, StartupArgs.BrowserFolder(null, settings, out _));

                var all = new DirectoryScanner(new ImageFileTypes()) { Archives = true, SlowArchives = true };
                T.Eq(5, all.Scan(dir.Path, true).Count);
                T.True(all.HasAnyImage(tgz, false));
            }
            finally { ArchiveStore.SlowArchiveBytes = usual; }
        });

        ArchiveStore.Clear();
    }
}
