# uCSim

Every function of the assembly app, and where its behavior comes from. The [manual](../manual/ucsim.md) teaches how to use it, with programs to try (`UcsimManualTests` runs them).

uCSim is a second app in this repository, for assembly programming without a board: an assembler and simulator of the
68HC11 (see [The 68HC11 core](processor-cores.md#the-68hc11-core)), of the ATmega328P (see [The ATmega328P](#the-atmega328p)), of the
ESP32-C3 (see [The ESP32-C3](#the-esp32-c3)), and of the RP2040 (see [The RP2040](#the-rp2040)). It includes an instruction reference (Help tab) and an exercise checker driven by exercise files (Check Exercise tab).
The app, the checker, and the command-line tool reach the processor through one interface, on the same cores as
uBoardSim's boards; the toolbar's **Processor** selector lists them (`GAPS.md`, U1). uCSim is not affiliated with
or endorsed by the authors of Wookie, or by Motorola, Freescale, or NXP.

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Ucsim/` | The layer under the app: the processor interface (`Processors/`), the exercise checker (`Checking/`), the guide, and the number converter |
| `src/UBoardSim.Ucsim.App/` | The user interface (Avalonia): the editor, List View, Help, Check Exercise, and the panels |
| `src/UBoardSim.Ucsim.Desktop/` | The desktop app (Windows, macOS, Linux) |
| `src/UBoardSim.Ucsim.Browser/` | The browser app (WebAssembly) |
| `src/UBoardSim.Ucsim.Cli/` | A developer command-line tool, `ucsim`: `asm`, `run`, `labcases`, and the `difftest` harness, for the processor `--processor` names (not needed to use the app) |

### The ATmega328P

Choosing **ATmega328P (AVR)** in the toolbar changes the assembler, the registers, the memory, the help, and the guide to
the AVR's; everything else in the window works as it does for the 68HC11. The assembler is uBoardSim's (see
[Assembler](assembler-and-debugger.md#assembler)), so a program has the bytes avr-gcc gives it, and the simulator is uBoardSim's chip with its
peripherals, at 16 MHz.

- Numbers are written `0x`, and code addresses are flash byte addresses, as the GNU tools give them. A program starts at
  `main`, after its start-up code, with the cycle count at 0. It ends when `main` returns, or at a loop or a sleep that
  nothing can interrupt, once no timer drives a pin, no byte is on its way out of the serial port, and the watchdog is not
  about to reset the chip.
- The Memory panel shows data (the registers, I/O registers, and SRAM), flash, or EEPROM. INT0 and INT1 hold PD2 and PD3
  low while pressed in.
- The **I/O Registers** panel shows every I/O register by peripheral, as for the 68HC11, with the ports open at first and the timers, the A/D
  converter, the serial ports, and the rest folded; which are open is remembered. A click on a bit inverts it, as the
  program's write would, and a value can be typed in. A click on a PINB, PINC, or PIND bit drives that pin from outside.
  Pointing at a register or a bit says what it is for. The panel draws the list a processor gives
  (`IProcessor.Peripherals`), so another processor needs a list, not a panel.
- A program stops with a message at what a chip does without a sign: reading SRAM it never wrote, running past its end,
  a stack that grows into the variables or out of SRAM, and a `pop` or `ret` from an empty stack.
- Back runs the program again from its start to one instruction earlier, with the changes made by hand at their places,
  since the peripherals' state cannot be saved. It is offered for the first 20 million instructions.
- `ucsim -p avr asm FILE.S` writes the listing and an Intel HEX file; `ucsim -p avr run FILE.S` runs the program and prints
  the registers and variables.

### The ESP32-C3

Choosing **ESP32-C3 (RISC-V)** changes the same things to the RV32IMC core's. The assembler takes the GNU assembler's
syntax, with ESP-IDF's register names (`#include "soc/gpio_reg.h"`), and gives the bytes the GNU assembler and linker do
without linker relaxation. The simulator is uBoardSim's chip at 160 MHz, with the cycles measured on a real one.
[Macros and included files](#macros-and-included-files) work as in the GNU assembler.

- A program starts at `main` with `sp` at the end of SRAM, `.bss` cleared, interrupts off, and the watchdogs off. It ends
  when `main` returns, or at a loop or a `wfi` that nothing can interrupt, once the LED PWM controller drives no pin, no
  byte is on its way out of the serial port, and no watchdog is about to reset the chip.
- Registers, addresses, and words are 32 bits. The Memory panel shows SRAM, the program in flash, the constants in flash,
  RTC memory, or SRAM at its addresses for code, and changes to the one that holds the address typed. GPIO9 holds that pin low while pressed in.
- The I/O Registers panel lists the pins, their IO MUX, interrupts, and outputs, the interrupt controller, the timers, the
  LED PWM controller, UART0 and UART1, the USB serial port, the A/D converter, SPI, I2C, the RMT, the clocks, and the CPU's
  control registers, with the pins open at first.
- A program stops with a message at what a chip does without a sign, among them a peripheral used without its clock and a
  byte or halfword written to an I/O register. Once the program sets `mtvec`, exceptions go to its own routine instead.
- Back is offered for the first 10 million instructions.
- `ucsim -p rv32imc asm FILE.S` writes the listing and an Intel HEX file; `ucsim -p rv32imc run FILE.S` runs the program
  and prints the registers and variables.

### The RP2040

Choosing **RP2040 (Cortex-M0+)** changes the same things to the Cortex-M0+ core's. The assembler takes the GNU
assembler's unified syntax, with the pico-sdk's register names (`#include "hardware/regs/sio.h"`) and literal pools
(`ldr r0, =value`, `.ltorg`), [macros, and included files](#macros-and-included-files), and gives the bytes the GNU assembler and linker do. The simulator is core 0 of uBoardSim's
chip at 125 MHz; it needs no boot ROM.

- A program starts at `main` as after the pico-sdk's start-up code: `sp` at the end of SRAM, `.bss` cleared, interrupts
  on, and every peripheral out of reset. It ends when `main` returns, or at a loop or a `wfi` that nothing can interrupt,
  once PWM and PIO drive no pin, no byte is on its way out of the serial port, and the watchdog is not about to reset the
  chip.
- **Peripherals start in reset**, in Settings, leaves the peripherals in reset as the chip itself does, for a program that
  releases them through the RESETS register. The guide's Resets topic shows how.
- Registers, addresses, and words are 32 bits. The Memory panel shows SRAM, the program in flash, or the constants in
  flash, and changes to the one that holds the address typed. GPIO15 holds that pin low while pressed in.
- The I/O Registers panel lists SIO's pins, the pins' functions, interrupts, and pads, the resets, the timer, PWM, the UARTs,
  SPI, I2C, DMA, PIO, the clocks, SysTick, the interrupt controller, the A/D converter, and the watchdog, with SIO's pins open at first.
- A program stops with a message at what a chip does without a sign, among them a peripheral used while in reset, a read
  of SRAM it never wrote, and a HardFault (an unaligned access is one) when it has no `isr_hardfault` of its own.
- Back is offered for the first 10 million instructions.
- `ucsim -p cortex-m0plus asm FILE.S` writes the listing and an Intel HEX file; `ucsim -p cortex-m0plus run FILE.S` runs
  the program and prints the registers and variables.

### Macros and included files

The assemblers of the ATmega328P, the ESP32-C3, and the RP2040 take the GNU assembler's directives for these:

- **Macros**: `.macro name first, second=5, third:req, rest:vararg` to `.endm`, with `\first` for a value, `\@` for the number of the
  macro's use, `\()` to end a name, `.exitm`, and `.purgem`. Values are separated by commas or spaces, and can be given by name
  (`second=7`). After `.altmacro`, a macro's values take the places of their names without `\`, `LOCAL top` gives a label of its own to each use, `%` in front of a
  value gives its number, and `<a, b>` is one value; `.noaltmacro` ends that.
- **Repeats**: `.rept`, `.irp`, and `.irpc` to `.endr`.
- **Conditions**: `.if`, `.ifdef`, `.ifndef`, `.ifb`, `.ifnb`, `.ifc`, `.ifnc`, `.ifeq`, `.ifne`, `.ifgt`, `.ifge`, `.iflt`, and `.ifle`, with
  `.elseif`, `.else`, and `.endif`; `.error` and `.warning`.
- **Files**: `.include "delay.inc"`, and `#include "own.h"` for a file with `#define`s, from the folder of the program's file or a
  folder in it. The program has to be saved, or opened from a file, first. The browser version cannot read other files, and the exercise checker's batch
  takes programs of one file.
- **Sections**, for the ESP32-C3 and the RP2040: besides `.text`, `.rodata`, `.data`, and `.bss`, a name of the program's own with its flags: `"ax"` is code, `"a"`
  constants, and `"aw"` variables (with `@nobits`, those without values). On the ESP32-C3, a name that
  begins with `.iram` (`.section .iram1, "ax"`) is code in SRAM, at 0x40380000: the start-up code puts it there, the variables come after it,
  as ESP-IDF's linker has them, and it runs without the cache. There, too, `.rtc.text` is code, `.rtc.data` and `.rtc.rodata` values, and `.rtc.bss` variables that start
  at 0, all in RTC memory from 0x50000000, which keeps them in deep sleep: when the program wakes, it starts again at `main`, with SRAM's variables as at first
  and those in RTC memory as they were. Variables in `.rtc_noinit` come after them; the start-up code never sets those, so they keep their values through every
  reset but power-on (uCSim's Reset button is one), where they hold no values to rely on. The ATmega328P's names begin
  with `.text`, `.data`, `.bss`, `.noinit`, or `.progmem` (tables in flash). `.pushsection`, `.popsection`, and `.previous` go between them on each processor.

The same three assemblers share the directives for data: `.fill`, `.float`/`.single`, `.double`, `.octa`, `.sleb128`, `.uleb128`, `.string8`, `.string16`, `.string32`,
`.base64` (not for the ATmega328P), `.dc`, `.dcb`, and `.ds` with their sizes, `.org` and `. = address` (forward only), and `.balign` and `.p2align` with a value of 2 or 4 bytes
(`.balignw`, `.balignl`) and a largest number of bytes. `.print` shows its text among the messages. Those for the debugger and for a printed listing change nothing.
`.struct` and `.offset` start a structure's layout: a label after them is a number, the place of its field, and takes no memory, and a value there is an error.
`.incbin` takes a file's bytes from the program's folder, and `.float16` (not for the ATmega328P) numbers in 2 bytes. Subsections (`.data 1`) are errors that say what to write in their place.
The ESP32-C3's takes `.insn` with the 32-bit formats or an instruction's number, and `.option arch` for the extensions that the core has. In `.type` and `.section`, `@` starts a comment for the
RP2040, so `@function` is an error there that asks for `%function`. Compared with GNU as, mnemonic by mnemonic, every form that both take gives the same bytes. uCSim refuses a few on purpose:
a register written as a number (`add r16, 5`, which avr-as takes for `add r16, r5`), a branch to a number, and the instructions that the chip does not have.

The List View shows each instruction that a macro, a repeat, or a file puts in the program below the line that uses it, with +
before it; Step goes through them, and each takes a breakpoint. A message names the line that uses the macro, and the macro's own line after it.

### Running uCSim

Desktop app, from the repository folder:

```
dotnet run --project src/UBoardSim.Ucsim.Desktop
```

`tools/make_release.sh` builds uCSim with uBoardSim, as self-contained zips for Windows, macOS (`uCSim.app`), and
Linux. The Mac app is not signed: the first time, Control-click uCSim.app and choose Open; if macOS still refuses,
open System Settings > Privacy & Security and choose Open Anyway.

**Opening .asm files from Explorer or Finder**: double-clicking an `.asm` file opens it in uCSim once uCSim is the
file type's default app. If the editor has changes that were not saved, uCSim asks before replacing them.

- Windows: each time uCSim starts, it adds itself to Explorer's **Open with** list for `.asm` files (for the current
  user; no administrator rights). Windows does not let a program make itself the default, so set it once:
  right-click an `.asm` file, choose **Open with > Choose another app**, select uCSim, and select **Always**. If
  `uCSim.exe` is moved, start it once from its new place. Each file opened this way opens in a new window.
- Mac: the app declares `.asm` files (as "68HC11 assembly source"), so it appears under **Open With** once it is in
  Applications and has been opened once. To make it the default, select an `.asm` file, choose **File > Get Info**,
  choose uCSim under **Open with**, and click **Change All**. A file opened from Finder while uCSim is running opens
  in the running window.
- Linux: `uCSim file.asm` opens the file; a file manager can use that command.

Browser version (a static website; any modern browser, including Safari on an iPad):

```
dotnet workload install wasm-tools        # once
dotnet publish src/UBoardSim.Ucsim.Browser -c Release -o out/ucsim-browser
cd out/ucsim-browser/wwwroot
python3 -m http.server 8000
```

Then open `http://localhost:8000`, or `http://<the computer's IP address>:8000` on a tablet on the same network. The
page must be served over HTTP; opening `index.html` directly from the file system shows only the loading page, as does
a build made without the wasm-tools workload. `tools/make_pages.sh` builds it together with uBoardSim's browser
version (see "The browser version").
Browsers that support a save dialog (Chrome, Edge) save files normally; Safari does not let web pages save files, so
on an iPad, copy the source text out of the editor instead. Opening files works everywhere. On a screen narrower than
900 pixels or shorter than 600 (a phone, or a tablet in portrait), the side panels move into a **Simulator** tab next
to Source and List View, and the toolbar becomes one row that scrolls sideways.

The command-line tool assembles and runs programs:

```
dotnet run --project src/UBoardSim.Ucsim.Cli -- --processor hc11 run tests/Hc11Programs/largest.asm   # assemble and run
dotnet run --project src/UBoardSim.Ucsim.Cli -- --processor hc11 asm myprog.asm --strict               # writes myprog.lst and myprog.s19
```

`--processor` (or `-p`) names the processor; `hc11` (the 68HC11, the default), `avr`, `rv32imc`, or `cortex-m0plus`. `--mode`
picks the processor mode as Settings does in the app: `expanded` (Rug Warrior Expanded, the default), `bootstrap`
(Rug Warrior Bootstrap), `briefcase`, or `full` (Full Memory); both commands warn about code or data where the mode
has no memory. `--strict` turns on strict Motorola syntax. `--wookie` gives Wookie's results where Wookie and the
Motorola documents disagree. `run --chip-stop` makes STOP act as on a 68HC11, as when Settings' **STOP ends the
program** is off; the run then names the first STOP that did nothing because S was set.

`run` also takes a `.hex` file, or a `.s19` file with `hc11` (see below).

### Programs from other assemblers

**Open** and `ucsim run` take Intel HEX for the ATmega328P, the ESP32-C3, and the RP2040, and S-records for the 68HC11
(`IProcessor.SourceFromObject`, `UBoardSim.Ucsim/ObjectFiles`). The program becomes assembly source, which goes through the same assembler,
listing, and checks as any other:

- Each record's checksum and length must be right, and no byte may be in the file twice.
- The start is the address in the file's start record (S9 when it is not 0; types 03 and 05 in Intel HEX). Without one it is address 0 for the
  ATmega328P, the start of `.text` for the ESP32-C3 and the RP2040, and for the 68HC11 the reset vector at $FFFE. If that is missing too, it is the
  first run of bytes from which everything reached is an instruction, and the status line and the source say that this is a guess.
- What the program reaches from its start is code, through branches, calls, and the addresses in its tables and vectors. What it does not reach is code when it
  reads as instructions up to a return or a jump, and data otherwise. Data that reads as instructions can therefore be shown as code, and a
  routine that is called only through a computed address can be shown as data, which stops the program there.
- uCSim assembles the source and compares it with the file. An instruction that the assembler writes differently (a 32-bit RISC-V instruction
  that has a 16-bit form, for one) is put between `.option norvc` and `.option rvc`, or given by its number with `.insn` or `.inst`. The file opens only when every byte
  is the same.
- Bytes outside the memory where uCSim places a program are an error, with the linker's options for the right addresses.
- The 4096 bytes after `.data` are set to 0 for the ESP32-C3 and the RP2040, since the file does not say how large `.bss` is. Reads of a `.bss` variable before
  it has a value are not reported there.

### Which 68HC11

uCSim does not simulate one particular 68HC11 part:

- The instruction set is the M68HC11 CPU's, which is the same on every 68HC11 part.
- The control registers at $1000-$103F follow the MC68HC11A8 layout in the M68HC11 Reference Manual (M68HC11RM
  Rev. 6.1). For example, port A bit 3 is output only, as on the A8; E-series parts can also make it an input.
- The memory map comes from the processor mode (Full Memory, Briefcase, Rug Warrior Bootstrap, or Rug Warrior
  Expanded), as in Wookie, not from a part's RAM, ROM, and EEPROM sizes. There is no EEPROM or ROM programming.
- The SCI, SPI, and A/D registers store values only, as in Wookie.
- Times are given for a 2 MHz E clock (an 8 MHz crystal).

About (toolbar) gives the same summary.

### The screen

Toolbar: New, Open, Recent (the 8 files opened or saved most recently; desktop version), Save, Save As, Save LST,
**Assemble**, **Step**, **Back**, **Run/Stop**, **Reset**, **Processor**, **Settings**, and About (the build, the
chosen processor and which part of it uCSim simulates, and Report a problem; crash reports are described under
[The app](app.md)).

**Processor** (toolbar) chooses the processor the program is written for: the 68HC11, with which uCSim starts,
the ATmega328P, the ESP32-C3, or the RP2040. The window title names the chosen processor ("untitled.asm - uCSim
(68HC11) ..."), as do About and the CPU panel's title. What belongs to a processor comes from it: the CPU panel's
registers and flags, the processor modes and the processor's own choices in Settings, the Help tab's instructions,
directives, and syntax, the Source editor's coloring and tips, the peripherals in the I/O Registers panel, and the
Serial Port panel. The rest of the window stays as it is.

**Settings** holds the choices that are usually set once: the processor mode (Full Memory, Briefcase, Rug Warrior
Bootstrap, or Rug Warrior Expanded, the default), the Run speed, **Strict Motorola syntax**, **STOP ends the program**
(see [STOP and the S bit](#stop-and-the-s-bit)), the code text size (Smaller text and Larger text; also F1 and F2), the **Tab width** (2 to 16 spaces; 8, as in Wookie, by default), **Show tabs**, and a button that restores the default panel layout. Escape, Close, or a click outside the
page closes it.

**Panels**: the window is columns of panels. The **Program** panel holds the Source, List View, Help, and Check
Exercise tabs; the others are CPU, Variable Watch, Stack, I/O Registers, Memory, Cache, Pin Scope, Serial Port, Memory Map,
and Number Converter. At first there are three columns: CPU, Variable Watch, and Stack on the left; Program in the
middle; the rest on the right. Click a panel's title to collapse or expand it. In the title, ▲ and ▼ move the panel up
or down, and ◀ and ▶ move it to the column on that side, at the same height. Moving a panel past the outermost column
adds a column, and a column with no panels disappears, so the number of columns is up to you. The Program panel's
column takes the width the other columns leave; drag the dividers between columns to resize them, and the divider
below the Program panel when other panels share its column. When the columns do not fit the window, the other columns
are narrowed in proportion until the window is wider again. On a phone-sized screen all panels are in one column.
uCSim keeps the layout. The CPU panel's title shows the processor mode.

The Register/Variable breakpoint and IRQ and XIRQ (held low until pressed again) are at the top of the List View. Wookie sets breakpoints only in its List View (its
Source Code View has none), and uCSim does the same.

uCSim remembers the window's place and size, the processor, the processor mode, the behavior, strict syntax, the code font size,
the tab width, Show tabs, Cycles, the run speed, the register and Variable Watch bases, decimal memory, the panel layout (columns, order, widths, the Program panel's height, and which
panels are expanded), and the recent files between runs (Wookie's Window, Load/Save Settings, done automatically). They are kept in
`settings.json` in the application-data folder (on Windows, `%APPDATA%\uCSim`; on a Mac, `~/Library/Application Support/uCSim`); deleting that file restores the
defaults.

Keyboard shortcuts, as in Wookie:

| Key | Action |
|:--|:--|
| F10 | Start/Stop (also F5) |
| Space or F11 | Step (Space only when the cursor is not in a text box; right after Assemble it steps) |
| Shift+F11 | Step Back (uCSim only) |
| F1, F2 | Smaller and larger code text (also the A- and A+ buttons, and Ctrl+minus and Ctrl+plus) |
| Ctrl+N | New |
| Ctrl+L | Open |
| Ctrl+S | Save (to the file opened or saved last; asks for a file the first time) |
| Ctrl+A | Save As, when the cursor is not in a text box (in a text box, Ctrl+A selects all); also Ctrl+Shift+S |
| Ctrl+P or Ctrl+T | Save LST (Wookie prints; uCSim saves the listing, which any editor can print) |
| Ctrl+X | Exit (desktop version, when the cursor is not in a text box; in a text box, Ctrl+X cuts) |
| F7 | Assemble (uCSim only) |

On a Mac, Cmd works in place of Ctrl.

- **Source editor**: line numbers (the same numbers the assembler's messages use), and colors that show how the
  assembler reads each line: labels (column 1) blue, instructions purple, directives teal, operands brown, comments
  green, and an unknown mnemonic red. A moment after each change the text is assembled in the background (nothing is
  loaded), so a column mistake shows while typing: an instruction typed in column 1 is blue like a label, a space
  inside an operand turns the rest of the line comment-green, and `INCA A` shows the A as a comment. Lines with an
  error have a red background, lines with a warning amber, the word the message is about is underlined, and pointing
  at the line shows the message. Pointing at an instruction or directive shows its Help entry. Tabs stay tabs and
  line up at every 8 columns, as in Wookie (the Tab width in Settings changes this for the Source editor and the List View;
  the file and the .LST file keep the tabs as written); Enter keeps the indentation of the line above. **Show tabs** (Settings)
  draws each tab as → and each space as ·, to find a space where a tab belongs.
- **Back** (Shift+F11): steps back one instruction, undoing its changes to the registers, memory, the stack, the
  ports, and the timer, up to 10,000 instructions (also after Run stops at a breakpoint or an error). Stepping back
  past a click on an input LED returns that input to its level at the time. Editing a register, memory, or a
  variable starts the history again.
- **Last** (under the List View): after each Step, what the instruction did and why its condition codes came out as
  they did, or why a branch was or was not taken, for example "CMPA: A − M = $7F − $80 = $FF ... signed 127 −
  (−128) = 255, outside −128 to 127. N = 1 (bit 7 of $FF), Z = 0 (the values differ), V = 1 (signed overflow), C = 1
  (borrow: unsigned, the first value is smaller)." With Wookie behavior (see "Wookie behavior and Motorola spec"),
  where a flag differs from the Motorola rule, the explanation says so. It covers the arithmetic, compare, logic, load and store, shift,
  increment and decrement, multiply and divide, branch, and bit instructions.
- **Source / List View**: after assembling, the List View shows the listing, highlights the next instruction, and
  shows errors in red. Double-click or double-tap an instruction to set or delete a breakpoint (shown as BKPT); as in Wookie, uCSim asks
  Yes or No first. **Cycles** (under the List View) shows each instruction's E-clock cycles after its bytes (`4~`):
  the counts in the Motorola reference guide (Wookie's differ for a few instructions; WookieQuirks.md, W13). The saved .lst file
  keeps Wookie's format.
- **Run speed** (Settings): full speed, or 1,000, 100, 10, or 2 instructions per second. At 100 per second or
  slower the List View follows the program; at 10 per second or slower the Last line explains each instruction.
- **M68HC11 CPU**: every register is editable (type a value, then Tab). The CCR bits are toggle buttons. **Base**
  shows the registers in hex, decimal, or binary, in turn (one column in binary, so 16 bits fit); a leading `$` or `%`
  enters hex or binary in any base.
- **Variable Watch**: labeled RMB lines first, then FCB and FDB lines in source order, as in Wookie. RMB rows are
  Wookie's: RMB 1 is a 1-byte row; RMB n (n >= 2) is n/2 2-byte rows named LABEL, LABEL2, LABEL4, ..., plus a 1-byte
  row if n is odd. FCB and FDB tables get one row per element: `TABLE FCB 23,7,91` gives 1-byte rows TABLE, TABLE+1,
  and TABLE+2, and `W FDB $1234,7` gives 2-byte rows W and W+2. A table shows at most 8 rows; Add watches any other
  address. An unlabeled FCB or FDB line that directly follows another continues its table (TABLE+3, ...); any other
  unlabeled line is named by its address ("$B100"). Unlabeled RMB lines and FCC, ZMB, BSZ, and FILL lines are not
  listed. (Wookie shows a list such as `FCB 23,7,91` as one row holding its first byte, and splits a list only where a
  comma is followed by a space, pairing FCB bytes into 2-byte rows; see "Differences from Wookie".) As in Wookie: **Base** (labeled with the current base) shows the values in hex, decimal, or binary
  (`%00000001 00101100`), in turn; a value is changed by typing over it (Wookie's Modify; a leading `$` or `%` enters
  hex or binary in any base); **Delete** removes a row; and **Add** watches a byte or a word at any address, with an
  optional name. Assembling again rebuilds the list from the program, as Wookie does.
- **Stack**: from SP+1 to the stack base, each byte labeled with its source (A, B, XH, XL, RetH, RetL, CCR, ...). The
  values follow the registers' base (hex, decimal, or binary).
- **Memory**: 256 bytes at a time. X = no memory mapped, faded = never written, red = changed by the last step or run.
  Double-click a byte to change it: type the value and press Enter (or use the Set address boxes).
  **Decimal** shows the bytes in decimal (the addresses and column headings stay in hex; Set then takes a decimal
  value). **Show ASCII** adds each row as characters ($20-$7E; other bytes as `.`), as in Wookie. **Clear** sets every
  byte of memory to $00 without loading the program's code and data again (Reset loads them); the registers and the
  I/O registers ($1000-$103F) keep their values, and Back cannot undo it.
- **I/O Registers**: the control registers $1000-$103F by peripheral, with each register's address, value, and named bits.
  The ports are open at first, and the timer, the pulse accumulator, the SCI, the SPI, the A/D converter, and the rest
  are folded; which are open is remembered. Type a new value in a register's box (Wookie's Register Watch, Modify), or
  click a bit to invert it: a click on a set flag that a 1 clears clears that flag alone, and a click on an input pin's
  bit in PORTA, PORTC, PORTD, or PORTE changes the level applied to the pin. 16-bit registers such as TCNT are one row.
- **Ports**, in the I/O Registers panel: each port also has a row of LEDs. Each bit shows O (output) or I (input); click an
  input LED to change the level applied to that pin. **Active High** or **Active Low** sets whether a lit LED means 1 or 0.
  Port C has a **STRA** button that applies one active edge to the strobe A input, and port B, in Briefcase mode, a **STRB** light for the strobe B output (the Pin Scope draws it too). The display and the keypad are at the
  panel's top.
- **Display** (Briefcase mode): four characters. A write to PORTB shows that character at the position given by
  port C bits 1-0, where 0 is the rightmost character. **Segments** (the default) draws them on a 14-segment display,
  as Wookie does: uppercase letters, digits, and punctuation ($20-$5F) show; lowercase letters and control codes show
  nothing; bit 7 is ignored. With Segments off, the display shows plain ASCII characters. "Incorrect PIOC Setup"
  appears unless PIOC bits HNDS, OIN, PLS, and INVB are 0 (PIOC $00 or $02), as in Wookie; the reset value $03 shows
  it. In a mode without ports B and C it does not appear, since no value of PIOC would make the display work. While it shows, a write to PORTB is ignored: the character is lost, not shown later when PIOC is corrected.
- **Keypad** (Briefcase mode): a 16-key keypad on port C, as in Wookie's Keypad window. Keys 0-F are in four rows:
  0-3, 4-7, 8-B, C-F. Key k joins row pin PC(k / 4) to column pin PC(4 + k mod 4). With DDRC = $0F, the columns
  PC7-PC4 read 1, except that while a key is held, its column reads 0 when the program drives its row low. A key is
  down only while the mouse button holds it, and a press does not set STAF or latch PORTCL. With any other DDRC value
  the keypad does nothing, and "DDRC is not set properly!" appears, as in Wookie. While the keypad drives PC7-PC4,
  their input LEDs cannot be clicked.
- **Pin Scope**: up to four port pins as waveforms over the last 100 to 10,000,000 cycles, with frequency, duty
  cycle, and period from the last complete period, at the 68HC11's E clock of 2 MHz or the ATmega328P's CPU clock of 16 MHz. Wookie's Pin Scope shows one pin, chosen
  with Attach (port A-D, pin 0-7), with a window-size slider from 0 to 250,000 clocks and the period in seconds; for
  a loop that toggles a port C pin every 9 E cycles, both report 111111.111 Hz and 50.00% duty.
- **Cycles** (all but the 68HC11): the explanation of the last step ends with the instruction's clock cycles and what the pipeline did in
  them: fetched the next instruction, held it, or dropped it at a jump. On the ESP32-C3 and the RP2040 it also says when
  most of the cycles were a wait for flash, at a miss of the cache.
- **Cache** (the ESP32-C3 and the RP2040): the cache through which the CPU reads its program and constants from flash. It shows the
  reads so far with the hits and misses, where each read of the last instruction was looked for (set, byte in the line, and tag), and the
  lines in each set, with those just read in bold. The ESP32-C3's has 64 sets of 8 lines of 32 bytes; the
  RP2040's 1024 sets of 2 lines of 8 bytes, whose two words come from flash one at a time. A read is an instruction, once for each line it is in, or a
  constant; on the RP2040 it is a word that the core fetches, which can hold two instructions. The cache is empty at the program's start.
- **Analog inputs**, in the I/O Registers panel's A/D converter: a slider and a box for the voltage on each analog pin.
  The 68HC11 has PE0 to PE7, 0 to 5 V; the ATmega328P ADC0 to ADC5, and AIN0 and AIN1 under Analog comparator, 0 to 5 V (AVCC and AREF are 5 V); the RP2040 GPIO26 to GPIO29
  and the ESP32-C3 GPIO0 to GPIO4, 0 to 3.3 V. The voltage stays over a reset. The pin's digital input sees it too: a voltage between the
  chip's levels for 0 and 1 leaves the bit as it was. A click on the pin's bit applies the supply voltage or 0 V.
- **Serial Port**: what the program sends from its first serial port (the ATmega328P's USART0, the 68HC11's SCI), as text or in hex, the baud rate and frame it has set,
  and a box for text to send to it. The text arrives on PD0 (RXD) as frames at the program's baud rate, so the Pin Scope
  shows them, and the program loses bytes that it does not read in time. A byte shows when the program writes it to UDR0,
  a frame before its last bit leaves PD1; the 68HC11's shows when its start bit does. For the ESP32-C3 the panel has a
  choice of port: UART0, UART1 (on the pins the program gives it in the GPIO matrix), and the USB Serial/JTAG port, which has packets
  and no baud rate.
- **Memory Map**: the current processor mode's regions (RAM, the control registers, the vectors, and the addresses
  with no memory) and, after Assemble, where the program's code, data, and RMB variables are; a block where the mode
  has no memory is red.
- **Number Converter**: a number written as the assembler writes it (`$7F`, `%01111111`, `@177`, `'A`, `127`, `-1`)
  in hex, unsigned decimal, signed 8-bit and 16-bit decimal, binary, and ASCII. With the ATmega328P chosen it reads and
  writes the GNU assembler's forms (`0x7F`, `0b01111111`, `0177`, `'A'`).

#### I/O behavior

$1000-$103F are the 68HC11 control registers, following chapters 7 (Parallel Input/Output) and 10 (Main Timer and
Real-Time Interrupt) of the M68HC11 Reference Manual (M68HC11RM Rev. 6.1):

- Port A ($1000): bits 0-2 input only, bits 3-6 output only, bit 7 bidirectional with its direction in PACTL bit 7
  (DDRA7). This is the MC68HC11A8 arrangement the Reference Manual describes; on E-series parts bit 3 is also
  bidirectional (DDRA3 in PACTL), which is not modeled.
- Port B ($1004) output only; port C ($1003) bidirectional under DDRC ($1007); port D ($1008) six bits under DDRD
  ($1009); port E ($100A) input only.
- Reading a port returns the output latch for output bits and the applied input level for input bits
  (with DDRC = $F0, writing $60 and applying 1 to pins 0 and 1 reads back $63). A write to port A, C, or D stores only the bits that are
  outputs at the time of the write, as in Wookie. A pin switched from output to input keeps the level it had, as
  in Wookie (its input LED then shows that level until clicked): with DDRC = $0F, writing $F5 after $3C reads $35.
- PIOC reads $03 after reset. STAF is read-only. (In Wookie, a write to PIOC can set STAF, which then reads back but
  requests no interrupt; WookieQuirks.md, W22.)
- PORTCL reads the port C pins until an STRA edge has latched a value.
- Strobe A: an active STRA edge (rising when PIOC EGA = 1, the reset value) copies the port C pins into PORTCL
  ($1005) and sets STAF. Reading PIOC while STAF = 1, then reading PORTCL, clears STAF. STAF with STAI = 1 requests
  an IRQ interrupt, which uses the IRQ vector at $FFF2.
- Strobe B (sections 7.5.3 and 7.6 of the manual), in Briefcase mode; in the others the pin is the bus's R/W. INVB in PIOC makes its active level 1,
  otherwise 0. With HNDS 0 a write to PORTB makes it active for two E cycles. With HNDS 1 a read of PORTCL (OIN 0) or a write to PORTCL (OIN 1)
  makes it active, for two cycles with PLS 1, or until STRA's active edge with PLS 0. Edges are at whole E cycles; the chip's are a quarter cycle later.
  The full-output handshake's three-state variation is not simulated. Wookie does not show STRB.
- TCNT ($100E) counts E-clock cycles from reset, including the instruction that reads it, plus 2 (Wookie gives the
  same values), divided by the TMSK2 prescaler (1, 4, 8, or 16).
- TOF sets when TCNT passes $FFFF; RTIF sets every 8192 E cycles times 1, 2, 4, or 8 (PACTL RTR1-RTR0); OC1F-OC4F
  and I4/O5F set when TCNT reaches TOC1-TOC5; an edge on PA2, PA1, or PA0 chosen in TCTL2 copies TCNT into TIC1-TIC3
  and sets IC1F-IC3F. Each requests its interrupt when enabled in TMSK1 or TMSK2, in the Reference Manual's priority
  order, below IRQ. Writing 1 to a TFLG1 or TFLG2 bit clears it. An output compare changes its pin at the match
  as TCTL1 says (OC2 is PA6, OC3 PA5, OC4 PA4, OC5 PA3), and output compare 1 those that OC1M names, to OC1D's levels. A pin an output
  compare has keeps its level until the first match, and a write to PORTA does not change it. A 1 written to CFORC acts at the
  next timer count, without the flag. Wookie does not change the pins.
- SCI (section 9 of the manual): TxD is PD1 and RxD PD0 while TE and RE are set. Baud rate, 8 or 9 data bits, the double buffers, the preamble,
  breaks, the wakeup function, and TDRE, TC, RDRF, IDLE, OR, and FE with their clearing sequences and the interrupt at $FFD6. A byte
  written to SCDR without a read of SCSR before it is not sent, since TDRE stays set. NF never sets: the lines have no noise.
- SPI (section 8): the master in all four modes and rates, with SPIF, WCOL, and the mode fault, and the interrupt at $FFD8. A slave
  has no master to clock it. SCK, MOSI, and SS are outputs only where DDRD says so, and MISO reads PD2's level.
- A/D converter (section 12): a write to ADCTL starts four conversions, the first result 34 E cycles after the write and each of the others
  32 later, then CCF; SCAN and MULT work. Without ADPU in OPTION no result comes. Reserved channels read $00.
- With CONFIG $0C the COP timer is off, and only a programmer turns it on, so it is not simulated.
- TOC1-TOC4 and TI4/O5 reset to $FFFF, SPCR to $04, SCSR to $C0, INIT to $01, and CONFIG to $0C.
- Pulse accumulator (PACTL PAEN set): in event mode PACNT counts PA7 edges (falling when PEDGE = 0, rising when
  PEDGE = 1) and each sets PAIF; in gated mode PACNT counts every 64 E cycles while PA7 is high (PEDGE = 0) or low
  (PEDGE = 1), and the gate's closing sets PAIF. PACNT passing $FF sets PAOVF. Both request interrupts when enabled
  in TMSK2. Wookie counted PA7 edges the same way.
- The remaining registers store values but have no behavior. Wookie does not simulate the SCI, SPI, or A/D
  (writing SCDR, SPDR, or ADCTL there changes no flag).

In every mode but Briefcase, ports B and C are the external bus, as in the 68HC11's expanded mode and in Wookie:
PORTB, PORTC, and PORTCL read 0, even right after a write, and the display does not change. DDRC and PIOC still read
back what was written, and the other registers work as in Briefcase mode (`tests/Hc11Golden/probes/P_ports_*`).

#### Processor modes

| Mode | Memory | Program starts at |
|:--|:--|:--|
| Full Memory | all 64 KB | the first instruction |
| Briefcase | $0000-$01FF, $1000-$103F, $C000-$FFFF | the first instruction |
| Rug Warrior Bootstrap | $0000-$01FF, $1000-$103F, $8000-$FFFF | $0000 |
| Rug Warrior Expanded | $0000-$01FF, $1000-$103F, $8000-$FFFF | the first instruction |

The Rug Warrior modes are for the Rug Warrior robot board, a 68HC11 with 32 KB of external RAM at $8000-$FFFF. In
Bootstrap mode, as in the 68HC11's special bootstrap mode (where a program loaded into internal RAM runs from $0000),
the program starts at $0000, so it must be placed there. The memory maps and start addresses are the ones Wookie
uses.

Loading a program presets the vectors as Wookie does. In every mode, $FFFE holds the program's start address
($C000 in Rug Warrior Bootstrap mode). In Briefcase mode, each interrupt vector from $FFDA to $FFF6 points to a 3-byte
pseudo-vector in RAM ($00CA-$00F4), where a program puts a JMP to its routine. In Rug Warrior Bootstrap mode, as in the
68HC11's bootstrap mode, the CPU reads its vectors from $BFC0-$BFFF, and $BFDA-$BFF6 point to the same pseudo-vectors.
In Full Memory and Rug Warrior Expanded modes the interrupt vectors are not set (WookieQuirks.md, "Interrupt vectors
in each mode").

#### Illegal opcodes

An illegal opcode, including a fetch from memory the program never wrote, follows the Reference Manual (section 5.6.2)
when the program has set the illegal opcode vector at $FFF8: the registers are stacked with the address of the illegal
opcode as the return address, I is set, and execution continues at the vector. When the vector is not set, the
simulation stops with "Illegal opcode fetched at xxxx" and PC on the illegal opcode. Wookie always stops with the
message and does not use the vector.

### Help

- **Help tab**: "Using uCSim", a guide to the app (getting started, writing a program, addressing modes, assembler messages, Step,
  Back, Run, and Reset, breakpoints, the run-time errors, the panels, processor modes and the memory map, I/O,
  interrupts, the differences from Wookie, the Number Converter, cycles and timing, files, shortcuts, and the
  exercise checker); the assembler directives (ORG, EQU, FCB, FDB, FCC, RMB, BSZ, ZMB, FILL, END, OPT, PAGE, NAM, TTL,
  SPC); then every 68HC11 instruction with its operation, flag effects, and each addressing mode's syntax, opcode,
  bytes, and cycles; search by name or by words ("stack", "branch if", "directive"). All text is written for this
  project from the Freescale reference documents.
- **Explain** (under the List View): opens the Help entry for the next instruction while stepping.
- **Assembler messages** say what is wrong and, where it can tell, what to do. Each message appears under its line
  in the List View, and the first error is also in the status bar; double-clicking a message selects its line in
  the Source tab. Examples:
  - a mistyped mnemonic or directive: `LDDA` gives "Did you mean LDAA?", `ORGG` gives "Did you mean ORG?";
  - a mnemonic in column 1: "LDAA is in column 1, so it is read as a label ...; start the line with a tab";
  - an undefined label that differs from a defined one in case or by a typo: "Did you mean ONES? Labels are
    case-sensitive";
  - a duplicate label names the line that defined it first.
- **Warnings** for programs Wookie assembles without comment but that probably do not do what was meant: a space
  that ends the operand early (`LDAA # 5`, `LDAA COUNT + 1`), code or data that overwrites earlier bytes (two ORG
  lines that overlap), a value that does not fit in 16 bits, division by zero, a negative RMB/BSZ/ZMB/FILL count,
  and bytes that pass $FFFF.

### Exercise checker

The **Check Exercise** tab checks a program against an exercise described in a **exercise file** (JSON) and reports what passes.
It does not grade: there are no points or scores. Every result says that passing the checks does not mean an exercise is
complete or correct, and shows the exercise file's `notChecked` text (what the exercise requires that the file does not
check). No exercise is built into uCSim; the program supplies general checks, and each exercise file turns on the ones it
needs.

An exercise is for one processor, named by its `processor` field: `hc11` (the 68HC11, also when the field is missing),
`avr` (the ATmega328P), `rv32imc` (the ESP32-C3), or `cortex-m0plus` (the RP2040). The app checks it with that processor chosen in the toolbar, and otherwise says which one to
choose. For the ATmega328P, a program ends when main returns or at a loop that nothing interrupts, where the table below
says STOP; `set` changes `.byte`, `.word`, `.space`, `.ascii`, `.equ`, `NAME =`, and `#define` lines; outputs can be
`@R0` to `@R31`, `@X`, `@Y`, `@Z`, `@SP`, and `@SREG`; a value of two bytes has its low byte first in memory; the header
is the leading `;`, `//`, or `/* */` comments; and a subroutine starts at its label, which `orgPattern` matches, and ends
at the next `.global` or section, or at the line `endPattern` matches, with RET counted for RTS. `maxStop` and
`insDesOnlyInSubroutine` are the 68HC11's alone, and an error in an exercise for another processor.

The Check Exercise tab has three parts:

- **Check my program**: checks the program in the Source tab against the chosen exercise. Each check shows pass or
  not passed, the details, and the exercise file's hint for a check that did not pass. Each test case shows expected and
  actual values.
- **Exercise file**: an editor for the open exercise file next to the full format reference. **New exercise** puts a starter exercise
  in the editor, **Apply** uses the edited text, and **Save exercise file...** saves it. Anyone can add test cases
  here.
- **Check many programs**: checks a .zip of programs (every .asm, .S, and .s file inside; for example, all submissions downloaded
  from a learning management system) or several assembly files, and lists checks passed, cases passed, and the checks not passed for each program. Select a program to see
  its full report. An optional reference solution supplies the expected outputs for cases without expected values
  (random cases); the random seed (default 1) gives every program the same random values. When a file name has the
  form `name_..._file.asm`, the part before the first `_` is shown as the submitter's name. **Save results
  (.csv)...** and **Save all reports (.zip)...** save the results.

#### Complete and shared exercise files

An exercise file can check more than its author wants to share (for example hidden test cases). Keep a complete file
for checking and give others a separate, shorter file.

#### Loading an exercise file

1. **Open exercise file...** on the Check Exercise tab. The app remembers the file for the next start (the browser version
   keeps it in the browser's local storage; the desktop version in the user's application-data folder).
2. Browser version: a file named `exercises.json` next to `index.html` on the web site that hosts the app loads at start.
   Put an exercise file there, so users do not need to open anything.
3. Desktop version: a file named `exercises.json` next to the program loads at start.

An exercise's `detect` pattern selects it automatically, for example from a header line "* Largest value".

##### The example exercise file

- `tests/Hc11Programs/examples.json`: two example exercises, "Largest value in a table" and "Count the one bits with a subroutine",
  that use most fields. Their reference programs are `tests/Hc11Programs/largest.asm` and `tests/Hc11Programs/bitcount.asm`.

#### General checks

Each runs only when the exercise file sets its field. The format reference in the app (and `src/UBoardSim.Ucsim/Checking/ExerciseFileFormat.cs`)
describes every field.

| Check | Exercise file fields | How it is decided |
|:--|:--|:--|
| Assembler errors and warnings | (always) | any message from the assembler |
| Results | `outputs`, `cases` | each test case is run to STOP and the outputs (registers such as `@A`, `@D`, `@CCR`, or memory at labels) are compared with the expected values |
| Simulator errors | `cases` | any run-time error, or no STOP, in a results test case |
| Inputs changed | `inputs` | the input bytes after STOP differ from before |
| Stack balanced | `stackBalanced` | SP back at its LDS value at STOP |
| Closed stack | `noClosedStack` | 68HC11: an instruction other than a push, a pull, a call, or a return reads or writes a byte between SP and the lowest place SP has been |
| Header fields | `header.fields` | each field's regular expression must match a line of the leading comment block |
| Description, pseudocode | `header.requireDescription`, `requirePseudocode`, headings, minimum words or lines | text under the heading in the header |
| Pseudocode constructs | `header.forbiddenInPseudocode` | regular expressions that must not match a pseudocode line |
| Comments | `minCommentPercent`, `countGroupComments` | share of instructions with a comment; with `countGroupComments`, a comment on the adjacent instruction line also counts |
| Branch labels | `branchLabelPattern` | every branch or JMP target must match; JSR and BSR targets are exempt |
| Forbidden or required instructions | `forbiddenMnemonics`, `requiredMnemonics` | mnemonics used in the program |
| STOP count | `maxStop` | at least one and at most this many |
| Hard-coded addresses | `noHardcodedAddresses` | a number as a direct or extended operand (`LDAA $B000`), or a number of $0100 or more loaded into X or Y |
| Required lines | `requiredLines` | regular expressions that must match a line (for example a template's data section) |
| Subroutine | `subroutine` | number of RTS in the subroutine section; reads or writes of main-program labels by subroutine instructions; writes outside the stack (`noStaticVariables`); INS and DES outside the subroutine; how far SP is below its place before the call after each RTS (`resultBytesOnStack`, for a result passed over the stack) |

A misspelled field name in an exercise file is reported as an error, so a typo does not silently turn a check off.

### Strict Motorola syntax

No single official assembler syntax exists for the 68HC11: Motorola's Reference Manual defines mnemonics and
operand forms, and each assembler chose its own field rules. The **Strict Motorola syntax** switch (and `--strict`
on the command line) adds two checks:

1. Only mnemonics from the Motorola 68HC11 instruction set. The alternate mnemonics (CMPD, CMPX, CMPY, LDA,
   LDB, STA, STB) are errors that name the official mnemonic.
2. No spaces inside an operand field, because the Motorola AS11 assembler separates fields with whitespace.
   `FCB 0, 1, 5` is an error; write `FCB 0,1,5`.

With the switch off, uCSim also accepts those alternate mnemonics and spaces after the commas in FCB and FDB
lists (`FCB 3, 9, 27`). The switch changes only how the assembler reads the source; it does not change how
instructions run. With Wookie behavior it also makes commas between bit-instruction operands (`BSET $10,$80`) an
error rather than Wookie's bytes and a warning; with the Motorola spec they are always an error.

### STOP and the S bit

On a 68HC11, reset sets the S bit of the CCR, and STOP does nothing while S is set; a program clears S (TPA,
ANDA #$7F, TAP) before STOP can stop the clock. The labs end every program with STOP, so uCSim's **STOP ends the
program** setting is on by default: STOP halts the simulation whatever S holds. Reset gives CCR = $D0 either way (with Wookie
behavior and the setting on, $50, as in Wookie). With it off, uCSim follows the chip in either behavior: a STOP
with S set does nothing and the program runs on, and the status line names the first STOP that did so. The exercise
checker always runs with STOP ending the program.

### Mistakes the simulator reports

A program that is wrong should not seem right because the simulator starts from zeros. These checks go beyond a 68HC11, which would
run on with whatever its registers held (`Simulator.CheckMistakes`; Wookie behavior has none of them):

- **A register or flag without a value.** Reset sets only S, X, I, and PC. An instruction that computes with, stores, or branches on A, B,
  X, Y, or N, Z, V, C, or H before the program sets it stops with "STD uses register B, which has no value yet". Pushing, pulling,
  exchanging, and an interrupt's saving and restoring carry "no value" along without an error (`RegisterValues`). A value typed
  into the register counts as set.
- **Data that runs.** An instruction fetched from an address the program filled with FCB, FDB, or FCC stops with "This is data, not an instruction".
- **Bytes left on the stack.** At STOP, a note gives their number.

`ErrorExplainer` adds to each run-time error what the program's lines and the simulator's state show to be the likely cause: a missing STOP
or RTS, a forgotten `#`, a variable never stored, a loop that passes the end of its table, a pointer that holds a value and not an address, or
a mode without memory there. The assembler also warns about a 2-byte instruction on a 1-byte variable, a store to a label with no
RMB, and a store over an instruction.

The ATmega328P, the ESP32-C3, and the RP2040 have the same kind of checks (`ReplayedProcessor.Mistakes.cs`, on in every program;
`CheckMistakes` turns them off for tests of single instructions):

- **A register or flag without a value.** The start-up code sets only r1 on the ATmega328P, ra, sp, gp, and tp on the ESP32-C3, and sp and lr
  on the RP2040. The first instruction that needs another one stops the program: "ADD uses r16, which has no value yet". Each
  processor's `RegisterUse` table says what an instruction needs and sets. Moves, saving on the stack, and an exception's
  own saving carry "no value" along, and clearing a register by itself (`eor r16, r16`) needs none.
- **Return addresses.** A `ret` that takes other bytes than its call pushed, and a return through `ra` or `lr` to a call that has returned
  already. An address the program pushed or computed itself is a jump, and passes.
- **Data that runs, and running on into a subroutine**, once the program has called it and all calls have returned. A main program that
  falls into its subroutine on purpose, to run it a second time, stops here too.
- **Past the end of a table.** The start-up code fills .data with zeros up to the next word. These bytes count as never written.
- **Bytes left on the stack** when main returns, as a note, on the ESP32-C3 and the RP2040.

The ATmega328P's assembler adds what avr-gcc does not say: a register's name where an I/O address belongs (`out PORTB, r16` without
`_SFR_IO_ADDR` reaches another register), `lds` and `sts` with a label in flash, and the address of a variable in `ldi`.

What cannot be reported is a mistake that the program's data never reaches: a signed branch in place of an unsigned one gives the right
result while every value is below 128. The exercise checker's cases are for those.

The stack checks are uCSim's own as well: a 68HC11 pulls whatever is above SP. When a person types SP, the bytes above it that hold values count as
on the stack (`Simulator.StackTyped`), so one PULX or RTS can be tried on starting values typed in or placed with FCB. Wookie answers a typed SP with
"stack undefined" until the program's LDS has run.

### Where the behavior comes from

- **Opcodes, lengths, cycles, and flag effects** are generated (`tools/hc11_opcodes/gen_opcodes.py`) from Table 1 of the
  Freescale *M68HC11E Series Programming Reference Guide* (M68HC11ERG Rev. 2.1).
- **Assembler syntax** follows the *Motorola Freeware 8-Bit Cross Assemblers User's Manual* (AS11): fields
  separated by whitespace, `*` comment lines, case-sensitive labels, `$` `%` `@` `'` constants, space-separated
  bit-instruction operands, and the directives BSZ, EQU, FCB, FCC, FDB, FILL, ORG, RMB, and ZMB, plus END as Wookie accepts it. Where Wookie 2.3.6 behaves differently, uCSim follows Wookie (see "Checked by
  running Wookie" below).
- **Alternate mnemonics**: LDA, LDB, STA, STB, CMPD, CMPX, CMPY, ORA, ORB, LDAD, and STAD, the set Wookie 2.3.6
  accepts.
- **Messages**: messages Wookie shows use Wookie's wording ("Unrecognized Mnemonic", "Symbol undefined",
  "Phasing Error" for a label defined twice, "DID NOT ASSEMBLE!!!", "Errors encountered", and the five run-time
  errors). All other messages are uCSim's own wording.
- **Simulator behavior** (processor modes, run-time errors, Stack window labels, breakpoints, port windows, IRQ)
  follows what Wookie 2.3.6 did with test programs.
- Nothing was taken from the Wookie program file, and no code from Wookie, AS11, or any other simulator is used.
  Wookie was used only as a black box: test programs were assembled and run in it, and its listings, S-records,
  windows, and messages were compared with uCSim's.

### The processor interface

`UBoardSim.Ucsim.Processors.IProcessor` is what the app, the exercise checker, and `ucsim --processor` use of a
processor, so a second processor needs an adapter, not changes to the app:

- assembling (`Assemble` gives an `AssembledProgram` of `ProgramLine`s with their messages, the coloring's fields, and
  what the checker needs: the official mnemonic, a branch's target label, calls, and addresses written as numbers),
  the List View's rows (`Listing`), the listing and object files, and the mode's memory map;
- loading, `Step`, `Run`, `StepBack`, instruction and register or variable breakpoints, and the interrupt lines;
- the registers as `ProcessorRegister`s (name, short name, width, role, and the flags register's named bits), memory
  in one or more `MemorySpace`s (the 68HC11 has one; the AVR will have data and program spaces, the program space
  counting words), Variable Watch, and the stack;
- `SaveState` and `RestoreState`;
- the instruction reference (`IInstructionReference`: the Help tab's entries, the Source editor's tips, and the line
  under the List View) and the explanation of the last step;
- the modes and on or off options Settings shows, and the panels of the processor's peripherals;
- the debug target: `Execution` (`CoreExecutionControl`, halting before an instruction, as GDB's breakpoints do) and
  the core family's `I<Prefix>DebugTarget`.

`ProcessorCatalog` lists the processors in the selector's order and makes the available ones. `Hc11Processor` is the
68HC11's adapter over `Hc11Assembler` and `UBoardSim.Mc68hc11`'s `Simulator`.

### Verification

- `Hc11WookieGoldenTests` and `Hc11WookieQuirkTests` (see [Tests](tests.md)), plus `Hc11FeatureTests` and
  `UcsimTests`. The feature tests cover every table entry round-tripped through the assembler, flag effects checked against
  the Freescale table for every opcode from 200 random states each, the example programs, strict mode, each Wookie
  run-time error, and the exercise checker: each example reference program passes every check of its exercise, and
  faulty variants made from them (MUL, a wrong branch label, a changed input, a hard-coded address, two STOPs, a
  missing header field, goto in the pseudocode, a changed data line, a signed compare, a missing CMPA, an assembler
  error, a subroutine reading main-program data, a subroutine writing a variable, an 8-bit index with ABX, a byte
  left on the stack, two RTS, INS and DES in the main program, no JSR) each fail the intended check. Checking many
  programs is tested on a .zip (names, a Latin-1 file, the CSV, and the reports .zip).
- `tools/hc11_opcodes/difftest.py`: runs every opcode from random states through this CPU and through the independent
  Python emulator `m68hc11` (PyPI, Apache-2.0) and compares registers, flags, memory writes, and cycles.
  In 12,200 cases there were 4 kinds of disagreement, and in each the Freescale Reference Manual
  (M68HC11RM Rev. 6.1) supports this implementation:
  LDY/STY extended take 6 cycles; RTI cannot set the X bit; FDIV overflow gives quotient $FFFF.
- `tests/UBoardSim.Ucsim.App.Tests` runs the main window without a screen: it assembles a program, steps it to STOP,
  steps back, shows help and the number converter, and checks a program against an exercise file. The desktop and
  browser builds compile.

### Wookie behavior and Motorola spec

Wookie 2.3.6 disagrees with the Motorola reference manual in a few places: some condition-code results (TAB, TBA,
EOR, the right shifts, BCLR, SBC), DAA on values that are not BCD sums, ASR n,Y, some cycle counts, 16-bit reads of
TCNT, the timer flags after reset, its stack checks, and how it reads two kinds of source lines. uCSim has two
behaviors:

- **Motorola spec** (the default): the results the Motorola manual gives.
- **Wookie behavior**: the same results as Wookie, so a program gives the same answer in uCSim as in Wookie.

The app uses Motorola spec and does not offer the choice: the Behavior setting is hidden, and a Behavior saved by an
earlier version is ignored. To offer it again in Settings, make `BehaviorChoiceVisible` in
`src/UBoardSim.Ucsim.App/ViewModels/MainViewModel.cs` return true. On the command line, `--wookie` selects Wookie behavior.
The quirk tests run each program with both behaviors, and so do the Wookie golden tests: with Wookie behavior every
golden must give Wookie's results, and with Motorola spec it must give them too except where the golden's `.spec` file
gives the Motorola documents' result instead. Each `.spec` file names the quirks that explain it, so a program differs
from Wookie in the default behavior only where a documented quirk says it should.

`tools/measurements/wookie/WookieQuirks.md` lists every difference, and `tests/Hc11Quirks` has a short program with notes for each one that
shows it in Wookie.

### Differences from Wookie

Deliberate:

- Where Wookie disagrees with the Motorola manual, uCSim follows the manual (see "Wookie behavior and Motorola
  spec" and WookieQuirks.md). For example, MUL takes 10 cycles (Wookie: 11), TAB and TBA clear N and Z when the value
  calls for it, and TFLG1 and TFLG2 are $00 after reset.
- Variable Watch shows every element of an FCB or FDB table (up to 8 rows), one byte or one word per row. Wookie
  splits a list only where a comma is followed by a space, so `TABLE FCB 23,7,91,42,64` is one row holding $17, and
  `FCB 23, 7, 91` becomes 2-byte rows that combine separate bytes ($1707, $5B). RMB rows are the same as Wookie's.
- Panels are arranged in columns in one window instead of separate floating windows, so the layout works on a tablet
  and can be rearranged; uCSim saves the layout and the other settings automatically instead of with Wookie's
  Window menu.
- Variable Watch values are edited in place instead of in Wookie's Modify dialog, and each row has its own Delete
  button.
- The Memory panel fades bytes that have never been written, to make "Reading from uninitialized memory" errors
  easier to understand.
- uCSim warns about expressions that Wookie evaluates silently in a surprising way (`3*4` is 3, `(2+3)*4` is 0,
  `0x1F` is 0) and about immediate or direct values that do not fit; in strict mode these are errors. It also warns
  about the other mistakes listed under "Help" above, and adds suggestions to Wookie's error messages.
- Bit-instruction operands separated by commas (`BSET $10,$80`) are an error, with a message that says to use
  spaces. Wookie reads the line as an indexed instruction with a different mask. With Wookie behavior, uCSim
  produces Wookie's bytes and a warning instead, unless strict syntax is on (WookieQuirks.md).
- An illegal opcode takes the illegal opcode trap when the program sets its vector (see "Illegal opcodes"); Wookie
  ignores the vector. Without the vector, PC stays on the opcode; Wookie moves PC past it.
- Messages Wookie does not have use uCSim's own wording.
- The 14-segment characters are uCSim's own drawings. Wookie shows `&` for `@` and `@` for `&`; uCSim shows each
  as itself.
- **Reset** reloads the program into memory (restoring FCB data the program may have changed) and resets the CPU.
- **Where the program starts**: Reset sets PC from the reset vector at $FFFE-$FFFF, as the 68HC11 does at power-on
  or reset, and so does Assemble. After Assemble, Wookie (and uCSim's Wookie behavior) sets PC to the first
  instruction in the source (the first line that is not a directive such as ORG, FCB, or RMB). Loading presets $FFFE
  to the first instruction, so the two agree unless the program sets the reset vector itself (ORG $FFFE / FDB START).
  See WookieQuirks.md. In Rug Warrior Bootstrap mode the program starts at $0000.
- In Briefcase mode, program bytes at unmapped addresses are not loaded, and the status bar says so.

Wookie behavior not reproduced (rare cases):

- Wookie adds an empty listing line when a carriage return and line feed straddle a 4,096-byte block of the source
  file, so its listing line numbers are one higher from there on. The addresses and bytes are the same.
- Wookie does not end a line at a carriage return by itself (some editors leave CR CR LF line ends); it reads the
  next line as part of that one. uCSim ends a line at each carriage return.
- In Rug Warrior Bootstrap mode, Wookie's XIRQ vector ($BFF4) holds $F16C instead of $00F1, and the bytes of
  $BF00-$BFFF it does not set hold leftover text that reads without an error (WookieQuirks.md).

Not implemented: printing (uCSim saves the
source and the listing, which any editor can print).

### Checked by running Wookie

Wookie 2.3.6 was run under Wine with about 200 test programs (the Wookie golden tests and the probes; `tools/measurements/wookie/goldens/README.md` says how), and uCSim
was changed to match it:

- **Listing and S-records**: the same listing layout (29-column prefix, source kept as typed, symbol table,
  "DID NOT ASSEMBLE!!!" and "N Error(s) encountered"), CRLF line ends, and S1 records of 32 bytes followed by
  `S9030000FC`. On 68 assembler test files, uCSim's addresses, bytes, and S-records agree with Wookie's, and
  uCSim reports a message on every line where Wookie reports one (the Wookie assembler golden tests).
- **Instructions**: about 3,900 one-instruction test cases plus 22 programs that run an instruction on all 256
  operand values give the same registers, flags, memory, and cycles as Wookie (the Wookie instruction golden tests).
- **Comments**: a `*` or `;` where the mnemonic would start (after a tab, spaces, or a label) begins a comment; a label
  before it is defined at the address of the next instruction (golden tests P15 and P16).
- **Expressions**: + - / % & | ^ evaluated left to right, with a leading unary minus. Evaluation stops at `*`, `(`,
  `<`, `>`, or `~`, and a missing operand counts as 0 (`LDAA` assembles as `96 00`).
- **Directives**: END does not stop assembly; NAM, TTL, SPC, and OPT are ignored; an FCB value over 255 is an
  error; an EQU with a forward reference is an error.
- **PAGE** starts a new listing page: the PAGE line is replaced by a form feed, the file name, 35 spaces, and
  `page   2` (3, ...); a label on the PAGE line is defined.
- **Errors in the program**: a branch out of range assembles as `$FE`; an index offset outside 0-255 is an error; a
  label on a line with an unrecognized mnemonic is not defined.
- **Registers at reset**: A, B, X, Y, SP = 0, CCR = $50 (X and I set), PC = the program start. uCSim gives CCR = $D0, as the chip does, unless Wookie behavior is on.
- **STOP**: the simulation halts with PC on the STOP instruction (see [STOP and the S bit](#stop-and-the-s-bit)).
- **Run-time errors** read "Instruction at c002: Reading from uninitialized memory at b000." The faulting
  instruction completes (an uninitialized byte reads as 0) and PC moves past it.
- **Keypad**: rows, columns, the DDRC rule, and momentary keys (`tools/measurements/wookie/T16b_keypad_rows.asm`).
- **I/O**: the port, timer, display, and Full Memory behavior described under "I/O behavior" above.
- **Variable Watch** buttons (Add, Modify, Delete, Base), **Register Watch** Modify, the **pulse accumulator** (PA7
  edges counted in PACNT), and the RTI interrupt rate (64 RTI interrupts in 8 timer overflows, as the manual gives).
- **Variable Watch** rows (uCSim keeps Wookie's RMB rows; its FCB and FDB rows differ on purpose), the **Rug Warrior** memory maps and start addresses, the display's character set, and the
  Memory window's Show ASCII column.
