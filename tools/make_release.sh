#!/bin/bash
# Publishes the desktop apps, uBoardSim and uCSim, for Windows, macOS, and Linux and zips each build into a folder, as
# the Release workflow (.github/workflows/release.yml) does; it also runs on a computer with the .NET SDK. Each build is
# self-contained, so the computer that runs it needs no .NET. The macOS builds are app bundles (uBoardSim.app and
# uCSim.app) with an ad hoc signature over the whole bundle: without one, macOS reports a downloaded app as damaged
# and offers no way to open it. The signing uses codesign on a Mac and rcodesign (Apple Codesign,
# github.com/indygreg/apple-platform-rs) elsewhere; an ad hoc signature does not identify a developer, so macOS still
# asks the user to allow the app once. It also zips each app's browser version (a static website for any web server) as
# uBoardSim-<version>-browser.zip and uCSim-<version>-browser.zip; both need the wasm-tools workload (it
# links SkiaSharp's native code into the WebAssembly, and compiles uBoardSim's ahead of time), installed here if it is
# missing.
#
# Usage: make_release.sh <version, YYYY.MMDD.HHMM> <output folder>
# RIDS, when set, names the runtimes to build (for example RIDS=osx-arm64); the default builds all four.
# BROWSERS, when set, names the browser versions to build (uBoardSim, uCSim, or both); BROWSERS= builds none.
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

# Signs an app bundle ad hoc, so that its signature covers Info.plist and every file in the bundle.
sign_bundle() {
  if command -v codesign > /dev/null; then
    codesign --force --deep --sign - "$1"
  elif command -v rcodesign > /dev/null; then
    rcodesign sign "$1"
  else
    echo "make_release.sh: neither codesign nor rcodesign is installed; the macOS builds must be signed" >&2
    exit 1
  fi
}

# publish <app name> <project folder> <bundle identifier> <extra Info.plist keys>
publish() {
  local name="$1" project="$2" identifier="$3" extra="$4"
  for rid in ${RIDS:-win-x64 osx-arm64 osx-x64 linux-x64}; do
    # On Windows and Linux the program is one file: the runtime, the libraries, and their native code are inside it,
    # so the folder holds the program and its data files (the CircuitPython image) and nothing else. On macOS the
    # program is one file too, with the native libraries beside it, so that the bundle's Contents/MacOS holds only
    # Mach-O files, whose signatures are inside the files: codesign keeps the signature of any other file there in
    # extended attributes, which a zip loses, and macOS then reports the app as damaged. Data files go to
    # Contents/Resources.
    local single="-p:PublishSingleFile=true -p:DebugType=embedded"
    case "$rid" in
      win-*|linux-*) single="$single -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true" ;;
    esac
    # shellcheck disable=SC2086
    dotnet publish "$ROOT/src/$project" -c Release -r "$rid" --self-contained true $single \
      -p:Version="$VERSION" -p:InformationalVersion="$INFO" -o "$WORK/$rid/$name" -v quiet -nologo
    # SkiaSharp's and HarfBuzzSharp's packages add their native debug symbols (about 100 MB), which no one running the
    # app needs.
    rm -f "$WORK/$rid/$name"/*.pdb
    case "$rid" in
      osx-*)
        app="$WORK/$rid/$name.app"
        mkdir -p "$app/Contents/Resources"
        mv "$WORK/$rid/$name" "$app/Contents/MacOS"
        if [ -d "$app/Contents/MacOS/firmware" ]; then
          mv "$app/Contents/MacOS/firmware" "$app/Contents/Resources/"
        fi
        icon=""
        if [ -f "$ROOT/src/$project/Assets/$name.icns" ]; then
          cp "$ROOT/src/$project/Assets/$name.icns" "$app/Contents/Resources/"
          icon="  <key>CFBundleIconFile</key><string>$name.icns</string>"
        fi
        cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$name</string>
  <key>CFBundleDisplayName</key><string>$name</string>
  <key>CFBundleIdentifier</key><string>$identifier</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>$name</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
$icon
$extra
</dict>
</plist>
PLIST
        chmod +x "$app/Contents/MacOS/$name"
        sign_bundle "$app"
        (cd "$WORK/$rid" && zip -qry "$OUT/$name-$VERSION-$rid.zip" "$name.app")
        ;;
      *)
        [ -f "$WORK/$rid/$name/$name" ] && chmod +x "$WORK/$rid/$name/$name"
        (cd "$WORK/$rid" && zip -qry "$OUT/$name-$VERSION-$rid.zip" "$name")
        ;;
    esac
    echo "$name-$VERSION-$rid.zip"
  done
}

publish uBoardSim UBoardSim.Desktop io.github.bfiegelatmissouri.uboardsim '  <key>NSBluetoothAlwaysUsageDescription</key>
  <string>uBoardSim lets phones nearby use the Bluetooth services of a simulated board, when you ask it to.</string>
  <key>NSMicrophoneUsageDescription</key>
  <string>The microphones of a simulated circuit can hear what the microphone of this computer hears.</string>
  <key>NSCameraUsageDescription</key>
  <string>The camera of a simulated circuit can see what the camera of this computer sees.</string>'

# uCSim opens .asm files from Finder: it is listed under Open With, and opens them when no other app is their default.
publish uCSim UBoardSim.Ucsim.Desktop io.github.bfiegelatmissouri.ucsim '  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key><string>68HC11 assembly source</string>
      <key>CFBundleTypeRole</key><string>Editor</string>
      <key>LSHandlerRank</key><string>Default</string>
      <key>LSItemContentTypes</key><array><string>io.github.bfiegelatmissouri.ucsim.asm</string></array>
    </dict>
  </array>
  <key>UTImportedTypeDeclarations</key>
  <array>
    <dict>
      <key>UTTypeIdentifier</key><string>io.github.bfiegelatmissouri.ucsim.asm</string>
      <key>UTTypeDescription</key><string>68HC11 assembly source</string>
      <key>UTTypeConformsTo</key><array><string>public.plain-text</string><string>public.source-code</string></array>
      <key>UTTypeTagSpecification</key><dict><key>public.filename-extension</key><array><string>asm</string><string>ASM</string></array></dict>
    </dict>
  </array>'

# publish_browser <app name> <project folder>: the published wwwroot folder, zipped.
publish_browser() {
  local name="$1" project="$2"
  if ! dotnet workload list 2>/dev/null | grep -q '^wasm-tools'; then
    dotnet workload install wasm-tools
  fi
  dotnet publish "$ROOT/src/$project" -c Release -p:Version="$VERSION" -p:InformationalVersion="$INFO" \
    -o "$WORK/browser/$name" -v quiet -nologo
  (cd "$WORK/browser/$name/wwwroot" && zip -qr "$OUT/$name-$VERSION-browser.zip" .)
  echo "$name-$VERSION-browser.zip"
}

for name in ${BROWSERS-uBoardSim uCSim}; do
  case "$name" in
    uBoardSim) publish_browser uBoardSim UBoardSim.Browser ;;
    uCSim) publish_browser uCSim UBoardSim.Ucsim.Browser ;;
    *) echo "make_release.sh: no browser version named $name" >&2; exit 1 ;;
  esac
done
