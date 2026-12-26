#!/bin/bash
# Sign and notarize an already built Slog.app. This file does not contain an Apple certificate.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="${1:-}"
ENTITLEMENTS="$ROOT/tools/Slog.entitlements.plist"

instructions() {
  cat <<'EOF'
Notarization was not run. This repository does not contain an Apple certificate.

On a Mac, Max must:
  1. Install a Developer ID Application certificate in the login keychain.
  2. Store notarytool credentials once (the Apple ID password is an app-specific password):
       xcrun notarytool store-credentials slog-notary \
         --apple-id "you@example.com" --team-id TEAMID --password "app-specific-password"
  3. Publish and pack Slog on that Mac, unzip Slog.app if PackMac produced a zip, then run:
       export APPLE_SIGN_IDENTITY="Developer ID Application: Name (TEAMID)"
       export APPLE_NOTARY_PROFILE="slog-notary"
       tools/notarize-mac.sh /path/to/Slog.app

The script signs with the hardened runtime and tools/Slog.entitlements.plist, submits a zip to notarytool, and staples the ticket. Accessibility and Input Monitoring stay system permissions on the user's Mac; they are not embedded here.
EOF
}

if [[ -z "$APP" || ! -d "$APP" ]]; then
  echo "Usage: tools/notarize-mac.sh /path/to/Slog.app" >&2
  instructions >&2
  exit 2
fi

if [[ -z "${APPLE_SIGN_IDENTITY:-}" || -z "${APPLE_NOTARY_PROFILE:-}" ]]; then
  instructions >&2
  exit 2
fi

if ! command -v codesign >/dev/null || ! xcrun --find notarytool >/dev/null 2>&1; then
  echo "codesign and notarytool are available only on a Mac with Xcode command-line tools." >&2
  instructions >&2
  exit 2
fi

case "$(lipo -archs "$APP/Contents/MacOS/Slog")" in
  arm64) platform=AppleSilicon ;;
  x86_64) platform=Intel ;;
  *) echo "Unsupported app architecture" >&2; exit 2 ;;
esac
output="$(dirname "$APP")/Slog-macOS-$platform.zip"
if [[ -e "$output" ]]; then
  echo "Move the existing archive before signing: $output" >&2
  exit 2
fi
while IFS= read -r -d '' library; do
  codesign --force --options runtime --timestamp --sign "$APPLE_SIGN_IDENTITY" "$library"
done < <(find "$APP/Contents/MacOS" -type f \( -name '*.dylib' -o -name createdump \) -print0)
codesign --force --options runtime --timestamp \
  --entitlements "$ENTITLEMENTS" \
  --sign "$APPLE_SIGN_IDENTITY" \
  "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"

WORKDIR="$(mktemp -d)"
trap 'rm -rf "$WORKDIR"' EXIT
ditto -c -k --keepParent "$APP" "$WORKDIR/Slog-notarize.zip"
xcrun notarytool submit "$WORKDIR/Slog-notarize.zip" \
  --keychain-profile "$APPLE_NOTARY_PROFILE" \
  --wait
xcrun stapler staple "$APP"
xcrun stapler validate "$APP"
spctl --assess --type execute --verbose "$APP"
ditto -c -k --keepParent "$APP" "$output"
shasum -a 256 "$output"
