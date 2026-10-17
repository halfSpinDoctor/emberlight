# Emberlight for macOS - notes for Claude Code

Read `PLAN.md` (this folder) first: it has the decisions, the Windows-to-Mac mapping and the phases. The root
`CLAUDE.md` still applies (license, attribution, architecture rule, behaviour decisions); this file adds the Mac
rules.

- **Never push the `mac` branch to GitHub** (or any remote the user hasn't named); it stays local. The user's
  decision, 2026-10-16.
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

## Toolchain: `net8.0-macos`, not `net10.0-macos` - found 2026-10-16
This machine (a 2018 Intel Mac mini, macOS 12.7.6 Monterey, Xcode 14.2 - the newest Xcode this OS can run) can't
build the plan's original target. Tried in order, with `-p:ValidateXcodeVersion=false` to get past the version gate
and see how far each actually got:
- `net10.0-macos` (needs Xcode 27) - clang itself fails: the runtime's headers use a format attribute this old
  clang can't parse.
- `net9.0-macos` (needs Xcode 26.5) - clang succeeds but the linker fails: missing Swift compatibility symbols
  that only exist in a newer Xcode's toolchain.
- `net8.0-macos` (needs Xcode 16.0, i.e. two majors ahead of 14.2) - **builds and runs**, with only a
  recommended-version warning. Verified: the built `.app` launches, installs its menu bar, and a window exists
  on-screen with the right default geometry (checked via `CGWindowListCopyWindowInfo`, not a screenshot - this
  session's `screencapture` has no Screen Recording permission here and only ever shows the desktop wallpaper over
  *any* app's windows, not just this one).

If this machine is ever upgraded past its ceiling (macOS Sequoia 15 - it was dropped from Tahoe 26) onto hardware
that can run Xcode 26+, re-run the same probe against `net9.0-macos`/`net10.0-macos` before assuming this still
holds; the gap may have narrowed, or the newer TFMs may be worth the jump at that point.

**Consequence for Core:** multi-targeting `src/Emberlight.Core` (`net10.0;net8.0`) does *not* work around this -
the .NET 8 SDK's restore fails just from seeing `net10.0` listed in a referenced project's `TargetFrameworks`,
even with `SetTargetFramework` on the `ProjectReference`. `Emberlight.Core` stays `net10.0`-only. Instead,
`mac/Emberlight.Core.Net8/` is a second project that compiles `src/Emberlight.Core`'s own `.cs` files
(`<Compile Include>`, no `net10.0` ever mentioned) into a second `Emberlight.Core.dll` under `net8.0`; the Mac app
and Mac tests reference that instead of the real Core project. Keep both in sync automatically (it's a glob over
the same source, not a copy) - the only manual step is remembering *why* two "Core" outputs exist.

**`mac/global.json` pins the whole `mac/` subtree to the .NET 8 SDK** (`rollForward: latestFeature`) - needed so
`dotnet build`/`dotnet run` from inside `mac/` resolve to an SDK whose workload manifest actually knows about the
`net8.0-macos` pack. Because of this, `mac/Emberlight.Mac.sln` only lists the Mac-side projects plus
`Emberlight.Core.Net8` - the real `src/Emberlight.Core/Emberlight.Core.csproj` (net10.0) is deliberately *not* in
it, since the pinned SDK can't build net10.0 at all. `LangVersion` is `latest` rather than a hard-coded number in
every Mac-side project, since the .NET 8 SDK's compiler doesn't support `14.0`.
`-p:ValidateXcodeVersion=false -p:CheckEolWorkloads=false` are needed on every build (Microsoft's defaults both
hard-error otherwise - one on the Xcode-version mismatch above, the other because `net8.0-macos` is past its own
support window).

## Commands
    sudo dotnet workload install macos          # run once per SDK band that needs it (see below)
    cd mac && dotnet build Emberlight.Mac.sln -p:ValidateXcodeVersion=false -p:CheckEolWorkloads=false
    cd mac && dotnet run --project Emberlight.Mac -p:ValidateXcodeVersion=false -p:CheckEolWorkloads=false
    dotnet run --project tests/Emberlight.Tests          # Core tests, unchanged, run from the repo root (net10.0)
    cd mac && dotnet run --project Emberlight.Mac.Tests  # Mac-only pure logic, once any exists (net8.0)

`dotnet workload install macos` must be run once under each .NET SDK band in use (it's banded per major version,
not shared) - under the default/latest SDK for Windows-side work, and separately under .NET 8
(`cd mac && sudo dotnet workload install macos`, relying on `mac/global.json` to select that band) for the Mac app.
Needs `sudo`; the user runs this themselves.
