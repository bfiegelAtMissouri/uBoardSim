# Assemblers, disassemblers, and debuggers

## Assembler

`AvrAssembler.Assemble` assembles a program in GNU as syntax, for the ATmega328P or for a chip given as an
`AvrChipConfig` (its flash size and its instructions), and returns the bytes, an
Intel HEX file, a listing (each line's address and bytes), the symbols, and the errors and warnings with their line
numbers. Labels are flash byte addresses starting at 0, as avr-ld places `.text`.

What it accepts, as GNU as does:

- Comments: `;` to the end of the line, `#` at the start of a line that is not one of the directives below, `/* ... */`,
  and `//`, as in a `.S` file.
- The C preprocessor's directives, as avr-gcc runs them on a `.S` file: `#include <avr/io.h>` for the names of the chip's
  registers, bits, interrupt vectors, and memory sizes (`out _SFR_IO_ADDR(PORTB), r16`, `sbi _SFR_IO_ADDR(DDRB), DDB5`,
  `sts TCCR1B, r16`, `ldi r16, hi8(RAMEND)`), `_BV`, and `__SFR_OFFSET` (defined as 0 before the include, `out PORTB,
  r16`); `#define`, with parameters too, and `#undef`; `#if`, `#ifdef`, `#ifndef`, `#elif`, `#else`, and `#endif`; and
  `#error`. A name used without the include is reported with the line to add.
- `$` separates two statements on one line.
- Numbers: decimal, `0x` hexadecimal, `0b` binary, `0` octal, and character constants such as `'A'` and `'\n'`.
- Labels (case-sensitive) and numeric local labels (`1:` with `1b` and `1f`).
- Expressions with GNU as precedence, which differs from C (`1<<3+1` is 9), and `lo8`, `hi8`, `hh8` (`hlo8`),
  `hhi8`, `pm`, `gs`, `pm_lo8`, `pm_hi8`, and `pm_hh8`. A comparison gives -1 for true.
- `.` is the address of the next instruction in an instruction's operands (so `rjmp .-2` jumps to itself), and the
  current address in a data directive.
- Directives: `.org` and `. = address` (forward only; pads with 0 or the fill value), `.byte`, `.word`/`.short`/`.hword`/`.2byte`,
  `.long`/`.int`/`.4byte`, `.quad`/`.8byte`, `.ascii`, `.asciz`/`.string`, `.space`/`.skip`/`.zero`, `.align`/`.p2align`, `.balign`,
  `.equ`/`.set`/`=`, `.equiv`/`.eqv`/`==`, `.text`, `.data`, `.section` (`.text`, `.data`, `.bss`, `.noinit`, and `.progmem.data`), `.pushsection`,
  `.popsection`, `.previous`, `.comm`, `.lcomm`,
  `.global`, `.end`, [those for data](ucsim.md#macros-and-included-files) that uCSim's other assemblers have too (`AssemblyData`), and, with no effect, those for the
  linker, the debugger, and a printed listing, such as `.type`, `.size`, `.weak`, and `.title`.
- [Macros, repeats, conditions, and included files](ucsim.md#macros-and-included-files). A file is looked for in the folder of the
  program's own file, in uBoardSim too. `AssemblyResult.Expansions` lists what they put in the program (`AssemblyExpander`).
- Tables in flash: `.section .progmem.data`, which goes between the interrupt vectors and the start-up code, as avr-ld has it.
- Variables in SRAM: `.data` (with values), `.section .bss`, `.section .noinit`, `.comm`, and `.lcomm`, at the addresses
  avr-ld gives them. `AssemblyResult.Variables` lists them.
- A program with `.global main` gets what avr-gcc links around it, byte for byte (`AvrStartup`): the interrupt vectors,
  which run a `.global` routine such as `TIMER0_OVF_vect`; the code that sets the stack pointer and calls `main`; and an
  endless loop after `main` returns. A program without a global `main` stays as it is, from address 0, as with
  `-nostartfiles`.
- As with avr-gcc, the values of `.data` are copied from flash only when the program has `.global __do_copy_data` (the C
  compiler adds it to its own output), and `.bss` is cleared only with `.global __do_clear_bss`. The assembler warns, as
  avr-gcc does not, when nothing copies `.data`, and when an interrupt routine is not `.global` and so never runs.

Where it differs from avr-as 2.26:

- It reports as errors some values that avr-as accepts or only warns about: an 8-bit constant outside -128 to 255
  (such as `ldi r16, 256`), and a data address above 0xFFFF for LDS or STS.
- It rejects the instructions the chip does not have, as avr-as does for the chip's `-mmcu`: no simulated ATtiny has
  MUL, MULS, MULSU, FMUL, FMULS, FMULSU, JMP, or CALL; the ATmega48PA and ATmega88PA have no JMP or CALL; only the
  ATmega2560 has ELPM, EIJMP, and EICALL; and no simulated chip has DES, XCH, LAC, LAS, or LAT. The app assembles for
  the board's or bare chip's microcontroller.
- It accepts the byte-select functions in data directives (`.byte lo8(x)`), which avr-as 2.26 does not.
- The only headers it has are `<avr/io.h>`, `<avr/interrupt.h>`, and `<avr/sfr_defs.h>`. It has no sections of other names,
  among them `.eeprom` and `.rodata`. Lines of `.text.fast` and `.text` stay in their order, where avr-ld puts each section's
  together. An `.if` can compare the distance between two labels where avr-as finds it not constant. An `#if`'s expression has GNU as's operator precedence, not C's, and `#` before a macro's parameter does not make a string.

It warns, as avr-as does, when LD, ST, or LPM uses half of the pointer register pair as the data register with
post-increment or pre-decrement, which the AVR Instruction Set Manual says is undefined.

## Disassembler and debugger

`AvrDisassembler.Disassemble` turns one instruction into its mnemonic, operands, and comment, and `Text` gives the
line as avr-objdump prints it (for example `breq	.-2      	;  0x39c`). Where an opcode has two names (BRCS and
BRLO, ADD and LSL), it uses avr-objdump's. `IsOn(instructions)` says whether a chip with those instruction groups
(`AvrChipConfig.Instructions`) has the instruction; it is false for words that are not instructions (`.word`).
`OnAtmega328P` is `IsOn` for the ATmega328P.
`DisassembleRange` disassembles flash from start to end, as avr-objdump -d does.

`AvrDebugger` runs a board one step at a time (`new AvrDebugger(uno.Cpu, uno.Step)`):

- Breakpoints on instruction addresses (flash byte addresses, as in a listing). A run stops before the instruction
  at a breakpoint, and the next run starts by running it.
- The BREAK instruction stops a run; continuing runs it as NOP, as the ATmega328P does with on-chip debugging off.
- Data watches stop a run when a register, I/O register, or SRAM byte changes value.
- Step runs one instruction, into calls and into an interrupt routine if one is taken. Step over runs a CALL,
  RCALL, or ICALL until it returns to the next instruction at the same stack depth. Step out runs until a RET or
  RETI leaves the current routine.
- A run stops at an instruction the chip does not have (see "Instructions" under "Differences from avr8js").
- A run stops at a cycle limit, or when `Pause` is called from another thread.

While a design runs on the desktop, each microcontroller, an AVR, a Pico, a XIAO, or a Feather, has a GDB server: the first (in the order of the parts'
names) on localhost port 3333, the next on 3334, and so on, as the status line lists. avr-gdb, or a debugger in VS
Code that runs it, connects with `target remote localhost:3333` and debugs the program from its ELF file, with the
sketch's source, breakpoints, `next` and `step`, variables, and watchpoints. Connecting halts the microcontroller, and
while it is halted the whole design waits, its time standing still. `load` writes the ELF file's program into the
flash, and `monitor reset` resets the microcontroller and leaves it halted at its reset address. With a debugger
connected, BREAK halts the microcontroller, as it does with on-chip debugging; disconnecting lets it run again. The
server (`GdbServer` with `AvrGdbStub`) speaks GDB's remote serial protocol: registers r0 to r31, SREG, SP, and PC (a
byte address), memory as avr-gdb addresses it (the flash from 0, the data space from 0x800000, the EEPROM from
0x810000), software and hardware breakpoints, and write, read, and access watchpoints on data addresses, which an
instruction's load or store sets off (a PUSH, a POP, or a CALL's return address does not). The browser version has
no GDB server.

**Program > Set up debugging in VS Code and the Arduino IDE** (`DebugSetup`) writes what the editors need to debug the selected
board, into the folder of its sketch: a configuration "uBoardSim: NAME" in `.vscode/launch.json` and, for a Pico, a XIAO,
or a Feather, the board's entries in `debug_custom.json`, which the Arduino IDE 2 reads. Whatever else is in the two files
stays. To debug a sketch:

1. In the Arduino IDE, turn on **Sketch > Optimize for Debugging** and choose **Sketch > Export Compiled Binary**. The
   sketch's `build` folder then has the program and, beside it, the ELF file that names its lines and variables.
2. Load that program into the board in uBoardSim, choose the menu command, and run the design.
3. In VS Code, with Microsoft's C/C++ extension, open the sketch's folder and start "uBoardSim: NAME" in Run and Debug. In
   the Arduino IDE, press Start Debugging. While `debug_custom.json` is in the folder, that debugs the board in uBoardSim,
   not a real one; delete the file to debug a real one.

The debugger does not load the program: after changing the sketch, export it and load it again. The command uses the
newest GDB of the board's Arduino platform. Arduino's AVR platform has none for Windows or the Mac, so an Uno, a Mega, or a bare AVR
needs avr-gdb installed, and is debugged in VS Code only: the Arduino IDE does not debug AVR boards. The debug adapters of VS Code's
C/C++ extension (1.36.0) and of the Arduino IDE 2.3.11 (cortex-debug 1.5.1, started by the IDE's own extension) were each
run, with the files the command wrote, against a Pico, a XIAO ESP32C3, and a Feather in a design, and VS Code's against an
Uno with avr-gdb 16.2: a breakpoint in a function of the sketch, its variables, a step, a step out, the breakpoint again, a
pause, and disconnecting. The editors' windows were not clicked through. A step out of `loop()` on an Uno can take minutes:
the compiler puts `loop()` and `delay()` into `main()`, and GDB leaves such a function one instruction at a time, the delay
included. A breakpoint is quicker.

A Feather's CircuitPython program is debugged in VS Code with Microsoft's Python extension, line by line in the student's own
code:

1. Select the Feather and choose the same menu command. It writes `.vscode/launch.json` beside `code.py` and turns on
   **Program > Pause CircuitPython code at breakpoints**.
2. Run the design (stop it first if it is running).
3. In VS Code, open the folder that holds `code.py`, click left of a line's number to set a breakpoint (a red dot; without the
   Python extension VS Code sets none in a .py file), and start "uBoardSim: NAME (CircuitPython)" in Run and Debug. Continue, Step Over, Step Into, Step Out, Pause, the Variables
   panel, a variable's value under the pointer, and any expression in Watch work. A breakpoint can have a condition (right-click
   its red dot), and one whose condition fails with an error stops. The Variables panel changes a global variable's value. To stop at a line that runs once at the start, press the board's
   RESET after VS Code connects.

