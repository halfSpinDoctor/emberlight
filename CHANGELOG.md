# Changelog

Each release's notes. The release workflow copies the section for the tag it is building into the GitHub release,
above GitHub's automatic list of commits. Earlier releases (v0.1.0, v0.2.0) have only that automatic list.

## Unreleased

**New**

- View pictures inside ZIP, 7z, RAR, TAR and compressed TAR archives (and .cbz, .cb7, .cbr, .cbt): turn on **Archives** (status bar, View menu or Preferences).

## v0.3.0 - 2026-12-09

**New**

- Beat-synced slideshow: `B` changes slides to the music playing on the PC (it listens to the default output device).
  `N` shows a tempo graph for debugging, `I` shows the beat lines, and Preferences > Beat has the options.
- AI upscaling of small pictures in the slideshow: `U` turns it on and off, `Y` the little indicator in the lower-left
  corner. Pictures the slideshow would enlarge by at least 2x are upscaled 2x by Real-ESRGAN on the GPU (DirectML).
  Settings are in Preferences > Upscaling. The model files are not included yet, so until they are installed the
  feature says "model not installed".
- File > Show in Explorer (also in the thumbnails' right-click menu) opens the folder with the selected files highlighted.

**Fixed**

- Deleting files on a network share or a USB stick used to delete them permanently without saying so (those drives
  have no Recycle Bin). Now they get their own warning ("Do you want to delete them permanently? This can't be
  undone.", No by default), and are deleted only if you confirm.
- Photos with an embedded preview that is turned differently from the picture (some camera files) no longer show
  sideways in the grid or flash sideways in the slideshow.
- The "Next folder" message after Ctrl+Left / Ctrl+Right stays up until the new folder's first picture is on screen.

## v0.2.3 - 2026-12-01

**New**

- With "Include subfolders" on, Ctrl+Down / Ctrl+Up (View > Next / Previous Subfolder) select the first image of the
  next or previous folder, the top folder first. The slideshow has the same keys.
- View > Group by Folder (with Include subfolders on): keeps each subfolder's images together and marks the first
  image of each with a gray bar and the folder's name.
- Slideshow: `D` reshuffles the random order; with random order off it jumps to a random image and carries on in
  sort order.

**Changed**

- Slideshow: `I` now just turns the file info on and off, and the new `E` key turns the EXIF data on and off
  (it can show without the file info). Before, `I` cycled through off, file info, and file info plus EXIF.
  `Shift+I` (more EXIF details) is unchanged.

## v0.2.2 - 2026-10-19

**New**

- Pinned folders: pin folders to a list above the folder tree (File > Pinned Folders, or right-click a folder in the
  tree), open the first nine with Ctrl+1 to Ctrl+9, reorder them, and give a pin its own name (Rename Pin).
- Right-click menu on thumbnails (Copy To, Move To, Rename, Move to Recycle Bin) and a Rename command (File menu, F2).

**Network shares and responsiveness**

- The window no longer freezes when a network connection (VPN or Wi-Fi) drops while you are browsing a share, and it
  recovers when the connection returns.
- Opening a dead network location, or starting with a last-viewed folder that is no longer reachable, no longer
  freezes the window; existence checks, the info panel's size and EXIF reads, and slideshow folder jumps now run in
  the background.
- Folders on network shares load faster: sorting by size, date or EXIF date reads file information in parallel, and
  the latest sort request wins when several are made in a row.

## v0.2.1 - 2026-10-16

This release reorganizes the application and Core logic, and fixes bugs.

**Reorganization**

- Almost all of the app's decision-making moved out of the Windows (WPF) windows into the platform-neutral
  `Emberlight.Core` library, where it is unit tested; the windows now mainly draw, route input and call Core. Core
  is grouped into area folders (Browser, Slideshow, Imaging, Files, Settings, Common). The test suite grew from 161
  to 363 tests.
- Apart from the fixes and changes below, the app behaves as before.

**Bug fixes**

- Moving files into the folder they are already in no longer takes them out of the grid.
- The folder tree now shows subfolders created or deleted while the app is open, and drives that connect later
  (a VPN reconnecting mapped drives, a USB stick) appear within a few seconds.
- The thumbnail grid no longer flickers when the folder on screen is rescanned (for example after a subfolder is
  deleted with "Include subfolders" on).
- A file that appeared while the grid was being re-sorted no longer drops out of the grid.
- The info panel no longer shows a half-written "Folder:" / "Size:" for a file that has just been deleted.
- Colour swatches no longer show thin seams at 125% or 150% display scaling.

**New and changed**

- A colour picker beside the slideshow colour preferences (presets, a colour square, hue and opacity), alongside
  typing a colour by hand. Colour preferences no longer accept the rarely used `sc#` (scRGB) form.
- Every delete to the Recycle Bin now asks first: `Are you sure you want to send "<filename>" to the Recycle Bin?`
  (previously only above 10 files).
- The slideshow help screen (H) lists each key on its own line.
