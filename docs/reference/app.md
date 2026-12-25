# uBoardSim: the app

Every function of the app, and how the design is simulated behind it. [Boards and parts on the breadboard](breadboard.md) and [The board
windows](board-windows.md) continue this page. The [manual](../manual/README.md) is the place to start.

The app edits a design on a breadboard and runs it. It runs on Windows, macOS, and Linux (`src/UBoardSim.Desktop`)
and in a web browser (`src/UBoardSim.Browser`), with one user interface (`src/UBoardSim.App`, Avalonia 12).

```
dotnet run --project src/UBoardSim.Desktop
```

## On this page

- [Releases](#releases)
- [Crash reports](#crash-reports)
- [About](#about)
- [Work kept in the browser](#work-kept-in-the-browser)
- [Editing](#editing)
- [Schematic](#schematic)
- [What boards keep](#what-boards-keep)
- [Running](#running)
- [Logic analyzer](#logic-analyzer)
- [Meter](#meter)
- [The browser version](#the-browser-version)

## Releases

The Release workflow (`.github/workflows/release.yml`) builds the desktop app for Windows (x64), macOS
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

## Crash reports

uBoardSim and uCSim (`src/UBoardSim.Reporting`) keep a session log of each run's actions in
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

## About

Help > About uBoardSim gives the build and, while a design runs or after it has, its speed: the simulated time against the
clock, the shares of the time spent simulating and updating the views, how long a simulated second takes to compute, and the
processor, with a button that copies them.

## Work kept in the browser

The browser versions keep the open design (uBoardSim, with its programs) or program
(uCSim) and its name in the browser's local storage every two seconds when it has changed, and open it again on the
next visit, so a reload or a closed tab loses nothing. It stays with that browser on that computer until the site's
data is cleared; Save still keeps a copy on the computer, and New starts over. When the browser refuses to keep it
(storage full or blocked), Messages or the status bar says so once. A design named in the address (`?project=`,
`?example=`) opens in place of the kept one, which stays until the named design is changed.

## Editing

Click a part in the parts list, then click the breadboard to place it. Drag a part to move it; a leg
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
- **Feather**, three designs whose programs are CircuitPython files in a folder of their own: the
  [six I2C boards](breadboard.md#the-feather-sensor-example), and the [sound and the camera](breadboard.md#the-feathers-sound-and-camera-examples).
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

## Schematic

The Schematic tab draws the design from its nets: a symbol for each part (breadboards are left
out), with each pin labeled by its net's name. Pins with the same label are connected. A net takes a supply's name
(5V, 3V3, GND), else the name of the board pin on it (D13, A0), else N1, N2, and so on; a pin that nothing else
connects to is marked with an x. A board shows only its connected pins, power and analog on the left and digital on
the right; a chip shows pins 1 to n/2 down the left and the rest up the right, as on the package. Parts are placed
in columns, the board first and then each part after the part it connects to; dragging a symbol moves it, and the
project keeps that place. Connections cannot be edited in the schematic, so it always matches the breadboard.
Clicking a symbol selects the part, and while the design runs, LEDs light and the status bar gives the voltage of
the pin under the mouse.

## What boards keep

A board remembers from one run to the next what a real one keeps with its power off: an AVR its
EEPROM, a Pico the flash its program's UF2 file does not write, and an ESP32 board its data partitions (Arduino's
Preferences and EEPROM libraries, Bluetooth bonds, a file system). An e-paper display keeps its picture too, and a microSD card its files, which the card's properties
list and copy to and from the computer while the design is stopped (`MainView.Card.cs`). Loading
another program leaves them, as an upload does. **Program > Erase what the boards saved** starts them anew, and so does
opening a design; they are not saved in the design's file. A phone that paired with a board before its memory was erased
has to forget it first, as with a real board.

## Running

Program > Load HEX or assembly loads the board's program: an Intel HEX file, or GNU as assembly (`.S`,
`.s`, or `.asm`), which is assembled with assembly errors listed under Messages. A project saved on the desktop
records the program file's path, relative to the project file, and loads it when the project is opened. Run (F5)
builds the circuit from the nets and powers the board on; the design runs at real time while the computer keeps up
(the status bar shows its time, and, averaged over five seconds, the speed when it falls below about 90 % of real time). While it runs, LEDs light, the 7-segment digit and the screen show what the
circuit drives, a click on a keypad key or a pushbutton holds it down until the mouse button is released (with Shift, until the next click on it, so
that several can be down at once) and draws it in orange, the board's reset button holds it in reset in the same way, and the status bar gives the voltage of the pin under the mouse. The Serial Monitor shows what the board sends
and sends a line to it, with the line ending and baud rate chosen below it. A bare chip gets a Serial Monitor from its
properties: Serial Monitor TX is the chip pin the program's serial output leaves on (software serial on any pin, or
the USART's TXD), Serial Monitor RX the pin it drives (through 1 kΩ, as the Uno's adapter does), and Baud its rate.
With more than one Serial Monitor connection, each line shows its part's name first, and the box sends to the first
board's, else the first chip's. Stop (Shift+F5) goes back to editing.

## Logic analyzer

The Logic analyzer tab records any part's pins while the design runs. Check the channels (the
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

## Meter

The Meter tab is a digital multimeter on the running design. DC volts reads the red lead's pin less the
black lead's (type or choose any part pin; the black lead starts on the board's first GND pin). DC current reads the
current through a resistor (from lead 1 to lead 2), an LED or diode (from A to K), or a transistor's collector without
opening the circuit, as a clamp meter does. Three times a second it shows the average over the simulation's time since the last reading, so a PWM
output reads as its average, as on a real meter, with the value now and the least and greatest values since the leads
were placed. It shows "unknown" on a net where the solver found no voltage (GAPS.md, N1), as the status bar does under the mouse.
Resistance reads the ohms between the two leads as a real meter does on a circuit whose power is off: every path through
resistors, potentiometers, coils, and switches that are closed now, but none through LEDs, other semiconductors, chips' pins, or the
supplies. Above 40 MΩ it shows OL.

## The browser version

`dotnet publish src/UBoardSim.Browser -c Release` builds a static site (the `wwwroot`
folder of the published output) that any web server can host, such as GitHub Pages. It needs the wasm-tools workload
(`dotnet workload install wasm-tools`), which links SkiaSharp's native code into the WebAssembly (without it the page
stops at its loading message) and compiles Release builds ahead of time; the interpreter runs the simulator far below
real time. `tools/make_pages.sh FOLDER` builds uBoardSim's and uCSim's browser versions into one site, with a landing
page, uBoardSim in `uboardsim/`, uCSim in `ucsim/`, and `docs/manual` and `docs/reference` as web pages (`tools/render_docs.cs`)
in `manual/` and `reference/`, where Help > Manual (F1) leads. The releases carry each app as a zip
(`tools/make_release.sh`). The Pages workflow (Actions > Pages > Run workflow) publishes that site at
https://bfiegelatmissouri.github.io/uBoardSim/. The page's address can open a design: `?example=tic-tac-toe`
opens the example, `?project=URL` opens a project file, `?hex=URL` loads the board's program (a HEX file or
assembly), and `&run=1` runs the design; URLs may be relative to the page. For example,
`index.html?example=tic-tac-toe&hex=sketch.hex&run=1`.
