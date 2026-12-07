#!/bin/bash
# Checks out the Arduino AVR core and the libraries that build_arduino_sketch.sh uses for the test sketches, from the
# bfiegelAtMissouri forks at fixed commits, into a folder. The forks keep these sources available if the original
# repositories move or change; each commit is the one of the release named beside it.
#
# Usage: fetch_arduino_sources.sh <folder>
set -e
DEST="${1:?usage: fetch_arduino_sources.sh <folder>}"
mkdir -p "$DEST"
fetch() {
  local name="$1" commit="$2" owner="${3:-bfiegelAtMissouri}"
  if [ -d "$DEST/$name/.git" ] && [ "$commit" = "$(git -C "$DEST/$name" rev-parse HEAD)" ]; then
    echo "$name: already at $commit"
    return
  fi
  rm -rf "${DEST:?}/$name"
  git init -q "$DEST/$name"
  git -C "$DEST/$name" fetch -q --depth 1 "https://github.com/$owner/$name" "$commit"
  git -C "$DEST/$name" checkout -q FETCH_HEAD
  echo "$name: $commit"
}
fetch ArduinoCore-avr 42fa4a1ea1b1b11d1cc0a60298e529d37f9d14bd          # 1.8.6
fetch Adafruit-ST7735-Library 62112b90eddcb2ecc51f474e9fe98b68eb26cb2a  # 1.11.0
fetch Adafruit-GFX-Library 249bc2b105bdeb0022f7e4762e77a38e94aa0d7b
fetch Adafruit_BusIO 3b8364267c3ee6e16bad91bc2101aefbd5b5915f
fetch Keypad d04fa7c44d783f356de9dc8227e98fa034600700                   # 3.1.1
fetch Arduino-Blinkenlight d0da0ecb045876eef3e3ef70778cfd61bbfd1f68     # v2.3.0
# ATTinyCore, for build_attinycore_sketch.sh, from its own repository (not forked).
fetch ATTinyCore c0a1f40140d0b7d06a6994473dc6b8c8aca48a37 SpenceKonde    # 1.5.2
