* W13  Instructions whose E-clock cycle counts differ in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   The cycle count of every instruction is in the M68HC11 Reference Manual (appendix A) and in Table 1 of the
*   M68HC11E Programming Reference Guide (M68HC11ERG). The timer counter TCNT counts these E-clock cycles.
*
* WHAT WOOKIE 2.3.6 DOES (measured for every instruction and addressing mode by reading TCNT before and after)
*   These instructions take a different number of cycles in Wookie; all others match the guide.
*
*     Instruction             Guide   Wookie
*     ASLD / LSLD             3       2
*     BCLR dd mm (direct)     6       3
*     BSET dd mm (direct)     6       5
*     CPD dd (direct)         6       5
*     CPX (all 5 modes)       4/5/6/6/7   one fewer: 3/4/5/5/6
*     CPY (all 5 modes)       5/6/7/7/7   one fewer: 4/5/6/6/6
*     MUL                     10      11
*     SBCA dd, SBCB dd        3       2
*     TST n,Y                 7       6
*
* WHY IT MATTERS
*   Delay loops timed by counting cycles, and anything measured with TCNT or the Pin Scope, run for a different
*   time in Wookie when they use these instructions (CPX and CPY are common in loops).
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000-$0001 in the Memory window: the
*   E cycles between the two TCNT reads.
*
* EXPECTED RESULTS (the whole run takes 73 E cycles in Wookie and 82 by the guide; $0000 holds the measured part,
* $32 = 50 in Wookie and $3B = 59 by the guide)
*@ wookie: cycles 73
*@ spec:   cycles 82
*@ wookie: memory 0000 00 32
*@ spec:   memory 0000 00 3B

	ORG	$0010
	FDB	$0000		data for BCLR, BSET, CPD, and SBCA
	ORG	$0040
	FCB	$00		data for TST 0,Y
	ORG	$C000
	LDX	#$0040
	LDY	#$0040
	LDD	$100E		TCNT before
	STD	$0002
	ASLD			3 (Wookie 2)
	BCLR	$10 $01		6 (Wookie 3)
	BSET	$10 $01		6 (Wookie 5)
	CPD	$10		6 (Wookie 5)
	CPX	#$0000		4 (Wookie 3)
	CPY	#$0000		5 (Wookie 4)
	MUL			10 (Wookie 11)
	SBCA	$10		3 (Wookie 2)
	TST	0,Y		7 (Wookie 6)
	LDD	$100E		TCNT after
	SUBD	$0002
	STD	$0000		cycles from the first LDD's read to the second's
	STOP
	END
