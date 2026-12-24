# uBoardSim: the app

Every function of the app, and how the design is simulated behind it. The [manual](../manual/README.md) is the place to start.

The app edits a design on a breadboard and runs it. It runs on Windows, macOS, and Linux (`src/UBoardSim.Desktop`)
and in a web browser (`src/UBoardSim.Browser`), with one user interface (`src/UBoardSim.App`, Avalonia 12).

```
dotnet run --project src/UBoardSim.Desktop
```

**Releases.** The Release workflow (`.github/workflows/release.yml`) builds the desktop app for Windows (x64), macOS
(Apple silicon and Intel), and Linux (x64) and publishes the builds as a GitHub release named for the build's date and
time in UTC (for example v2026.1130.2100), with notes on installing and GitHub's generated notes (merged pull
requests and a link to the changes since the last release). It runs only when started
by hand: on GitHub, Actions > Release > Run workflow, which also offers to mark the release a pre-release (the
default) and runs the tests first unless that box is cleared (about 15 more minutes). One Linux runner builds all four, with
`tools/make_release.sh`, which also runs on a computer with the .NET SDK and `zip`. Each build is self-contained
(.NET included). The Windows and Linux builds are each one program file with the runtime and libraries inside
(uBoardSim's folder also holds the CircuitPython image in `firmware/`). The macOS builds are app bundles with an ad hoc signature
over the whole bundle (`codesign` on a Mac, `rcodesign` on the Linux runner), without which macOS reports a downloaded
app as damaged; the signature names no developer, so macOS asks before opening them the first time, and the release
notes say how to allow them. Their Contents/MacOS holds only the program and its native libraries, and
uBoardSim's CircuitPython image is in Contents/Resources/firmware.

**Crash reports.** uBoardSim and uCSim (`src/UBoardSim.Reporting`) keep a session log of each run's actions in
`<app>/logs` under the user's local application data (Help > Open log folder in uBoardSim). An exception nothing
catches writes a crash report there: the build (its date and time and the commit it was built from), the platform,
the exception with the source file and line of each frame (release builds carry their debug information inside the
program files), and the last 300 actions; the open design or program is saved beside it as a recovery file. The
user's home folder is written as `~`. A panel then shows the report and offers **Report on GitHub**, which copies
the report and opens a new issue on this repository with as much of it as fits in the address, **Copy report**, and
**Open log folder**. A crash that ends the app shows the same panel the next time it starts. Help > Report a problem
in uBoardSim, and Report a problem in uCSim's About box, open a new issue with the build and platform. The browser
versions write no files: the report of a crash that ends the page is kept in the browser's local storage, and the next
visit shows it.

**About.** Help > About uBoardSim gives the build and, while a design runs or after it has, its speed: the simulated time against the
clock, the shares of the time spent simulating and updating the views, how long a simulated second takes to compute, and the
processor, with a button that copies them.

**Work kept in the browser.** The browser versions keep the open design (uBoardSim, with its programs) or program
(uCSim) and its name in the browser's local storage every two seconds when it has changed, and open it again on the
next visit, so a reload or a closed tab loses nothing. It stays with that browser on that computer until the site's
data is cleared; Save still keeps a copy on the computer, and New starts over. When the browser refuses to keep it
(storage full or blocked), Messages or the status bar says so once. A design named in the address (`?project=`,
`?example=`) opens in place of the kept one.

**Editing.** Click a part in the parts list, then click the breadboard to place it. Drag a part to move it; a leg
that lands on a breadboard hole or a board socket is in that hole. Drag one leg of a resistor, LED, or capacitor to
move that leg alone. Drag from a hole or a pin to another hole or pin to add a wire, in the color chosen on the
toolbar. Drag a wire to put a bend where it was grabbed, drag a bend to move it, and double-click a bend to remove
it. Shift and drag a wire to move the whole wire: its bends move with it, and each end goes to the hole or pin under
its new place (the wire stays put where an end would land on none). The arrow keys move the selected wire or part one
hole. R turns the selected part a quarter turn, Delete removes it (with its wires), and Ctrl+Z and Ctrl+Y undo
and redo. Ctrl+C copies the selected part with its settings, turn, legs, and program; Ctrl+X copies it and removes it
with its wires; Ctrl+V makes a copy follow the mouse, with a new name, until a click drops it (Esc cancels). Wires
are not copied. The copy lasts until the app closes, so a part can go from one design to another (a board's program
is named relative to the design file it came from). Drag empty space or use the right button to pan; the wheel zooms. View > Turn a quarter turn turns the view
to match a breadboard that sits on the bench the other way. Every part's pins are marked in lime green, so the
places that connect stand out from the breadboard's holes. The status bar names the pin or hole under the mouse and
the part pins on its net. The right panel shows the selected part's settings (a resistor's resistance, an LED's
color, the board's program), and the Nets tab lists the nets. Projects are saved as `.ubsim` files (JSON: the parts,
their places, and the wires; nets are worked out from them). Save asks for an optional note about this version; the
file keeps a running list of the notes, each with the date and time it was saved, and File > Version notes lists them
under Messages. Enter saves, Escape cancels the save, and a blank note adds nothing to the list. Undo never removes a
note. File > Examples opens a design that ships with the app:

- **Tic-Tac-Toe**: the Tic-Tac-Toe build's design.
- **The digital electronics labs**, each lab's build on an 830-point breadboard with a 5 V bench supply,
  wired as the lab's figures draw it (every chip decoupled, every unused input tied):
  - Lab 1: 555 clock, too fast to see blink (NE555 astable, 4.7 kΩ, 10 kΩ, 0.1 µF: about 583 Hz on an LED).
  - Lab 2: Slow 555 clock counting in binary on four LEDs (the 1.9 Hz clock, 10 kΩ, 33 kΩ, 10 µF, that the later
    labs keep, clocking a CD4029 counting up in binary).
  - Lab 3: Priority encoder from gates, with a NAND-only A0 (74LS04, 74LS08, 74LS32, and 74LS00; a DIP switch sets
    D3 to D0).
  - Lab 4: Gated D latch, and a JK flip-flop dividing the clock by two (74LS00 and 74LS04 latch with a slide switch
    for D; 74LS112 with buttons that pull J, K, PRE, and CLR LOW).
  - Lab 5: Decade counter shown on a 7-segment digit (74LS90, SN74LS47, and the common-anode KYX-3101B).
  - Lab 6: 8-bit shift register walking a bit across eight LEDs (CD4015 cascaded, a DATA button).
  - Lab 7: Step button counting 0 to 6 and starting over (74LS221 one-shot, 74LS90 truncated to MOD-7 through a
    74LS08 and a 74LS32, a RESET button), and Two decade counters counting 0 to 99 (two 74LS90s on the 555 clock).
  - Lab 8: 4-bit bus loading a register (74LS125 buffer, 74LS173 register, seven buttons), and H-bridge turning a
    DC motor either way from two buttons (Part C's board: 2N4403 and 2N4401 transistors with 1 kΩ and 330 Ω base
    resistors, 150 Ω control-node resistors, a 1N5817 across each transistor, and an RF-300FA motor; PB1 turns it
    one way, PB2 the other, and neither or both brake it). The lab builds the H-bridge on a small breadboard of its
    own, and so does the example.

  The NE555's HIGH (about 3.6 V with its clock LED) is close to the CD4000's guaranteed VIH of 3.5 V;
  CMOS inputs switch near half the supply, so the counter and register run (see GAPS.md, C32).

**Schematic.** The Schematic tab draws the design from its nets: a symbol for each part (breadboards are left
out), with each pin labeled by its net's name. Pins with the same label are connected. A net takes a supply's name
(5V, 3V3, GND), else the name of the board pin on it (D13, A0), else N1, N2, and so on; a pin that nothing else
connects to is marked with an x. A board shows only its connected pins, power and analog on the left and digital on
the right; a chip shows pins 1 to n/2 down the left and the rest up the right, as on the package. Parts are placed
in columns, the board first and then each part after the part it connects to; dragging a symbol moves it, and the
project keeps that place. Connections cannot be edited in the schematic, so it always matches the breadboard.
Clicking a symbol selects the part, and while the design runs, LEDs light and the status bar gives the voltage of
the pin under the mouse.

**What boards keep.** A board remembers from one run to the next what a real one keeps with its power off: an AVR its
EEPROM, a Pico the flash its program's UF2 file does not write, and an ESP32 board its data partitions (Arduino's
Preferences and EEPROM libraries, Bluetooth bonds, a file system). An e-paper display keeps its picture too. Loading
another program leaves them, as an upload does. **Program > Erase what the boards saved** starts them anew, and so does
opening a design; they are not saved in the design's file. A phone that paired with a board before its memory was erased
has to forget it first, as with a real board.

**Running.** Program > Load HEX or assembly loads the board's program: an Intel HEX file, or GNU as assembly (`.S`,
`.s`, or `.asm`), which is assembled with assembly errors listed under Messages. A project saved on the desktop
records the program file's path, relative to the project file, and loads it when the project is opened. Run (F5)
builds the circuit from the nets and powers the board on; the design runs at real time while the computer keeps up
(the status bar shows its time, and, averaged over five seconds, the speed when it falls below about 90 % of real time). While it runs, LEDs light, the 7-segment digit and the screen show what the
circuit drives, a click on a keypad key or a pushbutton holds it down until the mouse button is released (with Shift, until the next click on it, so
that several can be down at once) and draws it in orange, the board's reset button works, and the status bar gives the voltage of the pin under the mouse. The Serial Monitor shows what the board sends
and sends a line to it, with the line ending and baud rate chosen below it. A bare chip gets a Serial Monitor from its
properties: Serial Monitor TX is the chip pin the program's serial output leaves on (software serial on any pin, or
the USART's TXD), Serial Monitor RX the pin it drives (through 1 kΩ, as the Uno's adapter does), and Baud its rate.
With more than one Serial Monitor connection, each line shows its part's name first, and the box sends to the first
board's, else the first chip's. Stop (Shift+F5) goes back to editing.

