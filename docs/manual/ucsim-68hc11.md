# The 68HC11 in uCSim

Every program on this page is complete. Copy one into the **Source** tab and press **Assemble** (F7).

## The registers

| Register | Use |
|:--|:--|
| A, B | Two 8-bit accumulators, where arithmetic happens. Together they are D, 16 bits, with A the high half |
| X, Y | 16-bit pointers into tables |
| SP | The stack pointer |
| PC | The address of the next instruction |
| CCR | The flags: C carry, V signed overflow, Z zero, N negative, and the interrupt masks I and X |

## A line of a program

```
LABEL   LDAA  COUNT      comment
```

A label starts in the first column. Everything else starts after a tab or spaces. A `*` in the first column makes the whole line a comment. Numbers are decimal
unless they start with `$` (hex) or `%` (binary).

## Where the operand comes from

| Written | Name | Loads |
|:--|:--|:--|
| `LDAA #5` | Immediate | The number 5 |
| `LDAA $10` | Direct | The byte at address $0010 |
| `LDAA $B000` | Extended | The byte at address $B000 |
| `LDAA 3,X` | Indexed | The byte 3 past the address in X |

Forgetting the `#` is the most common mistake: `LDAA 5` reads memory at address 5. With **Cycles** checked under the listing, you can
see what each form costs.

## Walking through a table

X points at a value, and `INX` moves it to the next. B counts what is left. This program finds the largest of five values:

```asm
        ORG   $B000
TABLE   FCB   23,7,91,42,64
COUNT   EQU   5
BIGGEST RMB   1

        ORG   $C000
        LDX   #TABLE      X points at the first value
        LDAB  #COUNT      B counts the values left
        CLRA              A holds the largest so far
NEXT    CMPA  0,X         is this value larger?
        BHS   KEEP
        LDAA  0,X         yes: keep it
KEEP    INX
        DECB
        BNE   NEXT
        STAA  BIGGEST
        STOP
```

`FCB` puts bytes in memory, `RMB` reserves room, and `EQU` only names a number. Set the run speed to 2 instructions a second and watch X move along
the table.

`BHS` and `BLO` compare unsigned numbers; `BGE` and `BLT` compare signed ones. Change 91 to 200 and it still works. Change `BHS` to `BGE`, and 200 counts as −56.

## When something is wrong

uCSim stops at a mistake it can see and says which line it was and what to look at. A 68HC11 starts with nothing certain in A, B, X, Y, or the flags, so a
program that reads one before setting it stops too, even though the panel shows 0. Leave out the `CLRA` above, for example, and the program stops at the
first `CMPA`.

Some mistakes give a right answer by luck: a `BGE` where `BHS` belongs works until a value passes 127. Try your program with other values, large ones
included.

## Subroutines and the stack

`JSR` puts the return address on the stack and jumps; `RTS` takes it back. The program must say where the stack is first, with
`LDS`. This one doubles a number in a subroutine that leaves B as it found it:

```asm
        ORG   $B000
VALUE   FCB   21
RESULT  RMB   1

        ORG   $C000
        LDS   #$01FF      the stack, at the top of internal RAM
        LDAB  #7          something the subroutine must not lose
        LDAA  VALUE
        JSR   DOUBLE
        STAA  RESULT
        STOP

DOUBLE  PSHB              save B
        TAB
        ABA               A = A + B
        PULB              and bring it back
        RTS
```

Step into `DOUBLE` with the Stack panel open. It labels each byte: RetH and RetL are the return address, and B is the saved register. Take the `PULB` out and
`RTS` returns to a wrong address, because the last thing pushed is the first thing pulled.

## Processor modes

Settings has the **processor mode**, which decides where there is memory:

| Mode | For |
|:--|:--|
| Rug Warrior Expanded | The start setting: RAM at $0000-$01FF and $8000-$FFFF |
| Rug Warrior Bootstrap | The same memory, but the program starts at $0000 |
| Briefcase | Ports B and C, the display, and the keypad. RAM at $0000-$01FF and $C000-$FFFF |
| Full Memory | Memory everywhere, and no use of the ports |

If a red block shows in the Memory Map after Assemble, an `ORG` points where the mode has no memory. In Briefcase mode, for example, $B000 is empty.

## The display

Choose **Briefcase** mode for this one. The I/O Registers panel then has a display of four characters. Port C's two lowest bits choose the position, 0 at the
right, and a write to port B puts a character there:

