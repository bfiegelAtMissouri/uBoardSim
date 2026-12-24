# The board windows

The Boards menu opens a window for one board by itself, without a breadboard. [Boards and parts on the breadboard](breadboard.md) describes the
boards in a design.

## On this page

- [Feather ESP32-S3 TFT](#feather-esp32-s3-tft)
- [MKS DLC32 V2.1](#mks-dlc32-v21)
- [Raspberry Pi Pico and Pico 2](#raspberry-pi-pico-and-pico-2)
- [Seeed Studio XIAO ESP32C3](#seeed-studio-xiao-esp32c3)
- [Arduino Nano ESP32](#arduino-nano-esp32)

## Feather ESP32-S3 TFT

Boards > Feather ESP32-S3 TFT (CircuitPython) opens a window for the Adafruit Feather
ESP32-S3 TFT running CircuitPython 10.3.2, whose unmodified image ships with the app (`firmware/circuitpython`). The
first time, it asks to download the ESP32-S3 mask ROM from Espressif's esp-rom-elfs release on GitHub, which is not in
this repository because its release does not state a license for redistribution; it checks the file's SHA-256 digest
and keeps it in a `uBoardSim/firmware` folder in the user's local application data, so later runs work offline. The
window shows the board's screen, NeoPixel, and red
LED, with its RESET and BOOT buttons (BOOT is held while the mouse button is down). The program tab edits the program:
before the first run it is the drive's starting code.py, and Save to CIRCUITPY writes it over USB while CircuitPython
runs, which restarts the program. CircuitPython runs the first of code.txt, code.py, main.txt, and main.py that it
finds on the drive, so when another of those files comes before the one being edited, saving says which file runs
instead; Open from CIRCUITPY loads the file that runs into the editor, and the tab is named for it. The CIRCUITPY tab
lists the drive's files and its free space. Add files and Add folder copy files from the computer into the selected
folder (a library's .mpy file or folder goes in lib, which a new drive has), leaving out hidden files such as
.DS_Store; New folder, Delete, Open in editor, and Save to computer work on the selected file or folder; and Erase
drive starts over with the starting code.py. Delete and Erase drive act on a second click. A copy that does not fit
changes nothing. While CircuitPython runs, these go over USB as a computer's file manager does, and CircuitPython
restarts the program after a change; while the board is paused, they wait for Run. The drive is kept between
sessions: stopping the board or closing the window saves it as `CIRCUITPY.img` in a `uBoardSim/feather` folder in the
user's local application data, and the next window starts with it, with the program that runs in the editor. A write
CircuitPython has not finished, within about a second of a save, may not be kept. The Serial tab is the USB serial
console (Ctrl-C enters the REPL and Ctrl-D leaves it), and the Sensors and pins tab sets what the BME280, VL53L1X, LSM6DSOX, PMSA003I, and LTR-390UV on the STEMMA QT connector measure,
the voltages on A0 to A5, the CPU temperature, and the battery's voltage and charge. While the board runs, the
toolbar shows the emulated time and its speed as a percentage of real time.

Wi-Fi: the board joins an access point that takes any network name but an empty one, and any password, whether
`wifi.radio.connect` asks for it or settings.toml does (`CIRCUITPY_WIFI_SSID` and `CIRCUITPY_WIFI_PASSWORD`). The
access point is a router at 192.168.50.1 on channel 6 that leases the board 192.168.50.2 by DHCP and reaches the
internet through this computer, as a home router does: it answers name lookups with this computer's, and it passes
the board's TCP connections, UDP datagrams (NTP, for one), and pings on through this computer's own connections. The
router's address stands for this computer, so a server running on this computer is reachable from the board at
192.168.50.1. A scan (`wifi.radio.start_scanning_networks`) finds the access point on channel 6, under the name the
program last asked to join. The board can also start its own access point (`wifi.radio.start_ap`), which a simulated
computer joins, taking its address from the board's DHCP server (192.168.4.2, the board being 192.168.4.1). The
board's TCP ports in the Ports box (80 to start with; numbers separated by commas) are forwarded to this computer,
through whichever network the board is on, so a server on the board is reachable at `http://localhost:<port>/`, or at
8000 more than the port if this computer will not give it (in use, or kept for administrators); the status line says
where each is. Open in browser opens port 80: CircuitPython's web workflow (its file browser and serial console, with
`CIRCUITPY_WEB_API_PASSWORD` in settings.toml) or a program's own web server. The radio is not simulated: Espressif's
Wi-Fi driver runs as it would up to the radio, and the bridge stands in for the rest (see `WifiBridge` under the
ESP32-S3 chip). For CircuitPython it needs the 10.3.2 image the app ships, whose symbol table the app keeps. A compiled
program has Wi-Fi when its symbol table is beside it: the .elf file with the program's name (sketch.ino.elf for
sketch.ino.bin or sketch.ino.merged.bin, firmware.elf for firmware.bin), or for ESP-IDF's flasher_args.json, the .elf
of the application it names.

Load program runs a program compiled for the Feather ESP32-S3 TFT instead of CircuitPython: an Arduino sketch, a
PlatformIO project, or an ESP-IDF application. It takes the files the build makes: Arduino's `sketch.ino.merged.bin`
(written whole), `sketch.ino.bin`, or `sketch.ino.elf`; PlatformIO's `firmware.bin` or `firmware.elf`; or ESP-IDF's
application `.bin` or `flasher_args.json`. An application goes in the first application partition (factory, else
app0) of the partition table beside it, with the bootloader beside it, found by the names Arduino
(`sketch.ino.bootloader.bin`, `sketch.ino.partitions.bin`), PlatformIO (`bootloader.bin`, `partitions.bin`), and
ESP-IDF (`bootloader/bootloader.bin`, `partition_table/partition-table.bin`, or the offsets in `flasher_args.json`)
give them; without them it uses the bootloader and partition table of the CircuitPython image. An ELF file is made
into an application image as esptool's elf2image does (for ESP-IDF's hello_world, byte for byte the image esptool
made). A file built for another chip, or one that does not fit the board's 4 MB of flash or its partition, is refused
with a sentence saying why. Reload loads the files again after the program is compiled again, and CircuitPython goes
back to CircuitPython and its drive. The Serial tab shows what the program sends over USB, as a USB serial device
(Arduino's USB-OTG TinyUSB mode) or through the USB Serial/JTAG port (its Hardware CDC mode, where the ROM's boot
messages also appear), and the UART0 tab what UART0 sends, where the ROM and the bootloader write their messages.

Boards > Feather ESP32-S3 TFT (Arduino, PlatformIO, ESP-IDF) opens the same board for compiled programs only, for a
course that programs it in C or C++: it needs only the ESP32-S3 ROM (no CircuitPython download), has no editor,
CIRCUITPY tab, or CircuitPython button, and Run waits for a program. An application needs its bootloader and partition
table beside it (or a merged image): this window never borrows CircuitPython's. The window remembers
the last program it loaded and loads it again, paused, in the next window, so a student compiles, presses Reload, and
starts where they left off.

Boards > Feather ESP32-S3 Reverse TFT (CircuitPython) and (Arduino, PlatformIO, ESP-IDF) open the same windows for the
Reverse TFT (Adafruit 5691): its TFT is on GPIO42 (CS), 40 (DC), and 41 (RST), its NeoPixel's power on GPIO21, and
in place of BOOT it has the D0, D1, and D2 buttons. Its CircuitPython 10.3.2 image is downloaded the first time, as
the ROM is, and its CIRCUITPY drive is kept apart from the TFT's.

## MKS DLC32 V2.1

Boards > MKS DLC32 V2.1 opens a window for the Makerbase laser and CNC controller. The first time, it
asks to download the ESP32 mask ROM from Espressif's esp-rom-elfs release, kept as the ESP32-S3 ROM is.

- Flash: the board's 4 MB of flash is kept between sessions, with what the program wrote to it, such as FluidNC's
  settings and the `config.yaml` uploaded to it, so the next session starts the same program with them. Load program
  writes a program compiled for the ESP32 into the flash, in the forms the Feather window takes, with the bootloader
  at 0x1000. Each file goes over the 4 KB flash sectors it covers, and the rest of the flash keeps what it held, as
  with esptool. For FluidNC, choose `wifi/firmware.bin` in FluidNC's release folder, which finds `bootloader.bin`,
  `partitions.bin`, and `littlefs.bin` beside it. `littlefs.bin` (FluidNC's file system) is written only into an
  erased partition, as FluidNC's install-fs script would write it the first time, so loading FluidNC again keeps its
  `config.yaml`. Erase flash erases the whole flash, as esptool's erase_flash does.
- Board: the left panel shows the 74HC595 shift register's outputs (I2SO.0 to I2SO.7), each A4988 driver's position
  in steps (a step with DIR high counts up) and DIR level, whether the drivers are enabled, the laser output's duty
  cycle and frequency on GPIO32, and the beeper. The limit switch and probe buttons press and release the switches.
- Serial: the board's USB serial port (its CH340 on UART0), with buttons for FluidNC's real-time commands (`?`, `!`,
  `~`, and Ctrl-X). Upload file sends a file, such as a `config.yaml` from FluidNC's configuration files, to FluidNC's
  file system with its `$Xmodem/Receive` command, as fluidterm does; FluidNC reads a new `config.yaml` when it
  restarts (`$Bye` or Reset).
- Machine: each axis is a carriage on a rail, with the axis's limit switch at one end. A step moves the carriage toward
  the switch or away from it, as the DIR level and the motor's wiring say; the switch closes when the carriage reaches
  it, so FluidNC's homing (`$H`) finds it; and steps against the hard stops (1 mm past the switch, and the travel from
  it) are lost and counted. The Machine tab sets each axis's steps per millimeter, travel, and wiring (the defaults
  match FluidNC's `MKS_DLC32_v21_laser.yaml`, whose homing is turned off), shows each carriage's distance from its
  switch, and moves the carriages to the middle of their travel, where they start. The machine stays where it is
  across resets and new programs. Clearing Machine connected leaves the switches to the buttons. Inertia,
  acceleration limits, and switch bounce are not modeled.
- Wi-Fi: this computer joins the access point FluidNC starts (SSID FluidNC, the board at 192.168.0.1) when FluidNC's
  `firmware.addrinfo` is beside the `firmware.bin` loaded (or an ELF file with the program's name beside another
  program); the window remembers where it was for the flash's program. Open WebUI opens FluidNC's web page in this
  computer's browser at `http://localhost/`; FluidNC's WebSocket is on the same port, and its telnet server is at
  port 23 of this computer. A port this computer will not give (in use, or kept for administrators) is offered at
  8000 more than its number instead, where the WebUI may not find its WebSocket. The radio is not simulated:
  Espressif's Wi-Fi driver runs as it would up to starting the access point, and the frames FluidNC's network stack
  sends to the driver go to this computer instead, which gets its address (192.168.0.2) from FluidNC's DHCP server.
  The symbol table says where the driver's functions are. Set to station mode (`$Sta/SSID`, `$Sta/Password`, and
  `$WiFi/Mode=STA`, then `$Bye` to restart), FluidNC instead joins the simulated access point described under the
  Feather window (192.168.50.2), and the same ports are forwarded to it there.
- Path: the X and Y carriages' path in millimeters from their switches (FluidNC's machine coordinates after homing),
  red where the laser is on (darker for more power) and gray where it is off.
- SD card: the microSD card's files (a 256 MB card formatted FAT32, as cards are, which FluidNC finds in `/sd`, for
  `$SD/List` and `$SD/Run=file.gcode`). Add files copies files from the computer, Delete and Save to computer work on
  the selected file, Erase card replaces it with an empty one, and clearing Card in the socket takes it out of the
  board. Change the files while FluidNC is not reading the card. Files FluidNC writes, such as an upload to
  `/sd/name`, appear there too.
