# Emberlight - project notes for Claude Code

**Emberlight** is a Windows-only, fully managed C# (.NET 10, WPF) port of **Phoenix Slides** (macOS Objective-C image
browser + slideshow, https://github.com/gobbledegook/creevey by Dominic Yu), plus a few features beyond the original.
See `README.md` for the mapping from original classes to this code.

**macOS version (`mac` branch only):** a personal AppKit build of Emberlight lives under `mac/`. Read
`mac/PLAN.md` and `mac/CLAUDE.md` before working on it. Mac-specific code never goes in Core; generic Core changes
land on `main` first. The `mac` branch is pushed to GitHub as a backup copy (user's decision, 2026-11-26, reversing the earlier "stays local"), but it
is a permanent separate branch: **never merge `mac` into `main`, never open a PR from it, never build releases from it** (the
release workflow only runs on `v*` tags, CI only on `main`). `main` is merged *into* `mac`, never the other way.

Naming (decided with the user): the app was developed as "Phoenix Slides for Windows" and renamed **Emberlight** so
it doesn't reuse the original author's name. The attribution "Emberlight is a Windows port of Phoenix Slides by
Dominic Yu" must stay prominent (README first lines, About box, installer comments, `LICENSE-NOTICE.md`); the license
requires credit. The user rejected "Phoenix Photos" (too close to the original, and "Phoenix" is overloaded). The icon is
kept as designed. Settings live in `%APPDATA%\Emberlight`; the one-time migration from the old `%APPDATA%\PhoenixSlides`
folder was removed at the user's request (they were the only user), so the app itself mentions Phoenix Slides only as
attribution.

## License - read before suggesting anything about distribution
The original is **CC BY-NC-SA 2.0**; this port is an adaptation. Keep `LICENSE-NOTICE.md`, keep attribution,
non-commercial only, share-alike. Do not copy code from the original repo's bundled third-party libraries
(libjpeg, exiftags, dcraw). The user wants a fully managed port: **no native code, no C library wrappers**.

## Commands
    dotnet build Emberlight.sln
    dotnet run --project tests/Emberlight.Tests          # core tests; exit code = number of failures
    dotnet run --project src/Emberlight.App              # the WPF app (Windows only)
Target framework is **net10.0 / net10.0-windows** (C# 14; migrated from .NET 8 on 2026-10-13 with SDK 10.0.401).
.NET 10 is an LTS release (supported until November 2028). Core and the tests build and run on Linux/macOS too; the App needs Windows.

## Packaging
`scripts/publish.ps1` (self-contained + framework-dependent single-file x64 builds), `installer/Emberlight.iss`
(Inno Setup, per-user install, optional "Open with" entries), `.github/workflows/release.yml` (tag `v*` -> GitHub
release). Icon: `src/Emberlight.App/Assets/app.ico` (placeholder generated with Pillow). Version is set in two
places: the App `.csproj` and the `.iss`. Release notes: add a `## vX.Y.Z - date` section to `CHANGELOG.md` before
tagging; the release workflow copies that section into the GitHub release above GitHub's automatic commit list (a tag
without a section just gets the automatic list). Builds are intentionally **unsigned** (user won't pay for a certificate; the
user turned off Windows 11 Smart App Control to run it). `publish.ps1` has an optional signing step (store cert, .pfx or
Azure Artifact Signing) that is inert unless a signing option is given; see README "Windows security prompts". The packaging files were written without a Windows machine; the user has since built and run an exe from them
(it launched but was blocked by Smart App Control, so the build itself works). The release workflow has run
successfully on GitHub for v0.1.0 and v0.2.0; the installer script has not been confirmed on Windows - verify it on
first use. WPF can't be trimmed; don't enable PublishTrimmed.

## Architecture rule: decisions live in Core, UI stays thin
`src/Emberlight.Core` (one dependency, SharpCompress; unit tested) holds every piece of real logic. `src/Emberlight.App`
(WPF) only renders, routes input (key maps, focus rules) and makes platform calls (WIC, Recycle Bin, dialogs, drag and
drop). When adding a feature, write the logic in Core with tests first and keep the WPF side to glue.
Core is grouped in area folders; the namespace is `Emberlight.Core` throughout (folders only, no sub-namespaces):
- **Browser/** - `FileListing` (sorted grid items, `Reconcile`), `SubfolderScope`, `BrowserCommands` (keys as
  commands), `SubfolderJumper`, `FolderGroups`, `PinnedFolders`, `FolderTreeRoots`/`TreeChildren`, `ClickExpandTracker`, `ThumbnailGridMath`, `ThumbnailScheduler`.
- **Slideshow/** - `SlideshowState` (navigation), `SlideshowCommands`, `KeyHelp`/`SlideshowHelp`, `FolderJumper`
  (Ctrl+Right/Left), `SlideshowFollow`, `SlidePreload`, `WindowFit`, `WheelStepper`.
- **Imaging/** - `ExifReader`/`ExifData`, `ImageOrientation`, `ImageInfo`, `DecodePolicy`, `GifAnimation`
  (`GifCompositor`)/`GifAnimationBuilder`, `ImageViewport`/`ZoomMath`, `ViewerInput`.
- **Files/** - `DirectoryScanner`, `FolderWatcher`, `FolderNavigator`, `FileComparers`/`SortOrder`, `FileTransfer`,
  `FileEdits` (`OrientationEditor`, `FileDeletion`, `FileRename`, `IRecycleBin`), `PathUtil`, `ImageFileTypes`, `StartupArgs`,
  `ImageFiles` (all reading of an image's contents and details goes through it, never `FileStream`/`FileInfo`, so that
  archive entries can be added; see `docs/archive-support-plan.md`).
- **Archives/** - `ArchivePath` (virtual paths such as `a.zip\dir\p.jpg`), `ArchiveIndex`, `ArchiveStore` (lists and reads
  ZIP, TAR, compressed TAR, 7z, RAR), `Unpacking` (temp-folder pass for compressed TARs and solid 7z/RAR), `ScanNotes`. See "Archives" under behaviour decisions.
- **Settings/** - `AppSettings`/`SettingsStore`, `PreferencesInput`/`PreferencesFollowUp`, `ColorText`,
  `ColorPicker` (`ColorPickerModel`, `Hsv`).
- **Imaging/** also holds the upscaling logic: `UpscalePlan`, `SizeBudgetLru`, `ColourMatch`, `TileUpscaler`/`ITileModel` (see "AI upscaling" below).
- **Audio/** - beat-synced slideshow (ported from the `mac` branch, 2026-12-08): `Fft`, `OnsetEnvelope`, `BeatTracker`,
  `BeatAnalyzer`/`BeatDiagnostics` (pure, tuned on the Mac against real music with `tools/beatlab`), `BeatEngine` (source ->
  worker thread -> analyzer), `BeatText` (overlay lines, options from settings), `ISystemAudioSource`, `AudioConvert`/`StreamResampler`.
- **Common/** - `DisplayText`/`SlideshowOverlay` (all user-visible strings), `RandomizableList`, `LruCache`,
  `ListExtensions`, `NaturalStringComparer`, `FileSizeFormatter`, `BuildVersion`.

Windows-side pairings to keep in step: the slideshow window's `MapKey` (keys to `SlideshowCommand`) and `HelpKeys`
(key names for `SlideshowHelp`); the main window's `MapWindowKey`/`MapGridKey` (keys to `BrowserCommand`). WIC's GIF
metadata queries stay in `ImageService`; `ColorText` doesn't read WPF's `sc#` scRGB form.
Compare paths with `PathUtil.Comparer`/`PathUtil.Comparison`/`PathUtil.SamePath`, never a hard-coded
`OrdinalIgnoreCase` (that stays only for file extensions), so case rules live in one place.
As of 2026-10-16 nothing is left to move out of the App, and the plan is to stop extracting unless a macOS front end
(which would share Core) becomes real; prefer keeping new logic next to its area's existing types.

## Tests
Custom dependency-free runner in `tests/Emberlight.Tests` (helpers in `TestHarness.cs`; synthetic EXIF/JPEG/PNG
builder in `ExifTestBuilder.cs`). No NuGet packages are used in the tests, and only SharpCompress (7z, RAR, compressed TAR; user approved, managed, MIT) in Core (the App also has ONNX Runtime for upscaling; see "AI upscaling"); keep it that way unless there is a strong
reason (a JPEG 2000 decoder would be one). Register new test groups in `Program.cs`. `TESTS.md` (repo root)
describes every test in a line or two: update it whenever tests are added, renamed or removed. The `FolderWatcher` tests
are timing based and could be flaky on a loaded CI machine.

## Verification status (be honest about this)
- Core: ~548 tests, fuzz tests, and mutation checks (deliberately break the code, confirm tests fail).
- App: originally written on Linux where WPF cannot run, so it was only compile-checked against WPF API
  definitions. Since then the user has run it on Windows: it launches and works, large folders load well, and
  the features below were exercised. Treat anything not listed as untested until run.
- `VirtualizingGridPanel` (custom WPF panel) was written to WPF's real VirtualizingPanel contract; no problems
  reported so far, but it is the most intricate piece of UI code.

## Design rules (decided with the user)
- **Keep the window as simple as Phoenix Slides.** Don't add permanent on-screen controls (toolbars, buttons, panels)
  unless they're clearly justified; prefer menu items, keyboard shortcuts and right-click menus, which cost nothing
  until used. (Back/forward buttons for folders were turned down for this reason.) Something the user switches on
  themselves can show up when they do: the pinned-folder list exists only while a folder is pinned.
- **Right-click menus only contain items that are also in the menu bar**, with the same names, shortcuts and
  handlers. A right-click menu is a shortcut to existing commands, never a place for new ones.
  **Exceptions (agreed with the user): managing pins.** A pin's right-click menu has Rename Pin and Move Up / Move
  Down (only there),
  and the folder tree's right-click menu has Pin Folder / Unpin Folder, which works on the folder clicked rather than
  the folder on screen like File > Pinned Folders > Pin Current Folder. Don't add others without asking.

## Behaviour decisions made with the user (keep these)
- **Pinned folders** (`PinnedFolders` in Core, `AppSettings.PinnedFolders`): saved in the settings, and saved as soon
  as they change. Shown in a list above the folder tree (`PinList`) only while something is pinned; 22 px rows like
  the tree, about six rows and then it scrolls, with a 1 px `DividerStrokeColorDefaultBrush` line between it and the
  tree (the tree's own border brush is invisible in Fluent); no limit on the number. Clicking a pin opens it like File > Open (the
  tree expands to it); the pin for the folder on screen is highlighted. Pins never expand in place (no duplicate
  subtrees). New pins go at the bottom; order is changed with Move Up / Move Down on the pin's right-click menu (no
  drag and drop). Pin with File > Pinned Folders > Pin Current Folder, or the tree's right-click Pin Folder; unpin
  with the same commands or the pin's right-click Unpin Folder. File > Pinned Folders lists every pin, which is how the
  Ctrl+1 to Ctrl+9 shortcuts (first nine pins) are shown; the pin tooltips show path and shortcut. Labels are the folder
  name, plus the parent's name when two pins share a name (the full path if that still matches).
  **Rename Pin** (pin's right-click menu, or F2 in the pin list for the highlighted pin; `PinNameWindow`) gives a pin
  its own name, which replaces the label entirely and is shown exactly as typed (the user chose this over a note in
  [ ] after the name). Named pins are left out of the same-name comparison. Emptying the name goes back to the
  automatic label; clicking OK on the unchanged text changes nothing. Names are saved in
  `AppSettings.PinnedFolderNames` (path -> name, beside the plain path list, so older settings files still load) and
  are dropped when the pin is unpinned. Nothing checks pins at startup (an offline drive could
  stall the window); a pin is looked for on a worker thread when opened, and a missing one gives a status-bar message
  and stays pinned.
- **Thumbnail right-click menu** (`ThumbContextMenu` in `MainWindow.xaml`, set on each grid cell by
  `ThumbContainerStyle`): Copy To, Move To, Rename, Show in Explorer (opens the folder with the selected files highlighted, one window per folder; `ExplorerShell`, added 2026-12-09 to match the Mac's Show in Finder), then Move to Recycle Bin. The File menu lists them in the same
  order. Right-clicking an unselected thumbnail selects just it; inside a selection it keeps the selection (the
  ListBox's own behaviour). No menu on empty grid space.
- **Rename** (File menu, right-click menu, `F2` in the grid): one file at a time (greyed out otherwise; F2 then says
  so in the status bar), in a small dialog (`RenameWindow`) rather than editing on the thumbnail. The name without its
  extension is selected at first. The name is checked as it is typed (`FileRename.Problem`: Windows' forbidden
  characters, reserved device names, a trailing dot, 255 characters, a name already taken), and Rename is greyed out
  while it's invalid. Changing the extension asks first (Yes/No), and says so if the file will leave the grid. A
  change of case only works (through a temporary name). Afterwards the file stays selected under its new name.
  The user tried the right-click menu and Rename in the app on 2026-10-16, including these cases; all worked.
- **Archives** (ZIP, TAR, compressed TAR, 7z, RAR and their comic names; plan and remaining phases in `docs/archive-support-plan.md`): off by
  default; status-bar checkbox beside Subfolders, View > Archives and Preferences > View. An archive behaves like a
  subfolder. Read only (Delete, Rename, Move, Rotate are refused; Copy To takes a copy out; Show in Explorer shows the
  archive). Password-protected and damaged archives are skipped with a status-bar note; **no new popups**. Nothing is
  ever written to a disk path made from an entry's name except the last part, by Copy To. No archives inside archives.
  **Slow** archives (compressed TARs, solid 7z/RAR) are unpacked in one pass to `%TEMP%\Emberlight-archives\pid-N`
  (made-up file names; deleted at exit, orphans swept next run). Those of 100 MB or more are only read when opened on
  purpose, unless Preferences > View > Include slow archives (`AppSettings.SlowArchives`) is on; skips are counted in
  the status bar. **To come back to (user, 2026-12-22): RAR is untested** - see "To do: test RAR" in
  `docs/archive-support-plan.md`.
  Compressed TARs are decompressed by us (`Unpacking.Decompress`, buffered), not by SharpCompress's format detection,
  which calls bzip2 files over 900,000 bytes damaged; without the buffer bzip2 was 20x slower.
- **Image formats:** whatever WIC decodes natively (JPEG, PNG, TIFF, BMP, GIF). HEIC, WebP, RAW and JPEG 2000 are
  intentionally out of scope for now.
- **Animated GIFs** play in the slideshow only (thumbnails show the first frame). WIC gives the frames and metadata
  (`ImageService.LoadGifAnimation`); `GifCompositor` (Core) composes them following each frame's disposal, delays of
  0-1 become 100 ms (as browsers do), and it loops forever. `GifPlayer` shows the frames in one `WriteableBitmap`
  through `Viewer.ReplaceBitmap`, so zoom/pan/rotate keep working. Auto-advance waits at least one play-through
  (`GifAnimation.Duration`). Both are preferences on the Slideshow tab, on by default: "Play animated GIFs"
  (`SlideshowPlayGifs`; off = first frame only, and the frames aren't loaded at all) and, indented under it, "Let GIFs
  finish before auto-advancing" (`SlideshowGifsFinish`). The user chose the Slideshow tab over a separate GIF tab.
- **Colour preferences** (slideshow background, behind transparent pictures) can be typed (#RRGGBB, #AARRGGBB or a
  colour name) or picked: `Controls/ColorPickerButton` beside each box opens a popup with preset swatches, a
  saturation/brightness square, a hue bar and an opacity bar (alpha matters: #00000000 lets the slideshow background
  show through). Its `Text` is bound two-way to the box; the logic is `ColorPickerModel`/`Hsv` in Core (HSV, so the hue
  survives dragging to grey or black). WPF has no colour picker; the user chose this over WinForms' ColorDialog (no
  alpha, not Fluent) and the Extended WPF Toolkit (NuGet). The picker writes #RRGGBB, or #AARRGGBB when not opaque; a
  name typed by hand stays as typed. Esc/Enter close the picker without closing Preferences. The old "e.g." hint
  beside the boxes is now in their tooltips and the popup's footer.
- **Info panel width** is adjustable with a splitter (`InfoSplitter`, hidden with the panel), like the folder tree's,
  and saved as `AppSettings.InfoPanelWidth` (default 280, kept within 160-800) when the panel is hidden and at exit.
- **Behind transparent pictures** defaults to white (`#FFFFFF`; it was `#00000000`, i.e. the black slideshow
  background showed through). Only affects new settings files; a saved colour is kept. GIFs whose frames would exceed 256 MB are shown still. WPF's `GifBitmapEncoder` ignores
  frame metadata (delay, disposal, position), so test GIFs must be patched by hand.
- **Include subfolders** (checkbox in the status bar + View menu): by default stays on while browsing inside the folder
  tree where it was switched on and switches off when you pick a folder outside that tree. Preferences > View lets the
  user choose "Always" instead (`AppSettings.IncludeSubfoldersMode`, `PathUtil.SubfoldersStayOn`); this choice is
  deliberately not in the View menu. During slideshow folder jumps it
  stays on, and the browser's tree root moves to the folder jumped to.
- **Preferences** are saved when OK is clicked (plus session state - last folder, window size, sort - at exit).
  The Preferences View tab mirrors the View menu's settings (sort, filenames, subfolders, info panel, More EXIF
  details, which is now persisted) and the Slideshow tab mirrors the Slideshow menu.
- **Loading feedback:** status-bar progress bar and text while scanning/sorting/loading a folder.
- **Rescans of the folder on screen don't flicker** (the watcher's RescanNeeded, e.g. a subfolder deleted with
  subfolders included; the subfolders switch; Preferences): the grid stays as it is while scanning and is then updated
  in place (`FileListing.Reconcile`, `MainWindow.ApplyRescan`), keeping thumbnails, selection and scroll position; the
  busy indicator appears only if the scan takes over 400 ms. F5 / View > Refresh still reloads from an empty grid
  (the user's "start over", and it also catches edits a watcher overflow missed). Measured: the old path blanked the
  grid for a couple of frames during a 1,500-file rescan; the in-place path never did.
- **Slideshow Ctrl+Right / Ctrl+Left:** jump to the next/previous *sibling* folder in natural name order. Skips
  folders with no images, stops at the ends (beep + message, no wrap-around), keeps random mode (new folder starts
  on its first image, then shuffled). The reference folder is the folder the slideshow was started from (or last
  jumped to) while the current slide is inside it, otherwise the slide's own folder. The browser follows in the
  background (debounced 400 ms) and selects the last-viewed image when the slideshow closes.
- **Status bar (right side, in this order):** Slideshow button, Include subfolders, Random, thumbnail-size slider. The Random
  checkbox and Slideshow > Random Order are the same setting (`AppSettings.SlideshowRandom`), kept in sync by
  `SyncMenuState`. The Slideshow button is disabled while the grid is empty. Browser shortcuts: `Ctrl+F` toggles
  Include subfolders, `Ctrl+S` toggles Random (handled in `OnPreviewKeyDown`).
- **Network shares:** a UNC share without a drive letter (`\\server\share`) gets a top-level tree entry, labelled
  `share (\\server)`, the first time a folder on it is opened (`SelectPathInTree`, `PathUtil.NetworkShareLabel`).
  For this session only; there's no browsing of a server's shares (that needs native calls). Tree folders read their
  subfolders on a worker thread (`EnsureChildrenLoadedAsync`); `SelectPathInTree` walks down level by level and stops
  if the user picks another folder meanwhile (`_treeSelectVersion`).
  The top level is built off the UI thread too (`BuildTreeRootsAsync`): each drive's readiness is checked separately
  and the drive slotted into letter order when it answers, so an offline mapped drive can't stall startup. The drive
  letters are looked at again every 5 s (`OnDrivePoll`, `FolderTreeRoots.CompareDrives`/`DriveInsertIndex`): new or
  not-yet-ready letters get a readiness check (so mapped drives appear when a VPN connects), vanished letters are
  removed. A drive whose letter stays but whose connection drops stays in the tree, as in Explorer. File > Open
  and drag-and-drop still check that the folder exists on the UI thread (the user chose to leave those).
- **Starred shortcuts first:** a folder opened at startup, with File > Open, "Open with", drag and drop, a pin or a
  slideshow follow that is a starred shortcut's folder (Pictures, Desktop, Documents, Downloads) or inside one is shown
  under that shortcut, not under its drive (`FolderTreeRoots.TreeChain`, used by `SelectPathInTreeAsync`); the closest
  shortcut wins. Folders outside them still go through the drive. Not yet run on Windows.
- **Folder tree:** clicking a folder's name expands it (`OnTreePreviewMouseDown`), and clicking another folder collapses
  the folders earlier clicks opened, except the new folder's parents (`ClickExpandTracker`). Folders opened with the
  arrow or keyboard are never auto-collapsed (using a folder's arrow stops tracking it). Folders the app opens itself
  (startup folder, File > Open, drag and drop, slideshow follow) count as clicked at every level (`OpenAsIfClicked`). Double-click doesn't collapse;
  keyboard navigation neither auto-expands nor auto-collapses. A folder's subfolders are re-read every time it is
  expanded, and live for the folder on screen (the watcher's `FoldersChanged`) and on F5; the update adds and removes
  entries in place (`TreeChildren.Compare`), so open folders stay open.
- **Group by Folder** (View menu, `AppSettings.GroupByFolder`, off by default, enabled only with Include subfolders;
  `FolderGroups` in `Browser/`) is an *experiment* the user wanted to try before deciding whether to keep it: the
  listing's comparer puts the folder's own images first, then each top-level subfolder's images (natural order, deeper
  folders belong to their top-level one) with the chosen sort inside each (`FileListing.SetGrouping`, applied at every
  rescan by `MainWindow.ApplyGrouping`). The marker is the light version: the first image of each subfolder gets a gray
  bar on its left edge and a small name label, drawn by the item template from `VirtualizingGridPanel.GroupLabel`,
  which the panel sets on each visible container from `ViewSettings.GroupLabeler` (so no per-item state, and the grid
  geometry is unchanged). The full version (a real break/rule between groups) would need row-aware grid maths and was
  not built. Known loose end: a slideshow started from the grid follows the grouped order, but files it adds later are
  placed with the plain sort comparer. Not yet run on Windows.
- **Ctrl+Down / Ctrl+Up (subfolder jump)**, browser (View > Next/Previous Subfolder, greyed out unless Include
  subfolders is on) and slideshow: select/show the first image of the next/previous folder among the listed images
  (`SubfolderJumper` in `Browser/`: top folder first, then a depth-first walk in natural name order, so a folder is
  followed by its own subfolders), whatever the sort order. "First" is by the grid's order (slideshow: the unshuffled
  order; a shuffled show stays shuffled). Up always goes to the previous folder, not to the start of the current one.
  No wrap-around (beep + message). In the browser this replaces the ListBox's Ctrl+Up/Down focus-without-selecting.
  Not yet run on Windows.
- **Slideshow `S`:** toggles random for the *running* slideshow only (does not change the saved setting). Off = continue in
  sort order from the current slide; on = current slide first, rest reshuffled. Shows a toast. Quit keys: `Q`, `Esc`, `.`.
- **Slideshow `` ` `` (fast as possible, 2026-12-15):** auto-advance whose interval follows measured load times
  (`SlidePace` in `Slideshow/`: average decode time + average display time over the last 12 slides; clamped 0.03-10 s,
  0.5 s until the first slide is timed). Decodes are timed wherever they happen (foreground and preload,
  `SlideshowWindow.LoadTimed`); `RestartTimer` pushes the current value into `SlideshowState`, so Space-to-pause and the
  end of the show work as for any timer. While on, preloading ignores the 200 ms settle rule and looks only ahead.
  Like beat sync it is left by a timer key or by `B` (and `B` leaves it), and `` ` `` again restores the old interval. AI upscaling, if on, is switched off while fast mode runs (it would hold the show up) and back on when fast mode ends (only if it is still off; closing the slideshow restores it too).
  Not yet run on Windows; the 12-slide window and the "load + display" formula are untuned guesses.
- **Slideshow `D`:** random on = reshuffle (current slide first); random off = jump to a random *other* slide and
  carry on in sort order (random stays off; the user changed this from "turn random on" after trying it). Toast says
  which. Running slideshow only, like `S`.
- **Slideshow mouse wheel:** up = previous slide, down = next, one slide per notch (`WheelStepper` adds up touchpad
  steps). Ctrl+wheel zooms, and a zoomed-in picture pans with the wheel instead (the viewer handles those first).
- **"Open with" / files on the command line:** start a slideshow (if the preference is on) with the browser opened
  behind it at that folder (`MainWindow.ShowSlideshow`), so quitting the slideshow returns to the browser with the
  last-viewed image selected instead of exiting the app.
- **Theme:** WPF's Fluent theme (`ThemeMode="System"` in `App.xaml`) follows the Windows light/dark setting and accent
  colour. The API is still experimental in .NET 10 (warning WPF0001, suppressed in the App `.csproj`). Windows use the
  solid `ApplicationBackgroundBrush` rather than Fluent's translucent Mica (wallpaper tint would skew photos). The
  slideshow window stays black by design.
- "Rotate" in the browser edits the EXIF orientation tag only (lossless); there is no pixel rotation.
- **Deleting asks first, every time** (browser Delete key and menu, and the slideshow's Delete key), Yes/No, in the
  user's wording: `Are you sure you want to send "<filename>" to the Recycle Bin?`; several files: "these N files"
  (`FileDeletion.ConfirmationText`). This replaced asking only above 10 files. The slideshow holds auto-advance while
  asking.
  **Volumes without a Recycle Bin** (found 2026-12-09, tested: a UNC path made `FileSystem.DeleteFile(..., SendToRecycleBin)` delete the file for good, silently): `RecycleBin.CanRecycle` says only fixed local drives have one (UNC shares, mapped network drives and USB sticks do not; it does not know about a fixed drive whose bin is turned off). `FileDeletion.Run` (Core) asks the usual question for the recyclable files and a separate warning (Warning icon, default No: "can't be moved to the Recycle Bin. Do you want to delete it permanently? This can't be undone.") for the others, and deletes those with `File.Delete` only if confirmed. Declining the warning leaves them. Same as the Mac's "Delete Immediately". Not yet tried on a real share or USB stick from the app.
- **Move To:** read-only files move like any other (as in Explorer; the user chose to keep it). Moving files into the
  folder they are already in leaves them where they are and in the grid ("N already in that folder").

## Gotchas learned the hard way
- Name the sort-field enum `SortField` (a `SortKey` collides with `System.Globalization.SortKey`).
- A WPF binding to a *derived* property only updates if you raise `PropertyChanged` for it too
  (`ViewSettings.OuterCellWidth/Height` must be raised alongside `CellWidth`).
- Custom `VirtualizingPanel`: touch `InternalChildren` before using `ItemContainerGenerator`; `Panel` handles Reset
  but not Add/Remove/Replace/Move; use `protected override` for `BringIndexIntoView`.
- `FileSystemWatcher` doesn't reliably report the watched folder itself being deleted, hence `FolderWatcher` polls.
- With a non-virtualizing list, adding thousands of items freezes WPF (all containers are measured in one pass).
- Slideshow key bindings assume a US keyboard layout.
- The thumbnail loading placeholder is the app icon with square corners (`ImageService.MakeIconPlaceholder`): it paints
  the icon's gradient (colours sampled from `app.ico`) and draws the icon clipped inside its rounded rim. If the icon
  artwork changes, re-sample those colours; if `app.ico` loses its 256 px frame, the old grey placeholder is used.
- Fluent theme: a custom `Style` must use `BasedOn="{StaticResource {x:Type ...}}"`, or it silently falls back to the
  classic look. Don't hard-code UI colours; use Fluent brushes such as `TextFillColorSecondaryBrush` or
  `DividerStrokeColorDefaultBrush` so both light and dark work. Fluent list items have a minimum height and padding:
  `ThumbContainerStyle` resets them, because the grid maths needs exact cell sizes. The status bar has compact styles
  in `StatusBar.Resources` (no 120 px checkbox minimum width or 32 px minimum heights; slider 30 px tall, since any
  shorter clips the bottom of its thumb, and lifted 1 px so the track lines up with the labels); it is 36 px tall instead
  of Fluent's 66. If the slider height changes, re-measure the lift: it depends on the height.
  The folder tree is compact too (`TreeView.Resources`): 12 px text and 22 px rows instead of 14 px and ~31 px.
  Menus likewise: 12 px text, a 30 px menu bar and 24 px items instead of 49 and 36. Fluent's menu templates hard-code
  their margins (padding only adds to them), so `OnMenuItemLoaded` shrinks the named template parts (`Border`, its
  content grid, `CheckBoxIconBorder`) when each item loads; it does nothing if a future template renames them.
  It also fixes the check box column at 22 px in every drop-down (Fluent sizes it per menu, to zero without toggles),
  indents submenu headers (Sort By) to match, and shows the Sort By direction arrow in that column: the arrow is the
  sort item's `Icon` (set in `SyncMenuState`), bound into the template's `CheckBoxIcon`.
  Preferences uses 12 px text too, with slimmer fields and 13 px group headings (styles in `PreferencesWindow.xaml`'s
  resources), but check box and radio rows keep Fluent's 32 px height: the user found tighter rows too cramped. The
  window is 520 x 612 (was 560 x 640), sized to the tallest tab (Slideshow); if a tab gains rows, check it still fits.
- `TreeViewItem.BringIntoView()` right after adding rows does nothing useful (they aren't laid out yet); defer it with
  `Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ...)`, as `SelectPathInTreeAsync` does.

## Beat sync (B in the slideshow) - added 2026-12-08
`B` changes slides to the music playing on the PC. Capture is `App/Audio/WasapiLoopbackSource` (WASAPI loopback of the
default output device through hand-written `[ComImport]` declarations; the user chose this over NAudio, to keep "no NuGet"),
behind Core's `ISystemAudioSource`. Silence arrives as zeros (loopback delivers nothing while silent) so time stays
continuous; a changed default output device is followed and the stream resampled to the original rate. The slideshow keeps the
Core timer active with `BeatFallbackSeconds` as its interval (so Space-to-pause and end-of-show work); the timer only fires
slides while the tracker isn't locked; beats call `SlideshowWindow.OnBeat`. Any timer key leaves beat mode; B again restores
the old interval. Options are on Preferences > Beat (`AppSettings.Beat*`); `I` shows the beat lines. Verified: Core tests,
and a throwaway console run captured ~5 s of live system audio in 5 s. Tried by the user on two EDM tracks (2026-12-08): works, as good as the Mac. Not verified: device switching, the silence fill with
truly silent output. `N` shows the tempo-graph debug window (`App/BeatVisualizerWindow`: owned by the slideshow, WS_EX_NOACTIVATE so keys still reach
the slideshow, drag to move, 30 Hz from `BeatEngine.Diagnostics()`; ported from the Mac, layout checked by rendering it with a real analyzer).
The Mac's per-window "occluded" hold isn't needed here. Only the default output device is listened to (not per-app).

## AI upscaling (U in the slideshow) - added 2026-12-08
Real-ESRGAN x2plus on the GPU, for pictures the slideshow would enlarge by at least `UpscaleMinGain` (default 2x). Design copied from the Mac
build (`mac` branch). Core: `UpscalePlan` (verdicts, tile layout, look-ahead), `SizeBudgetLru`, `ColourMatch`, `TileUpscaler` (cuts into windows, runs
an `ITileModel`, stitches, optional colour match), `UpscaleText`, upscale fields in `AppSettings`. App (`Upscaling/`): `DirectMlTileModel` (ONNX Runtime +
DirectML, fp16 model, one session per window shape), `UpscaleCache` (PNG files in `%TEMP%\Emberlight-upscale\pid-N`, deleted at exit, orphans removed next run),
`UpscaleService` (one worker, priority queue); `SlideshowWindow.Upscale.cs` is the slideshow side (fade-in or wait mode, look-ahead, U and Y keys, `Controls/UpscaleIndicator`,
info lines); `ImageViewerControl.CrossfadeTo`; Preferences > Upscaling. The viewer keeps the picture's own pixel size and just swaps in the 2x bitmap.
- **The one NuGet dependency** (the user agreed 2026-12-08, as the strong reason for the no-NuGet rule): `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4 plus `Microsoft.AI.DirectML` 1.15.4.
  Windows 10's own `DirectML.dll` is too old for ONNX Runtime (error 887A0004), so the newer one is copied beside the exe (csproj `Content` item; it is bundled in a single-file publish).
  Measured by `tools/upscale-bench`: DirectML fp16 22 ms per 256 px window on an RTX 3080 (about the Mac's Neural Engine), 10x faster than the Intel iGPU.
  Single-file framework-dependent publish works (exe 37.7 MB) and upscaled in the published exe; `onnxruntime.lib` and two `DirectML*.pdb` files also land in the publish folder (unneeded).
- **The network runs in a second process** (`Upscaling/TileWorkerProcess`, entry point `Program.Main`; the same exe started with `--upscale-worker`, talking binary tiles over stdin/stdout;
  `UpscaleService` holds a `TileWorkerProcess.Client` as its `ITileModel`, started on first use and restarted if it dies). Reason, found 2026-12-09: running DirectML in the *same process* as WPF's
  hardware rendering crashes (access violation in D3D12Core/NVIDIA driver `nvwgf2umx.dll` inside `InferenceSession.Run`, within seconds of back-to-back runs; kills the app, no managed catch).
  Reproduced with a plain animating WPF window + the model; gone with WPF software rendering, and gone with the model in its own process (not helped by: pauses between runs, graph optimisation off,
  `disable_metacommands`, a single session). RTX 3080, driver 621.24, Windows 10; cause not pinned down further. Verified: 75 s of held-down Right arrow, worker killed mid-run (app carries on, worker restarts), published single-file exe.
  Slideshow look-ahead: `Navigate` sets `_flipping` (this move came within 200 ms of the previous); flipping drops queued upscales and a settle timer re-queues the look-ahead afterwards, a single step keeps the jobs still in the window.
- **The model is not in the repository or the installer yet.** `DirectMlTileModel` looks for `RealESRGANx2-fp16-<W>x<H>.onnx` (shapes 256x256, 384x384, 384x256, 256x384) in `Models` beside the exe,
  then `%APPDATA%\Emberlight\Models`; a missing shape is just not used, and with none the feature says "model not installed". Made with `tools/upscale-bench/py/export.py W H` (33 MB each, the fp16 one).
  How users get them (installer, download, bundled) is undecided.
- **Several slideshows at once** (windowed + full screen; added 2026-12-09, kept in App on purpose): `UpscaleService` is shared, but every `Request`/`Retain` names its owner (the slideshow window). A job is shared by the owners that want it; `Retain` only gives up the caller's claims; priorities are per owner and the active window (`SetForeground`, set on Activated) goes first only among jobs at the same depth (`BackgroundPenalty` = 1, so a window's current slide never waits behind the other's look-ahead). The badge/info queue count is `PendingFor(this)`; the other stats stay global. Built but not run with two slideshows on Windows.
- Pictures with any transparency are skipped (the result is opaque). The result is cached per path+size+date. GPU is DirectML device 0: on a laptop with iGPU + dGPU
  that may be the wrong one (untested). Only tried on the RTX 3080 / Windows 10 so far. **Colour match is switched off** (user's decision 2026-12-08, "for now"): the setting and Preferences checkbox were removed and the service passes `false`; `ColourMatch` and `TileUpscaler`'s `matchColour` parameter stay in Core, tested, for later (it was tuned for the Mac's int8 model; unmeasured for fp16).
- **No PiperSR-2x model choice on Windows** (user's decision 2026-12-09): the Mac build offers PiperSR-2x beside Real-ESRGAN, but it did not work well and the RTX GPU makes Real-ESRGAN fast enough, so Windows stays Real-ESRGAN only. Do not suggest porting it.
- Not yet done: the user hasn't looked at it in use (fade, wait mode, indicator, Preferences tab); only a smoke test (the real app and the published exe both upscaled a picture into the cache).

## Not ported / ideasLossless pixel rotation (jpegtran), RAW (dcraw), update checker, F1-F12 slide categories, Finder alias
resolution, localization (original has 6 languages), app icon, JPEG 2000 (WIC has no built-in decoder; would need a
managed decoder such as CSJ2K via NuGet). Possible extra: a separate key for stepping through subfolders inside the
starting folder when "include subfolders" is on.
