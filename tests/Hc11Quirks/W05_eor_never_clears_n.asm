* W05  EORA and EORB set N but never clear it in Wookie (except EORB n,Y)
*
* WHAT THE MOTOROLA MANUAL SAYS
*   EORA M: A = A exclusive-OR M. N is set from bit 7 of the result, Z if the result is zero, V is cleared
*   (M68HC11 Reference Manual, appendix A, EOR; CCR effects "- - - - * * 0 -"). $FF EOR $80 = $7F, so N = 0.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values with 8 condition-code patterns, and in every addressing mode)
*   Wookie sets N when the result is negative but never clears it: if N was 1 before the EOR, it stays 1. Z and V
*   are correct. The one exception is EORB n,Y (EORB with Y indexing), which follows the manual.
*   Here LDAA #$FF sets N, so after EORA #$80 Wookie still has N = 1 and BMI branches, although A = $7F.
*
* WHY IT MATTERS
*   Toggling bits with EOR and then testing the sign (BMI, BPL, BGE, BLT) takes the wrong branch in Wookie.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000 in the Memory window: $01 means BMI
*   branched (Wookie), $02 means it did not (Motorola).
*
* EXPECTED RESULTS
*@ both:   register A 7F
*@ wookie: memory 0000 01
*@ spec:   memory 0000 02

	ORG	$C000
	LDAA	#$FF		N = 1
	EORA	#$80		A = $7F; Motorola: N = 0; Wookie: N stays 1
	BMI	MINUS
	LDAB	#2		positive
	STAB	$0000
	STOP
MINUS	LDAB	#1		"negative"
	STAB	$0000
	STOP
	END