- Logic analyzer: as in the main window, on the board's signals: GPIO16, GPIO17, and GPIO21 (I2S0's BCK, WS, and DATA,
  or the GPIO levels the program drives on them); the shift register's outputs I2SO.0 to I2SO.7; the laser's PWM on
  GPIO32; UART0's TX and RX (GPIO1 and GPIO3); the limit and probe inputs; and the microSD card's CS, SCK, MOSI, and
  MISO. Some are drawn from what the peripherals send, since those peripherals are modeled by their data rather than
  their pins: each I2S0 frame one BCK period at a time; the LEDC PWM from its frequency and duty (as a steady level
  above 1 MHz); each byte UART0 receives at the baud rate (8 data bits, no parity, one stop bit), while its TX is drawn
  from the pin's own edges; and each SPI2 byte in mode 0 at SPI2's clock, starting when the program starts the transfer
  or when the one before it ends. A change the program makes is placed at the start of the 64-instruction slice that
  makes it.
- Storage: the flash and the card are kept as `flash.sparse` and `sdcard.sparse` in a `uBoardSim/dlc32` folder in the
  user's local application data. They hold only the parts that are not erased (flash) or zeros (card), so they take
  little space.
- Not modeled: the touch screen.
- FluidNC's official `MKS_DLC32_v21_laser.yaml` gives the Z limit input (GPIO34) without `:low`, so with the board's
  pull-up and no switch pressed, FluidNC reports that input as active at startup and enters an alarm; the X and Y
  inputs are active low.

