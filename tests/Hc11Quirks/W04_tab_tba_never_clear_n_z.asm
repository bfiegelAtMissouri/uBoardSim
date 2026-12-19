* W04  TAB and TBA set N and Z but never clear them in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   TAB copies A into B and TBA copies B into A. Both set N from bit 7 of the value, set Z if the value is zero,
*   clear V, and leave C alone (M68HC11 Reference Manual, appendix A, TAB and TBA; CCR effects "- - - - * * 0 -").
*   After LDAB #5 / LDAA #0 / TBA, the value $05 is positive and not zero, so N = 0 and Z = 0.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values with 8 condition-code patterns)
*   Wookie sets N when the value is negative and Z when it is zero, but it never clears either flag. If N or Z was
*   already 1, it stays 1. V is cleared correctly.
*   Here LDAA #0 sets Z, so after TBA Wookie still shows Z = 1 and BEQ branches, although A = $05.
*
* WHY IT MATTERS
*   A program that copies a value with TAB or TBA and then branches on it (BEQ, BNE, BMI, BPL) takes the wrong
*   branch in Wookie whenever an earlier instruction left N or Z set.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, then Step (F11) through the program and watch Z in the CCR row of
*   the MCU window, or Run (F10) and look at $0000 in the Memory window: $01 means BEQ branched (Wookie), $02 means
*   it did not (Motorola).
*
* EXPECTED RESULTS
*@ both:   register A 05
*@ wookie: memory 0000 01
*@ spec:   memory 0000 02

	ORG	$C000
	LDAB	#5
	LDAA	#0		Z = 1
	TBA			A = $05; Motorola: Z = 0; Wookie: Z stays 1
	BEQ	ZERO
	LDAB	#2		not zero
	STAB	$0000
	STOP
ZERO	LDAB	#1		"zero"
	STAB	$0000
	STOP
	END
