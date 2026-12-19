# How the Wookie comparison data was made

The tests in `tests/UBoardSim.Tests` compare the simulator with results recorded from Wookie 2.3.6. Wookie is needed only to
record new results. Running the tests needs only .NET (Visual Studio's Test Explorer, or `dotnet test`).

## What is recorded

| Folder (in `tests/Hc11Golden`) | Programs | What Wookie gave |
|:--|:--|:--|
| `asm` | Assembler test programs: every instruction in every addressing mode, number formats, expressions, directives, branch ranges, and mistakes (`gen_asm.py`), plus earlier probe programs | The listing (`.lst`) and S-records (`.s19`) Wookie wrote |
| `cpu` | About 3,900 one-instruction test cases in 66 programs (`gen_cpu.py`), and 24 programs (X_...) that run one instruction on all 256 operand values with 8 condition-code patterns, or probe ASR n,Y and TCNT reads (the 22 exhaustive ones come from `gen_exhaustive.py`) | Registers, condition codes, memory operand, stack bytes, and E-clock cycles of every case, read from Wookie's Memory window |
| `probes` | Small programs that test interrupts and their timing (RTI, TOF, OC2, SWI, WAI), Briefcase-mode interrupt vectors, the timer, A/D, and COP registers, and which instructions Wookie checks for an undefined stack (written by hand; `tools/wookie/README.md` lists the scripts that ran them) | Registers (MCU window), memory (Memory window), and any message at the end of the run |
| `programs` | The example programs in `tests/Hc11Programs` | Registers (MCU window) and all memory the program uses (Memory window) at STOP |

A `.wookie` file holds what Wookie showed after a run (`Hc11WookieGoldenTests.cs` documents the format). The `.asm` next
to it is the exact program that was run.

## What the 68HC11 does in the same programs

The tests also run every golden with the Motorola spec behavior (the default). There the results must be Wookie's,
except where a `NAME.spec` file next to the golden gives what the Motorola documents give. A `NAME.spec` starts with
`#` lines naming the quirks in `tools/measurements/wookie/WookieQuirks.md` that explain it, then has the lines that
replace Wookie's: for a run, `stop`, `register`, `memory`, and `display` lines in the `.wookie` format; for an
assembler golden, `error line N` (the Motorola syntax reports an error there), `Wookie line N` (no counterpart in the
source), and `assembles yes` or `assembles no`.

`gen_spec.py` writes the `.spec` files for the instruction programs (`cpu`) and the interrupt-latency probes
(`P_lat_*`, `P_irqlat_*`) without the simulator: it reads each program's inputs from its text, applies the manual's
rules and the guide's cycle counts, and first checks each rule against Wookie's results (every bit a quirk does not
explain must match Wookie). The other `.spec` files are written by hand; the ones for `P_rti_pseudo` and `P_prio`
hold the simulator's values and say so. After changing a golden in `cpu` or a latency probe, run
`python3 tools/measurements/wookie/goldens/gen_spec.py` from the repository root.

## How a program was run in Wookie

Wookie ran under Wine on a virtual X display in a Linux workspace, driven by the scripts in `tools/wookie` of the HC11Sim repository (kept there with their glyph tables):

1. Restart Wookie, choose the processor mode, load the program, and press Assemble. Wookie writes `~tmp.lst` and
   `~tmp.s19` next to the source; those are the assembler results.
2. Reset and Run, wait for the program to reach STOP, and close any message box (its screenshot is kept).
3. Open the Memory window, make it 77 rows tall, jump to each address, and read the hex digits from a screenshot
   by comparing each two-digit cell with images of all 256 values that Wookie itself drew (`memread.py`, calibrated
   with a program that stores $00-$FF). Each page is read twice, from jumps one row apart, and the overlapping rows
   must agree.
4. Read the registers from the MCU window the same way (`mcuread.py`).

## Adding a program

1. Write the program (Full Memory or Briefcase mode) so that it ends with STOP.
2. Run it in Wookie and note the registers and the memory it changes.
3. Add `NAME.asm` and `NAME.wookie` to `tests/Hc11Golden/programs`, in the format in
   `Hc11WookieGoldenTests.cs`, for example:

```
mode FullMemory
register A 3F
register SP 01FF
memory B000
00 05 00 78
```

The new program then runs as a test in Test Explorer.

To show one Wookie behavior that differs from the Motorola manual, add a program to `tests/Hc11Quirks` instead,
with `*@` expectation lines (see `Hc11WookieQuirkTests.cs` and the existing programs there).
