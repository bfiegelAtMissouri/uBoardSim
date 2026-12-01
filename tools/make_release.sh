#!/bin/bash
# Publishes the desktop app for Windows, macOS, and Linux and zips each build into a folder, as the Release workflow
# (.github/workflows/release.yml) does; it also runs on a computer with the .NET SDK. Each build is self-contained, so
# the computer that runs it needs no .NET. The macOS builds are app bundles (uBoardSim.app); they are not signed.
#
# Usage: make_release.sh <version, YYYY.MMDD.HHMM> <output folder>
set -e
VERSION="${1:?usage: make_release.sh <version> <output folder>}"
OUT="${2:?usage: make_release.sh <version> <output folder>}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
# The informational version is the date and time the version number gives: 2026.1130.2100 is 2026-11-30 21:00.
INFO="$(echo "$VERSION" | sed -E 's/^([0-9]{4})\.([0-9]{2})([0-9]{2})\.([0-9]{2})([0-9]{2})$/\1-\2-\3 \4:\5/')"
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

for rid in win-x64 osx-arm64 osx-x64 linux-x64; do
  dotnet publish "$ROOT/src/UBoardSim.Desktop" -c Release -r "$rid" --self-contained true \
    -p:Version="$VERSION" -p:InformationalVersion="$INFO" -o "$WORK/$rid/uBoardSim" -v quiet -nologo
  case "$rid" in
    osx-*)
      app="$WORK/$rid/uBoardSim.app"
      mkdir -p "$app/Contents"
      mv "$WORK/$rid/uBoardSim" "$app/Contents/MacOS"
      cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>uBoardSim</string>
  <key>CFBundleDisplayName</key><string>uBoardSim</string>
  <key>CFBundleIdentifier</key><string>io.github.bfiegelatmissouri.uboardsim</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>uBoardSim</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
      chmod +x "$app/Contents/MacOS/uBoardSim"
      (cd "$WORK/$rid" && zip -qry "$OUT/uBoardSim-$VERSION-$rid.zip" uBoardSim.app)
      ;;
    *)
      [ -f "$WORK/$rid/uBoardSim/uBoardSim" ] && chmod +x "$WORK/$rid/uBoardSim/uBoardSim"
      (cd "$WORK/$rid" && zip -qry "$OUT/uBoardSim-$VERSION-$rid.zip" uBoardSim)
      ;;
  esac
  echo "uBoardSim-$VERSION-$rid.zip"
done
