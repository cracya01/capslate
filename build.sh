#!/bin/bash
# Build Capslate.app in a system temp dir, install it to /Applications, relaunch.
# The temp build dir is removed afterwards, so only /Applications/Capslate.app remains.
set -euo pipefail
cd "$(dirname "$0")"

WORK=$(mktemp -d -t translator-build)
trap 'rm -rf "$WORK"' EXIT
APP="$WORK/Capslate.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

swiftc -O -swift-version 5 -parse-as-library \
  -target arm64-apple-macos26.0 \
  Core.swift Engines.swift TranslateUI.swift SettingsUI.swift Translator.swift \
  -o "$APP/Contents/MacOS/Capslate"

cp Info.plist "$APP/Contents/"
cp Resources/AppIcon.icns "$APP/Contents/Resources/"
# Prefer a stable self-signed identity in the login keychain, so macOS permissions survive rebuilds.
# Without it, fall back to ad-hoc signing (permissions may need re-granting after each rebuild).
IDENTITY="Local Self-Signed Code Signing"
# No -v: a self-signed cert isn't "valid" (trusted), but codesign can still use it.
if security find-identity -p codesigning | grep -q "\"$IDENTITY\""; then
  codesign --force --sign "$IDENTITY" "$APP"
else
  echo "Signing identity \"$IDENTITY\" not found, using ad-hoc signing."
  codesign --force --sign - "$APP"
fi

# Versions before the rename ran as "Translator".
pkill -x Capslate || true
pkill -x Translator || true
sleep 1
rm -rf /Applications/Capslate.app
ditto "$APP" /Applications/Capslate.app
open /Applications/Capslate.app
echo "Installed /Applications/Capslate.app"
