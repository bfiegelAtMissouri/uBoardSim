#!/bin/bash
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Builds the browser versions of uBoardSim and uCSim into one static website for GitHub Pages or any web server: a
# landing page at the top, uBoardSim in uboardsim/, uCSim in ucsim/, and the manual and reference (docs/, rendered by
# render_docs.cs) in manual/ and reference/. Both apps need the wasm-tools workload (it links
# SkiaSharp's native code into the WebAssembly, and compiles uBoardSim's ahead of time), installed here if it is
# missing. An exercises.json in ucsim/ loads into uCSim's Check Exercise tab at start (docs/reference/ucsim.md).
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
demo=""
favicon=""
for app in ${APPS:-uboardsim ucsim}; do
  case "$app" in
    uboardsim)
      project=UBoardSim.Browser
      link='<li><img src="uboardsim/icon.png" alt="" width="56" height="56"><div><h2>uBoardSim</h2><p>Microcontroller boards and circuits on a breadboard. Feathers, Arduinos from the Uno to the Nano Every and Nano ESP32, the Pico and Pico 2, and the XIAO, with sensors, displays, and logic chips.</p><a class="button" href="uboardsim/">Open in the browser</a></div></li>'
      demo='<a class="button main" href="uboardsim/?example=lab5-decade-counter-display&amp;run=1">Try it now in your browser</a>
  '
      ;;
    ucsim)
      project=UBoardSim.Ucsim.Browser
      link='<li><img src="ucsim/icon.png" alt="" width="56" height="56"><div><h2>uCSim</h2><p>Assembly language, one step at a time, on the 68HC11, ATmega328P, ESP32-C3, and RP2040.</p><a class="button" href="ucsim/">Open in the browser</a></div></li>'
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
  # The first app's icon is the page's.
  favicon="${favicon:-<link rel=\"icon\" type=\"image/png\" href=\"$app/icon.png\">}"
done

# GitHub Pages runs Jekyll on a site published from a branch, which drops folders whose names start with an
# underscore, such as _framework; .nojekyll turns it off.
touch "$OUT/.nojekyll"
dotnet run "$ROOT/tools/render_docs.cs" -- "$ROOT" "$OUT"
cp "$ROOT/tools/site.css" "$OUT/site.css"
cat > "$OUT/index.html" <<HTML
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <title>uBoardSim and uCSim</title>
  $favicon
  <link rel="stylesheet" href="site.css">
</head>
<body>
  <header><a class="home" href="./">uBoardSim</a><a href="manual/">Manual</a><a href="reference/">Reference</a><a href="https://github.com/bfiegelAtMissouri/uBoardSim">GitHub</a></header>
  <main class="landing">
  <h1>The lab bench, on your computer</h1>
  <p class="lead">Build a circuit on a breadboard, program the microcontroller, and press Run. The program you write here is the one you
  load on the real board.</p>
  <p>$demo<a class="button main" href="https://github.com/bfiegelAtMissouri/uBoardSim/releases">Download for Windows, Mac, or Linux</a>
  <a class="button" href="manual/quick-start.html">Quick start</a></p>
  <img src="manual/images/feather-example.png" alt="An Adafruit Feather with six I2C boards, running CircuitPython in uBoardSim">
  <ul class="apps">$links
  </ul>
  <p>The downloaded apps run faster than the browser versions, and only they have Bluetooth and debugging.
  <a href="manual/install.html">Install</a> helps you choose.</p>
  </main>
</body>
</html>
HTML
echo "$OUT"