**Logic analyzer.** The Logic analyzer tab records any part's pins while the design runs. Check the channels (the
filter box narrows the list), then press Record and Stop. The channels are listed while the design is stopped too:
Record then arms the analyzer (the button reads Cancel until the run), and the recording starts with the next run,
from its first step, so a board's start-up is in it. A pin reads high at half the board's supply or more, and
each change is placed at the simulation's time when the circuit's solved voltage crosses that level (or, for a pin
only the board reads, when the board's drive changes). The wheel zooms about the pointer, dragging pans, and Fit shows
the whole recording; the orange line under the pointer gives the time from the start. Decoders read the recording:
UART (a line and its baud rate, idling high or low; 8 data bits, no parity, one stop bit), SPI (SCK, MOSI, and
optionally MISO and CS, in modes 0 to 3, 8 bits most significant first), I2C (SCL and SDA: start, repeated start,
address, data, ACK and NAK, stop), and I2S (BCK, WS, and DATA, Philips or MSB-aligned). Their results are drawn under
the waveforms, red where a framing or parity error was found, and listed with their times; clicking a line in the
list shows it. Save .vcd writes the recording as a Value Change Dump file, which PulseView and GTKWave open. A
recording keeps at most 2,000,000 changes.

**Meter.** The Meter tab is a digital multimeter on the running design. DC volts reads the red lead's pin less the
black lead's (type or choose any part pin; the black lead starts on the board's first GND pin). DC current reads the
current through a resistor (from lead 1 to lead 2), an LED or diode (from A to K), or a transistor's collector without
opening the circuit, as a clamp meter does. Three times a second it shows the average over the simulation's time since the last reading, so a PWM
output reads as its average, as on a real meter, with the value now and the least and greatest values since the leads
were placed. Resistance is not measured.

**The browser version.** `dotnet publish src/UBoardSim.Browser -c Release` builds a static site (the `wwwroot`
folder of the published output) that any web server can host, such as GitHub Pages. It needs the wasm-tools workload
(`dotnet workload install wasm-tools`), which links SkiaSharp's native code into the WebAssembly (without it the page
stops at its loading message) and compiles Release builds ahead of time; the interpreter runs the simulator far below
real time. `tools/make_pages.sh FOLDER` builds uBoardSim's and uCSim's browser versions into one site, with a landing
page, uBoardSim in `uboardsim/`, uCSim in `ucsim/`, and `docs/manual` and `docs/reference` as web pages (`tools/render_docs.cs`)
in `manual/` and `reference/`, where Help > Manual (F1) leads. The releases carry each app as a zip
(`tools/make_release.sh`). The Pages workflow (Actions > Pages > Run workflow) publishes that site at
https://bfiegelatmissouri.github.io/uBoardSim/. The page's address can open a design: `?example=tic-tac-toe`
opens the example, `?project=URL` opens a project file, `?hex=URL` loads the board's program (a HEX file or
assembly), and `&run=1` starts it; URLs may be relative to the page. For example,
`index.html?example=tic-tac-toe&hex=sketch.hex&run=1`.

**Boards.** The boards are the Uno R3, the Mega 2560 R3, the Nano, the Nano Every, the Raspberry Pi Pico, the Raspberry
Pi Pico 2, the Arduino Nano ESP32, the Seeed XIAO ESP32C3, and the Adafruit Feather ESP32-S3 TFT and Reverse TFT. The
Mega's headers are in the Uno's places, with the communication header, A8 to A15, and the double header (D22 to D53)
added; its SPI is on D50 to D53. The Nano has 30 legs 0.6 in apart and sits across the breadboard's center gap; A6 and
A7 are analog inputs only. The Fio is simulated but not yet in the parts list.

The Arduino Nano Every (ATmega4809) has the Nano's 30 legs in the same places. Program > Load program gives it a HEX
file built for it with the Arduino IDE (the "Arduino megaAVR Boards" platform) or an assembly program with
avr/iom4809.h's names (`PORTB_DIR`, `VPORTA_IN`, `TCA0_SINGLE_PER`). A4 and A5 are each on two of the chip's pins, as
on the board, one for the ADC and one for the TWI, and A6, A7, and AREF are digital pins too. D13 carries the board's
LED and its 330 Ω. The Serial Monitor is the USB port, a sketch's Serial; Serial1 is on D0 and D1. The board keeps its
EEPROM from one run to the next, and avr-gdb can debug it. GAPS.md, "ATmega4809", lists what no chip has confirmed.

The Pico (RP2040) and Pico 2 (RP2350A, its Arm or RISC-V cores) have 40 legs in two rows 0.7 in apart, named as the boards'
pinouts name them (GP0 to GP22, GP26 to GP28, RUN, ADC_VREF, 3V3, 3V3_EN, VSYS, VBUS, AGND, and the GND pins, which
are joined). Program > Load program gives one a UF2 file, built for the pico or pico2 board (with the Arduino-Pico
core or the Pico SDK); a design records its path as it does a HEX file's. A
board runs with its boot ROM, the same image the Pico window fetches or is given (Boards > Raspberry Pi Pico and Pico
2); without it the board does nothing and the Messages say so. The board is powered from USB: 3V3 is 3.3 V, VBUS 5 V,
VSYS 4.7 V, and ADC_VREF 3.3 V through the board's 200 Ω. A header pin that something is wired to drives its net as
its pad does, an output through 0.5 V over its drive strength (125 Ω at the default 4 mA: the datasheet's VOL of at
most 0.5 V at that current), a pull-up or pull-down through 65 kΩ (50 to 80 kΩ in the datasheet), and both pulls as a
bus keeper; the net reaches the pin through the RP2040 datasheet's thresholds (low at or below 0.8 V, high at or above
2.0 V), and GP26 to GP28 reach the ADC as voltages. RUN has a pull-up, and held low it holds the chip in reset. The
Serial Monitor shows what the board sends over its USB serial port (Arduino's Serial) and UART0 (the Pico SDK's
default console), and sends to both; Run > Press Reset resets the chip. The board runs a round of its chip at a time
(64 cycles of each core, or every core asleep until its next event) in turns with the design's other
microcontrollers and parts, so its pins change on the round boundaries, within about half a microsecond. GP23 to GP25
and GP29 are the board's own (the regulator's mode, VBUS sense, the LED, and VSYS / 3), and the LED on GP25 lights on
the drawing.