## Raspberry Pi Pico and Pico 2

Boards > Raspberry Pi Pico and Pico 2 opens a window for either board, chosen at
the top left: the Pico (an RP2040 with 2 MB of flash) or the Pico 2 (an RP2350A with 4 MB of flash, running its Arm
or RISC-V cores, as the program was built). Load UF2 writes a UF2 file into the flash, as copying it to the board's drive in BOOTSEL mode does, and starts
the board again from power-on; a file with no blocks for the chosen chip (built for the other board) is refused. Run and Pause
start and stop the board, Reset restarts the chip with the program still in flash, and BOOTSEL holds the button down
while it is pressed (pico-sdk programs can read it; held through a reset, it starts the boot ROM's USB mode, which is
not modeled).

- Boot ROM: neither ROM ships with the app. The Pico's (`b2.elf` from the b2 release of raspberrypi/pico-bootrom-rp2040, the
  version in the chips sold now) and the Pico 2's (`bootrom-combined.bin` from the A4 release of raspberrypi/pico-bootrom-rp2350)
  are downloaded on first use, checked against their SHA-256 digests, and kept in the firmware cache folder. Without a connection,
  Choose ROM file takes one built from the source or read from a board, and keeps it in the same folder. A chosen file must be the
  chip's ROM size and start with the ROM's "Mu" marker and the chip's number.
