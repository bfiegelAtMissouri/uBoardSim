* W06  ASR, ASRA, and ASRB always clear V in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   For the shift and rotate instructions, V = N exclusive-OR C after the shift (M68HC11 Reference Manual,
*   appendix A, ASR: "V: N xor C = [N and not C] or [not N and C]"). ASRA on $01 gives $00 with C = 1 and N = 0,
*   so V = 1.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values with 8 condition-code patterns, accumulator and memory forms)
*   Wookie sets V when bit 7 changes during the shift (bit 7 of the operand exclusive-OR bit 7 of the result). For a
*   left shift that is the same as N xor C, but an arithmetic right shift never changes bit 7, so Wookie always
*   clears V after ASR, ASRA, and ASRB.
*
* WHY IT MATTERS
*   Only a program that tests V (BVS, BVC, BGE, BLT, BGT, BLE) right after ASR sees a difference.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000: $01 means BVS branched (Motorola),
*   $02 means it did not (Wookie).
*
* EXPECTED RESULTS
*@ both:   register A 00
*@ wookie: memory 0000 02
*@ spec:   memory 0000 01

	ORG	$C000
	LDAA	#$01
	ASRA			A = $00, C = 1, N = 0; Motorola: V = 1; Wookie: V = 0
	BVS	VSET
	LDAB	#2
	STAB	$0000
	STOP
VSET	LDAB	#1
	STAB	$0000
	STOP
	END
