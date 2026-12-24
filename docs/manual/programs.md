# Loading programs

Select a board and press **Load program** (Ctrl+L). Each board takes the file its own tools make. **Program > Reload** loads the same
file again after you build it anew.

| Board | File |
|:--|:--|
| Uno, Mega 2560, Nano, Nano Every, and AVR chips | `.hex`, or an assembly source file (`.S`, `.s`, `.asm`) |
| Raspberry Pi Pico, Pico 2 | `.uf2` |
| Feather ESP32-S3 TFT, Reverse TFT | `code.py`, or a compiled program as for the XIAO |
| XIAO ESP32C3 and ESP32C6, Nano ESP32 | `.ino.merged.bin` from the Arduino IDE, or ESP-IDF's build |

## From the Arduino IDE

1. Choose your board under **Tools > Board**, as if it were plugged in.
2. Choose **Sketch > Export Compiled Binary**.
3. Choose **Sketch > Show Sketch Folder**, and open the `build` folder and the folder in it.
4. Load the file the table names. For an Uno, take the `.ino.hex`, not the one with the boot loader.

> [!IMPORTANT]
> Leave an ESP32 program in its build folder. Wi-Fi and Bluetooth need the `.elf` file that the IDE puts beside it.

For a Pico, use the Arduino-Pico core (by Earle Philhower) or the Pico SDK.

## Assembly

An AVR board or chip takes a GNU assembly source file directly, with the names of `<avr/io.h>`. Errors are listed in **Messages**
with their lines. [uCSim](ucsim.md) is the better place to learn assembly, since it steps through a program and shows every register.

## More than one board

Every board and every chip has its own program: select it, then load. They all run together, and one can talk to another over the
wires between them.

## A window for one board

The **Boards** menu opens a board alone, without a breadboard. That is handy for a program that needs only the board and its screen.
