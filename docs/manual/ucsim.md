# uCSim

uCSim teaches assembly language without a board. You write a program, assemble it, and watch every register, flag, and byte of
memory change as it runs, one instruction at a time, forward or back.

![uCSim with a 68HC11 program that writes to its ports](images/ucsim.png)

## Processors

Choose one in the toolbar. The window stays the same; the registers, the assembler, and the help change with it.

| Processor | Kind | Syntax |
|:--|:--|:--|
| 68HC11 | 8-bit, the one uCSim starts with | Motorola |
| ATmega328P | 8-bit AVR, the chip of the Arduino Uno | GNU |
| ESP32-C3 | 32-bit RISC-V | GNU |
| RP2040 | 32-bit Arm Cortex-M0+, the chip of the Raspberry Pi Pico | GNU |

## A first program

This one adds two numbers on the 68HC11. Type it into the **Source** tab, with a tab or a few spaces before each instruction:

```asm
        ORG   $B000
FIRST   FCB   20
SECOND  FCB   22
SUM     RMB   1

        ORG   $C000
        LDAA  FIRST
        ADDA  SECOND
        STAA  SUM
        STOP
```

1. Press **Assemble** (F7). The **List View** shows each line with its address and bytes. A mistake is explained under its line.
2. Press **Step** (F11) and watch A in the CPU panel. The line under the listing says what the instruction did and why each flag changed.
3. Press **Back** (Shift+F11) to undo a step.
4. Press **Run** (F5) to go to the end. SUM is $2A in the Variable Watch.

Nothing you do here can break anything. Change the numbers, assemble again, and see what moves.

## Where to go next

| Page | What it covers |
|:--|:--|
| [Writing and running programs](ucsim-programs.md) | The editor's colors, error messages, stepping, breakpoints, and what the panels tell you |
| [The 68HC11](ucsim-68hc11.md) | Addressing modes, tables, subroutines, the stack, the display and keypad, and interrupts |
| [The ATmega328P, ESP32-C3, and RP2040](ucsim-gnu.md) | The same program on each, subroutines, pins, timers, and the serial port |
| [Exercises](ucsim-exercises.md) | Checking your program, and writing exercises for others |

The **Help** tab in the app has every instruction of the chosen processor, with its forms, bytes, cycles, and flags. The
[reference](../reference/ucsim.md) has the full details, with the places where uCSim differs from Wookie.

## Opening and saving

Programs are plain text files, `.asm` for the 68HC11 and `.S` for the others. **Save** (Ctrl+S) keeps the program, and **Save LST** the
listing, which any editor can print. In the browser version, Chrome and Edge ask where to save; on an iPad, copy the text out of the editor
instead.

**Open** also takes a program that another assembler or a compiler made: `.s19` for the 68HC11 and `.hex` for the others. This helps when a
program needs an instruction or a directive that uCSim's assembler does not have. Choose the processor first. uCSim writes assembly source
with the same bytes at the same addresses, so you can step through it, set breakpoints, and read the help as usual. Such a file holds no
names and no comments, so the source has labels such as `L_C01A` in their place. Some files do not say where the program starts; uCSim then
starts at the first code in the file and tells you the address. **Save** asks for a new name and leaves the `.hex` or `.s19` file as it is.

## Shortcuts

| Key | Action |
|:--|:--|
| F7 | Assemble |
| F5 or F10 | Run, stop |
| F11 or Space | Step (Space when the cursor is not in a text box) |
| Shift+F11 | Step back |
| F1, F2 | Smaller, larger code |
| Ctrl+N, Ctrl+L, Ctrl+S | New, open, save |

On a Mac, Cmd works in place of Ctrl.
