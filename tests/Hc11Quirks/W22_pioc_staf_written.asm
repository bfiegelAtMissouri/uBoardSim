* W22  In Wookie, a write to PIOC can set STAF
*
* WHAT THE MOTOROLA MANUAL SAYS
*   STAF (PIOC bit 7) is read-only: only an active edge on the STRA pin sets it, and reading PIOC and then PORTCL
*   clears it (M68HC11 Reference Manual, section 7, PIOC register description). Writing $FF to PIOC therefore
*   reads back $7F.
*
* WHAT WOOKIE 2.3.6 DOES (observed in a freshly started Wookie in Full Memory, Briefcase, and Rug Warrior Expanded
*   modes; tests/HC11Sim.Tests/Golden/probes/P_ports_*)
*   PIOC reads back what was written, including STAF: writing $FF reads $FF, and writing $C0 reads $C0. A STAF set
*   this way requests no interrupt: with STAI = 1 and the I bit cleared, the IRQ routine did not run.
*
* WHY IT MATTERS
*   A program that writes PIOC (for example $FF or $C0) and then polls STAF finds it set at once in Wookie, as if a
*   strobe had arrived, but not on an EVB. Writing PIOC with bit 7 clear ($40, $43, ...) behaves the same in both.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Briefcase. Load, Assemble, Run (F10), and look at $0000: $FF in Wookie, $7F per the manual.
*   $0001 counts IRQ interrupts: 0 in both.
*
* EXPECTED RESULTS
*@ mode Briefcase
*@ wookie: memory 0000 FF 00
*@ spec:   memory 0000 7F 00

	ORG	$0000
R	RMB	2
	ORG	$C000
	LDS	#$01FF
	CLR	R+1
	LDAA	#$7E		JMP at the IRQ pseudo-vector
	STAA	$00EE
	LDX	#ISR
	STX	$00EF
	LDAA	#$FF
	STAA	$1002		PIOC: STAF and STAI, and every other bit
	LDAA	$1002
	STAA	R
	CLI
	NOP
	NOP
	SEI
	STOP
ISR	INC	R+1		count interrupts
	LDAA	$1002		read PIOC, then PORTCL: clears STAF
	LDAA	$1005
	RTI
	END
