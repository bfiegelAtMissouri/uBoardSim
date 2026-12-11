#!/bin/sh
# Builds the ESP-IDF test programs in tests/EspIdfPrograms, each in its own build folder: classic_peripherals for the
# ESP32, s2_peripherals for the ESP32-S2, and the others for the ESP32-S3. The test suite runs each from the path in an
# environment variable naming its build/flasher_args.json: UBOARDSIM_ESP32S3_WIFI_STATION for wifi_station,
# UBOARDSIM_ESP32_PERIPHERALS for classic_peripherals, and UBOARDSIM_ESP32S2_PERIPHERALS for s2_peripherals.
#
# Usage: sh tools/build_esp_idf_programs.sh   (from the repository folder, in a shell where ESP-IDF's export.sh has run;
# written for ESP-IDF 6.0)
set -e
cd "$(dirname "$0")/../tests/EspIdfPrograms"
for project in */; do
    case "$project" in
        classic_*) target=esp32 ;;
        s2_*) target=esp32s2 ;;
        *) target=esp32s3 ;;
    esac
    (cd "$project" && idf.py set-target "$target" && idf.py build)
done
