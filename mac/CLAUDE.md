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
**Development machine history:** this toolchain investigation was done on the original dev machine (a 2018 Intel
Mac mini, macOS 12.7.6 Monterey, Xcode 14.2 - the newest Xcode that OS can run). Development moved to a MacBook
(macOS 15.8.1, Xcode 26.x) on 2026-10-18, which *could* build newer TFMs this old machine couldn't - **the decision
was made to stay on `net8.0-macos` anyway** (the user's own call: this is a personal project with no pressing
reason to move, the target already works end to end, and - see "Minimum supported macOS version" below - the user
wants builds to keep running on macOS 12 and later, which the current target already guarantees). Don't bump the
TargetFramework without the user asking for it; if that ever happens, re-read this whole section first, since some
of the flags below are specific to the *old* machine's toolchain gap and may not need to carry over, while others
are structural to `net8.0-macos` Release builds and will.

Tried in order on the old machine, with `-p:ValidateXcodeVersion=false` to get past the version gate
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

If the *old* Mac mini is ever upgraded past its ceiling (macOS Sequoia 15 - it was dropped from Tahoe 26) onto
hardware that can run Xcode 26+, or if there's ever a reason to reconsider the TargetFramework on the new laptop
(which already clears this ceiling today), re-run the same probe against `net9.0-macos`/`net10.0-macos` before
assuming this still holds; the gap may have narrowed, or the newer TFMs may be worth the jump at that point.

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

## Minimum supported macOS version: 12 and later (requirement, not just a default)
The user wants Emberlight to keep running on macOS 12 and later, not just whatever happens to be on the current
dev machine. `net8.0-macos`'s own official minimum is macOS 10.15 (10.15+ is supported, though Microsoft only
*tests* 11+), which already covers 12+ with room to spare; `SupportedOSPlatformVersion` in
`Emberlight.Mac.csproj` is set to `10.15` to match. This has also been verified empirically, not just by the
support matrix: both a Debug build (`dotnet run`) and the Release `.app` (`build.sh`) launch and run correctly on
the original dev machine's macOS 12.7.6 Monterey. As long as the TargetFramework stays `net8.0-macos`, this floor
shouldn't move on its own - but if it's ever changed, re-verify the actual minimum for whatever TFM is chosen
(don't assume a specific number without checking: the three `net*.0-macos` generations found during the toolchain
investigation above didn't share one minimum, and the one that matters here is the *runtime* floor, which is a
different question from which Xcode is needed to *build* it).

## Release build properties (`Emberlight.Mac.csproj`) - which are structural vs machine-specific
Found 2026-10-17 getting `mac/build.sh`'s Release build working; see `mac/PLAN.md` Phase 8 for the debugging story.
Listed here so a future machine change doesn't accidentally drop one that's still needed, or keep one that was only
ever a workaround for the old machine's Xcode ceiling:
- **`PublishTrimmed=true` + `LinkMode=None`** - structural to any `net8.0-macos` Release build, not tied to this
  machine. The macOS workload's own Release build target rejects `PublishTrimmed=false` outright ("macOS projects
  must build with PublishTrimmed=true"); `LinkMode=None` is the documented way to disable trimming while still
  satisfying that. Expect to need both on any machine building this target in Release.
- **`Registrar=dynamic`** (lowercase - the property is case-sensitive) - likely a workaround specific to the *old*
  machine's Xcode 14.2. Even with `LinkMode=None`, the linker's "Setup" step still ran a static-registrar pass that
  needs the macOS 15 SDK headers (shipped with Xcode 16+) to generate native glue - headers Xcode 14.2 doesn't
  have. The dynamic registrar generates that glue via reflection at runtime instead, sidestepping the missing
  headers entirely. **A machine with Xcode 16+ actually installed (the new laptop's Xcode 26.x qualifies) should
  have those headers already**, so this property may no longer be necessary there - but it's a normal, supported
  registrar mode either way (just a different code-gen strategy, with a small runtime-reflection cost instead of
  ahead-of-time native glue), so there's no urgency to remove it. Only worth revisiting if there's a specific
  reason to compare against the static registrar.

## Build-time flags (`-p:...`) - which address a machine constraint vs the TFM itself
- **`-p:ValidateXcodeVersion=false`** - bypasses Microsoft.macOS's check that the installed Xcode meets the SDK's
  recommended minimum (Xcode 16.0, for Microsoft.macOS 15.0.8319). Needed on the old machine because its Xcode 14.2
  is below that floor. **On a machine whose Xcode already meets or exceeds 16.0 (the new laptop's Xcode 26.x
  does), this check passes on its own - the flag becomes a no-op.** Safe to drop there, or safe to leave (it only
  ever bypasses a check that would otherwise pass).
- **`-p:CheckEolWorkloads=false`** - bypasses the SDK's check that the `net8.0-macos` *workload itself* (not any
  particular Xcode) is past its official support window. This is independent of which machine or Xcode version is
  building it - since the decision above is to stay on `net8.0-macos`, expect to still need this flag on the new
  laptop too, and on any future machine, for as long as that stays the target.

## Commands
    sudo dotnet workload install macos          # run once per SDK band that needs it (see below)
    cd mac && dotnet build Emberlight.Mac.sln -p:ValidateXcodeVersion=false -p:CheckEolWorkloads=false
    cd mac && dotnet run --project Emberlight.Mac -p:ValidateXcodeVersion=false -p:CheckEolWorkloads=false
    dotnet run --project tests/Emberlight.Tests          # Core tests, unchanged, run from the repo root (net10.0)
    cd mac && dotnet run --project Emberlight.Mac.Tests  # Mac-only pure logic, once any exists (net8.0)

`dotnet workload install macos` must be run once under each .NET SDK band in use (it's banded per major version,
not shared) - under the default/latest SDK for Windows-side work, and separately under .NET 8
(`cd mac && sudo dotnet workload install macos`, relying on `mac/global.json` to select that band) for the Mac app.
Needs `sudo`; the user runs this themselves. **This is per-machine, not carried over by git** - on a new machine
(e.g. the laptop from 2026-10-18 onward), it needs to be run there too before the first build.