The student's own modules beside `code.py` stop at breakpoints too. While the program is stopped, the whole design waits. Saving
one of these files runs the program anew, with the breakpoints where they were. The
files are never changed: the board runs copies of them with a check before each statement (`PythonInstrumenter`), and a small module on the
CIRCUITPY drive that holds a flag for each line and reports the variables (`PythonMailbox`). It is all ordinary Python, so
nothing depends on the CircuitPython release. A check takes about 2 µs, measured on a real Feather too: a loop of arithmetic takes 2.7
times as long, which matters little to a program that mostly waits. With the menu item off, the program runs as it is.
`PythonDebugServer` speaks the Debug Adapter Protocol, on port 3433 for the first program and the next ports for others. VS Code
1.149.1 with the Python Debugger extension 2026.6.0 was run against the six-board example: a breakpoint, steps, the variables, and
disconnecting. Limits:

- Adafruit's libraries, `boot.py`, and modules in folders run without stopping.
- An expression in Watch or in a condition is worked out by the board's own Python, so one that calls a function does what the function
  does.
- The call stack shows the function that is stopped, not its callers: Python on the board has no way to ask for them.
- In a function, a variable that first gets its value in an `if`, a loop, or another block is listed only within that
  block, and one that a `del` or an `except ... as` names is not listed. A function's own
  variables cannot be changed.
