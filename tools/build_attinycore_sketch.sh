#!/bin/bash
# Builds an ATtiny85, ATtiny84, or ATtiny4313 sketch into an Intel HEX file with avr-gcc, from a source checkout of
# ATTinyCore 1.5.2 (the release the Arduino IDE's Boards Manager installs), as the IDE would with ATTinyCore's
# default menu settings: the internal 8 MHz clock, millis() enabled, link-time optimization enabled, and on the
# ATtiny84 the clockwise pin mapping. The HEX file contains code from ATTinyCore (LGPL); keep it out of this
# repository.
#
# Usage: build_attinycore_sketch.sh <ATTinyCore checkout> <sketch.ino> <output folder>
#
# ATTinyCore's Wire, SPI, SoftwareSerial, and EEPROM libraries are on the include path. Set BOARD=attiny85 (the
# default), attiny84, or attiny4313, and LTO=0 to build without link-time optimization (the IDE's "LTO: Disabled").
# fetch_arduino_sources.sh checks out ATTinyCore.
set -e
case "${BOARD:-attiny85}" in
  attiny85) MCU=attiny85; VARIANT=tinyX5; BOARD_DEFINE=ARDUINO_AVR_ATTINYX5; EXTRA="-DNEOPIXELPORT=PORTB" ;;
  attiny84) MCU=attiny84; VARIANT=tinyX4_reverse; BOARD_DEFINE=ARDUINO_AVR_ATTINYX4; EXTRA="" ;;
  attiny4313) MCU=attiny4313; VARIANT=tinyX313; BOARD_DEFINE=ARDUINO_AVR_ATTINYX313; EXTRA="" ;;
  *) echo "BOARD must be attiny85, attiny84, or attiny4313" >&2; exit 1 ;;
esac
if [ "0" = "${LTO:-1}" ]; then
  LTO_C=""; LTO_CPP=""; LTO_ELF=""
else
  LTO_C="-flto -fno-fat-lto-objects"; LTO_CPP="-flto"; LTO_ELF="-g -flto -fuse-linker-plugin"
fi
CORE="$1/avr"; SKETCH="$2"; OUT="$3"
rm -rf "$OUT/obj"
mkdir -p "$OUT/obj"
INC="-I$CORE/cores/tiny -I$CORE/variants/$VARIANT"
SRCS=$(find "$CORE/cores/tiny" -maxdepth 1 -name '*.c' -o -maxdepth 1 -name '*.cpp' -o -maxdepth 1 -name '*.S')
# A library's sources are in its src folder and the folders under it (Wire) or at its top (SPI, SoftwareSerial,
# EEPROM).
for lib in Wire/src SPI SoftwareSerial EEPROM; do
  INC="$INC -I$CORE/libraries/$lib"
  SRCS="$SRCS $(find "$CORE/libraries/$lib" -maxdepth 2 -name '*.c' -o -maxdepth 2 -name '*.cpp')"
done
COMMON="-mmcu=$MCU -DF_CPU=8000000L -DCLOCK_SOURCE=0 -DARDUINO=10819 -D$BOARD_DEFINE -DARDUINO_ARCH_AVR $EXTRA -Os -g
  -ffunction-sections -fdata-sections -w"
CXXFLAGS="$COMMON -std=gnu++11 -fpermissive -fno-exceptions -fno-threadsafe-statics $LTO_CPP"
CFLAGS="$COMMON -std=gnu11 $LTO_C"
{ echo '#include <Arduino.h>'; echo "#line 1 \"$(basename "$SKETCH")\""; cat "$SKETCH"; } > "$OUT/sketch.cpp"
OBJS=""
n=0
for src in $SRCS "$OUT/sketch.cpp"; do
  n=$((n + 1))
  obj="$OUT/obj/$n.o"
  case "$src" in
    *.c) avr-gcc $CFLAGS $INC -c "$src" -o "$obj" ;;
    *.S) avr-gcc $COMMON -x assembler-with-cpp $INC -c "$src" -o "$obj" ;;
    *) avr-g++ $CXXFLAGS $INC -c "$src" -o "$obj" ;;
  esac
  OBJS="$OBJS $obj"
done
avr-gcc -mmcu=$MCU -Os $LTO_ELF -Wl,--gc-sections -o "$OUT/sketch.elf" $OBJS -lm
avr-objcopy -O ihex -R .eeprom "$OUT/sketch.elf" "$OUT/sketch.hex"
avr-size "$OUT/sketch.elf"
