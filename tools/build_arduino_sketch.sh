#!/bin/bash
# Builds an Arduino Uno, Mega 2560, Nano, or Fio sketch into an Intel HEX file with avr-gcc, from source checkouts of
# the Arduino AVR core and the libraries, as the Arduino IDE would (without link-time optimization). The HEX file
# contains code from the Arduino core (LGPL); keep it out of this repository.
#
# Usage: build_arduino_sketch.sh <ArduinoCore-avr checkout> <sketch.ino> <output folder> [<library source folder>...]
#
# A library source folder is the folder that holds its .h and .cpp files: the library's src folder if it has one.
# For example, for the tic-tac-toe reference sketch:
#   git clone --depth 1 --branch 1.8.6 https://github.com/arduino/ArduinoCore-avr
#   git clone --depth 1 --branch 1.11.0 https://github.com/adafruit/Adafruit-ST7735-Library
#   git clone --depth 1 https://github.com/adafruit/Adafruit-GFX-Library
#   git clone --depth 1 https://github.com/adafruit/Adafruit_BusIO
#   git clone --depth 1 --branch 3.1.1 https://github.com/Chris--A/Keypad
#   git clone --depth 1 --branch v2.3.0 https://github.com/tfeldmann/Arduino-Blinkenlight
#   build_arduino_sketch.sh ArduinoCore-avr TicTacToe_Reference/TicTacToe_Reference.ino build \
#     TTTDisplay/src Adafruit-ST7735-Library Adafruit-GFX-Library/src Adafruit_BusIO Keypad/src Arduino-Blinkenlight/src
# Folder names must not contain spaces. Set BOARD=mega, nano, or fio to build for the Arduino Mega 2560, Nano, or
# Fio (the default is BOARD=uno).
set -e
case "${BOARD:-uno}" in
  uno) MCU=atmega328p; VARIANT=standard; BOARD_DEFINE=ARDUINO_AVR_UNO; F_CPU=16000000L ;;
  mega) MCU=atmega2560; VARIANT=mega; BOARD_DEFINE=ARDUINO_AVR_MEGA2560; F_CPU=16000000L ;;
  nano) MCU=atmega328p; VARIANT=eightanaloginputs; BOARD_DEFINE=ARDUINO_AVR_NANO; F_CPU=16000000L ;;
  fio) MCU=atmega328p; VARIANT=eightanaloginputs; BOARD_DEFINE=ARDUINO_AVR_FIO; F_CPU=8000000L ;;
  *) echo "BOARD must be uno, mega, nano, or fio" >&2; exit 1 ;;
esac
CORE="$1"; SKETCH="$2"; OUT="$3"; shift 3
mkdir -p "$OUT/obj"
INC="-I$CORE/cores/arduino -I$CORE/variants/$VARIANT -I$CORE/libraries/SPI/src -I$CORE/libraries/Wire/src -I$CORE/libraries/Wire/src/utility"
SRCS=$(find "$CORE/cores/arduino" "$CORE/libraries/SPI/src" "$CORE/libraries/Wire/src" -name '*.c' -o -name '*.cpp' -o -name '*.S')
for lib in "$@"; do
  INC="$INC -I$lib"
  SRCS="$SRCS $(find "$lib" -maxdepth 2 -name '*.c' -o -maxdepth 2 -name '*.cpp')"
done
COMMON="-mmcu=$MCU -DF_CPU=$F_CPU -DARDUINO=10819 -D$BOARD_DEFINE -DARDUINO_ARCH_AVR -Os -g -ffunction-sections -fdata-sections -w"
CXXFLAGS="$COMMON -std=gnu++11 -fpermissive -fno-exceptions -fno-threadsafe-statics"
CFLAGS="$COMMON -std=gnu11"
# The IDE adds #include <Arduino.h> to the sketch (and prototypes, which a sketch that defines functions before
# their use does not need).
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
avr-gcc -mmcu=$MCU -Os -Wl,--gc-sections -o "$OUT/sketch.elf" $OBJS -lm
avr-objcopy -O ihex -R .eeprom "$OUT/sketch.elf" "$OUT/sketch.hex"
avr-size "$OUT/sketch.elf"
