#!/bin/bash
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Builds the browser versions of uBoardSim and uCSim into one static website for GitHub Pages or any web server: a
# landing page at the top, uBoardSim in uboardsim/, and uCSim in ucsim/. Both need the wasm-tools workload (it links
# SkiaSharp's native code into the WebAssembly, and compiles uBoardSim's ahead of time), installed here if it is
# missing. An exercises.json in ucsim/ loads into uCSim's Check Exercise tab at start (README, "uCSim").
#
# Usage: make_pages.sh <output folder>
# APPS, when set, names the apps to build (uboardsim, ucsim, or both); the landing page lists only those.
set -e
OUT="${1:?usage: make_pages.sh <output folder>}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

links=""
favicon=""
for app in ${APPS:-uboardsim ucsim}; do
  case "$app" in
    uboardsim)
      project=UBoardSim.Browser
      link='<li><a href="uboardsim/"><img src="uboardsim/icon.png" alt="" width="48" height="48">uBoardSim</a>: microcontroller boards and circuits on a breadboard</li>'
      ;;
    ucsim)
      project=UBoardSim.Ucsim.Browser
      link='<li><a href="ucsim/"><img src="ucsim/icon.png" alt="" width="48" height="48">uCSim</a>: 68HC11 assembly programming, with an exercise checker</li>'
      ;;
    *) echo "make_pages.sh: no app named $app" >&2; exit 1 ;;
  esac
  if ! dotnet workload list 2>/dev/null | grep -q '^wasm-tools'; then
    dotnet workload install wasm-tools
  fi
  dotnet publish "$ROOT/src/$project" -c Release -o "$WORK/$app" -v quiet -nologo
  rm -rf "${OUT:?}/$app"
  cp -R "$WORK/$app/wwwroot" "$OUT/$app"
  links="$links
    $link"
  favicon="<link rel=\"icon\" type=\"image/png\" href=\"$app/icon.png\">"
done

# GitHub Pages runs Jekyll on a site published from a branch, which drops folders whose names start with an
# underscore, such as _framework; .nojekyll turns it off.
touch "$OUT/.nojekyll"
cat > "$OUT/index.html" <<HTML
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <title>uBoardSim and uCSim</title>
  $favicon
  <style>
    body { font-family: system-ui, sans-serif; margin: 2em; max-width: 40em; line-height: 1.5; }
    ul { list-style: none; padding: 0; }
    li { margin: 0.75em 0; }
    img { vertical-align: middle; margin-right: 0.5em; }
  </style>
</head>
<body>
  <h1>uBoardSim and uCSim</h1>
  <p>Simulators for the digital electronics labs, in the browser: nothing to install.</p>
  <ul>$links
  </ul>
</body>
</html>
HTML
echo "$OUT"