The XIAO ESP32C3 has 14 legs in two rows 0.6 in apart: D0 to D6 down one side from the USB end, and D7 to D10, 3V3,
GND, and 5V back up the other, as Seeed's pin map gives them. Program > Load program gives it a program compiled for
it, in the forms its window takes (Arduino's `.ino.merged.bin`, or `.ino.bin` or `.ino.elf` with the bootloader and
partition table beside it; ESP-IDF's application `.bin` or `flasher_args.json`), read from the file when the design
runs. It runs with the ESP32-C3 mask ROM its window downloads (Boards > Seeed Studio XIAO ESP32C3); without it the
board does nothing and the Messages say so. The board is powered from USB: 3V3 is 3.3 V and 5V 5 V. A header pin that
something is wired to drives its net as its pad does: an output through 0.66 V over its rated current (33 Ω at the
20 mA the pins start with: the datasheet's VOH of at least 0.8 VDD at 40 mA, scaled by FUN_DRV), a pull-up or
pull-down through the datasheet's 45 kΩ. An output is GPIO_OUT's bit or an output signal the GPIO matrix routes to the
pin that the simulator has as a level: the LEDC channels' (analogWrite's PWM switches the net high and low), UART0's
and UART1's TX (UART0's also on D6 through its IO MUX function), and I2C0's SCL and SDA, which the Arduino core makes
open drain, so a part's pull-ups hold the lines high. The UARTs receive from their RX pins, and I2C0 reads the
acknowledge and the bits a part sends on SDA, so Serial1 to another board and an I2C part such as a BME280 work.
While the pin is not an output, the net reaches it through the datasheet's thresholds (low at or below 0.825 V, high
at or above 2.475 V) and reaches the ADC as a voltage. The pads start as a XIAO's did at the start of an Arduino
sketch (tools/measurements/c3_pads): GPIO9, 20, and 21 (D9, D7, and D6) pulled up, the other header pins with no pull,
and a pin with no pull and nothing driving it reads low. The Serial Monitor shows what the board sends over its USB
port (Arduino's Serial, and the ROM's and bootloader's messages) and sends to it; Run > Press Reset presses RESET.
The board runs a round of its chip at a time (64 instructions, or 3.2 µs while the core waits) in turns with the
design's other microcontrollers. See GAPS.md, B1, for what does not reach the pins yet.

The Arduino Nano ESP32 has 30 legs in two rows 0.6 in apart, as Arduino's pinout gives them from the USB end: D13, 3V3, B0,
A0 to A7, VBUS, B1, GND, and VIN down one side, and D12 to D2, GND, RST, D0, and D1 down the other. Program > Load program
gives it a program compiled for it, in the forms its window takes; it does not run CircuitPython. It needs the ESP32-S3 mask
ROM, which running the design downloads. Powered from USB, 3V3 is 3.3 V, VBUS 5 V, and VIN 4.7 V. Its pins drive and read
their nets as the Feathers' do, with what Arduino's schematic puts on them: 976 kΩ from D13 to ground, 976 kΩ and an LED
behind 499 Ω from 3V3 to B0 (red) and to B1 (green), so a button from B0 to GND lights the red LED, and 499 Ω in series with
TX (D1). RST has 5.1 kΩ to 3V3, and held low it holds the chip in reset. The drawing shows LED_BUILTIN and the RGB LED, and a
click on RESET presses it. The core fades the RGB LED for about 0.9 s before setup(); a second reset in that time asks for
Arduino's recovery program, which a sketch build does not contain, so the board does not start again until the design is run
again. It has Wi-Fi and Bluetooth as the Feathers do.

The Feather ESP32-S3 TFT and Reverse TFT have Adafruit's Feather headers seen from the display side, USB at the left:
the long one RST, 3V (twice, joined), GND, A0 to A5 (GPIO18, 17, 16, 15, 14, and 8), SCK, MOSI, MISO, RX, TX, and DB
(GPIO43, UART0's TX); the short one BAT, EN, USB, D13, D12, D11, D10, D9, D6, D5, SCL, and SDA. RX, TX, SCL, and SDA
are GPIO2, 1, 41, and 42 on the TFT and GPIO38, 39, 4, and 3 on the Reverse TFT. Program > Load program gives one a
CircuitPython file (`code.py`, copied to the CIRCUITPY drive with a `lib` folder beside it), which runs on
CircuitPython 10.3.2 for the board, or a program compiled for it in the forms its window takes. Running the design
downloads what is missing first: the ESP32-S3 mask ROM, and for the Reverse TFT its CircuitPython image (the TFT's
ships with the app). The board is powered from USB: 3V is 3.3 V and USB 5 V. Its pins drive and read their nets as the
XIAO's do, with the ESP32-S3 datasheet's 45 kΩ pulls and thresholds, and its pads start as a Feather ESP32-S3 TFT's
did at the start of an Arduino sketch (tools/measurements/s3_pads); a pin with no pull and nothing driving it reads
low. GPIO_OUT, the LEDC channels, the three UARTs' TX, and both I2C controllers' SCL and SDA drive the pins, and the
UARTs and I2C read them, so Serial1 to another board and an I2C part on SCL and SDA work; SPI and the RMT do not reach
the pins yet (GAPS.md, B1). The board's 10 kΩ
pull-ups on SCL and SDA hold those nets high while TFT_I2C_POWER is on, as CircuitPython and the Arduino core turn it
on. The drawing shows the TFT's screen, the NeoPixel, and the red LED; a click on Reset resets the chip, and the
buttons (BOOT on the TFT; D0, D1, and D2 on the Reverse TFT, D0 pulling GPIO0 low and D1 and D2 pulling their pins
to 3.3 V) are held while the mouse button is down, or, with Shift, until the next click. The Serial Monitor is the board's USB serial port.
A click on a touch pin (GPIO1 to GPIO14; on the TFT board TX, RX, A4, A5, D5, D6, and D9 to D12), or on any hole or pin on its
net, is a finger there until the mouse button is released, or with Shift until the next click, for `touchio` and `touchRead()`; the Nano ESP32's touch pins work
too. Nothing is on
the STEMMA QT connector.

**File > Examples > Feather: six Adafruit I2C boards on STEMMA QT cables, in CircuitPython** opens a Feather with a BME280, LSM6DSOX,
VL53L1X, PMSA003I, LTR-390UV, and DRV2605L chained to it. Its program goes to `uBoardSim examples/feather-i2c-sensors/code.py` in
your documents, with Adafruit's libraries in the `lib` folder beside it, as on a CIRCUITPY drive. **Edit program**, in the Feather's properties
and the Program menu, opens it in VS Code, or in the computer's text editor without VS Code (`ProgramEditor`); any other editor works too. Files that are there already are left as they are.

Saving a Feather's CircuitPython program while the design runs copies it to the board, which starts it anew, as saving to a real
CIRCUITPY drive does. (Changed libraries need Run.)

These boards and the Feathers have STEMMA QT sockets. Drag from one board's socket to another's for a cable, which joins their GND,
power, SDA, and SCL; each socket takes one cable. The header pins work too, on the breadboard. (The Feather's socket is always
powered here; on the board, TFT_I2C_POWER switches it.)

A Feather, a XIAO ESP32C3, or a Nano ESP32 on the breadboard has Wi-Fi. The design's boards share one room: a router that leads to this computer's
network and the internet, and any access point a board starts. The board's properties hold the design's network name and
password: with a name set, a board that asks for another does not find it, and a wrong password is refused, as on a real
network; without one, any name and password work. Boards that joined the same name reach one another (192.168.50.2, .3,
and so on), broadcasts included; boards under different names do not. A board can join an access point another board
starts, and loses it when that stops. CircuitPython takes the name and password from its code or from a `settings.toml` beside
`code.py`, which is copied to the CIRCUITPY drive; a compiled program needs its .elf file beside it. The Messages show
when each board joins and its address, and where the servers it runs are on this computer.

The Feathers, XIAOs, and Nano ESP32s in a design have Bluetooth LE too, among themselves: a board advertises, scans, connects as a client or a
server, reads, writes, notifies, and pairs with another, with Arduino's BLE library or CircuitPython's `_bleio` (on which
`adafruit_ble` is built). A compiled program needs its .elf file beside it, as for Wi-Fi. Two things a real
board does as well: a program with Arduino-ESP32 3.3.12's library cannot connect to a
CircuitPython board, which asks for longer packets at once, and the library takes that for a failure (a real Feather and an
ESP32-C6 did the same, 12 times of 12; `tools/measurements/ble_hci/measured_early_mtu.txt`); and CircuitPython as a client asks for
up to 300 ms between exchanges, so finding a server's services takes some seconds. While CircuitPython scans or waits on a
connection it keeps its processor busy, and the design runs at a fraction of real time.

Phones nearby reach a board's Bluetooth in one of two ways, chosen under **Bluetooth phones** in the board's properties
before the design runs; the Messages say what phones can find. The choice is not saved.

**This computer's Bluetooth** offers the services of the first board that advertises, one board at a time. An app should look for the board's service, not its name: Windows shows phones the computer's name, and a
Mac sends the board's only if it is short (8 letters beside one 128-bit service). Neither sends the program's own
advertising data, so beacons do not work, and each keeps some services for itself (Windows: Device Information; macOS: that,
Battery, Current Time, and HID), which the Messages name. The computer connects to the board once at the start to learn its
services, so the program sees one short connection; a program that does not advertise again after it is started again.
Pairing is between the phone and the computer, and between the computer and the board without a passkey. On a Mac, macOS asks once
whether uBoardSim may use Bluetooth. This was tried on a Mac with a real Feather in a phone's place, with Arduino and
CircuitPython, and on a Windows 11 PC with a phone and a CircuitPython program: finding the service, reading, notifications,
writing, leaving, and advertising again. Some computers' Bluetooth cannot offer services at all, which the
Messages say; `tools/windows_bluetooth_check` is a small program that finds out. The browser version has no Bluetooth.

**Radio board** (Bluetooth radio board): an ESP32-S3 or ESP32-C3 board on USB, such as another Feather, is the radio of the
first board in the design whose program has Bluetooth. Phones see just what the program sends: its name, whole, its advertising
data, its services, and its pairing, under the radio board's address. Load the sketch in `tools/bluetooth_radio` on the board
once with the Arduino IDE (esp32 platform, **USB CDC On Boot** enabled), and choose its port. The radio keeps real time, so a
design that runs slower than real time answers late; the other boards in the design do not hear the one with the radio. A real
Feather and a real XIAO ESP32C3 were the radio and an ESP32-C6 the phone when this was tried, with an Arduino sketch.

The properties also list the boards' TCP ports to offer on this computer (80 unless changed): a server on one
is at localhost under the same port, or one from 8000 more when that is taken (http://localhost:8080). Checking "Let
other devices connect" offers them to this computer's network too, so an app on a phone reaches the board; the
Messages give the address, which is this computer's, not the board's 192.168.50.2. Anyone on that network can then
connect, so the box starts unchecked in every session and is not saved with the design, and the computer's firewall may
ask first. The network has to let its devices reach one another. The Feather window has the same choice beside its
Ports. UDP ports are not offered, and the browser version offers none.

**Microcontroller chips.** The ATmega328P (under Microcontrollers in the parts list) is the Uno's chip on its own,
in the 28-pin DIP, for a circuit built around it: it sits across the breadboard's center gap, and its pins have the
datasheet's names (PD0 to PD7, PB0 to PB5, PC0 to PC5, RESET, VCC, AVCC, AREF, the two GND pins, XTAL1, and XTAL2).
It runs from the supply wired to VCC (1.8 to 5.5 V, with GND at 0 V), not from a board; without it, the chip does
nothing and the Messages say so. Its properties are its low, high, and extended fuse bytes and the frequency of its
crystal or external clock. The low fuse chooses the clock (CKSEL3:0, SUT1:0, CKDIV8): a crystal or ceramic resonator
on XTAL1 and XTAL2 or a low-frequency crystal (at the frequency given), an external clock on XTAL1, or the internal
8 MHz or 128 kHz oscillator, divided by 8 with CKDIV8 programmed (CLKPR starts at 0011), with the start-up times
the datasheet gives for each (19 CK plus 0, 4.1, or 65 ms after a reset; 6 CK to 16K CK after power-down). A design
without fuse settings keeps its Clock setting's meaning: 16 MHz is a crystal (low fuse 0xFF, as Arduino's boot loader
sets), 8 MHz the internal oscillator (0xE2), and 1 MHz the same with CKDIV8 (0x62, as the chip comes from the
factory). The crystal itself is not simulated, only its frequency. With the internal oscillator, XTAL1 and XTAL2 are
PB6 and PB7 (D20 and D21, as MiniCore numbers them), and with an external clock XTAL2 is PB7; otherwise they are the
oscillator's, and read 0. RESET has the chip's internal pull-up; held low, it holds the chip in reset, and the
program starts 65 ms after it is released (with the default fuses). With RSTDISBL programmed (high fuse bit 7), pin 1
is PC6, a port pin, and external reset does not work; otherwise PINC6 reads 0, and DDC6 and
PORTC6 store what is written without effect on the pin, as an ATmega328P measured. WDTON programmed
(high fuse bit 4) keeps the watchdog on. A reserved CKSEL or SUT setting holds the chip in reset, since what the chip
does is undefined. With CKOUT programmed, PB0 is CLKO, which outputs the system clock (after CLKPR) from reset on:
its edges, two in every CPU cycle, are finer than the simulator's step of one CPU cycle, so the net carries the
square wave's average (half the supply, which a digital input reads as neither level) and a logic analyzer on it
draws the edges from the clock's frequency. CLKO runs in idle and ADC noise reduction and stops in the other
sleep modes, as an ATmega328P on its internal oscillator measured (`tools/measurements/v3_clko`). Each chip
and board gets its own program: select it, then Program > Load (Run asks for any without one). A design can hold
several microcontrollers, boards and chips. The one furthest behind in the design's time always runs next, for the
cycles of its own clock, until it passes the next one (by at most one instruction), a part's timer, or a capacitor
step; a pin's change reaches the others through the circuit at once, so each sees another's change within one of its
own instructions. An ESP32 board, which runs its chip in rounds of up to 64 instructions, takes each change at the
time it happened, for the peripherals that time or count edges. So one can be another's I2C slave:
its TWI answers, through the wires and the pull-up resistors on SDA (PC4) and SCL (PC5), the master's address and
bytes, and holds SCL low while its program handles each one. The Serial Monitor, the screen, and the toolbar's Reset
belong to the first board (or the first chip, with no board).

The ATmega168PA, ATmega88PA, and ATmega48PA (also under Microcontrollers) are the ATmega328P with less memory: 16, 8,
and 4 KB of flash, 1 KB, 1 KB, and 512 bytes of SRAM, and 512, 512, and 256 bytes of EEPROM, with the same pins, pin
names, clocks, and peripherals. Their differences from the ATmega328P are simulated: BODLEVEL is in the high fuse and
BOOTSZ and BOOTRST in the extended fuse; the boot loader section is 128 to 1024 words (none on the ATmega48PA, so no
IVSEL); the ATmega88PA's and ATmega48PA's interrupt vectors are one word each; and the pages are 64 words on the
ATmega168PA and 32 on the ATmega88PA. The ATmega48PA has no boot loader section: with SELFPRGEN (extended fuse bit 0)
programmed, SPM runs from anywhere in the flash and halts the CPU for each page erase or write, and BLBSET only reads the fuses and lock bits with LPM. The original ATmega48 (without the PA suffix) is offered too: it is the ATmega48PA with
the signature 0x1E 0x92 0x05 and without BODS and BODSE, so the brown-out detector stays on in sleep.

The ATtiny85, ATtiny45, and ATtiny25 (also under Microcontrollers) are the 8-pin DIP chips that differ only in their
memory sizes (8, 4, and 2 KB of flash; 512, 256, and 128 bytes of SRAM and of EEPROM). Pin 1 is RESET, pin 4 GND,
pin 8 VCC, and pins 2, 3, 5, 6, and 7 are PB3, PB4, PB0, PB1, and PB2. A program's pins 0 to 4 are PB0 to PB4, as the
Arduino cores for these chips number them; the analog inputs A1 to A3 are ADC1 (PB2), ADC2 (PB4), and ADC3 (PB3), and
A0 is ADC0 on RESET. With the RSTDISBL fuse unprogrammed (the default), PB5 is RESET: DDB5, PORTB5, and PINB5 read 0,
but the ADC reads the voltage on RESET. With RSTDISBL programmed (high fuse bit 7), PB5 is a port pin, the program's
pin 5, and RESET no longer resets the chip. The fuse properties (low, high, and extended) and the crystal or external clock's frequency set the clock.
The low fuse chooses the clock (CKSEL3:0, SUT1:0, CKDIV8): the internal 8 MHz oscillator (0xE2, the default; 0x62, the
1 MHz a new chip runs at, with CKDIV8 programmed), the 16 MHz PLL clock (0xF1), the 128 kHz oscillator, a crystal or a
low-frequency crystal on XTAL1 (PB3) and XTAL2 (PB4), an external clock on CLKI (PB3), or the ATtiny15 compatibility
mode (a 1.6 MHz system clock with the prescaler disabled, and Timer/Counter1's PLL always on at 25.6 MHz). SUT1:0 set
the reset time-out (14 CK and 0, 4, or 64 ms) and the wake-up from power-down. With the PLL as system clock, PLLE reads
1 and LSM cannot be set. CKOUT outputs the clock on PB4, except during reset and with a crystal, which uses PB4. A
design without fuse settings takes the low fuse from its clock: 8 MHz, 1 MHz, 16 MHz (the PLL), or a crystal at any
other frequency. Simulated: port B with INT0 (PB2) and the pin change interrupt, Timer/Counter0 (PWM on PB0 and
PB1), Timer/Counter1 (the prescaler of 1 to 16384, CTC with OCR1C, PWM on OC1A (PB1) and OC1B (PB4) with their
complements on PB0 and PB3, the buffered compare registers, and the 64 MHz PLL clock with PCKE), the ADC (the 1.1 V and
2.56 V references, the differential inputs with gains of 1 and 20, unipolar or bipolar, and the temperature sensor),
the analog comparator, the EEPROM, the watchdog, the sleep modes, PRR, CLKPR, and the USI (DI/SDA on PB0, DO on PB1,
USCK/SCL on PB2; see below). Timer/Counter1's dead time generator (DTPS1, DT1A, DT1B) delays the rising edges of its PWM outputs, and its
synchronization delays at CK are as an ATtiny85 measured: a TCNT1 write reaches the counter four cycles later (two
with the PLL clock, unmeasured), a start counts first five cycles after the TCCR1 write, and OCF1A and OCF1B are set
at the timer clock after the match. Self-programming: with SELFPRGEN (extended fuse bit 0) programmed, SPM runs from
anywhere in the flash on 32-word pages (16 on the ATtiny25), a page erase or write halts the CPU for 4.5 ms (the
datasheet's maximum), CTPB
erases the page buffer, and RFLB and RSIG read the fuses, lock bits, and signature row with LPM (byte 3 of the row is
the second calibration byte); as measured on the ATtiny85, SPM with RFLB writes the lock bits from R0 while the CPU
runs on, and LPM then reads LB2 as programmed with LB1; there is no SPM ready interrupt. DWDR (I/O 0x22) reads 0xFF and ignores writes, as measured on the ATtiny85.

The ATtiny84, ATtiny44, and ATtiny24 (also under Microcontrollers; the A versions have the same registers) are the
14-pin DIP chips with 8, 4, and 2 KB of flash and 512, 256, and 128 bytes of SRAM and of EEPROM. Pin 1 is VCC, pin 14
GND, and pin 4 RESET (PB3); pins 2, 3, and 5 are PB0, PB1, and PB2, and pins 13 down to 6 are PA0 to PA7. A program's
pins follow the clockwise pin mapping of ATTinyCore, its default: 0 to 7 are PA0 to PA7, and 8, 9, and 10 are PB2,
PB1, and PB0; A0 to A7 are ADC0 to ADC7 (PA0 to PA7). With RSTDISBL programmed (high fuse bit 7), PB3 is a port pin,
the program's pin 11, and RESET no longer resets the chip; unprogrammed, DDB3, PORTB3, and PINB3 read 0. The fuse
properties and the crystal or external clock's
frequency set the clock, as on the ATtiny85: the internal 8 MHz oscillator (0xE2, the default; 0x62 with CKDIV8),
the 128 kHz oscillator, a crystal or a low-frequency crystal on XTAL1 (PB0) and XTAL2 (PB1), or an external clock on
CLKI (PB0), with the start-up times SUT1:0 select. CKOUT outputs the clock on PB2, except during reset. A design
without fuse settings takes the low fuse from its clock: 8 MHz, 1 MHz, or a crystal at any other frequency. Simulated: ports A and B
with INT0 (PB2) and both pin change interrupts, Timer/Counter0 (PWM on PB2 and PA7), Timer/Counter1 (16-bit, the
ATmega328P's modes, PWM on PA6 and PA5, input capture from PA7 or the analog comparator), the ADC (the 1.1 V
reference, the 0 V and 1.1 V inputs, the temperature sensor, and the differential pairs with gains of 1 and 20,
reversed with MUX5, unipolar or bipolar; ADLAR is in ADCSRB), the analog comparator (AIN0 on PA1, AIN1 on PA2), the
EEPROM, the watchdog, the sleep modes (standby included), PRR, CLKPR, and the USI (DI/SDA on PA6, DO on PA5, USCK/SCL
on PA4). Self-programming works as on the ATtiny85, with 32-word pages (16 on the ATtiny24); byte 3 of the signature
row is reserved and reads 0xFF. DWDR (I/O 0x27) reads 0xFF and ignores writes, as measured on an ATtiny84A.

The ATtiny4313 and ATtiny2313A (also under Microcontrollers) are the 20-pin DIP chips with 4 and 2 KB of flash and 256
and 128 bytes of SRAM and of EEPROM. Pin 1 is RESET (PA2), pin 10 GND, and pin 20 VCC. A program's pins 0 to 16 follow
the DIP's pins 2 to 19, skipping GND: PD0 (RXD), PD1 (TXD), PA1, PA0, PD2 to PD6, and PB0 to PB7. With RSTDISBL
programmed (high fuse bit 0), PA2 is a port pin, the program's pin 17, and RESET no longer resets the chip;
unprogrammed, DDA2, PORTA2, and PINA2 read 0. The fuse properties and the crystal or external clock's frequency set the clock, as on the ATtiny85: the internal
oscillator at 8 MHz (0xE4, the default; 0x64 with CKDIV8) or 4 MHz (0xE2), the 128 kHz oscillator, a crystal on XTAL1
(PA0) and XTAL2 (PA1), or an external clock on CLKI (PA0), with the start-up times SUT1:0 select. CKOUT outputs the
clock on PD2, except during reset. A design without fuse settings takes the low fuse from its clock: 8, 4, or 1 MHz,
or a crystal at any other frequency. Simulated: ports A, B, and D with INT0 (PD2), INT1 (PD3), and the three pin change
interrupts, Timer/Counter0 (PWM on PB2 and PD5) and the 16-bit Timer/Counter1 (PWM on PB3 and PB4, input capture from
PD6 or the analog comparator), which share TIMSK and TIFR, the USART on PD0 and PD1, the analog comparator (AIN0 on
PB0, AIN1 on PB1), the EEPROM, the watchdog, the sleep modes (SM1 and SM0 are MCUCR bits 6 and 4), PRR, and CLKPR.
The USI has DI/SDA on PB5, DO on PB6, and USCK/SCL on PB7, and USIBR at I/O address 0x00. BODCR's BPDS and BPDSE
turn the brown-out detector off for a sleep, by the same timed sequence as the ATmega328P's BODS. There is no ADC.
DWDR, which the datasheet gives no address, is I/O 0x27 as on the ATtiny84: it reads 0xFF and ignores writes, as
measured on an ATtiny2313A.
Self-programming works as on the ATtiny85, with 16-word pages (32 on the ATtiny4313); byte 3 of the signature row is
the 4 MHz oscillator's calibration byte. As an ATtiny2313A measured (`tools/measurements/t2313_audit`): SPM with RFLB
writes the lock bits as on the ATtiny85; a page erase or write takes 4.271 ms; an EEPROM erase or write alone takes
1.772 ms and both 3.406 ms; OSCCAL follows that chip's measured curves for the 8 MHz and 4 MHz oscillators (its
calibration bytes, 0x61 and 0x64, are the simulated chip's), with bit 7 reading 0, and a reset loads the 8 MHz byte
whichever oscillator the fuses select; and on the ATtiny2313A, data addresses 0xE0 to 0xFF repeat SRAM from 0x60, and
0x100 and up repeat the first 256 bytes.

The USI of all three families (datasheet section "USI – Universal Serial Interface") shifts USIDR by a USICLK strobe,
a Timer/Counter0 compare match A, or either edge of USCK, and counts in its 4-bit counter the strobes, the compare
matches, both USCK edges, or the USITC strobes, as USICS1:0 and USICLK select; an overflow sets USIOIF and copies USIDR
to USIBR. DO takes USIDR bit 7 through the output latch, which with an external clock opens on the edge that does not
shift, in the same cycle, as an ATtiny85 measured in three-wire mode (a cycle after SCL in two-wire mode). In three-wire mode DO overrides PORTx; in two-wire mode SDA and SCL are open drain with
their pull-ups off, the start detector sets USISIF and holds SCL low from its next falling edge until USISIF is
cleared, mode 11 also holds SCL low after an overflow until USIOIF is cleared, a stop sets USIPF, and USIDC reads 1
while USIDR bit 7 differs from SDA. The start detector needs no clock, so a start wakes the chip from any sleep mode;
PRUSI stops the rest.

**Parts catalog.** The parts list groups the parts (boards, microcontrollers, breadboards, basic parts, diodes,
transistors, power, displays and input, sensors, LEDs and sound, relays, logic, linear ICs, 74LS TTL, 74HC CMOS,
CD4000 CMOS) and has a search box. The logic chips are those of the lab's 74LS and CD4000 drawers that have no analog
timing, and the shift registers of Wokwi's parts list, with each pin named as in its datasheet (~ marks an
active-low pin, as ~1CLR):

- 74LS: 00, 02, 04, 05 (open collector), 08, 10, 11, 14, 20, 30, 32, 47 (open collector), 73, 74, 75, 85, 86, 90, 112,
  125, 138, 139, 151, 157, 173, 174, 175, 240, 244, 245, 257, 273.
- CD4000: 4001, 4011, 4013, 4015, 4016, 4017, 4020, 4023, 4027, 4029, 4040, 4046, 4049, 4051, 4053, 4066, 4069, 4070, 4071, 4081,
  4093, 4511, 4543, 40106.
- 74HC: 595 (shift register with output latches), 165 (parallel-load shift register), and the NLSF595 (a 595 with
  open-drain outputs, pins named as in onsemi's datasheet).

The monostables (74LS122, 74LS123, 74LS221, CD4538B) are listed with them but are timed by their external resistor
and capacitor; they are described with the analog parts below.

A chip works only with its supply pin (VCC or VDD) on a supply and its ground pin (GND or VSS) on GND; a 74LS chip
also needs 4.75 to 5.25 V, and a 74HC chip 2 to 6 V. Each output follows its inputs after the chip's typical propagation delay (a CMOS chip's grows as its supply falls; the CD4029B's is its data sheet's at 5, 10, and 15 V), which decides races as on the breadboard (a pulse shorter than the delay does not pass); all the changes that follow from one happen at one moment of the simulated time. The pins'
electrical models:

| Family | Inputs | Outputs |
|:--|:--|:--|
| 74LS | Each input sources current, as 1.5 V behind 6 kΩ (about 0.25 mA into a grounded input; an open input sits near 1.5 V and reads high). Low at 0.8 V or less, high at 1.4 V or more (the typical switching point; the datasheet guarantees high only from 2.0 V); between, the input keeps its level. | High: 3.4 V behind 120 Ω. Low: 0 V behind 30 Ω. An open-collector output that is off is released. |
| 74HC | Low at 45 % of VCC or less, high at 55 % or more (a typical chip switches near half; the data sheets guarantee 30 % and 70 %); between, the input keeps its level. An open input keeps its last level. | VCC or 0 V behind 50 Ω. An open-drain output that is off is released. |
| CD4000 | Low at 45 % of VDD or less, high at 55 % or more (as for the 74HC); between, the input keeps its level. An open input keeps its last level. | VDD or 0 V behind 800 Ω. The CD4511B's high outputs are 0.58 V below VDD behind 34 Ω at 5 V and 25 Ω from 10 V. The CD4066B, CD4051B, and CD4053B switches are 470, 180, and 125 Ω when closed at 5, 10, and 15 V, and the CD4016B's 580, 250, and 200 Ω (TI's typical values). |

Schmitt-trigger inputs switch at their data sheets' typical thresholds: 1.6 V rising and 0.8 V falling for the 74LS14;
2.9 V and 1.9 V at 5 V for the CD40106B and CD4093B, or 3.3 V and 2.3 V with both of a CD4093B gate's inputs joined. The
CD4051B's and CD4053B's switches have the resistance for the voltage from VEE to VDD; VEE goes to VSS or a negative
supply, and a warning says when it is open. The CD4029B counts in decades from a preset of 10 to 15 as it would in binary
until it reaches 0 or 9; the datasheet's sequence for those states is not modeled. The CD4543B shows 6 with segment a
and 9 with segment d, as its datasheet does (the CD4511B shows them without); PH high complements its outputs. The
CD4046B phase-locked loop is described with the analog parts below.

**Potentiometers and pushbuttons.** A potentiometer (a trimmer with three legs in a row: the ends 1 and 3 and the
wiper W) splits its resistance at the wiper's position, set in its settings; while the design runs, the settings'
slider or the mouse wheel over the part turns it, and the project keeps the position. A pushbutton (a 6 mm tactile
switch that straddles the breadboard's center gap) has legs 1 and 2 joined inside, as are 3 and 4; while the design
runs, clicking it presses it until the mouse button is released, joining the pairs.

**Contact bounce.** Pushbuttons, keypads, slide and DIP switches, the joystick's press, and the rotary encoder have a checkbox in their settings, "Contacts bounce", which is off for a new part. With it on, a contact opens and closes a few times over 0.5 to 6 ms, most often less than 2 ms, before it stays, so a program must debounce it as on a real board. With it off, a contact changes once.

**Modules.** The switches, sensors, LEDs, relays, and logic parts of Wokwi's parts list sit on a row of header pins
(the DIP switch and the bar graph straddle the gap). Their settings show their pins' use; their controls (switches,
sliders, and buttons) change them while the design runs, and the project keeps a switch's or a slider's value. A click on a
part selects it while the design runs too, which shows its controls. While running, clicking a slide switch moves its lever, clicking one of the DIP switches flips it, clicking a PIR sensor or a
joystick holds motion or the stick's press until the mouse button is released, and clicking the left or right half of
a rotary encoder turns it one detent (its center presses it); the mouse wheel moves a sensor's or a slide
potentiometer's first slider.

| Part | Model |
|:--|:--|
| Slide switch, DIP switch | Contacts of 0.05 Ω closed and open otherwise. |
| Slide potentiometer, analog joystick | 10 kΩ tracks from VCC to GND, the slider or the axis at its position (the joystick's axes rest at 0.5). Pressing the stick joins SEL to GND, which needs a pull-up. |
| Photoresistor module | A 10 kΩ resistor from VCC to AO and the LDR from AO to GND, 50 kΩ at 10 lux with gamma 0.7. DO, pulled up through 10 kΩ, is low while AO is below the threshold. |
| NTC temperature module | A 10 kΩ resistor from VCC to OUT and a 10 kΩ thermistor (beta 3950) from OUT to GND. |
| Gas sensor (MQ-2) | The sensor from VCC to AOUT and a 10 kΩ load to GND, with Rs = 10 kΩ × 17.8 × ppm^−0.455 (a fit to the datasheet's LPG curve). DOUT is low while AOUT is above the threshold. The heater is not modeled. |
| PIR sensor (HC-SR501) | With 4.5 V or more on VCC, OUT is 3.3 V from motion until the delay after the last motion. |
| Rotary encoder (KY-040) | CLK and DT pulled up through 10 kΩ; a detent pulls them low and releases them in turn, 2 ms apart, CLK first clockwise. SW joins GND while pressed. |
| RGB LED, LED bar graph | LEDs of 2.0 V (red) and 3.2 V (green and blue), common cathode or anode; the bar graph's segments are the LED part's colors and voltages. |
| Buzzer | 10 kΩ across its pins; the canvas shows the frequency of the voltage across it while it sounds. |
| Relay module | With 4 V or more on VCC, IN above 2.5 V (or below it, active low) joins COM to NO; otherwise COM joins NC. |
| DPDT relay | A 178 Ω coil that pulls in at 3.75 V across it and drops out below 0.5 V. |
| Clock generator | 0 V and 5 V behind 10 Ω, starting high, at the frequency set. |
| Logic gates, multiplexer, D flip-flops | Ideal parts with no supply pins: an input reads low at 1.5 V or less and high at 3.5 V or more (an open input reads low), and an output is 0 V or 5 V behind 10 Ω. |
| Text label | Text on the breadboard that connects to nothing. |

**I2C modules.** Character LCDs (16x2 and 20x4, on their parallel pins or behind a PCF8574 I2C backpack), OLEDs
(SSD1306 128x64 and SH1107 128x128), sensors (MPU-6050, BMP180, BME280, LSM6DSOX, VL53L1X, PMSA003I, LTR-390UV),
a DS1307 real-time clock, and a DRV2605L haptic motor driver work on a circuit's SDA and SCL wires: a microcontroller's I2C controller (an Uno's or a bare ATmega328P's TWI)
talks to them bit by bit. Each module watches its two lines: a START or STOP is SDA changing while SCL is high, it
reads each bit as SCL rises, and it drives SDA (open drain) only while SCL is low, for its acknowledges and the bits
of a byte read from it. A line reads low at 1.0 V or less and high at 2.3 V or more, so 3.3 V and 5 V buses both work.
Like most such modules, each has 10 kΩ pull-ups from SDA and SCL to its supply pin, draws 5 mA from its supply (a
1 kΩ load), and answers only with 1.8 V or more on its supply. A sensor's readings are controls in its properties,
and the I2C address of the LCD backpack and the OLEDs is a setting.

| Part | Model |
|:--|:--|
| HD44780 LCD (16x2, 20x4) | 8-bit and 4-bit buses, initialization by instruction, clear, home, entry mode, display, cursor and blink, cursor and display shift, function set, eight user characters, and the A00 character set. The busy flag, address counter, and data can be read back, in parallel and through the I2C backpack. Instructions take the data sheet's times (37 µs; clear and home 1.52 ms; the reset at power-on 10 ms), and what is sent meanwhile is lost. The parallel LCD takes RS, RW, and D0 to D7 on E's falling edge, with 2.7 V or more on VDD, and its weak pull-ups make an open RW high; a warning says when the contrast pin (V0) is not connected, but its voltage does not change the picture. |
| LCD I2C backpack (PCF8574, 0x27) | P0 RS, P1 RW, P2 E, P3 backlight, P4 to P7 D4 to D7, as LiquidCrystal_I2C expects. |
| SSD1306 OLED (0x3C) | Commands and display data, page, horizontal, and vertical addressing, start line, segment remap, COM scan direction, contrast, inverse, display on and off; upright with segment remap and reversed COM scan, as Adafruit_SSD1306 and U8g2 set them. Display offset, the multiplex ratio, and continuous scrolling (sideways, and sideways with up) work too, a scroll step every 2 to 256 frames. |
| SH1107 OLED (0x3C) | 16 pages of 128 columns in page or vertical addressing; upright without segment remap or COM reversal; display offset and multiplex ratio. |
| MPU-6050 (0x68, 0x69 with AD0 high) | WHO_AM_I, sleep after power-up, device reset, the ranges, the sample rate, the measurement registers, cycle mode, axes in standby, the low-pass and high-pass filters, the self-tests with their factory trim, the 1024-byte FIFO, and INT (pulsed or latched, active high or low, push-pull or open drain) for data ready, FIFO overflow, free fall, motion, and zero motion. |
| BMP180 (0x77) | The datasheet's example calibration; temperature and pressure measurements whose raw values the datasheet's calculation turns into the readings set. |
| BME280 (0x77), VL53L1X (0x29) | The Feather sensors' models. The BME280 takes its typical time for each measurement, has 16 to 20 bits by its oversampling, and follows a change through its IIR filter when a program turns it on, and the VL53L1X its timing budget and then its period between measurements, as measured on real ones (tools/measurements/feather_i2c_boards). |
| LSM6DSOX (0x6A, 0x6B with DO high) | Samples at the output data rates after each sensor's turn-on time, the full scales, filters, user offsets, self-tests, and timestamp; the FIFO with its six modes, tags, and compression; and free fall, wake-up, inactivity, 6D, tap and double tap, the step counter, significant motion, and tilt, in their registers and on INT1 and INT2. While the design runs, a button taps the board and a slider sets the steps a minute. |
| PMSA003I air quality sensor (0x12) | Adafruit's breakout (STEMMA QT): each read returns the sensor's 32-byte frame from its start ("BM", length 28, the PM1.0, PM2.5, and PM10 concentrations as standard particles and in the environment, both the values set, the six particle counts per 0.1 L, and the checksum), as Adafruit's PM25 libraries read it. It first answers 0.95 s after power-up. With "Simulate failed messages" checked (it is not at first), about 1 read in 28 fails as a real sensor's does: cut short, so its checksum is wrong, or not answered. Its values change every 1.02 s, as a real one's. The sensor's own correction between standard and environment values and its fan are not modeled. |
| LTR-390UV light and UV sensor (0x53) | Adafruit's breakout (STEMMA QT): PART_ID 0xB2, enable, light or UV mode, gain (1x to 18x), resolution (13 to 20 bits) with its conversion time and the measurement rate, data ready and power-on status cleared by reading MAIN_STATUS, and the 20-bit results, whose counts Adafruit's drivers convert back to the lux and UV index set. As measured, any write to MAIN_CTRL starts the conversion over, and a result not yet read stays ready through a change of mode, so a driver's first light reading after power-up can be 0. A result outside the thresholds sets the status's interrupt bit until the status is read, and pulls INT low if the program enabled it (INT_CFG's source, INT_PST's persistence; 10 kΩ holds INT at 3.3 V). |
| DS1307 (0x68) | The time registers in 24-hour or 12-hour mode, the clock-halt bit, 56 bytes of RAM, and the open-drain SQW/OUT pin (1 Hz, 4.096, 8.192, or 32.768 kHz, or a level), which needs a pull-up. The clock starts at the computer's time and runs with the simulation. |
| DRV2605L haptic motor driver (0x5A) | Adafruit's breakout (product 2305, STEMMA QT) with an ERM coin vibration motor on OUT+ and OUT-, from TI's datasheet (SLOS854): the register map and reset values (STATUS 0xE0, DEVICE_ID 7; MODE 0x40, standby), DEV_RESET, STANDBY, the internal trigger (GO), the external edge and level triggers on IN (IN/TRIG), the analog or PWM input followed from IN's voltage, real-time playback from RTP_INPUT (signed or unsigned), and diagnostics and auto-calibration that pass after the times measured with an ERM. GO plays the waveform sequencer (registers 0x04 to 0x0B: effects from the selected ROM library and waits of 10 ms steps) and clears itself at the end. Each ROM effect is its strength from the datasheet's effects list for the time that a real breakout takes in that library (`tools/measurements/feather_i2c_boards`): a strong click 68 ms in library 1, and the 1000 ms alert 979 ms. N_ERM_LRA selects ERM or LRA. OUT+ is driven at the drive level times VIN, so a meter across the motor or the logic analyzer shows the drive; the drawing shakes the motor and rings it while driven. In standby the outputs are pulled to GND through 15 kΩ. |

**SPI modules.** LED matrices with MAX7219 drivers, a Nokia 5110 LCD (PCD8544), 2.8 in ILI9341 TFTs (one with an FT6206
capacitive touch controller on I2C), a 2.9 in e-paper module, a microSD card module, and an MFRC522 RFID reader. They
are on their wires, on any pins of any microcontroller, whether its SPI peripheral or a program that clocks the bits out
itself (shiftOut, software SPI) drives them. They take a bit from MOSI at each rising edge of the clock while chip
select is low, most significant bit first, and change MISO, at 3.3 V, at each falling edge: SPI modes 0 and 3. In mode 1
every bit arrives one late, so a sketch with that mistake fails. The e-paper module has no MISO: its answers come on
DIN. Inputs read low at 1.0 V or less and high at 2.3 V or more. While running, holding the mouse button on the touch
TFT's screen touches it, and clicking the RFID reader holds its card at it or takes it away.

| Part | Model |
|:--|:--|
| MAX7219 LED matrix (chain of 1 to 8) | 16-bit words shift through the chain on CLK's rising edge and latch on CS (LOAD) rising; matrix 0 is at DIN. The digit, shutdown, scan limit, intensity, and display test registers; digit n lights row n - 1, bit 7 at the left. |
| Nokia 5110 (PCD8544) | Commands and display data by DC with CE low; function set, display control, X and Y addresses, horizontal and vertical addressing; RST resets it. The backlight lights with BL at 2 V or more. |
| ILI9341 TFT | The ST7789 model's commands and frame memory, as a 240x320 panel in BGR order, upright at Adafruit_ILI9341's rotation 0. It answers reads of its identification and status (one bit late, after the data sheet's dummy clock), power mode, MADCTL, pixel format, image format, signal mode, self-diagnosis, brightness settings, ID1 to ID3, ID4 (0x9341), and pixels. It scrolls vertically between fixed areas (0x33 and 0x37), as the ST7789 modules do, and has partial mode (0x12 and 0x30, white outside the area) and idle mode (0x39, 8 colors). |
| E-paper 2.9 in (Waveshare V2, SSD1680) | A 296x128 black and white panel. The controller has both RAMs, windows and address counters in every entry mode, pattern fills, border, gate settings, temperature register, deep sleep, and the update sequence of 0x22 and 0x20, with BUSY high until it is done. Updates play the waveform that the program loads, or the one in the chip, frame by frame on the glass, so a full update (about 2 s) flashes, a fast one takes 1 s, a partial one 0.64 s, and four grays 2.3 s, plus about 0.1 s to power the panel up. A partial update over the wrong old picture leaves remains, as on a real panel. The picture stays with the power off, and into the next run. RST also switches the panel's supply, as on the module, so a long reset takes its power. Commands sent while BUSY is high are lost. |
| FT6206 touch (0x38) | Vendor and chip IDs, and one touch point, in coordinates that run from the screen's opposite corner (Adafruit's examples map them back). |
| microSD card | A 16 MB card, blank and formatted FAT16 at each run, answering the SD library's commands in SPI mode; CD is joined to GND. |
| MFRC522 RFID | Every command, the FIFO with its water level, the error, status, and interrupt bits, the timer, IRQ (open drain until a program makes it push-pull), CRC_A added and checked by the chip, soft power-down, and the self-test. Frames take their bits' time at 106 kBd. A MIFARE Classic 1K card with a 4 or 7-byte UID answers REQA, WUPA, anticollision, SELECT, and HLTA, and after authentication with key A or B its 64 blocks read, write, increment, decrement, restore, and transfer as each sector's access bits allow. The card starts each run blank, with the keys FF FF FF FF FF FF. |

**Timed-protocol parts.** These parts measure the pulses a program makes, and make theirs, with the design's time;
their own pulses come from timers that stop a running microcontroller when they are due. While a microcontroller runs,
its clock is the design's time, to the cycle, with one microcontroller in the design or several. Inputs read low at 1.0 V or less and high at 2.3 V or more.

| Part | Model |
|:--|:--|
| HC-SR04 ultrasonic sensor | A TRIG pulse of 10 µs or more starts a measurement; about 0.5 ms after it ends, ECHO is high 58.3 µs a centimeter (343 m/s, there and back), or 38 ms past 400 cm. Needs 4.5 V. |
| DHT22 | After the host holds SDA low 0.8 ms or more: 80 µs low, 80 µs high, 40 bits (50 µs low, then 26 µs or 70 µs high) of humidity and temperature in tenths and a checksum. 10 kΩ pull-up on the module. |
| DS18B20 | 1-Wire reset and presence, write and read slots (sampled and held 30 µs into the slot), Read, Match, Skip, and Search ROM, Alarm Search (answered when the last conversion was at or beyond TH or TL), Convert T (750 ms at 12 bits, 93.75 ms at 9; read slots read 0 until it is done, and the temperature reads 85 °C before the first), Write, Read, Copy, and Recall Scratchpad, Read Power Supply, with Dallas CRC-8; its serial number comes from its name. DQ needs a 4.7 kΩ pull-up. With VDD at GND it runs from DQ, which then needs a strong pull-up while it converts or copies; without one the sensor starts again and reads 85 °C. |
| WS2812 LEDs (single, ring, matrix) | 24 bits each (green, red, blue) from DIN at 800 kHz (a high pulse over 0.6 µs is a 1), the rest passed to DOUT; a low of 50 µs shows the colors. Needs 3.5 V. |
| TM1637 4-digit display | START, STOP, bytes least significant bit first with an acknowledge; the data, address, and display control commands; segments A to G in bits 0 to 6, the colon in bit 7 of the second digit; a key scan that finds no key. 10 kΩ pull-ups on the module. |
| HX711 load cell amplifier | DT low when ready; 24 bits on SCK's rising edges, most significant first, and 1 to 3 more pulses for the next gain; 10 readings a second, the first 400 ms after power-up or a change of channel or gain; SCK high for 60 µs powers it down. The reading is 100 counts a gram at gain 128 on channel A; channel B reads 0. |
| Infrared receiver and remote | The remote's 20 buttons send NEC frames (address 0x00) to every receiver: a 9 ms burst, 4.5 ms of space, 32 bits, and a final burst, on DAT (low during a burst). Commands: POWER 162, MENU 226, TEST 34, + 2, BACK 194, PREV 224, PLAY 168, NEXT 144, 0 104, - 152, C 176, 1 48, 2 24, 3 122, 4 16, 5 56, 6 90, 7 66, 8 74, 9 82. No repeat codes. |
| Servo | Each PWM pulse from 400 µs to 2600 µs sets the horn: 544 µs for 0° to 2400 µs for 180°. It turns 60° in 0.1 s. Needs 4 V. |
| A4988 driver and stepper motor | The driver steps on STEP's rising edges by the microstep MS1 to MS3 choose, forward with DIR high, and drives each coil with VMOT times the cosine or sine of the electrical angle; it needs 3 V on VDD and 8 V on VMOT. The motor's shaft follows its two 20 Ω coils' field, 1.8° a full step. |

**Packaged parts.** A design can become a part that others place, study, and build on: an I2C board of your own, say,
with its microcontroller's firmware. File > Make this design a part gives the open design a title, an author, a
version, and a description, and a list of pins, in order along the part's header, each standing for a pin of the
design written as part.pin (u1.PC4, bb.j17). Files can come with the part (its source, a sketch, notes) for others to
learn from; each can be saved as a copy wherever the part is. Parts of the design checked for the front panel (a
keypad, a screen, buttons, switches, LEDs, digits) show on the placed part as they are arranged in the design, and
work while the design runs: keys, buttons, and switches take clicks, the wheel turns knobs, and screens and LEDs show;
the rest stay inside. File > Add this part to My parts puts it in the parts
list's My parts group, with the programs loaded for its microcontrollers; Save As keeps it as a .ubpart file to share,
and File > Import a part file adds one to My parts. A placed part is a purple board with its title above its header
pins. A design that places one keeps a copy of the part's design, so it opens on another computer; the placed part's
properties open that design in a window of its own, and offer the version in My parts when it differs. When the
design runs, each placed part is replaced by the parts inside it, under ids that start with the part's id and a slash
(part1/u1), each of its pins wired to the pin it stands for; a part may place other parts. My parts is kept in the
user's application data folder (uBoardSim/parts), or the folder the UBOARDSIM_PARTS environment variable names.

**Analog parts.** Capacitors (ceramic and electrolytic, with their capacitance set in the part's settings) charge
and discharge: while any capacitor can, the design runs in time steps of 10 µs, and each capacitor is stepped by the
backward Euler method. A capacitor between two supply nets (a decoupling capacitor) costs nothing. A part of the
circuit that has stopped changing is not stepped until something on it changes; its capacitors then start from the
voltage they held. Op-amps, transistors, and diodes are piecewise models: the solver moves each to the region its
voltages call for and solves again, up to 30 times; when they still disagree (parts that switch each other back and
forth instantly, with no resistor or capacitor to slow them), it keeps its last try and Messages names the nets
whose voltages may be wrong. A design can run
without a board, powered by bench supplies (DC power supply, 0 to 30 V): a supply holds its + terminal its voltage above
its − terminal once either is on a supply or GND, and in a design with no other ground the first supply's − terminal
is ground. The linear ICs:

| Parts | Model |
|:--|:--|
| NE555, LMC555, NE556 | Three 5 kΩ resistors from VCC through CV set the comparators' references (2/3 and 1/3 of VCC). TRIG below the lower reference sets the flip-flop; THR above CV resets it unless TRIG is still low; RESET below 0.7 V resets it first, and RESET left open reads high. Set: the output is VCC less 1.37 V behind 2.5 Ω (NE555, NE556) or VCC behind 150 Ω at 5 V (LMC555), and DIS is open. Reset: the output is low (behind 5 Ω, or 37.5 Ω for the LMC555 at 5 V), and DIS is shorted to GND through 10 Ω. A comparator changes at the end of the time step in which its input crosses, so each edge can be up to 10 µs late. |
| LM311, LM393, LM339 | Open-collector outputs that sink to ground through 20 Ω while + is below −. No hysteresis, strobe, or offset. |
| UA741, TL081, MC1458, LM358, LF353, TL072, TL082, NE5532, LM324, TL074, TL084 | A gain of 100,000 on the difference of the inputs, behind 50 Ω, the output limited to the datasheet's typical swing (1.5 V from each rail; the LM358 and LM324 down to 20 mV above V−, and the NE5532 2 V from each rail). The inputs draw no current; offset, bandwidth, and slew rate are not modeled. |
| ULN2003A, ULN2803A | An input at least 2 V above E turns its output on: 0.9 V above E behind 20 Ω. Each output has its clamp diode to COM. |
| 7805, 7806, 7808, 7812, 7815, 7824, 78L05, 78L12, 7905, 7912, 7915 | With IN and GND on supply nets, OUT is held at the regulator's voltage, or 2 V short of the input when the input is too low (reported). The output supplies any current. |
| LM317T, LM317LZ, LM337T | With IN on a supply net, OUT holds the typical reference voltage from ADJ (1.25 V above it; 1.25 V below it for the LM337T), but no closer than 2 V to IN. The typical ADJ pin current (50 µA out of ADJ; 65 µA into ADJ for the LM337T) flows through the resistor from ADJ. Leads ADJ, OUT, IN (LM337T: ADJ, IN, OUT) left to right with the marking toward you, as TI and onsemi number them; ST's LM317LZ differs. The current limit is the typical 2.2 A up to 15 V from IN to OUT, falling to 0.4 A at 40 V (0.2 A for the LM317LZ). OUT always passes the typical minimum load current (3.5 mA; 1.5 mA for the LM317LZ and LM337T), so with a lighter load it drifts toward IN. Thermal shutdown is not modeled. |
| LM386 | From the datasheet's schematic: 50 kΩ from each input to GND, VOUT at half the supply with no input, and a gain of 2 × 15 kΩ over the resistance between the input stage's emitters, 150 Ω plus the 1.35 kΩ from GAIN1 to GAIN8 with whatever is connected across it: 20 with nothing there, 200 with the pins joined, and with a capacitor there 200 at frequencies where the capacitor's impedance is small. VOUT is limited to the rails; the datasheet gives the swing only as a graph. BYPASS and the bandwidth are not modeled. |
| MC1488 | Each unit inverts (units 2 to 4 are NANDs); its inputs switch at TTL levels (0.8 V and 1.9 V above GND). The output is 2 V inside each supply, the datasheet's typical level into 3 kΩ at ±9 V (±7 V), behind 20 Ω. The short-circuit current limit is not modeled, and an input left open reads low. |
| MC1489 | Each input has 5 kΩ to GND (the datasheet's 3 to 7 kΩ). The output goes low when the input rises past the typical 1.25 V turn-on threshold and high again when it falls past the typical 1.0 V turn-off threshold; it is the typical 4 V high and 0.2 V low. The response-control pins are not modeled. |
| MAX232 | The drivers invert, with TTL inputs (0.8 V and 2 V), and put out the typical ±7 V into 3 kΩ, behind 20 Ω. The receivers have 5 kΩ to GND, switch at the typical 1.7 V and 1.2 V thresholds, invert, and put out the datasheet's minimum 3.5 V high and maximum 0.4 V low. The charge pumps are not modeled: the drivers swing whether or not the capacitors are there, and VS+ and VS− are not driven. |
| 74LS122, 74LS123, 74LS221, CD4538B | A trigger empties the timing capacitor (between CEXT and REXT/CEXT, or CX and RX/CX) and lets it charge through the timing resistor from the supply; the pulse ends when the capacitor reaches the level that makes it last K × R × C, the datasheets' formula: K = 0.45 for the 74LS122 and 74LS123 (onsemi's nominal value for C of 1000 pF or more), ln 2 for the 74LS221, and 1 for the CD4538B. CLR low ends the pulse and holds Q low. The 74LS units trigger when A low and B high becomes true with CLR high (on the 74LS122, A1 and A2 not both high, and B1 and B2 both high), and the 74LS122 and 74LS123 also on CLR rising; the CD4538B triggers on +TR rising with −TR high or −TR falling with +TR low. The 74LS122, 74LS123, and CD4538B restart the pulse on a trigger during it; the 74LS221 does not. The 74LS122's RINT is its internal 10 kΩ to REXT/CEXT. The 74LS chips' CEXT is taken as ground (onsemi: an internal connection to ground on the 74LS122 and 74LS123); the CD4538B's CX pins must be wired to VSS. Inputs and outputs are those of the 74LS and CD4000 families above. The pulse width's change for small capacitors is not modeled. |
| CD4046B | The VCO runs at (VCOIN − VSS) / (VDD − VSS) / (R1 × C1), plus 1 / (R2 × C1) when R2 is in place, from the resistors from R1 and R2 to VSS and the capacitor between C1A and C1B as they are when the design starts. The datasheet gives the VCO only as graphs; this formula matches TI's application-note example (10 kHz at VCOIN = VDD / 2 with R1 = 100 kΩ and C1 = 500 pF), and the real part runs slower than it at high frequencies. VCOOUT's edges fall on the 10 µs time steps, so its frequency is right on average and each period is off by up to a step; INH high stops it low. Phase comparator I is SIGIN XOR COMPIN. Phase comparator II drives PC2OUT high after a rising edge on SIGIN and low after one on COMPIN, and releases it once both have come; PP is low while PC2OUT is driven. Inputs and outputs are those of the CD4000 family; SFOUT follows VCOIN 1.8 V below it into a resistor to VSS (10 kΩ or more) and is off while INH is high; the zener from ZENER to VSS holds 5.5 V at 50 µA. |
| LM3900 | Each amplifier, from the datasheet's typical values: the + input's current is mirrored out of the − input (mirror gain 1); the − input sits at its bias point through its 1 MΩ input resistance and draws the 30 nA input bias current; the output is 2,800 times the − input's fall below the bias point, behind the 8 kΩ output resistance, from halfway between the supplies when the currents balance, limited to 0.09 V above GND and 0.5 V below VCC. The inputs sit at 0.6 V, the + input behind 100 Ω; the datasheet does not give these two values. |
| LM336Z-2.5 | A 2.5 V reference diode, under Diodes: from + (cathode) to −, 2.490 V at 1 mA with 0.2 Ω (the datasheet's typical values) on either side of it; forward, 0.7 V plus 2.5 Ω. Leads ADJ, +, − as ST's datasheet draws them; ADJ on the wiper of a 10 kΩ potentiometer from + to − trims it by about 120 mV each way, or about 70 mV with a diode at each end. |

**DC motor.** A small brushed DC motor (Basic parts > DC motor), the Mabuchi RF-300FA-12350 "solar motor" that the
lab's H-bridge drives, on two flexible leads, + (red) and − (black). Electrically it is the winding's resistance and
inductance in series with a back EMF proportional to the speed, stepped through time by the backward Euler method as
the capacitors are; while it changes speed the design runs in 10 µs steps. Mechanically the torque, the torque
constant times the current, turns the rotor's inertia against viscous friction, Coulomb friction while it turns, and
static friction that a standing rotor must overcome; the speed is advanced implicitly, so a long step stays stable. So
it draws its stall current at the start, speeds up, slows as its back EMF rises, reverses with the polarity, and stops
quickly when an H-bridge joins its leads (braking). Current from + to − turns it clockwise seen from the shaft end.
The parameters come from Mabuchi's datasheet, at the nominal 3 V: no load, 3500 r/min at 0.022 A; stall, 2.51 mN·m at
0.39 A.

| Quantity | Value | From |
|:--|:--|:--|
| Winding resistance | 7.69 Ω | 3 V over the 0.39 A stall current |
| Torque and back-EMF constant | 7.72 mN·m/A (7.72 mV·s/rad) | The no-load back EMF, 3 V less 0.022 A × 7.69 Ω, over 3500 r/min |
| Friction at no load | 0.170 mN·m | The torque constant times the 0.022 A no-load current, half Coulomb and half viscous (2.3 × 10⁻⁷ N·m·s/rad) |
| Static friction | 0.170 mN·m | Taken equal to the no-load friction: it starts at about 0.17 V |
| Inductance | 1.5 mH | An estimate; the datasheet gives none |
| Inertia | 2.0 × 10⁻⁷ kg·m² | An estimate for the rotor and a tape flag; the datasheet gives none (a 26 ms mechanical time constant) |

The stall torque that follows, 7.72 mN·m/A × 0.39 A less the friction, is 2.8 mN·m, 13 % above the datasheet's 2.51
mN·m: the datasheet's torque and speed constants do not agree exactly, and the model keeps the no-load figures and
the stall current. The breadboard draws the motor from the side beyond its legs, with a tape flag on the shaft that
turns at a hundredth of the motor's speed, an arrow and CW or CCW for the direction, and the speed in RPM on the can;
the schematic draws a circle with M. Hovering over a lead shows the speed and current, and the meter reads the
current. Brush and commutation ripple, temperature, and any load on the shaft are not modeled (GAPS.md, P5).

**Diodes and transistors.** Diodes have two flexible leads, A and K (the band); transistors have three leads in a row,
E, B, and C, left to right with the flat face (or a metal can's tab) toward you, except the BC547C (C, B, E), the
TO-220 parts (B, C, E, the metal tab away from you), and the 2N7000 (S, G, D). Each is piecewise linear, fit to its
datasheet as below; the schematic draws them as boxes for now.

| Parts | Model |
|:--|:--|
| 1N4148 | 0.6 V plus 14 Ω forward: 0.67 V at 5 mA (within the 0.62 to 0.72 V of the 1N4448, the same die) and 0.74 V at 10 mA (the 1N4148's maximum is 1.0 V). |
| 1N4150 | 0.68 V plus 1.5 Ω: 0.70, 0.83, and 0.98 V at 10, 100, and 200 mA, within the datasheet's limits there. |
| 1N4001, 1N4004, 1N4007 | 0.7 V plus 0.23 Ω: 0.93 V at 1 A, the datasheet's typical value. |
| 1N5404, 1N5408 | 0.7 V plus 0.1 Ω: 1.0 V at 3 A, onsemi's maximum (other makers give 1.2 V). |
| 1N5817 (Schottky) | 0.306 V plus 0.144 Ω, through the datasheet's maximum 0.32 V at 0.1 A and 0.45 V at 1 A. |
| KBP02M (bridge) | Four diodes of 0.7 V plus 0.3 Ω each, 1.0 V at 1 A, the datasheet's maximum per diode. Leads +, AC1, AC2, − left to right. |
| 1N4733A, 1N4735A, 1N4742A, 1N751A (zeners) | In reverse, the zener voltage at the datasheet's test current (5.1 V at 49 mA, 6.2 V at 41 mA, 12 V at 21 mA, 5.1 V at 20 mA) with the maximum dynamic impedance there (7, 2, 9, and 17 Ω) on either side of it; forward, 0.7 V plus 2.5 Ω (1.2 V at 200 mA, the 1N47xxA maximum) or, for the 1N751A, 0.7 V plus 4 Ω (1.5 V at 200 mA). |
| 2N3904, 2N3906, PN2222A, 2N2222A, PN2907A, 2N2907A, 2N4401, 2N4403, 2N5401, BC547C, MPSA06, 2N3053 | Off, active, or saturated. The base-emitter junction is a voltage plus a resistance within the datasheet's VBE(sat) or VBE(on) limits at its test current. Active, the collector current is beta times the base current: the middle of the datasheet's hFE range where it gives one (200 for most, 520 for the BC547C), otherwise its minimum (150 for the 2N5401 and 2N3053, 100 for the MPSA06). Saturated, the collector reaches the datasheet's maximum VCE(sat) at its test current, with 0.1 Ω around it. Breakdown, leakage, the Early effect, and hFE's change with current are not modeled. |
| MPSA13, TIP102, TIP120 (Darlingtons) | The same model with the minimum hFE (10000 for the MPSA13, 1000 for the TIP parts), a base-emitter voltage of 1.3 or 1.2 V, and the maximum VCE(sat) (1.5 V at 100 mA, 2.0 V at 3 A). |
| MJE3055T, TIP31A, TIP32A (power) | The same model with the minimum hFE at the datasheet's test current (45, 25, 25) and the maximum VCE(sat) (1.1 V at 4 A, 1.2 V at 3 A). |
| 2N7000 (N-channel MOSFET) | Drain to source is open below 2.1 V gate to source, the datasheet's typical threshold; its conductance rises linearly to the typical 1.8 Ω at 4.5 V and to the typical 1.2 Ω at 10 V, and stays there above that. Its body diode conducts from source to drain, 0.68 V at 10 mA. In saturation it passes 0.075 A at a gate voltage of 3 V, 0.40 A at 4 V, 0.82 A at 5 V, 1.27 A at 6 V, and 1.70 A at 7 V (onsemi's figure 1), whatever the drain voltage. |
| C106B1 (SCR) | Leads K, A, G. The gate is 0.55 V behind 1 kΩ to K. A gate current of at least the typical 15 µA fires it while A is above K; it stays on until its anode current falls below the typical 0.19 mA holding current. On, A to K is 1.0 V plus 0.3 Ω, 2.2 V at 4 A (the datasheet's maximum). |

The meter's DC current reads a diode's current from A to K (a zener's reverse current is negative) and a transistor's
collector current, a MOSFET's drain current, an SCR's anode current, and a DC motor's current from + to −. The 1N270 germanium diode is not in the catalog:
no datasheet for it was found.

**Feather ESP32-S3 TFT.** Boards > Feather ESP32-S3 TFT (CircuitPython) opens a window for the Adafruit Feather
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

**MKS DLC32 V2.1.** Boards > MKS DLC32 V2.1 opens a window for the Makerbase laser and CNC controller. The first time, it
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

**Raspberry Pi Pico and Pico 2.** Boards > Raspberry Pi Pico and Pico 2 opens a window for either board, chosen at
the top left: the Pico (an RP2040 with 2 MB of flash) or the Pico 2 (an RP2350A with 4 MB of flash, running its Arm
or RISC-V cores, as the program was built). Load UF2 writes a UF2 file into the flash, as copying it to the board's drive in BOOTSEL mode does, and starts
the board again from power-on; a file with no blocks for the chosen chip (built for the other board) is refused. Run and Pause
start and stop the board, Reset restarts the chip with the program still in flash, and BOOTSEL holds the button down
while it is pressed (pico-sdk programs can read it; held through a reset, it starts the boot ROM's USB mode, which is
not modeled).

- Boot ROM: neither ROM ships with the app. The Pico 2's (`bootrom-combined.bin` from the A4 release of
  raspberrypi/pico-bootrom-rp2350) is downloaded on first use, checked against its SHA-256 digest, and kept in the
  firmware cache folder. The Pico's 16 KB ROM has no published file to download: Choose ROM file takes one built from
  raspberrypi/pico-bootrom-rp2040 or read from a board, and keeps it in the same folder. A chosen file must be the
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

**Seeed Studio XIAO ESP32C3.** Boards > Seeed Studio XIAO ESP32C3 opens a window for the board, which runs programs
compiled for it. The first time, it asks to download the ESP32-C3 mask ROM from Espressif's esp-rom-elfs release,
kept as the ESP32-S3 ROM is. Load program takes a program in the forms the Feather window takes, built for the
ESP32-C3, with the bootloader at 0 (ESP-IDF's application `.bin` with `bootloader/bootloader.bin` and
`partition_table/partition-table.bin` beside it, or `flasher_args.json`), and starts the board again from power-on;
a file built for another chip is refused with a sentence saying why. Run and Pause start and stop the board, Reset
presses the RESET button, BOOT holds GPIO9 low while it is pressed, and Reload loads the files again after the program
is compiled again. The left panel shows the header pins D0 to D10 with their GPIO numbers, each pin's level, and
whether the chip drives it (out) or reads it (in). The USB Serial/JTAG tab shows what the program and the ROM send
through the USB-C port (the chip's USB Serial/JTAG controller), and text typed in the box goes to it with a carriage
return; the UART0 tab shows what UART0 sends. The XIAO also goes on the breadboard (see Boards).

**Arduino Nano ESP32.** Boards > Arduino Nano ESP32 opens a window for the board (an ESP32-S3 with 16 MB of flash and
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
GAPS.md, S3-25). The Nano ESP32 also goes on the breadboard (see Boards).

**Limits.** The parts list holds the parts above and the Tic-Tac-Toe build's parts. A design with a board or a
microcontroller chip runs only once each has a program.
