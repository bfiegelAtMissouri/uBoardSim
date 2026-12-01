#!/bin/bash
# Fetches FluidNC's v4.1.1 release for the ESP32 (the posix zip, checked against its SHA-256 digest) and
# bdring/fluidnc-config-files at a fixed commit into a folder, for the MKS DLC32 tests. Both are GPL-3.0 and are not
# kept in this repository. Afterward, set UBOARDSIM_FLUIDNC to <folder>/fluidnc-v4.1.1-posix and
# UBOARDSIM_FLUIDNC_CONFIGS to <folder>/fluidnc-config-files.
#
# Usage: fetch_fluidnc.sh <folder>
set -e
DEST="${1:?usage: fetch_fluidnc.sh <folder>}"
RELEASE=v4.1.1
ZIP_SHA256=9012318d5c9f46319a92648b68ad7c2da4d11645280e9d5c4b290740111a31b0
CONFIGS_COMMIT=f792c68d02f592115bdb48f678338535c27b6c48
mkdir -p "$DEST"

zip="$DEST/fluidnc-$RELEASE-posix.zip"
if [ ! -d "$DEST/fluidnc-$RELEASE-posix" ]; then
  curl -fsSL -o "$zip" "https://github.com/bdring/FluidNC/releases/download/$RELEASE/fluidnc-$RELEASE-posix.zip"
  echo "$ZIP_SHA256  $zip" | sha256sum -c -
  unzip -q -o "$zip" -d "$DEST"
  rm "$zip"
fi
echo "fluidnc-$RELEASE-posix: ready"

configs="$DEST/fluidnc-config-files"
if [ -d "$configs/.git" ] && [ "$CONFIGS_COMMIT" = "$(git -C "$configs" rev-parse HEAD)" ]; then
  echo "fluidnc-config-files: already at $CONFIGS_COMMIT"
else
  rm -rf "$configs"
  git init -q "$configs"
  git -C "$configs" fetch -q --depth 1 https://github.com/bdring/fluidnc-config-files "$CONFIGS_COMMIT"
  git -C "$configs" checkout -q FETCH_HEAD
  echo "fluidnc-config-files: $CONFIGS_COMMIT"
fi
