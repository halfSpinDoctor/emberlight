# Emberlight for macOS - plan

A personal macOS build of Emberlight (not a port of Phoenix Slides): every Emberlight feature, laid out like the
Windows version (folder tree on the left, thumbnail grid, info panel on the right, status bar), with a native Mac
look and Mac conventions. Not publicly distributed.

## Ground rules (decided with the user, 2026-10-16)
- **Branch:** all Mac work lives on the `mac` branch, which is never pushed to GitHub; it stays local. `main` is merged into `mac` from time to time so new Windows
  features and Core fixes come across.
- **Everything Mac-specific stays under `mac/`.** No Mac-specific code in `src/Emberlight.Core`. Generic Core
  changes are fine (e.g. a parameter instead of a hard-coded Windows word), as long as Windows behaviour is
  unchanged and the Core tests still pass. Generic Core changes should land on `main` first and be merged into
  `mac` (see "Core changes" below), so `src/` never diverges between branches and merges stay conflict-free.
- **UI:** native AppKit through .NET for macOS (`net10.0-macos`), built in code (no XIBs/storyboards). No NuGet, no
  bundled native libraries; only the system frameworks (AppKit, ImageIO, CoreGraphics, Foundation).
- **Mac conventions:** Cmd instead of Ctrl, menu bar at the top of the screen with an Emberlight application menu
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
      Emberlight.Mac.sln          Mac solution: Core + Mac app + Mac tests (Emberlight.sln stays Windows-only)
      Emberlight.Mac/             the AppKit app (net10.0-macos), references ../../src/Emberlight.Core
      Emberlight.Mac.Tests/       dependency-free runner like tests/Emberlight.Tests, for Mac-only pure logic
                                  (key maps, file-name rules, ImageIO type list filtering...)

Same architecture rule as Windows: decisions live in Core (or, if Mac-only, in plain classes the Mac tests can
cover); AppKit code only draws, routes input and makes system calls.

## Core changes (generic, on `main`)
Found by searching Core for Windows assumptions. Each one is a parameter or hook with today's Windows value as the
default, so the Windows app needs no changes.
1. **File-name rules** - `FileRename` hard-codes Windows' forbidden characters, reserved names (CON, PRN...) and the
   trailing-dot rule. Make the rules a value (`FileNameRules`, `FileNameRules.Windows` as default). The Mac supplies
   its own (only `/` and `:` forbidden, no reserved names, 255 UTF-8 bytes) from `mac/`.
2. **The trash's name** - "Recycle Bin" is in `FileDeletion.ConfirmationText`, `DisplayText.RecycleFailed` and the
   slideshow help's Delete line. Take the place name as a parameter ("Recycle Bin" by default; the Mac passes "Trash").
3. **Shortcut text for pins** - `PinnedFolders.ShortcutText` returns "Ctrl+1". Take the modifier text as a parameter
   (the Mac passes "⌘").
4. Doc-comment wording that says "Ctrl+Right" etc. can say "(on Windows)"; no code change.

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
| Colour picker popup | Decision needed: the system `NSColorPanel`/`NSColorWell` (has opacity), or port `ColorPickerButton` to AppKit |
| Win32 Yes/No boxes | `NSAlert` |
| "Open with" / command line | `CFBundleDocumentTypes` in Info.plist + `application:openFiles:` feeding `StartupArgs` |
| `app.ico` | `.icns` made from the same artwork |

## Keyboard mapping (proposal - confirm with the user)
Browser: Open Cmd+O, Refresh Cmd+R, Slideshow Cmd+Return (and the button), Info panel Cmd+I, Move to Trash
Cmd+Delete (Finder's), Rename Return (Finder's), pins Cmd+1 to Cmd+9, thumbnail size Cmd+= / Cmd+-, Settings Cmd+,.
Include subfolders and Random: Cmd+F / Cmd+S would match Windows but are Find / Save on a Mac; ask the user.
Slideshow: the single-letter keys stay as on Windows. Next/previous folder becomes **Cmd+Right / Cmd+Left**, because
Ctrl+arrows switch Spaces in macOS. Delete key = Move to Trash (asks first, as on Windows).
Scrolling: one slide per notch on a mouse wheel; trackpad deltas are added up by `WheelStepper` (tune how many points
make one step).

## Phases
Each phase ends with the app running on the Mac and the user trying it.
0. **Core prep (on `main`, can be done on Windows):** the three generic changes above, with tests and TESTS.md;
   merge into `mac`.
1. **Skeleton:** `mac/Emberlight.Mac.sln`, the app project, an application menu, an empty main window with the
   split view and status bar; settings load/save; window size and position remembered.
2. **Browser:** folder tree (shortcuts, volumes, lazy loading, click-to-expand rules), thumbnail grid with
   `ThumbnailScheduler`, sorting, thumbnail size slider, file names, info panel with splitter, loading feedback,
   in-place rescans (`FileListing.Reconcile`), Include subfolders, folder watcher.
3. **Slideshow:** `SlideshowState` navigation, key map and help screen, zoom/pan/rotate (`ImageViewport`), info
   overlay and EXIF, auto-advance, random, wheel, preload, folder jumps and browser follow, "open with".
4. **File commands:** thumbnail right-click menu, Copy To / Move To, Rename (`RenameWindow` as a sheet), Move to
   Trash with confirmation, Rotate (EXIF), drag and drop in and out.
5. **Pinned folders:** list, Cmd+number, File > Pinned Folders, Rename Pin, Move Up/Down, tree right-click Pin.
6. **Settings window:** the same tabs as Windows' Preferences; colour settings; ignored types.
7. **Animated GIFs and extra formats:** GIF playback rules; the ImageIO format list.
8. **Finishing:** icon, Info.plist file associations, a `mac/build.sh` that makes `Emberlight.app`.

## Open questions for the user
- Browser keys for Include subfolders and Random (Cmd+F / Cmd+S clash with Find / Save conventions).
- Colour settings: system colour panel, or port the Windows picker?
- The user's message was cut off at "In cases where..." (about Mac conventions) - ask what the rest was.
