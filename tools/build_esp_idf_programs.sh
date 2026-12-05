#!/bin/sh
# Builds the ESP-IDF test programs in tests/EspIdfPrograms for the ESP32-S3, each in its own build folder. The test
# suite runs wifi_station from the path in UBOARDSIM_ESP32S3_WIFI_STATION (its build/flasher_args.json).
#
# Usage: sh tools/build_esp_idf_programs.sh   (from the repository folder, in a shell where ESP-IDF's export.sh has run;
# written for ESP-IDF 6.0)
set -e
cd "$(dirname "$0")/../tests/EspIdfPrograms"
for project in */; do
    (cd "$project" && idf.py set-target esp32s3 && idf.py build)
done
