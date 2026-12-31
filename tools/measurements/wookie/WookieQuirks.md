# Where Wookie 2.3.6 differs from the Motorola documentation

The 68HC11 simulator (`UBoardSim.Hc11` and `UBoardSim.Mc68hc11`) has two behaviors, which `Hc11Behavior` selects.

| Behavior | What it does |
|:--|:--|
| **Motorola spec** (the default) | Follows the Motorola documents: the *M68HC11 Reference Manual* (M68HC11RM Rev. 6.1) and the *M68HC11E Series Programming Reference Guide* (M68HC11ERG Rev. 2.1) |
| **Wookie behavior** | Gives the same results as Wookie 2.3.6, including every difference listed below, so a program gives the same registers, memory, flags, cycle counts, and errors in the simulator as in Wookie |

Every difference below was found by running test programs in Wookie 2.3.6 and comparing the results with the Motorola
documents. Each one has a small program in `tests/Hc11Quirks` with notes on what the manual says, what Wookie does,
and how to see it in Wookie; the tests in `tests/UBoardSim.Tests` (Hc11WookieQuirkTests) check each program in both
behaviors. The Wookie golden tests (Hc11WookieGoldenTests) also run every recorded program in both behaviors, and
in the Motorola spec behavior a program may differ from Wookie only where its `.spec` file names one of the differences
below (tools/measurements/wookie/goldens/README.md). "Observed for all 256 values" means a test program ran the instruction on every value of the operand, with
8 combinations of the condition codes, and Wookie's results were read back (`tools/measurements/wookie/goldens/gen_exhaustive.py`).

## Instructions

| Program | Instruction | Motorola documents | Wookie 2.3.6 |
|:--|:--|:--|:--|
| W04 | TAB, TBA | N and Z set or cleared from the value; V cleared | N and Z are set when the value calls for it but never cleared; V cleared |
| W05 | EORA, EORB (all modes except EORB n,Y) | N set or cleared from the result | N is set when the result is negative but never cleared. EORB n,Y follows the manual |
| W06 | ASR, ASRA, ASRB | V = N xor C after the shift | V = 0 always |
| W07 | LSR, LSRA, LSRB, LSRD | V = N xor C after the shift (that is, V = C) | V = the operand's old bit 7 (bit 15 for LSRD) |
| W08 | RORA, RORB | V = N xor C after the rotate | V = old bit 7 xor old C |
| W08 | ROR on memory (extended and indexed) | V = N xor C after the rotate | V = 0 always |
| W09 | ASR n,Y | Shifts the byte at Y + n and stores it there | Reads the byte at Y + n but stores the result at X + n |
| W10 | SBCA, SBCB | A - M - C, with C and V from that subtraction | A - ((M + C) in 8 bits): the result is right, but M = $FF with C = 1 gives C = 0, and M + C = $80 gives a wrong V |
| W11 | BCLR | V cleared | V unchanged |
| W12 | DAA | The correction follows the digits, H, and C for every value of A | The nine rows of the manual's DAA table give the manual's result; any other combination of digits, H, and C adds 1 to A and sets C. V and H unchanged |

The left shifts and rotates (ASL, ASLA, ASLB, ASLD, ROL, ROLA, ROLB) and every other instruction give the same
registers, flags, and memory in Wookie as in the manual: about 3,900 test cases cover every instruction in every
addressing mode (tests/Hc11Golden/cpu/CPUnn).

Why the shifts differ: Wookie appears to compute V for every shift and rotate as "bit 7 changed". For a left shift that
equals the manual's N xor C, but for right shifts it does not.

## Cycle counts (W13)

Measured by reading TCNT before and after every instruction in every addressing mode.

| Instruction | Guide | Wookie |
|:--|:--|:--|
| ASLD, LSLD | 3 | 2 |
| BCLR direct | 6 | 3 |
| BSET direct | 6 | 5 |
| CPD direct | 6 | 5 |
| CPX immediate, direct, extended, n,X, n,Y | 4, 5, 6, 6, 7 | 3, 4, 5, 5, 6 |
| CPY immediate, direct, extended, n,X, n,Y | 5, 6, 7, 7, 7 | 4, 5, 6, 6, 6 |
| MUL | 10 | 11 |
| SBCA direct, SBCB direct | 3 | 2 |
| TST n,Y | 7 | 6 |

## Timer and interrupts (W14, W15, W17)

| Program | Motorola documents | Wookie 2.3.6 |
|:--|:--|:--|
| W14 | A 16-bit read of TCNT (LDD $100E, for example) returns both bytes from the same moment | The high byte is read one E cycle before the low byte, so when the low byte has just rolled over to $00 the value is $100 too low. Single-byte reads are correct |
| W15 | Entering an interrupt routine takes 12 E cycles | 11 E cycles |
| W15 | RTIF is set at the end of each real-time interrupt period | 8 E cycles before the end of each period |
| W15 | An interrupt that ends WAI reaches the routine 12 E cycles later | 2 E cycles later. While waiting, Wookie's TCNT keeps counting |
| W17 | Reset clears TFLG1 and TFLG2 | They start at nonzero values that vary from one launch of Wookie to another (seen: TFLG2/TFLG1 = $69/$6F, $73/$2D, $6E/$75; RTIF and PAOVF always set), and Wookie's Reset does not clear them. The simulator's Wookie behavior starts every run with $69/$6F |

