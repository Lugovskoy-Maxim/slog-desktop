#!/bin/bash
# Build from this checkout on the target Mac. No Apple account is needed.
set -euo pipefail
cd "$(dirname "$0")/.."
[[ "$(uname -s)" == Darwin ]] || { echo "Run on macOS 14 or newer" >&2; exit 2; }
command -v dotnet >/dev/null || { echo "Install the .NET 10 SDK first" >&2; exit 2; }
case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  x86_64) rid=osx-x64 ;;
  *) exit 2 ;;
esac
mkdir -p dist
stage="$(mktemp -d "$PWD/dist/local-mac.XXXXXX")"
dotnet publish src/Slog.Mac -c Release -r "$rid" --self-contained true -p:DebugType=None -o "$stage/publish"
codesign --force --sign - "$stage/publish/Slog"
dotnet run tools/PackMac.cs -- "$stage/publish" src/Slog.Mac/Assets/Slog.png NOTICE.txt "$stage/build.zip"
ditto -x -k "$stage/build.zip" "$stage"
app="$stage/Slog.app"
for native in "$app"/Contents/MacOS/*.dylib "$app/Contents/MacOS/createdump"; do
  codesign --force --sign - "$native"
done
codesign --force --sign - "$app"
codesign --verify --deep --strict --verbose=2 "$app"
"$app/Contents/MacOS/Slog" --verify-engine
echo "Local app ready. Move it to Applications before granting Accessibility and Input Monitoring."
echo "$app"
