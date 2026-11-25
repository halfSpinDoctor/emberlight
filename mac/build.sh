#!/usr/bin/env bash
# Builds a release Emberlight.app - the Mac equivalent of Windows' scripts/publish.ps1, except there's nothing to
# sign or package (mac/CLAUDE.md: "Personal build only: no signing, packaging or release workflow").
# Needs the .NET 10 SDK with the macOS workload and Xcode 26.3+ (ValidateXcodeVersion=false: see mac/CLAUDE.md).
set -euo pipefail
cd "$(dirname "$0")"

dotnet build Emberlight.Mac.sln -c Release -p:ValidateXcodeVersion=false

APP="$(pwd)/Emberlight.Mac/bin/Release/net10.0-macos/osx-arm64/Emberlight.app"
if [ ! -d "$APP" ]; then
    echo "Build succeeded, but Emberlight.app isn't where it was expected: $APP" >&2
    exit 1
fi

# The Release build leaves the bundled runtime dylibs (Contents/MonoBundle/*.dylib) with invalid ad-hoc
# signatures, and macOS then kills the app at launch ("Code Signature Invalid"). Re-sign them one by one, then
# the bundle (codesign --deep doesn't reach MonoBundle).
for f in "$APP"/Contents/MonoBundle/*.dylib; do codesign --force -s - "$f" 2>/dev/null; done
codesign --force -s - "$APP" 2>/dev/null
codesign --verify --deep --strict "$APP"

echo
echo "Built: $APP"
echo "Drag it to /Applications, or just double-click it where it is."
open -R "$APP"