These were measured with 48 RTI interrupts, 16 OC2 interrupts, and 16 TOF interrupts, taken during NOP loops, during
IDIV loops, and during WAI (tests/Hc11Golden/probes/P_lat_*): with the three timing rules above, the simulator gives the same TCNT
value as Wookie at the start of every one of those interrupt routines. TOF and the output-compare flags are set at the
correct cycle, and when several interrupts are pending, Wookie takes them in the manual's priority order
(tests/Hc11Golden/probes/P_prio).

Not emulated by Wookie, nor by the simulator in either behavior: the COP watchdog (a COP time-out does not reset; on an EVB,
COP is usually disabled by CONFIG anyway; tests/Hc11Golden/probes/P_cop).

## Peripherals that Wookie does not have (W23)

| Program | Motorola documents | Wookie 2.3.6 |
|:--|:--|:--|
| W23 | With ADPU set, writing ADCTL starts four conversions of 32 E cycles each; CCF is set after the fourth and the results are in ADR1-ADR4 | ADCTL keeps what was written, CCF is never set, and ADR1-ADR4 read 0 (tests/Hc11Golden/probes/P_adc) |
| W23 | The SCI and the SPI send and receive | SCSR always reads $C0, and SPIF is never set |
| W23 | STRB pulses for two E cycles after a write to PORTB in simple strobe mode | No window shows STRB |
| W23 | An output compare drives its pin as TCTL1 says | The flag is set, and the pin does not change |

## Parallel ports (W22)

| Program | Motorola documents | Wookie 2.3.6 |
|:--|:--|:--|
| W22 | STAF (PIOC bit 7) is read-only; only an STRA edge sets it, so writing $FF to PIOC reads back $7F | PIOC reads back what was written, including STAF ($FF reads $FF). A STAF set by a write requests no IRQ interrupt, even with STAI set and interrupts enabled |

The rest of the port behavior agrees with the manual in all four of these port recordings (tests/Hc11Golden/probes/P_ports_full,
P_ports_briefcase, P_ports_rugexp, P_ports_pins). In Full Memory and the Rug Warrior modes, ports B and C are the
external bus, so PORTB, PORTC, and PORTCL read 0 even after a write, while DDRC and PIOC read back what was written.
In Briefcase mode, a pin of port C, port D, or PA7 switched from output to input keeps the level it had: with DDRC =
$0F, writing $F5 after $3C reads $35, and clearing DDRC still reads $35. The manual does not say what an input pin
with nothing connected reads; the simulator keeps the level in both behaviors.

## Stack checks and error messages (W01, W02, W03, W16, W18)

The 68HC11 itself has no "stack undefined" or "Stack underflow" errors; these are Wookie's checks for
programs, and the simulator reproduces them in both behaviors. They differ in how the stack base is found.

