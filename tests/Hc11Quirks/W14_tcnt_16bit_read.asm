* W14  A 16-bit read of TCNT can be $100 too low in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   TCNT ($100E-$100F) counts E cycles. A 16-bit read (LDD, LDX, LDY, CPD, ...) of TCNT returns both bytes from the
*   same moment: reading the high byte latches the low byte for the next read (M68HC11 Reference Manual, section 10,
*   the main timer's free-running counter). Here the read happens when TCNT = $0100, so D = $0100.
*
* WHAT WOOKIE 2.3.6 DOES (measured over 1,024 reads at every value of the low byte)
*   Wookie reads the high byte one E cycle before the low byte. When the low byte has just rolled over from $FF to
*   $00, the high byte is still the old one, so the value is $100 too low: here D = $0000. Reads of single bytes
*   (LDAA $100E, LDAA $100F) are correct.
*
* WHY IT MATTERS
*   About 1 in 256 TCNT readings is $100 (256 E cycles) too low, so a time difference computed from two readings is
*   occasionally off by 256 cycles in Wookie.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000-$0001 in the Memory window.
*
* EXPECTED RESULTS
*@ wookie: memory 0000 00 00
*@ spec:   memory 0000 01 00

	ORG	$C000
	INX			3 cycles
	LDAB	#48		a delay so that the read below happens at TCNT = $0100
DELAY	DECB
	BNE	DELAY
	NOP
	NOP
	LDD	$100E		Motorola: D = $0100; Wookie: D = $0000
	STD	$0000
	STOP
	END
