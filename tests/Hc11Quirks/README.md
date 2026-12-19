# Programs that show where Wookie differs from the Motorola manual

Each program shows one difference between Wookie 2.3.6 and the Motorola documents. Its header says what the manual
says, what Wookie does, why it matters, and how to see it in Wookie. The `*@` lines at the end of the header are the
expected results: `wookie` lines are what Wookie 2.3.6 gave, `spec` lines are what the Motorola manual gives, and
`both` lines hold for both. `WookieQuirks.md` (in the repository folder) summarizes them all.

The tests check every program in the simulator's two behaviors (Hc11WookieQuirkTests in Test Explorer). Every program was also
run in Wookie 2.3.6 on October 29, 2026 (the Wookie automation script `tools/wookie/verify_quirks.py` in the HC11Sim repository), and Wookie gave each `wookie` and `both`
result. The message box texts in W01-W03 were compared by eye, and W13's total cycle count (no Wookie window shows it)
was checked through the TCNT difference the program stores. W15-W18 were run in Wookie on October 30, 2026, the same
way (W18's message box compared by eye). W22 was recorded on November 2, 2026, with the port probes in
`tests/Hc11Golden/probes` (P_ports_*).

| Program | Difference |
|:--|:--|
| W01 | The stack base is the value in the last `LDS #value` line of the program |
| W02 | Loading SP above that base is a "Stack underflow" |
| W03 | Without an `LDS #value` line, TXS never defines the stack |
| W04 | TAB and TBA never clear N or Z |
| W05 | EORA and EORB never clear N (except EORB n,Y) |
| W06 | ASR always clears V |
| W07 | LSR sets V from the old bit 7 |
| W08 | RORA/RORB V is old bit 7 xor old C; ROR on memory clears V |
| W09 | ASR n,Y writes its result to n,X |
| W10 | SBCA/SBCB add C to the operand in 8 bits first |
| W11 | BCLR leaves V unchanged |
| W12 | DAA on values that a BCD addition cannot produce |
| W13 | Cycle counts of ASLD, BCLR, BSET, CPD, CPX, CPY, MUL, SBCA, SBCB, and TST |
| W14 | A 16-bit TCNT read can be $100 too low |
| W15 | Interrupt timing: 11-cycle entry, RTIF set 8 cycles early, 2 cycles from WAI to the routine |
| W16 | RTI, SWI, WAI, TSX, and TSY are not checked for an undefined stack |
| W17 | TFLG1 and TFLG2 start nonzero |
| W18 | The error message names the last uninitialized byte read |
| W20 | Bit-instruction operands written with commas |
| W21 | Lines longer than 510 characters |
| W22 | A write to PIOC can set STAF (it reads back but requests no interrupt) |
