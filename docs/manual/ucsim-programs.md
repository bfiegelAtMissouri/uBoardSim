# Writing and running programs in uCSim

Everything here works the same for all four processors. The examples use the 68HC11.

## The loop you will repeat

Write a few lines in **Source**, press **Assemble** (F7), then **Step** (F11) through them while you watch the panels. Short pieces that you
have seen work are easier to build on than a long program that does not run.

## The editor's colors

The editor colors a line the way the assembler reads it, a moment after you type:

| Color | Read as |
|:--|:--|
| Blue | Label |
| Purple | Instruction |
| Teal | Directive, such as `ORG` or `.byte` |
| Brown | Operand |
| Green | Comment |
| Red | A word it does not know |

A color you did not expect is an early warning. On the 68HC11, an instruction typed in the first column turns blue, because a
word there is a label, and text after a stray space inside an operand turns green, because the operand ended at the space.

**Show tabs** in Settings draws tabs and spaces. Point at any instruction to see its help.

## When it does not assemble

The status bar names the first error, the line has a red background, and the List View explains each error under its line.
Double-click the message to go to the line. Fix the first error and assemble again; the others often disappear with it. An amber line is a
warning: it assembles, but probably does not do what you meant.

| Message on the 68HC11 | What to do |
|:--|:--|
| Did you mean LDAA? | A misspelled instruction |
| Labels are case-sensitive | `Count` and `COUNT` are two labels. Write it one way |
| Start the line with a tab | The instruction is in the first column |
| Remove the spaces inside the operand | Write `LDAA #5`, not `LDAA # 5` |

## Stepping

**Step** runs one instruction. Two lines under the listing go with it:

- **Next** says what the next instruction will do. **Explain** opens its help page.
- **Last** says what the instruction just did, with the numbers it used, and why each flag came out as it did. For a branch, it says
  which flags decided it.

Try to say what Next will do to the registers before you press Step. When you are wrong, **Back** (Shift+F11) undoes the instruction so that you can look
again. Back works after Run too, so you can go back from an error to the instruction that led there.

## Running

**Run** (F5) goes to the end of the program, a breakpoint, or an error. Press it again to stop. In Settings, **Run speed** slows the program down: at 100
instructions a second or fewer the listing follows it, which shows a loop at work.

**Reset** loads the program again and starts over. Variables go back to the values the program gives them.

## Breakpoints

- To stop at a line, double-click its instruction in the List View and answer **Yes**. The program stops after that instruction. Do the
  same to remove it.
- To stop at a value, choose a register or variable above the listing, a condition, and a value, and check **Enabled**. "Register B == 0000" stops
  a loop that counts down in B at its last turn.

## The panels

Click a panel's title to fold or open it, and use the arrows in the title to move it. Settings can put them all back.

| Panel | Shows | You can |
|:--|:--|:--|
| CPU | Registers and flags | Type a new value; click a flag |
| Variable Watch | The variables your program names | Type a new value; add any address |
| Memory | 256 bytes at a time. Faded bytes were never written; red ones just changed | Go to an address; double-click a byte to change it |
| Stack | What is on the stack, and what put it there | |
| I/O Registers | Every port and peripheral, bit by bit | Click a bit to invert it, or an input to change its level |
| Cache | What the flash cache holds, and its hits and misses (ESP32-C3 and RP2040) | |
| Serial Port | What the program sends | Type something for it to receive; choose the port (ESP32-C3) |
| Pin Scope | Up to four pins over time, with frequency and duty cycle | Choose pins and time span |
| Memory Map | Where code, data, and empty space are. Red is code or data where there is no memory | |
| Number Converter | One number in hex, decimal, binary, and ASCII | Type it in any of those forms |

**Base** on the CPU and Variable Watch panels switches between hex, decimal, and binary.

![Stepping through a RISC-V program](images/ucsim-riscv.png)

## When the program stops with an error

uCSim stops at mistakes that a real chip lets pass, where they show up later as odd behavior.

| It says | Usual cause |
|:--|:--|
| … has no value yet | A register or flag used before the program set it. The panel shows 0, but a real chip starts with anything there |
| Reading from uninitialized memory | A variable that never got a value, or a loop that runs past the end of its table |
| The program ran into its data, or ran on into a subroutine | No return, loop, or `STOP` at the end of the main program |
| … which is no return address | A push without its pop, or a pop too many, in a subroutine |
| … returns to … again | On the ESP32-C3 and the RP2040, a routine that calls another without saving `ra` or `lr` |
| Illegal opcode | The program ran past its end. It has no `STOP`, or a jump went astray |
| Stack undefined | A 68HC11 program that uses the stack without `LDS` first |
| Stack underflow | More taken off the stack than was put on, such as `RTS` without `JSR` |
| No memory mapped there | An address where the chip, or the 68HC11's processor mode, has nothing |

Press **Back** a few times from the error and watch the register that held the bad address. That is usually where the mistake is.

## A program that runs but gives the wrong answer

1. Write down by hand what each register should hold after the first pass through the loop.
2. Step through one pass and compare.
3. At the first difference, read the **Last** line.
4. Check the ends: does the loop run the right number of times, and does it stay inside its table?
