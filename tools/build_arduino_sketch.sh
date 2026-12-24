#!/bin/bash
# Builds an Arduino Uno, Mega 2560, Nano, Fio, or Nano Every sketch into an Intel HEX file with avr-gcc, from source
# checkouts of the Arduino AVR core and the libraries, as the Arduino IDE would (without link-time optimization, but for the
# Nano Every). The HEX file contains code from the Arduino core (LGPL); keep it out of this repository.
#
# Usage: build_arduino_sketch.sh <core checkout> <sketch.ino> <output folder> [<library source folder>...]
#
# A library source folder is the folder that holds its .h and .cpp files: the library's src folder if it has one.
# For example, for the tic-tac-toe reference sketch, with the sources from fetch_arduino_sources.sh:
#   tools/fetch_arduino_sources.sh src && cd src
#   ../tools/build_arduino_sketch.sh ArduinoCore-avr TicTacToe_Reference/TicTacToe_Reference.ino build \
#     TTTDisplay/src Adafruit-ST7735-Library Adafruit-GFX-Library/src Adafruit_BusIO Keypad/src Arduino-Blinkenlight/src
# Folder names must not contain spaces. Set BOARD=mega, nano, fio, or nano-every to build for the Arduino Mega 2560, Nano,
# Fio, or Nano Every (the default is BOARD=uno).
# The core is ArduinoCore-avr; for the Nano Every it is ArduinoCore-megaavr with the api folder of ArduinoCore-API copied
# into its cores/arduino.
set -e
ARCH=AVR; FLAGS=""
case "${BOARD:-uno}" in
  uno) MCU=atmega328p; VARIANT=standard; BOARD_DEFINE=ARDUINO_AVR_UNO; F_CPU=16000000L ;;
  mega) MCU=atmega2560; VARIANT=mega; BOARD_DEFINE=ARDUINO_AVR_MEGA2560; F_CPU=16000000L ;;
  nano) MCU=atmega328p; VARIANT=eightanaloginputs; BOARD_DEFINE=ARDUINO_AVR_NANO; F_CPU=16000000L ;;
  fio) MCU=atmega328p; VARIANT=eightanaloginputs; BOARD_DEFINE=ARDUINO_AVR_FIO; F_CPU=8000000L ;;
  nano-every)
    MCU=atmega4809; VARIANT=nona4809; BOARD_DEFINE=ARDUINO_AVR_NANO_EVERY; F_CPU=16000000L; ARCH=MEGAAVR
    # The Tools menu's default choice for Registers emulation is the ATMEGA328. The core's SPI library needs link-time
    # optimization: SPISettingsMegaAVR's copying constructor sets its members only where the compiler inlines it.
    FLAGS="-DAVR_NANO_4809_328MODE -DMILLIS_USE_TIMERB3 -DNO_EXTERNAL_I2C_PULLUP -flto" ;;
  *) echo "BOARD must be uno, mega, nano, fio, or nano-every" >&2; exit 1 ;;
esac
CORE="$1"; SKETCH="$2"; OUT="$3"; shift 3
mkdir -p "$OUT/obj"
INC="-I$CORE/cores/arduino -I$CORE/cores/arduino/api/deprecated -I$CORE/variants/$VARIANT -I$CORE/libraries/SPI/src -I$CORE/libraries/Wire/src -I$CORE/libraries/Wire/src/utility"
SRCS=$(find "$CORE/cores/arduino" "$CORE/variants/$VARIANT" "$CORE/libraries/SPI/src" "$CORE/libraries/Wire/src" -name '*.c' -o -name '*.cpp' -o -name '*.S')
# The sketch folder's other .c, .cpp, and .S files are part of the sketch, as in the IDE.
SKETCH_DIR=$(dirname "$SKETCH")
INC="$INC -I$SKETCH_DIR"
SRCS="$SRCS $(find "$SKETCH_DIR" -maxdepth 1 \( -name '*.c' -o -name '*.cpp' -o -name '*.S' \))"
for lib in "$@"; do
  INC="$INC -I$lib"
  SRCS="$SRCS $(find "$lib" -maxdepth 2 -name '*.c' -o -maxdepth 2 -name '*.cpp')"
done
COMMON="-mmcu=$MCU -DF_CPU=$F_CPU -DARDUINO=10819 -D$BOARD_DEFINE -DARDUINO_ARCH_$ARCH $FLAGS -Os -g -ffunction-sections -fdata-sections -w"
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
avr-gcc -mmcu=$MCU $FLAGS -Os -Wl,--gc-sections -o "$OUT/sketch.elf" $OBJS -lm
avr-objcopy -O ihex -R .eeprom "$OUT/sketch.elf" "$OUT/sketch.hex"
avr-size "$OUT/sketch.elf"
