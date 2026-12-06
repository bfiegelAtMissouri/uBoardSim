#!/bin/sh
# Builds the Cortex-M test programs in tests/ArmPrograms. The C programs are compiled with start.S, aeabi.c, and
# link.ld into RAM images loaded at 0x20000000: core_test for the Cortex-M0+ (core_test.bin) and the Cortex-M33
# (core_test_m33.bin), float_test for the Cortex-M33 (float_test_m33.bin), and dcp_test with dcp_ops.S for the
# RP2350's double-precision coprocessor on a Cortex-M33 (dcp_test_m33.bin). Each C program is also compiled for the
# build computer, whose output is saved as <name>.expected. Each assembly file other than start.S is a program of its
# own with its own vectors, for the core its name ends with (system_test.S for the Cortex-M0+, system_test_m33.S for
# the Cortex-M33); its <name>.expected is written by hand. The test suite runs the images on the emulated cores and
# compares their output.
#
# Usage: sh tools/build_arm_programs.sh   (from the repository folder; needs clang with the ARM target, ld.lld, and
# llvm-objcopy)
set -e
cd "$(dirname "$0")/../tests/ArmPrograms"
FLAGS="-O2 -ffp-contract=off -fno-math-errno"
M0PLUS="--target=thumbv6m-none-eabi -mcpu=cortex-m0plus"
M33="--target=thumbv8m.main-none-eabihf -mcpu=cortex-m33 -mfloat-abi=hard -mfpu=fpv5-sp-d16"
COMMON="-ffreestanding -fno-builtin -nostdlib -fuse-ld=lld -Wl,-T,link.ld"

build() # build <core flags> <source> <image> [more sources]
{
    clang $1 $COMMON $FLAGS -o "/tmp/$3.elf" start.S aeabi.c "$2" $4
    llvm-objcopy -O binary "/tmp/$3.elf" "$3.bin"
}

expect() # expect <source> <name>
{
    clang $FLAGS -o "/tmp/$2.host" "$1" -lm
    "/tmp/$2.host" > "$2.expected"
}

build "$M0PLUS" core_test.c core_test
build "$M33" core_test.c core_test_m33
build "$M33" float_test.c float_test_m33
build "$M33" dcp_test.c dcp_test_m33 dcp_ops.S
expect core_test.c core_test
expect float_test.c float_test_m33
expect dcp_test.c dcp_test_m33
for source in system_test.S system_test_m33.S; do
    [ -f "$source" ] || continue
    name="${source%.S}"
    case "$name" in *_m33) target="$M33" ;; *) target="$M0PLUS" ;; esac
    clang $target -ffreestanding -nostdlib -fuse-ld=lld -Wl,-T,link.ld -o "/tmp/$name.elf" "$source"
    llvm-objcopy -O binary "/tmp/$name.elf" "$name.bin"
done
cp core_test.expected core_test_m33.expected