| | Motorola spec behavior (the simulator's own rule) | Wookie behavior (Wookie 2.3.6) |
|:--|:--|:--|
| Stack base | The value the most recent LDS loaded | The value in the last `LDS #value` line of the program text, whether or not that line runs |
| Stack defined by | Any LDS, or TXS/TYS when the stack was undefined | Loading SP (LDS in any mode, TXS, or TYS) with exactly that base value. With no `LDS #value` line, the stack is never defined |
| LDS or TXS loading SP above the base | Allowed; LDS sets a new base | "Stack underflow" |

So in Wookie a program with two `LDS #` lines stops with "stack undefined" at the first push after the first LDS,
unless both load the same value.

| Program | Motorola spec behavior (the simulator's own rule) | Wookie behavior (Wookie 2.3.6) |
|:--|:--|:--|
| W16 | Every instruction that uses the stack stops with "stack undefined" before any LDS | JSR, BSR, RTS, PSHx, PULx, INS, and DES are checked. RTI, SWI, WAI, TSX, and TSY are not: they use SP = 0 (TSX loads X = $0001; SWI stacks at $FFF7-$FFFF) |
| W18 | When one instruction reads several uninitialized bytes, the message names the first | The message names the last. "Stack underflow" takes priority over "uninitialized memory" |

## Where the program starts after Assemble

| Motorola spec behavior | Wookie behavior (Wookie 2.3.6) |
|:--|:--|
| PC comes from the reset vector ($FFFE-$FFFF), as at power-on or reset of the 68HC11 | PC is the address of the first instruction in the source, even when the program sets $FFFE itself |

After Reset, both behaviors take PC from the reset vector, as Wookie's Reset does. Loading presets $FFFE to the first
instruction (see the next section), so the two agree unless the program writes $FFFE (ORG $FFFE / FDB START). Checked
in Wookie 2.3.6, Full Memory mode, with a program that sets $FFFE to $D000 and starts at $C000: PC = $C000 after
Assemble and $D000 after Reset. In Rug Warrior Bootstrap mode the program starts at $0000 in both behaviors.

## Interrupt vectors in each mode

Loading a program presets these vectors in both behaviors, as Wookie does (tests/Hc11Golden/probes/V_*, P_rti_pseudo,
P_swi_pseudo, P_rwb_swi). A program that sets a vector itself (ORG $FFF2 / FDB ISR) replaces the preset.

| Mode | Interrupt vectors | Reset vector ($FFFE) |
|:--|:--|:--|
| Full Memory | Not set | The program's start address |
| Briefcase | Each vector from $FFDA to $FFF6 holds the address of a 3-byte pseudo-vector in RAM ($00CA for $FFDA, $00CD for $FFDC, ..., $00EB for RTI at $FFF0, $00F4 for SWI at $FFF6), as the EVB's monitor sets them. A program puts a JMP to its routine at the pseudo-vector. $FFF8-$FFFD (illegal opcode, COP, clock monitor) are not set | The program's start address |
| Rug Warrior Expanded | Not set | The program's start address |
| Rug Warrior Bootstrap | As in the 68HC11's bootstrap mode, the CPU reads its vectors from $BFC0-$BFFF instead of $FFC0-$FFFF. $BFDA-$BFF6 point to the same pseudo-vectors as in Briefcase mode ($00EB for RTI at $BFF0, $00F4 for SWI at $BFF6) | $C000 (the program itself starts at $0000) |

Two details of Wookie's Bootstrap mode are not reproduced:
- Wookie's XIRQ vector ($BFF4) holds $F16C instead of $00F1, which looks like a Wookie error; the simulator uses $00F1.
- Wookie treats all of $BF00-$BFFF as written: the bytes it does not set hold leftover text (for example
  "IT_POLICY_AFTER_STARTUP=16" at $BFC0), and reading them gives no error. In the simulator, reading those bytes is a
  "Reading from uninitialized memory" error, as for any other byte the program did not write.

## Assembler (W20, W21)

| Program | Topic | Motorola documents | Wookie 2.3.6 | The simulator |
|:--|:--|:--|:--|:--|
| W20 | Bit-instruction operands with commas (`BSET $10,$80`) | Address, mask, and target are separate operands | Takes the instruction as indexed: the character after the comma picks X or Y and the rest is the mask, so `BSET $10,$80` is `BSET $10,X` with mask 80 decimal ($50) | Wookie behavior: Wookie's bytes and a warning. Motorola spec (or strict syntax): an error |
| W21 | Lines longer than 510 characters | The rest of the line is a comment | Characters 511 and on are read as another line | Warns; with Wookie behavior also reads the rest as another line |

Two more differences affect only Wookie's listing, not the assembled bytes, and the simulator does not reproduce them:

- **Listing line numbers**: when a file's carriage return falls on the last byte of a 4,096-byte block (byte
  4,095, 8,191, ...) and its line feed on the next, Wookie inserts an empty line in the listing, so from there on its
  line numbers (including those in error messages) are one higher than the editor's. A line of exactly 510 characters
  does the same.
- **A carriage return by itself** (CR CR LF at a line end, which some editors leave behind) does not end a line in
  Wookie, so the next line is read as part of that one. The simulator ends a line at any carriage return.
  (tests/Hc11Golden/asm/P11_s19_split shows it.)

## Reset (W22)

| Topic | Motorola documents | Wookie 2.3.6 | The simulator |
|:--|:--|:--|:--|
| The registers after reset (seen right after loading, so there is no program) | S, X, and I are set (CCR = $D0); N, Z, V, C, H, A, B, X, and Y hold anything | CCR = $50, with S clear; the registers are 0 | Wookie behavior: Wookie's. Motorola spec: CCR = $D0, and an instruction that uses a register or flag before the program sets it stops with an error |

## Reports about Wookie elsewhere

A search in October 2026 found these other descriptions of Wookie's behavior; the simulator matches each one:

- Wookie does not set SP before a program runs; a program must use LDS.
- A/D, SPI, and SCI are not emulated; memory keeps what earlier programs left; the displays update only when the
  program is stopped or stepped; Briefcase mode uses a pseudo-vector table in RAM.

An AI-written web summary also claims that Wookie's output-compare and input-capture timing is off by an instruction
and that it handles interrupt priority sequentially. The tests above found the output-compare flags set at the
correct cycle and the priority order correct; the timing differences found are the ones in W15.

## Other differences (unchanged by the behavior setting)

These are deliberate and listed in docs/reference/ucsim.md ("Differences from Wookie"): an illegal opcode takes the illegal opcode
trap when its vector is set (Wookie stops), the display shows `@` and `&` as themselves, and some messages use
the simulator's wording.