```asm
PORTC   EQU   $1003
PORTB   EQU   $1004
DDRC    EQU   $1007
PIOC    EQU   $1002

        ORG   $C000
        CLR   PIOC        the display needs this first
        LDAA  #$0F
        STAA  DDRC        PC0 to PC3 are outputs
        LDX   #TEXT
        LDAB  #3          start at the left
SHOW    STAB  PORTC       choose the position
        LDAA  0,X
        STAA  PORTB       and write the character
        INX
        DECB
        BPL   SHOW
        STOP

TEXT    FCC   "HC11"
```

"Incorrect PIOC Setup" on the display means that the `CLR PIOC` is missing.

**Keypad** attaches 16 keys to port C. PC0 to PC3 drive the rows and PC4 to PC7 read the columns. Drive one row low and read port C: a column reads 0 while its
key in that row is held.

## Strobes

Port B can tell a device that new data is there. After each write to PORTB, the **STRB** pin goes to its active level for two cycles. Choose **Briefcase** mode for this one too:

```asm
PIOC    EQU   $1002
PORTB   EQU   $1004

        ORG   $C000
        CLR   PIOC        simple strobe mode, STRB active low
        LDAA  #1
NEXT    STAA  PORTB       new data, and a pulse on STRB
        ASLA
        BCC   NEXT        eight bytes: 1, 2, 4, to 128
        STOP
```

Step through it and watch the STRB light beside port B go out at each `STAA` and come back with the next instruction. Then choose STRB in the **Pin Scope**, press **Reset**
and **Run**, and count the pulses. INVB, bit 0 of PIOC, makes the pulses high instead.

**STRA** goes the other way: a device tells the 68HC11 that it has put data on port C. The button at port C is that device. It copies the pins into PORTCL and sets STAF, bit 7 of PIOC.

## Interrupts

An interrupt runs a routine of yours in between two instructions. This program counts four ticks of the real-time interrupt, which comes
every 4.1 ms. It runs in the start mode, Rug Warrior Expanded:

```asm
TMSK2   EQU   $1024
TFLG2   EQU   $1025

        ORG   $B000
TICKS   FCB   0

        ORG   $C000
        LDS   #$01FF      an interrupt needs a stack
        LDAA  #$40
        STAA  TMSK2       real-time interrupts on
        CLI               and let interrupts in
WAIT    WAI               sleep until the next one
        LDAA  TICKS
        CMPA  #4
        BLO   WAIT
        STOP

TICK    LDAA  #$40
        STAA  TFLG2       clear the flag by writing 1 to it
        INC   TICKS
        RTI

        ORG   $FFF0       the real-time interrupt's vector
        FDB   TICK
```

## The serial port and analog inputs

This program sends a greeting at 9600 baud. It appears in the **Serial Port** panel:

```asm
BAUD    EQU   $102B
SCCR2   EQU   $102D
SCSR    EQU   $102E
SCDR    EQU   $102F

        ORG   $B000
TEXT    FCC   "Hello"
        FCB   0

        ORG   $C000
        LDAA  #$30
        STAA  BAUD        9600 baud
        LDAA  #$08
        STAA  SCCR2       transmitter on
        LDX   #TEXT
NEXT    LDAB  0,X
        BEQ   DONE
WAIT    LDAA  SCSR        bit 7, TDRE, is 1 when there is room
        BPL   WAIT
        STAB  SCDR
        INX
        BRA   NEXT
DONE    LDAA  SCSR        bit 6, TC, is 1 when the last byte has gone
        ANDA  #$40
        BEQ   DONE
        STOP
```

Read SCSR before each write to SCDR, as here: without that read the chip does not send the byte.

This one measures the voltage on PE0. Open **A/D converter** in the I/O Registers panel and set the voltage with PE0's slider, then run it:

```asm
ADCTL   EQU   $1030
ADR1    EQU   $1031
OPTION  EQU   $1039

        ORG   $B000
RESULT  RMB   1

        ORG   $C000
        LDAA  #$80
        STAA  OPTION      A/D converter on
        CLR   ADCTL       four conversions of PE0
WAIT    LDAA  ADCTL       bit 7, CCF, is 1 when they are done
        BPL   WAIT
        LDAA  ADR1
        STAA  RESULT      $00 for 0 V to $FF for 5 V
        STOP
```

Every interrupt program needs the same four things: a stack, the peripheral's own enable bit, `CLI`, and the routine's address in the
vector. The routine clears the flag, or it runs again at once, and it ends with `RTI`.

In Briefcase mode the vectors point to slots of 3 bytes in RAM instead. Put a jump there: `ORG $00EB`, then `JMP TICK`.

The **IRQ** and **XIRQ** buttons above the listing hold those pins low until you click them again.

## If you also use Wookie

Most programs give the same results in both. uCSim follows Motorola's manual where the two differ, and the Help tab lists
the differences under **Differences from Wookie**.
