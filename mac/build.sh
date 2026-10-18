#!/usr/bin/env bash
# Builds a release Emberlight.app - the Mac equivalent of Windows' scripts/publish.ps1, except there's nothing to
# sign or package (mac/CLAUDE.md: "Personal build only: no signing, packaging or release workflow"). Needs the
# .NET 8 SDK with the macOS workload installed (see mac/CLAUDE.md); mac/global.json pins this subtree to that SDK
# band, and -p:ValidateXcodeVersion=false/-p:CheckEolWorkloads=false bypass the two build-time gates documented
# there (this machine's Xcode is older than Microsoft.macOS wants, and net8.0-macos itself is past its own
# support window).
set -euo pipefail
cd "$(dirname "$0")"

dotnet build Emberlight.Mac.sln -c Release -p:ValidateXcodeVersion=false -p:CheckEolWorkloads=false

APP="$(pwd)/Emberlight.Mac/bin/Release/net8.0-macos/osx-x64/Emberlight.app"
if [ ! -d "$APP" ]; then
    echo "Build succeeded, but Emberlight.app isn't where it was expected: $APP" >&2
    exit 1
fi

echo
echo "Built: $APP"
echo "Drag it to /Applications, or just double-click it where it is."
open -R "$APP"
