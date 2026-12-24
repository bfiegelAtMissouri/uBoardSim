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

**Explain** opens the help page of the next instruction. Double-click a line in the List View to stop there.

## The panels

Click a panel's title to fold or open it, and use the arrows in the title to move it.

| Panel | Shows |
|:--|:--|
| CPU | Registers and flags, which you can change |
| Variable Watch, Stack, Memory | What the program stores, with the last change in red |
| I/O Registers | Every port and peripheral, with LEDs; click an input to change its level |
| Serial Port | What the program sends, and a box to send to it (ATmega328P and ESP32-C3) |
| Pin Scope | Pins as waveforms, with frequency and duty cycle |
| Memory Map | Where code, data, and empty space are |
| Number Converter | One number in hex, decimal, binary, and ASCII |

![Stepping through a RISC-V program](images/ucsim-riscv.png)

## Mistakes a real chip does not show

uCSim stops with a message when a program reads memory it never wrote, runs past its end, or lets the stack run into its
variables. On a chip these only show up later, as odd behavior.

## Shortcuts

| Key | Action |
|:--|:--|
| F7 | Assemble |
| F5 or F10 | Run, stop |
| F11 or Space | Step (Space when the cursor is not in a text box) |
| Shift+F11 | Step back |
| F1, F2 | Smaller, larger code |
| Ctrl+S | Save |

## Checking an exercise

If your instructor gave you an exercise file, open it in the **Check Exercise** tab and press **Check**. Each check that did not pass comes with a
hint. Passing all of them does not mean that the exercise is complete, and the report says what it did not look at.

## More

The **Help** tab holds a longer guide and every instruction. The [reference](../reference/ucsim.md) has the full details, with the
places where uCSim differs from Wookie.