- The board's own window has no debugger; a design does.

The Pico window has a GDB server too while its board runs: on port 3333, or the next free port when a running design has
that one, as its status line shows. arm-none-eabi-gdb (or gdb-multiarch) connects with `target remote localhost:3333`
(or `target extended-remote`) and debugs the program from its ELF file. Each core is a thread (thread 1 is core 0). A
halt stops both cores together, as OpenOCD's SMP configuration of the two chips does, while the rest of the chip goes on
as it does on the board: time passes, and the clocks, PWM, PIO, DMA, the UARTs, and the other peripherals run. The
timers (DBGPAUSE), the watchdog's countdown (CTRL.PAUSE_DBG0 and PAUSE_DBG1), and on the RP2350 the RISC-V platform
timer (MTIME_CTRL.DBGPAUSE_CORE0 and DBGPAUSE_CORE1) pause while the cores are halted, as their reset values choose,
unless the program clears those bits; SysTick does not count. A RISC-V program on a Pico 2 is debugged with riscv32-unknown-elf-gdb instead: once the ROM has changed the architecture,
the server describes the Hazard3 cores. The server (`GdbServer` with `ArmGdbStub`) gives GDB a
target description with the M-profile registers (r0 to r12, sp, lr, pc, and xpsr), the chip's address map (writes into
the flash's XIP window at 0x10000000 program the flash, so `load` works), software and hardware breakpoints, and write,
read, and access watchpoints, which a core's loads and stores set off, its exception stacking included (its instruction
fetches and DMA do not). With a debugger connected, BKPT halts the chip with the PC at the BKPT, as halting debug does,
and continuing there halts again until the debugger moves the PC past it. `monitor reset` (also `monitor reset halt` and
`monitor reset init`, as OpenOCD has them) resets the chip and leaves it halted in the boot ROM; `monitor halt` and
`monitor gdb_sync`, which the ESP32 platform's settings send, work as OpenOCD's. The cores run
instruction by instruction, whichever is behind, and a single step of one core lets the other run
until the step is done. Pausing the window stops the server answering until Run.

