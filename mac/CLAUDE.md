# Emberlight for macOS - notes for Claude Code

Read `PLAN.md` (this folder) first: it has the decisions, the Windows-to-Mac mapping and the phases. The root
`CLAUDE.md` still applies (license, attribution, architecture rule, behaviour decisions); this file adds the Mac
rules.

- **`mac` is pushed to GitHub as a backup copy** (user's decision, 2026-11-26; it was local-only before). It is a
  permanent separate branch: never merge it into `main`, never open a PR from it, never build releases against it
  (the release workflow only runs on `v*` tags, CI only on `main`). `main` is merged into `mac`, not the reverse.
  Push only to `origin`/`mac`, and only when the user asks.
- Work on the `mac` branch only. Everything Mac-specific stays under `mac/`; never put Mac-specific code in
  `src/Emberlight.Core`. Generic Core changes (a parameter with today's Windows value as the default) go to `main`
  first and are merged into `mac`.
- AppKit via .NET for macOS, UI built in code. No NuGet, no bundled native libraries.
- Mac conventions (Cmd, top menu bar, Trash, Finder), the Windows app's layout and command names.
- Personal build only: no signing, packaging or release workflow.
- **File commands (Copy To, Move To, Rename, Move to Trash, EXIF Rotate, drag and drop - `mac/PLAN.md` Phase 4)
  are deliberately not planned for this port.** The user's decision, 2026-10-17: lower priority for this testing
  version. Do not propose or start them as a "what's next" suggestion - only pick this phase up if the user
  brings it up again themselves.

## Toolchain: `net10.0-macos`, minimum macOS 15 - changed 2026-11-25
At the user's request the Mac app moved from `net8.0-macos` (macOS 10.15+, kept for macOS 12 support on the old
2018 Mac mini) to **`net10.0-macos` with `SupportedOSPlatformVersion` 15.0**, matching the laptop it is built on
(macOS 15.8.x). The old Mac mini is no longer a target. Consequences:
- `Emberlight.Core.Net8` and `mac/global.json` were deleted: the Mac app and Mac tests reference the real
  `src/Emberlight.Core` (net10.0) directly, and the default .NET 10 SDK is used everywhere.
- **Xcode 26.3 + Microsoft.macOS 27.0, verified 2026-11-25:** every workload set offered by the 10.0.4xx SDK
  (10.0.400-10.0.404) carries macOS 27.x, so there is no older workload to pin (that would need an older SDK
  band). Instead build with **`-p:ValidateXcodeVersion=false`** (it bypasses the "needs Xcode 27" check). With it,
  Debug (`dotnet run`) builds and runs on this machine (arm64, macOS 15.8), and Release builds too.
- `Registrar=dynamic` is back in the csproj: Release otherwise fails with MT0179 (needs the macOS 27 SDK headers).
  `PublishTrimmed`/`LinkMode` were removed (net10 rejects them: NETSDK1102).
- **Release launch crash, fixed 2026-11-25:** the Release `.app` was killed at launch ("Code Signature Invalid").
  Cause: every `Contents/MonoBundle/*.dylib` had an invalid ad-hoc signature after the build, and `codesign --deep`
  on the bundle doesn't reach them. `build.sh` now re-signs each dylib and then the bundle. Verified: the Release
  app then stays running.
- **Apple silicon (arm64) only:** the csproj sets `RuntimeIdentifier` `osx-arm64`; Intel Macs are not supported.
- Old notes about macOS 12 (e.g. the `NSColorWell` comment in `PreferencesWindow.cs`) are historical.

## Release build properties
The net8-era `PublishTrimmed=true` + `LinkMode=None` pair was dropped for net10 (see Toolchain above); only
`Registrar=dynamic` remains, for the Xcode 26.3 vs macOS 27 SDK gap. Drop it once Xcode 27 is installed.

## Commands
    sudo dotnet workload install macos          # once per machine, under the .NET 10 SDK
    cd mac && dotnet build Emberlight.Mac.sln -p:ValidateXcodeVersion=false
    cd mac && dotnet run --project Emberlight.Mac -p:ValidateXcodeVersion=false
    dotnet run --project tests/Emberlight.Tests          # Core tests (net10.0)
    cd mac && dotnet run --project Emberlight.Mac.Tests  # Mac-only pure logic, once any exists (net10.0)

## Mac-only settings
`MacSettings` (`Emberlight.Mac/MacSettings.cs`, saved as `mac-settings.json` beside `settings.json`, linked into
`Emberlight.Mac.Tests`) holds settings that exist only on macOS, so Core's `AppSettings` stays untouched. Added
2026-11-30: slideshow stacking (above everything, the old screen-saver level, or normal, so other apps' always-on-top
windows such as Picture in Picture stay visible) and "full screen in its own desktop Space" (native `ToggleFullScreen`
on a titled, resizable window with a hidden title bar; leaving full screen via the green button or Ctrl+Cmd+F leaves the
slideshow running in a normal window, Esc/Q quit). Auto-advance holds while the window is occluded (another Space or
app in front) and resumes on return, without touching the user's own pause (`_awayHold` in the controller). Both are in
Preferences > Slideshow. Built and unit tested, **not yet run by hand** - try the Space mode (Esc, Ctrl+Cmd+F, swipe
away) before relying on it.
