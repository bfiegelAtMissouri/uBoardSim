#!/bin/sh
# Builds the Cortex-M0+ test programs in tests/ArmPrograms: each C file other than aeabi.c is compiled for the
# Cortex-M0+ with start.S, aeabi.c, and link.ld into <name>.bin (a RAM image loaded at 0x20000000), and for the build
# computer, whose output is saved as <name>.expected. Each assembly file other than start.S is a program of its own
# with its own vectors; its <name>.expected is written by hand. The test suite runs <name>.bin on the emulated core and
# compares its output.
#
# Usage: sh tools/build_arm_programs.sh   (from the repository folder; needs clang with the ARM target, ld.lld, and
# llvm-objcopy)
set -e
cd "$(dirname "$0")/../tests/ArmPrograms"
FLAGS="-O2"
TARGET="--target=thumbv6m-none-eabi -mcpu=cortex-m0plus -ffreestanding -fno-builtin -nostdlib"
for source in *.c; do
    name="${source%.c}"
    [ aeabi = "$name" ] && continue
    clang $TARGET $FLAGS -fuse-ld=lld -Wl,-T,link.ld -o "/tmp/$name.elf" start.S aeabi.c "$source"
    llvm-objcopy -O binary "/tmp/$name.elf" "$name.bin"
    clang $FLAGS -o "/tmp/$name.host" "$source"
    "/tmp/$name.host" > "$name.expected"
done
for source in *.S; do
    name="${source%.S}"
    [ start = "$name" ] && continue
    clang $TARGET -fuse-ld=lld -Wl,-T,link.ld -o "/tmp/$name.elf" "$source"
    llvm-objcopy -O binary "/tmp/$name.elf" "$name.bin"
done