The Feather and DLC32 windows have a GDB server too while their boards run, on port 3333 or the next free port, for
Espressif's GDB (xtensa-esp32s3-elf-gdb for the Feather's ESP32-S3, xtensa-esp32-elf-gdb for the DLC32's ESP32, from
ESP-IDF's tools or the Arduino ESP32 platform), which connects with `target remote localhost:3333` and debugs the
program from its ELF file. The server (`GdbServer` with `XtensaGdbStub`) gives GDB its 'g' packet in the order
Espressif's GDB has for each chip (`XtensaGdbRegisters`, which `tools/gen_xtensa_gdb_registers.py` writes from that
GDB): the PC, the 64 physical address registers, the special and user registers, and the floating-point registers;
the debug, trace, and performance-monitor registers and the ESP32-S3's 128-bit Q registers read 0. Each core is a
thread; breakpoints, BREAK and BREAK.N, steps, and watchpoints work as on the Pico. A halt stops both cores and their
cycle counters (CCOUNT) while time and the peripherals go on, and it disables the timer group and RTC watchdogs, as
Espressif's OpenOCD does at each halt, so a long halt does not reset the chip; they stay disabled after the debugger
continues, as with OpenOCD. A step can enter an interrupt handler. GDB's `load` does not program the flash: the window
loads the program.

The XIAO ESP32C3 window has a GDB server too while its board runs, on port 3333 or the next free port, for
Espressif's riscv32-esp-elf-gdb (from ESP-IDF's tools or the Arduino ESP32 platform) or a GDB built for RISC-V, which
connects with `target remote localhost:3333` and debugs the program from its ELF file. The server (`GdbServer` with
`RiscVGdbStub`) gives GDB a target description with GDB's RISC-V register numbers: x0 to x31 (by their ABI names)
and the PC as 0 to 32, each CSR the core has, n, as 65 + n, named as RISC-V names it or, for the chip's own CSRs, as
Espressif's OpenOCD names them (mpcer, mpcmr, mpccr, and cpu_gpio_oen, cpu_gpio_in, and cpu_gpio_out), and priv, the
privilege level, as 4161. The 'g' packet holds x0 to x31 and the PC, as OpenOCD's does, and GDB reads the CSRs one at a
time. The core is thread 1; breakpoints, EBREAK and C.EBREAK, steps, and watchpoints work as on the Pico. A halt stops
the core and its cycle counter (mpccr) while time and the peripherals go on, and it disables the timer group and RTC
watchdogs, as Espressif's OpenOCD does at each halt; the super watchdog, whose auto-feed OpenOCD also turns on, is not
modeled. `monitor reset halt` leaves the chip halted at the ROM's reset vector; GDB keeps the registers it read before,
so `maintenance flush register-cache` (or the older `flushregs`) shows the new PC. gdb-multiarch 15.1 was tried
against the server with a short program in SRAM (registers, CSRs, priv, memory, a breakpoint, a step, a watchpoint,
`monitor reset halt`, and detaching); Espressif's GDB with a sketch's ELF file was tried with the board in a design (above).

`ArduinoUno.RecordPins("D11", "D13")` starts a `PinRecorder` on those pins (all pins when none are named);
`WriteVcd` writes the recording, with times in picoseconds from its start.
