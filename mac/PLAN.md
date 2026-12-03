# Emberlight for macOS - plan

A personal macOS build of Emberlight (not a port of Phoenix Slides): every Emberlight feature, laid out like the
Windows version (folder tree on the left, thumbnail grid, info panel on the right, status bar), with a native Mac
look and Mac conventions. Not publicly distributed.

## Ground rules (decided with the user, 2026-10-16)
- **Branch:** all Mac work lives on the `mac` branch, which is pushed to GitHub only as a backup copy: it is never merged into `main` and never released from. `main` is merged into `mac` from time to time so new Windows
  features and Core fixes come across.
- **Everything Mac-specific stays under `mac/`.** No Mac-specific code in `src/Emberlight.Core`. Generic Core
  changes are fine (e.g. a parameter instead of a hard-coded Windows word), as long as Windows behaviour is
  unchanged and the Core tests still pass. Generic Core changes should land on `main` first and be merged into
  `mac` (see "Core changes" below), so `src/` never diverges between branches and merges stay conflict-free.
- **UI:** native AppKit through .NET for macOS, built in code (no XIBs/storyboards). No NuGet, no bundled native
  libraries; only the system frameworks (AppKit, ImageIO, CoreGraphics, Foundation). Actually `net8.0-macos`, not
  the originally planned `net10.0-macos` - this machine's Xcode can't build anything newer; see `mac/CLAUDE.md`.
- **Mac conventions** (confirmed by the user: Mac location names, modifier keys, menus at the top of the screen):
  Cmd instead of Ctrl, menu bar at the top of the screen with an Emberlight application menu
  (About, Settings... Cmd+, , Quit Cmd+Q), Trash instead of Recycle Bin, Finder instead of Explorer, Mac key glyphs
  in menus and help (⌘ ⌥ ⇧ ⌃). Same command names as Windows wherever a Mac convention doesn't override them.
- **Look:** layout like the Windows app; controls are standard AppKit (no imitation of Windows 11 Fluent). Follows
  the system light/dark mode automatically. Slideshow stays black.
- **Formats:** everything ImageIO decodes that is easy to support: on top of JPEG/PNG/TIFF/GIF/BMP, at least HEIC/HEIF,
  WebP, AVIF, JPEG 2000, camera RAW (incl. DNG), PSD. Build the list from ImageIO at startup rather than hard-coding it.
- **Distribution:** none. Built and run locally on the user's Mac; no signing beyond what the build does itself,
  no DMG, no release workflow.