- Pins: the board's 40 header pins in their places, with each GPIO's level and whether the chip drives it (out) or
  reads it (in). A click on a GPIO drives it high from outside, the next low, and the next not at all; a pin the chip
  drives keeps the chip's level. Outside drives last through resets.
- LED: the green LED on GP25, dimmed by the duty cycle while PWM drives it.
- Serial console: what UART0 sends (GP0 and GP1, where pico-sdk's stdio goes by default), what the board sends over
  its USB serial port (the computer on the cable enumerates the board and opens the port, as for
  `pico_enable_stdio_usb`), and, while a PIO block drives GP0, the 115200 baud serial on that pin. Text typed in the
  box goes to UART0's receiver with a carriage return, a byte at a time as the program empties the receive FIFO, and
  to the USB serial port.
- Analog: the voltages on GP26 to GP28 (ADC0 to ADC2; empty for the pin's logic level) and the chip's temperature,
  which its temperature sensor reads. GP29 (ADC3) reads VSYS / 3 with VSYS at 4.7 V, as when USB powers the board,
  and GP24 reads VBUS present.
- Speed: the status line shows the emulated time and its speed as a percentage of real time. Busy loops run well
  below real time; while both cores sleep, time skips ahead to the next timer alarm.

## Seeed Studio XIAO ESP32C3

Boards > Seeed Studio XIAO ESP32C3 opens a window for the board, which runs programs
compiled for it. The first time, it asks to download the ESP32-C3 mask ROM from Espressif's esp-rom-elfs release,
kept as the ESP32-S3 ROM is. Load program takes a program in the forms the Feather window takes, built for the
ESP32-C3, with the bootloader at 0 (ESP-IDF's application `.bin` with `bootloader/bootloader.bin` and
`partition_table/partition-table.bin` beside it, or `flasher_args.json`), and starts the board again from power-on;
a file built for another chip is refused with a sentence saying why. Run and Pause start and stop the board, Reset
presses the RESET button, BOOT holds GPIO9 low while it is pressed, and Reload loads the files again after the program
is compiled again. The left panel shows the header pins D0 to D10 with their GPIO numbers, each pin's level, and
whether the chip drives it (out) or reads it (in). The USB Serial/JTAG tab shows what the program and the ROM send
through the USB-C port (the chip's USB Serial/JTAG controller), and text typed in the box goes to it with a carriage
return; the UART0 tab shows what UART0 sends. The XIAO also goes on the breadboard (see [Boards](breadboard.md#boards)).

## Arduino Nano ESP32

Boards > Arduino Nano ESP32 opens a window for the board (an ESP32-S3 with 16 MB of flash and
8 MB of octal PSRAM), which runs programs compiled for it with the Arduino IDE's "Arduino Nano ESP32" board (FQBN
esp32:esp32:nano_nora), PlatformIO, or ESP-IDF. It uses the ESP32-S3 mask ROM, downloaded once as for the Feather.
Load program takes a program in the forms the Feather window takes: Arduino's `.ino.merged.bin` (Sketch > Export
Compiled Binary), or `.ino.bin` or `.ino.elf` with `.ino.bootloader.bin` and `.ino.partitions.bin` beside it, with the
bootloader at 0; a file built for another chip, or one whose partitions do not fit in 16 MB, is refused with a sentence
saying why. Run and Pause start and stop the board, Reset presses the RESET button, B1 to GND holds the B1 pin (GPIO0)
low while it is pressed, and Reload loads the files again after the program is compiled again. The left panel shows the
Nano's two 15-pin headers as Arduino's datasheet lists them, from the USB connector's end: D13, 3V3, B0, A0 to A7,
VBUS, B1, GND, and VIN on one side and D12 to D2, GND, RST, D0, and D1 on the other, each digital pin with its GPIO
number (the core's default "By Arduino pin" numbering turns D0 to D13 and A0 to A7 into these GPIOs inside the sketch,
so the chip sees only GPIO numbers), its level, and whether the chip drives it; and LED_BUILTIN (D13, GPIO48, lit
high) and the RGB LED (red GPIO46, green GPIO0, blue GPIO45; common anode, so a color lights while its pin is low).
The USB (Serial) tab shows what the sketch's Serial sends through the USB-C port (the chip's USB-OTG controller with
TinyUSB, the board's default USB mode) and what the USB Serial/JTAG port sends, and text typed in the box goes to
both; the UART0 (Serial0) tab shows what UART0 sends on D1 (TX), where the bootloader writes. A GDB server serves the
chip as in the Feather window. The core's DFU interface is not modeled (see
GAPS.md, S3-25). The Nano ESP32 also goes on the breadboard (see [Boards](breadboard.md#boards)).
