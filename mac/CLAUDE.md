# Emberlight for macOS - notes for Claude Code

Read `PLAN.md` (this folder) first: it has the decisions, the Windows-to-Mac mapping and the phases. The root
`CLAUDE.md` still applies (license, attribution, architecture rule, behaviour decisions); this file adds the Mac
rules.

- **Never push the `mac` branch to GitHub** (or any remote the user hasn't named); it stays local. The user's
  decision, 2026-10-16.
- Work on the `mac` branch only. Everything Mac-specific stays under `mac/`; never put Mac-specific code in
  `src/Emberlight.Core`. Generic Core changes (a parameter with today's Windows value as the default) go to `main`
  first and are merged into `mac`.
- AppKit via .NET for macOS (`net10.0-macos`), UI built in code. No NuGet, no bundled native libraries.
- Mac conventions (Cmd, top menu bar, Trash, Finder), the Windows app's layout and command names.
- Personal build only: no signing, packaging or release workflow.

## Commands (to be filled in once the project exists)
    dotnet workload install macos
    dotnet build mac/Emberlight.Mac.sln
    dotnet run --project tests/Emberlight.Tests          # Core tests, unchanged
