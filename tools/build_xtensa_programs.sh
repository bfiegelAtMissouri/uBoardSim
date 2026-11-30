#!/bin/sh
# Builds the Xtensa test programs in tests/XtensaPrograms: each C file is compiled for the ESP32-S3 core with
# start.S and link.ld into <name>.bin (a RAM image loaded at 0x40000000), and for the build computer, whose output is
# saved as <name>.expected. Each assembly file other than start.S is a program of its own with its own vectors; its
# <name>.expected is written by hand. The test suite runs <name>.bin on the emulated core and compares its output.
#
# Usage: sh tools/build_xtensa_programs.sh   (from the repository folder; needs xtensa-esp32s3-elf-gcc from Espressif's
# toolchain on the PATH, and gcc)
set -e
cd "$(dirname "$0")/../tests/XtensaPrograms"
FLAGS="-O2 -ffp-contract=off -fno-math-errno"
for source in *.c; do
    name="${source%.c}"
    xtensa-esp32s3-elf-gcc $FLAGS -nostartfiles -T link.ld -Wa,--text-section-literals -o "/tmp/$name.elf" start.S "$source" -lgcc
    xtensa-esp32s3-elf-objcopy -O binary "/tmp/$name.elf" "$name.bin"
    gcc $FLAGS -o "/tmp/$name.host" "$source" -lm
    "/tmp/$name.host" > "$name.expected"
done
for source in *.S; do
    name="${source%.S}"
    [ start = "$name" ] && continue
    xtensa-esp32s3-elf-gcc -nostdlib -T link.ld -Wa,--text-section-literals -o "/tmp/$name.elf" "$source"
    xtensa-esp32s3-elf-objcopy -O binary "/tmp/$name.elf" "$name.bin"
done
