* W10  SBCA and SBCB add C to the operand in 8 bits first in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   SBCA M: A = A - M - C. C is set when the unsigned value M + C is larger than A (a borrow), and V when the
*   signed result overflows (M68HC11 Reference Manual, appendix A, SBC). $10 - $FF - 1 = $10 with a borrow, so
*   C = 1.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values of A with M = $FF and M = $7F, with C = 0 and C = 1)
*   Wookie first forms M + C in 8 bits and then subtracts that from A. The result is always right, but when
*   M = $FF and C = 1, M + C wraps to $00, so Wookie subtracts 0 and clears C. When M + C = $80 (M = $7F, C = 1),
*   V is computed for subtracting -128 and is wrong.
*
* WHY IT MATTERS
*   Multi-byte subtraction (SUBB on the low bytes, then SBCA on the high bytes) gives the right bytes, but the final
*   C (borrow) can be wrong in Wookie, so a following BCS or BLO can take the wrong branch.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000: $01 means BCS branched (Motorola),
*   $02 means it did not (Wookie).
*
* EXPECTED RESULTS
*@ both:   register A 10
*@ wookie: memory 0000 02
*@ spec:   memory 0000 01

	ORG	$C000
	LDAA	#$10
	SEC			C = 1 (a borrow from the low bytes)
	SBCA	#$FF		A = $10 - $FF - 1 = $10; Motorola: C = 1; Wookie: C = 0
	BCS	BORROW
	LDAB	#2
	STAB	$0000
	STOP
BORROW	LDAB	#1
	STAB	$0000
	STOP
	END