## Layout under `mac/`
    mac/
      PLAN.md                     this file
      CLAUDE.md                   working notes for Claude on the Mac (build commands, gotchas)
      global.json                 pins this subtree to the .NET 8 SDK band (see CLAUDE.md)
      Emberlight.Mac.sln          Emberlight.Core.Net8 + Mac app + Mac tests (Emberlight.sln stays Windows-only;
                                  the real, net10.0 src/Emberlight.Core isn't in this one - see CLAUDE.md)
      Emberlight.Core.Net8/       compiles src/Emberlight.Core's own .cs files again, under net8.0 (see CLAUDE.md)
      Emberlight.Mac/             the AppKit app (net8.0-macos), references Emberlight.Core.Net8
      Emberlight.Mac.Tests/       dependency-free runner like tests/Emberlight.Tests, for Mac-only pure logic
                                  (key maps, file-name rules, ImageIO type list filtering...)

Same architecture rule as Windows: decisions live in Core (or, if Mac-only, in plain classes the Mac tests can
cover); AppKit code only draws, routes input and makes system calls.

## Core changes (generic, on `main`) - done 2026-10-16 (commit 1741ce0, merged into `mac`)
Found by searching Core for Windows assumptions. Each is a parameter with today's Windows value as the default, so
the Windows app is unchanged. What the Mac passes:
1. **File-name rules** - `FileRename.Problem(path, typed, rules)` and `FileRename.Rename(path, typed, rules)` take a
   `FileNameRules` (default `FileNameRules.Windows`). The Mac defines its rules in `mac/`:
   `new FileNameRules("/:", [], NoTrailingDot: false, MaxNameLength: 255, NameLengthUnit.Utf8Bytes, "macOS")`.
2. **The trash's name** - `FileDeletion.ConfirmationText(paths, "Trash")`, `DisplayText.RecycleFailed(error, "Trash")`,
   `SlideshowHelp.Build(keys, footer, "Trash")` (default `FileDeletion.RecycleBin`).
3. **Pin shortcut text** - `PinnedFolders.ShortcutText(i, "⌘")` and `pins.ToolTip(i, "⌘")` give "⌘1" (default "Ctrl+").
Doc comments that say "Ctrl+Right" etc. describe Windows; no code change needed.
4. **Folder-tree root filtering** (added 2026-10-17, commit 3770b31) - `PathUtil.MatchesPattern`/`MatchesAnyPattern`
   ('*' wildcard, matches path separators too) and `FolderTreeRoots.FilterIgnored(roots, patterns)`;
   `AppSettings.IgnoredTreeRootPatterns` defaults to empty (today's Windows behaviour - nothing hidden). The Mac
   seeds its own default the first time settings load with an empty list (`MainWindowController`, same "only
   when untouched" convention as the sort-order default below): `/dev`, `/System/*`,
   `/Volumes/.timemachine/*`, `/Volumes/com.apple.TimeMachine.localsnapshots/*`, `/Volumes/Recovery` - mounts
   `DriveInfo.GetDrives()` reports on macOS that are never useful to browse. User-editable (hand-edit
   settings.json for now - there's no settings UI yet).

Already fine as they are: `SettingsStore.Load/Save` take a path (the Mac passes
`~/Library/Application Support/Emberlight/settings.json`); `ImageFileTypes` takes an extension list and has
`Register`; `FolderTreeRoots.DriveInsertIndex`/`CompareDrives` work on any root paths (`/Volumes/...`);
`PathUtil` ignores case, which matches the default Mac file system (APFS, case-insensitive); `WheelStepper` counts in
units of 120, so the Mac converts its scroll deltas to those units; `IRecycleBin` is already an interface.

## Mac-side mapping (Windows piece -> Mac piece)
| Windows | Mac |
|---|---|
| WPF window, Fluent theme | `NSWindow` + `NSSplitView` (tree | grid | info panel), status bar `NSStackView` at the bottom |
| `TreeView` + lazy loading | `NSOutlineView`, children read on a worker thread; same `ClickExpandTracker` and `TreeChildren` rules |
| Pin list above the tree | `NSTableView` above the outline view, shown only while something is pinned |
| `VirtualizingGridPanel` | `NSCollectionView` (virtualizes itself); `ThumbnailGridMath`/`ThumbnailScheduler` still decide sizes and load order |
| WIC decoding and thumbnails | ImageIO: `CGImageSourceCreateThumbnailAtIndex` (with `kCGImageSourceCreateThumbnailWithTransform`, so check orientation isn't applied twice), `CGImageSourceCreateImageAtIndex` |
| `ExifReader` (JPEG/TIFF/PNG) | `ExifReader` where it works; ImageIO's properties (`CGImageSourceCopyPropertiesAtIndex`) mapped to `ExifData` for HEIC/RAW/WebP |
| GIF frames + `GifCompositor` | ImageIO gives GIF frames and delays (`kCGImagePropertyGIFDictionary`); check whether its frames are already composed; if so, skip the compositor and keep `GifAnimation`'s timing rules |
| Recycle Bin | `NSFileManager.TrashItem` behind `IRecycleBin` |
| Drives + UNC shares | `/` plus `/Volumes/*` (network shares are mounted there too), polled like the drive letters |
| Shortcuts (★ Pictures...) | Same `FolderTreeRoots.Shortcuts` (.NET maps them to ~/Pictures etc.) |
| `FolderWatcher` (FileSystemWatcher) | Unchanged; .NET uses FSEvents on macOS |
| Slideshow window | Borderless full-screen `NSWindow` on the current screen, menu bar and Dock hidden (presentation options) |
| Colour picker popup | The system colour panel (user's choice): an `NSColorWell` beside each text box, `NSColorPanel.ShowsAlpha = true`; the well writes #RRGGBB / #AARRGGBB into the box (`ColorText` formats and parses), a name typed by hand stays as typed |
| Win32 Yes/No boxes | `NSAlert` |
| "Open with" / command line | `CFBundleDocumentTypes` in Info.plist + `application:openFiles:` feeding `StartupArgs` |
| `app.ico` | `.icns` made from the same artwork |

## Keyboard mapping
Decided with the user (Mac modifier keys throughout, so the user's "Ctrl+F"/"Ctrl+R" mean Cmd):
**Include subfolders Cmd+F** (kept from Windows despite Find), **Random Cmd+R** (instead of
Cmd+S, which is Save). Slideshow next/previous folder was originally moved to Cmd+Right/Cmd+Left, since
Ctrl+arrows switch Spaces in macOS by default - but matching Windows' own **Ctrl+Right / Ctrl+Left** exactly is
what the user actually wants, confirming Ctrl+arrows are free on their own machines (2026-10-17).
**Open Cmd+O** and **Refresh Cmd+Shift+R** (Cmd+R is now Random) are both done and confirmed, as is Slideshow's
plain Return (not Cmd+Return - a local event monitor, see `MainWindowController`'s constructor). Proposed, not
yet confirmed: Info panel Cmd+I, Move to Trash Cmd+Delete (Finder's), Rename Return (Finder's), pins Cmd+1 to
Cmd+9, thumbnail size Cmd+= / Cmd+-, Settings Cmd+, - Copy To / Move To / Trash are done (2026-12-03, see CLAUDE.md); the other file commands stay on hold (Phase 4).
Slideshow: the single-letter keys stay as on Windows. Delete key = Move to Trash (asks first, as on Windows).
Scrolling: one slide per notch on a mouse wheel; trackpad deltas are added up by `WheelStepper` (tune how many points
make one step).

## Phases
Each phase ends with the app running on the Mac and the user trying it.
0. **Core prep:** done (see "Core changes").
1. **Skeleton:** done 2026-10-16, confirmed running by the user. `mac/Emberlight.Mac.sln`; the app project
   (`AppDelegate`, `AppMenu`, `MainWindowController`); an application menu (About, Settings, Quit); an empty main
   window - an `NSSplitView` with three placeholder panes (Folders, Thumbnails, Info) above a placeholder status
   bar, both built with plain frames/autoresizing masks rather than Auto Layout; settings load/save
   (`SettingsStore`, loaded in `DidFinishLaunching`, saved in `WillTerminate`, path from `AppPaths.SettingsPath`);
   window size seeded from `AppSettings.MainWindowWidth/Height` and then handed to
   `NSWindowController.WindowFrameAutosaveName`, which remembers both size and position natively from the second
   launch on.
2. **Browser:** done 2026-10-17, confirmed working against real folders (including a slow network one) by the
   user. `FolderTreeController` (`NSOutlineView`: shortcuts/drives as roots, lazy per-folder loading, drive
   polling) and `ThumbnailGridController` (`NSCollectionView` with a uniform flow layout, `ThumbnailScheduler`
   driven from will-display/did-end-displaying rather than polling scroll position, `ThumbnailDecoder` for
   ImageIO decode); `StatusBarController` (busy indicator, item-count/selection text, Include Subfolders
   checkbox, thumbnail-size slider); `InfoPanelController` (header + scrollable EXIF/file-info body); a View menu
   (Sort By, Show Filenames, Refresh = Cmd+Shift+R - the plan's proposed shortcut, used without objection, so
   treating it as confirmed); `SubfolderScope` and `FolderWatcher` both wired into `MainWindowController`'s
   `NavigateAsync`, matching Windows' three update granularities (single-file upsert/remove, in-place
   `FileListing.Reconcile`, full reload for F5).

   **Not carried over from Windows, deliberately scoped down for this pass:** the folder tree's click-to-expand
   accordion behaviour (`ClickExpandTracker` exists in Core but isn't wired up - the tree uses plain AppKit
   disclosure-triangle expand/collapse for now); the "release thumbnails outside a retain margin" prefetch
   optimization (cells just request/release exactly what `NSCollectionView` reports via
   will-display/did-end-displaying, no overscan margin); fine-grained `NSCollectionView` insert/remove/reload
   animations (every update, including a `Reconcile` or watcher upsert, just calls `View.ReloadData()` - correct
   but not animated). Revisit any of these if they turn out to matter in practice.

   **AppKit lessons worth remembering for the rest of this port** (each cost real debugging time against the
   running app, not just reading docs): `NSOutlineView`/`NSCollectionView` need *width-only* autoresizing on
   their document view, never `HeightSizable` and never Auto Layout constraints with no explicit height - they
   self-size height from row/item count the way `NSTableView` always has, and fighting that broke scrolling
   outright. A column/text container's width needs an explicit, actively-driven setter (a clip-view
   frame-changed notification, in both the tree's column and the info panel's `NSTextView`) - AppKit's own
   "resize with the pane" machinery doesn't reliably fire here. `RegisterClassForItem`-created views need the
   `NativeHandle` constructor or they crash on creation. Custom `NSCollectionViewItem`s get no selection highlight
   for free. And `WillDisplayItem`'s synchronous cache-hit path must configure the cell it's handed directly,
   not re-query `View.GetItem(indexPath)` for it (unreliable mid-display-cycle) - this one looked fine until a
   full `ReloadData()` (resize, filename toggle) exposed it by tearing down every visible cell at once.
3. **Slideshow:** `SlideshowState` navigation, key map and help screen, zoom/pan/rotate (`ImageViewport`), info
   overlay and EXIF, auto-advance, random, wheel, preload, folder jumps and browser follow, "open with".
4. **File commands - on hold, 2026-10-17:** thumbnail right-click menu, Copy To / Move To, Rename (`RenameWindow`
   as a sheet), Move to Trash with confirmation, Rotate (EXIF), drag and drop in and out. The user's decision:
   lower priority for this testing version; see `mac/CLAUDE.md`. File > Open Folder (Cmd+O) was pulled out of
   this phase and done on its own instead, since it doesn't touch any file-mutating command.
5. **Pinned folders - done 2026-10-17, tested and confirmed by the user (commit 6185e85):** `NSTableView` pin list above the tree
   (collapsed to zero height while empty, with a 1px `NSBox` separator), tree right-click Pin/Unpin Folder, pin
   list right-click Rename Pin/Unpin Folder/Move Up/Move Down, F2 in the pin list, File > Pinned Folders (per-pin
   Cmd+1..9 - via each item's own KeyEquivalent, which AppKit dispatches globally on its own, unlike Windows'
   explicit key map) plus Pin/Unpin Current Folder, a from-scratch `PinNameWindow` rename dialog (the app's first
   custom modal dialog), and immediate settings persistence on every pin/unpin/rename/move.
6. **Settings window - done 2026-10-17, tested and confirmed by the user:** `PreferencesWindow` (`NSTabView`, 4 tabs -
   General/View/Slideshow/File Types - matching Windows' exactly), same commit model as Windows (nothing written
   to the live `AppSettings`/`ImageFileTypes` until OK, after validation; Cancel runs no code). Colour settings use
   the already-decided `NSColorWell`/`NSColorPanel` (not a ported `ColorPickerModel` popup) backed by `ColorText`
   for parse/format (`ColorConversion.cs`). Along with it, fixed real "persistent settings" gaps the Mac app had
   regardless of a settings window: startup folder restore (`StartupArgs.BrowserFolder` - the app previously
   always opened with an empty browser), `IgnoredFileTypes` actually filtering the scanner (was constructed with
   an empty `ImageFileTypes`, ignoring the setting entirely), and `CaptureSessionState`/`PrepareForQuit`
   (`LastFolderPath`, `FolderTreeWidth`, `InfoPanelWidth` previously only as fresh as whatever was in the settings
   file at launch, never updated from what was actually on screen). `SlideshowBackgroundColor` is wired into the
   slideshow window; `TransparentImageBackgroundColor` is not (needs alpha-compositing support `SlideImageView`/
   `SlideDecoder` don't have yet) - persists like the GIF-playback settings, which also have no Mac-side behavior
   yet (Phase 7), per the user's own call to include settings for not-yet-built features rather than hide them.
   Also added the Slideshow menu (Loop/Random Order/Scale Small Images Up/Show Actual Size/Auto-advance/Full
   Screen by Default - Windows' own 6 checkable items; its Image menu, Rotate/Reset Orientation, stays out per the
   Phase 4 hold), synced both ways with the status bar's Random checkbox and with Preferences.
   **Found and fixed during testing:** `NSColorWell.SupportsAlpha` threw `NSInvalidArgumentException`
   ("unrecognized selector") on macOS 12 Monterey - a newer API (added alongside `NSColorWellStyle`) that the
   binding exposes from a later SDK but doesn't exist as a real selector here; the exception crossed the
   native/managed boundary silently (no crash, no visible dialog - just "nothing happens" from the menu click).
   Removed; the well still works for picking a color, just not alpha, and the text box still accepts a typed
   `#AARRGGBB` directly. Also found: sibling `NSButton` radios are supposed to auto-group into mutual exclusivity
   just by sharing a superview, but that didn't hold here - clicking one left the other checked too, and the
   committed value was whichever radio happened to be checked first rather than whichever was actually clicked
   (both the General tab's startup-folder radios and the View tab's subfolder-mode radios). Fixed with an explicit
   `LinkRadioGroup` helper instead of relying on the automatic behavior. Also added a missing View menu entry
   (Include Subfolders, Cmd+F) the user caught was never ported, synced with the status bar checkbox and
   Preferences the same way Random Order is; and indented the subfolder-mode radios under their checkbox, matching
   Windows.
7. **Animated GIFs and extra formats - implemented 2026-10-17, initial testing looks good:**
   - **Extra formats** (`ImageFormatProbe.RegisterSupportedExtensions`): builds the supported-extension list from
     `CGImageSource.TypeIdentifiers` at startup (mapped to extensions via `UTType.PreferredFilenameExtension`),
     registered into the same `ImageFileTypes` instance Windows' fixed `BuiltIn` list uses - confirmed 53
     extensions on this machine (HEIC/HEIF, WebP, JPEG 2000, PSD, a dozen camera RAW formats incl. DNG, etc., on
     top of the original 9). The Preferences File Types tab needed no changes - it already builds its checkboxes
     from `ImageFileTypes.AllExtensions` dynamically.
   - **GIF playback** (`GifLoader`, `GifPixelConversion`, `GifPlayer`, all under `mac/Emberlight.Mac/Imaging`
     and `Slideshow`): simpler than Windows' pipeline, because ImageIO's GIF property dictionary exposes no
     left/top/disposal keys at all (unlike WIC) - confirmed via reflection, and empirically: `CGImageSource`
     already hands back each frame fully composited at canvas size. So `GifLoader` feeds every frame through the
     existing `GifAnimationBuilder`/`GifCompositor`/`GifAnimation` (unchanged from Core, no Core edits needed this
     phase) as a full-canvas "Keep" frame - reusing their memory-limit/duration/looping logic for free without
     needing to port the actual compositing algorithm. `GifPlayer` is a self-rescheduling `NSTimer`, matching
     Windows' DispatcherTimer-based player exactly. Wired into `SlideshowWindowController.DisplayCurrentAsync`
     (gated on `SlideshowPlayGifs`) and `RestartTimer` (gated on `SlideshowGifsFinish`, via the already-generic
     `SlideshowState.AutoAdvanceInterval`). `SlideDecoder.Load` always attempts the GIF decode regardless of the
     preference - simpler than Windows' "don't even load frames when off", and sidesteps a cache-consistency
     problem with the browser's shared preload cache (an entry decoded while the preference was off would
     otherwise need forcing to refresh the moment it's turned on mid-session).
   - **Verified empirically, not just "builds and runs"**: a hand-built 3-frame test GIF (distinct colors - red/
     green/blue - and delays - 300/150/500ms) confirmed byte-for-byte correct frame decode (BGRA channel order),
     exact delay conversion (ImageIO's `GIFUnclampedDelayTime` in seconds -> centiseconds, matching WIC's raw
     `/grctlext/Delay`), `GifCompositor`'s `Duration` summing correctly (0.95s), and `GifPlayer` actually ticking
     at the right cadence per frame - via temporary logging, the same methodology used for every other stubborn
     bug this session, removed once confirmed.
8. **Finishing - done 2026-10-17:** icon, Info.plist file associations, a `mac/build.sh` that makes `Emberlight.app`.
   - **Icon**: `Assets/app.icns` generated from `src/Emberlight.App/Assets/app.ico`'s 256x256 frame (upscaled
     through a full iconset with Pillow, assembled with `iconutil`). Needed `<BundleResource Include="Assets\app.icns"
     Link="app.icns" />` in the csproj - without the `Link` override, `BundleResource` preserves the source's
     `Assets/` subfolder inside `Contents/Resources/`, but `CFBundleIconFile` doesn't support a subpath.
   - **File associations**: `CFBundleDocumentTypes` declares `public.image` (the abstract UTI, not a hardcoded
     extension list - matches `ImageFormatProbe`'s "ask the OS" approach) with `LSHandlerRank = Alternate` (Emberlight
     offers itself in Finder's Open With, without claiming to be the system default viewer). "Open with"/command-line
     paths route through `AppDelegate.OpenUrls` -> `MainWindowController.OpenStartupPaths` (a Mac-side
     reimplementation of Windows' `StartupArgs.Plan`, so it reuses the window's own `_scanner`/`_types` rather than
     calling Core's `Plan` directly), buffered in `_pendingOpenPaths` if `OpenUrls` fires before `DidFinishLaunching`
     builds the window (macOS doesn't guarantee the order, unlike Windows reading argv up front).
   - **`mac/build.sh`**: `dotnet build -c Release`. Needed two csproj fixes past the Phase 0-7 build: the
     macOS workload's build target outright rejects `PublishTrimmed=false` ("macOS projects must build with
     PublishTrimmed=true"), and even with `PublishTrimmed=true` + `LinkMode=None`, the linker's "Setup" step still
     runs a static-registrar pass that needs the (unavailable on this machine) macOS 15 SDK headers. Fixed with
     `<Registrar>dynamic</Registrar>` (lowercase - the property is case-sensitive, rejects `Dynamic`) - the dynamic
     registrar builds its native glue via reflection at runtime instead of reading SDK headers at build time, which
     is exactly the workaround the linker's own MM0179 error text suggests ("use the dynamic registrar"). Verified:
     `./build.sh` completes with 0 errors and the built `.app` launches and runs correctly when invoked directly
     (`Contents/MacOS/Emberlight`).
   - **Found during testing, not a bug**: launching the freshly-built `.app` via LaunchServices (`open -a`) in an
     unattended background test appeared to hang indefinitely. Root cause: a macOS TCC permission dialog asking to
     access the Documents folder (triggered by `SettingsStore.Load` reading `~/Documents/Library/Application
     Support/Emberlight/settings.json`), which nobody was present to click - this is expected first-run behavior for
     a newly-identified bundle touching a protected folder, confirmed via a `sample`-derived thread backtrace showing
     the main thread blocked inside `open()`. Launching directly or via `dotnet run` (which inherits Terminal's
     existing grant) doesn't hit this. The user needs to click through this dialog themselves the first time, once,
     interactively - it isn't something the app or this build script can do anything about.

9. **Beat sync - built 2026-11-30 (on a `beatdetect` branch, merged into `mac` 2026-12-03):** `B` in the slideshow changes slides to the music playing on
   the Mac (Core Audio process tap, multi-band onset detection, autocorrelation tempo, phase-locked beat grid; see
   `mac/CLAUDE.md`). Mac-only, no Core changes; all its options (tempo limit, averaging window, timing offset, fallback
   interval, lock/release confidence, debug lines) are on their own **Beat** tab in Preferences; BPM and other details
   show in the `I` overlay. The tap and the first version were run by the user; the rewritten tracking is untested on
   real music.

## Open questions for the user
(none currently - Refresh as Cmd+Shift+R was the one open item, built into the View menu in Phase 2 and used
during testing without objection)
