# Viewing images inside archives - research and plan

Status: **phases 1-3 done** (Core and Windows; ZIP, TAR, compressed TAR, 7z, RAR and their comic names; RAR untested).
**Phase 4 (the Mac front end) is next** - see "Phase 4: notes for the Mac". Researched 2026-12-22.

Phase 1 added `ImageFiles` (Core/Files), used by everything that reads an image's contents, size or dates. Listing and
navigation (`DirectoryScanner`, `StartupArgs`, `FolderWatcher`, `FolderNavigator`) still use the file system and are
phase 2's work. The Mac's decoders move in phase 4: they are only on the `mac` branch, and can't be built on Windows.
`ImageInfo.ForFile(FileInfo, ...)` is kept until then so `mac` still builds after merging `main`.

## Short answer

One shared implementation in `Emberlight.Core` can do this for both Windows and macOS. .NET 10 has ZIP and TAR built
in; [SharpCompress](https://github.com/adamhathcock/sharpcompress) (MIT, pure C#, no native code) adds 7z, RAR and
the other compressed tars. Only the last step differs per platform: decoding bytes into a bitmap (WIC on Windows,
ImageIO on the Mac), and both can decode from memory.

The work is mostly not the archive reading. It is that the app assumes every image is a file on disk.

## Formats

| Format | Read with | Ease | Listing contents | Opening one image | Passwords | Plan |
|---|---|---|---|---|---|---|
| ZIP, CBZ | built in (`System.IO.Compression`) | Easy | Cheap (index at end) | Direct | Detectable per entry (`IsEncrypted`) | Phase 2 |
| TAR, CBT | built in (`System.Formats.Tar`) | Easy-moderate | Walks every header | Direct, if we keep our own offset index (to verify) | Format has none | Phase 2 |
| TAR.GZ, TGZ | built in (`GZipStream` + TAR) | Moderate | Decompresses everything | Sequential only | None | Phase 2 or 3 |
| TAR.BZ2, TAR.XZ, TAR.ZST | SharpCompress | Moderate | Decompresses everything | Sequential only | None | Phase 3 |
| 7Z, CB7 | SharpCompress | Moderate-hard | Cheap | Slow if solid (common) | Supported; names may be hidden | Phase 3 |
| RAR, CBR (v4, v5) | SharpCompress (read only) | Moderate-hard | Cheap-moderate | Slow if solid | Supported; names may be hidden | Phase 3 |
| ISO | not in SharpCompress (DiscUtils would) | Moderate | Cheap | Direct | None | Skip |
| CAB, LZH | no library found in this research | Hard | - | - | - | Skip |
| ARJ, ACE | SharpCompress (sequential) | Moderate | Walks everything | Sequential | ? | Skip (obsolete) |
| Single .gz / .bz2 | built in / SharpCompress | Easy | One file | - | None | Skip (rare for photos) |

## Cross-platform design

Core (`Archives/`, unit tested, shared):

- **Virtual paths.** `C:\Photos\trip.zip\day1\a.jpg` (on the Mac `/Users/x/trip.zip/day1/a.jpg`). Sorting, names,
  Group by Folder, subfolder jumps and pins then work with little change. It can't be ambiguous on disk: a path part
  is either a folder or a file.
- **One file-access layer** (exists, size, dates, open as a seekable stream) used for both real files and archive
  entries. Today these open paths directly: `ImageService`, `ExifReader`, `ImageInfo`, `DisplayText`,
  `FileComparers`, `DirectoryScanner`, `StartupArgs`, `FolderWatcher`, `UpscaleCache`, and the Mac's
  `ThumbnailDecoder`, `SlideDecoder`, `GifLoader`.
- **Archive reader interface** with a built-in (ZIP/TAR) and a SharpCompress implementation.
- **Index cache** keyed by archive path + size + modified time: entry list, image count, encrypted, solid.

Front ends: Windows decodes from a `MemoryStream`; the Mac uses `CGImageSource.FromData` instead of `FromUrl`.
Per `mac/CLAUDE.md`, Core changes land on `main` first and are then merged into `mac` (which is currently behind).

## The toggle

- View menu: **Show Archives** (both apps), with a shortcut to be chosen.
- Status bar (the app has no toolbar, by design): an **Archives** checkbox beside Subfolders.
- Preferences > View: the same setting (`AppSettings.ShowArchives`).

Proposed meaning: **an archive behaves like a subfolder.** Off: archives are ignored entirely. On: they appear in the
folder tree, can be opened, and are included when Include subfolders is on. Sibling jumps (Ctrl+Right/Left) treat
them as sibling folders.

## Looking inside before unpacking

- ZIP, 7z, RAR: read the entry list only and test extensions. Measured here: .NET 10 listed a 20,000-entry, 402 MB
  local ZIP in 74 ms.
- TAR: must walk the headers. Compressed TAR: must decompress the whole stream, so never probe one just to decide
  whether to show it.
- The tree shows archives without looking inside (as it shows folders without images). Probe only where it matters:
  folder jumps and Include subfolders, on a worker thread, cached.
- Find candidates by extension, but pick the reader by the file's first bytes: `.cbr` files that are really ZIPs
  (and the reverse) are common.

## Passwords

Skip for now, but say so ("password-protected, skipped" in the status bar), never fail silently.
ZIP lists names and flags encrypted entries, so unencrypted ones can still be shown. RAR and 7z can encrypt the file
list too; then nothing can be listed and the whole archive is skipped. No password prompt in any phase yet.

## Performance and solid archives

In a solid 7z or RAR, reaching one file means decompressing what came before it. Thumbnailing that naively is
quadratic. Plan: one sequential pass that writes the images to a session temp folder, showing thumbnails as they
arrive. Compressed TARs get the same treatment. This is what NeeView does for solid 7z. Reuse the pattern of
`UpscaleCache`: per-process folder, size limit, deleted at exit, orphans swept at start.

ZIP and plain TAR are read into memory per image and never touch disk. Keep the archive open between reads
(re-reading a big index per thumbnail is wasteful), but share read/delete access and close it when idle so the file
is not locked. A `ZipArchive` is not thread safe and thumbnails load in parallel: lock around reading the bytes,
decode outside the lock (or one handle per worker).

## Other considerations

**Behaviour inside an archive (read only)**

| Command | Behaviour |
|---|---|
| Delete, Move To, Rename, EXIF Rotate | Greyed out |
| Copy To | Extracts the selection (worth having) |
| Show in Explorer / Finder | Selects the archive |
| Drag out, "open with" style actions | Extract to temp first, or disabled in the first version |
| Refresh / watcher | A changed or deleted archive rescans its entries |

**Safety**

- Never build a disk path from an entry name (path traversal, "zip slip"). Temp files get generated names.
- Cap entry size, total temp size and entry count (decompression bombs).
- No archives inside archives in the first version.
- SharpCompress: use 0.48.0 or later ([CVE-2026-44788](https://github.com/adamhathcock/sharpcompress/security/advisories/GHSA-6c8g-7p36-r338),
  in `WriteToDirectory`, which we would not call). 0.51 has API breaks and is in beta; its default dictionary limits
  may reject very large-dictionary 7z files.

**Data quirks**

- Skip `__MACOSX/`, `._*`, hidden entries.
- Two entries can differ only by case, or repeat a name; `PathUtil.Comparer` ignores case, so dedupe.
- Old ZIPs without the UTF-8 flag may show garbled non-English names.
- Dates are the entry's time (ZIP: 2 s resolution, no time zone), no creation date. Size sort uses unpacked size.
- Corrupt or truncated archives: broken placeholder and a message; show what can be read.
- Very large archives on network shares: listing must be cancellable and off the UI thread.

**Project**

- SharpCompress would be the first NuGet package in Core (the "no NuGet" rule needs your agreement; the only current
  exception is ONNX Runtime). Phases 1 and 2 need no package. MIT is compatible with shipping inside this app; add
  its notice to `LICENSE-NOTICE.md`.
- "Open with" entries for `.cbz`/`.cbr` in the installer would be a natural follow-up.
- Update README, TESTS.md, CLAUDE.md, CHANGELOG.

## Phases

1. **File-access layer** in Core and both decoders, with no visible change. The riskiest refactor, done alone.
2. **ZIP/CBZ and TAR/CBT** (built in): virtual paths, scanner, tree, toggle, read-only commands, slideshow. Windows.
3. **SharpCompress**: 7z, RAR, compressed TARs, solid pre-extraction. First test: solid RAR (its docs contradict
   each other on which API handles it) and large-dictionary 7z.
4. **Mac front end** (can follow phase 2).

Tests: small fixture archives (built in code for ZIP/TAR; checked in for 7z/RAR, including solid, encrypted,
encrypted names, traversal names, truncated).

## Decisions made (2026-12-22)

- The SharpCompress package is approved.
- Support ZIP/CBZ, TAR/CBT, compressed TARs, 7Z/CB7 and RAR/CBR. ISO, CAB and LZH are skipped (as are ARJ, ACE and
  single .gz/.bz2 files).
- An archive behaves like a subfolder.
- The setting is called **Archives**, off by default: a status-bar checkbox beside Subfolders, a View menu item and
  Preferences > View. (Where this plan says "Show Archives", read "Archives".)
- Everything under "Other considerations" is agreed.
- Messages such as "password-protected, skipped" go to the status bar. **No new popups.** The slideshow has no status
  bar, so there they use its existing on-screen message, like the folder-jump messages.

## Slow archives (agreed)

**Slow archives under 100 MB are always unpacked**, whether or not the setting is on; the setting only decides what
happens to bigger ones.

A second setting, in Preferences > View only, off by default: **Include slow archives**.

"Slow" means the whole archive must be unpacked before its pictures can be shown: compressed TARs (slow even to
list) and solid 7z/RAR (quick to list, slow to open). Solid is 7-Zip's default, so many .7z files count. Solid can be
detected from the header without unpacking (to verify with SharpCompress).

- Off: slow archives are left out of automatic reading (Include subfolders, folder jumps, looking for images), and
  the status bar says how many were skipped.
- Opening one on purpose (tree, File > Open, drag and drop) always works, with the progress bar, and can be cancelled
  by choosing another folder.
- Slow archives under 100 MB are included anyway. The figure is a guess that has not been tuned by measurement.

Built in phase 3: `Unpacking` writes a slow archive's pictures to a per-process temp folder in one pass (4 GB kept in
all, 8 GB per archive, 1 GB of free space left). SharpCompress's dictionary limits are raised to 256 MB, since the
64 MB default refuses 7-Zip's stronger settings. RAR is untested for want of sample files. A big slow archive given on
the command line opens in the browser (with progress) instead of starting a slideshow. Slideshow folder jumps pass
over slow archives without saying so.

## Phase 4: notes for the Mac

Start by merging `main` into `mac`. The shared code (listing, reading, unpacking, the slow rule, messages, Copy To)
arrives with the merge, and SharpCompress comes with the reference to Core. What is left is in `mac/Emberlight.Mac`,
which was looked at only by searching it from Windows; Windows' `MainWindow` and `PreferencesWindow` are the example.

- **Decoding:** `ThumbnailDecoder`, `SlideDecoder`, `GifLoader` and `SlideshowWindowController` use
  `CGImageSource.FromUrl`, and the decoders and `UpscaleCache` use `FileInfo`. Read through `ImageFiles.OpenRead` /
  `TryGetDetails` and `CGImageSource.FromData` instead (`UpscaleCache`'s own cache files can stay as they are).
- **Folders:** use `ImageFolders.Exists` where `Directory.Exists` checks a folder the user browses to
  (`MainWindowController`). Pass the setting to `DirectoryScanner` (`Archives`, `SlowArchives`),
  `FolderNavigator.GetSubfolders` and `FolderWatcher` (also handle `ArchiveChanged`).
- **UI:** an Archives menu item and checkbox beside Subfolders (`AppSettings.Archives`, off by default), and in
  Preferences both that and Include slow archives (`AppSettings.SlowArchives`). Rescan when either changes.
- **Messages, no new popups:** show `ScanNotes.Summary`, and `DisplayText.ReadingArchive` from `ScanNotes.Reading`.
- **Read only:** refuse delete, rename, move and rotate when `ArchivePath.IsInArchive`; Show in Finder shows
  `ArchivePath.OnDisk`.
- **Unpacking:** call `ArchiveStore.StopUnpacking` when the browser moves on. Temporary files are deleted on .NET's
  `ProcessExit`, which may not run when a Mac app quits: call `ArchiveStore.Clear()` on quit and check.
- `ImageInfo.ForFile(FileInfo, ...)` can go once the Mac no longer uses it.

## To do: test RAR

Skipped for now (user's decision, 2026-12-22); **to be done later.** `.rar` and `.cbr` are offered but have never been
run: there are no sample files, and none can be made without WinRAR. Needed: a normal, a solid and a
password-protected RAR (one of them with encrypted file names), in both RAR4 and RAR5 if possible. Check listing,
reading, the solid unpacking pass (SharpCompress's documentation suggests solid RARs may need its `RarReader` rather
than `RarArchive`), the password messages, and add small fixtures to `tests/Emberlight.Tests/Fixtures`.

## How other viewers do it

| Project | Approach | How much was checked |
|---|---|---|
| [NeeView](https://github.com/neelabo/NeeView/tree/master/NeeView/Archiver) (C#/WPF) | Built-in ZIP into memory; native 7z.dll for the rest; solid 7z pre-extracted to temp | Source read |
| [YACReader](https://github.com/YACReader/yacreader/tree/develop/compressed_archive) (C++/Qt) | libarchive, unarr, 7-Zip backends | Folder listing only |
| [Simple Comic](https://github.com/MaddTheSane/Simple-Comic) (macOS) | XADMaster library | Submodule list only |
| [nomacs](https://github.com/nomacs/nomacs) | ZIP only, optional QuaZip | README only |
| [PicView](https://github.com/Ruben2776/PicView) (C#) | Lists many archive formats | Code not located |
| [ImageGlass](https://imageglass.org/docs/supported-formats) | No archive formats listed | Docs only |
| [Phoenix Slides](https://github.com/gobbledegook/creevey) | No archive support listed | README and file list |

The C/C++ and native libraries above are ruled out by the fully managed rule; NeeView's design is the useful model.
