* W08  ROR: V in Wookie is old bit 7 xor old C for RORA and RORB, and always 0 for ROR on memory
*
* WHAT THE MOTOROLA MANUAL SAYS
*   ROR shifts right through C: the old C goes into bit 7 and bit 0 goes into C. V = N exclusive-OR C after the
*   rotate (M68HC11 Reference Manual, appendix A, ROR). RORA on $01 with C = 0 gives $00 with C = 1 and N = 0, so
*   V = 1. ROR on a memory byte $01 gives the same V = 1.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values with 8 condition-code patterns)
*   RORA and RORB: V is set when bit 7 changes (old bit 7 exclusive-OR the old C). For $01 with C = 0, bit 7 stays
*   0, so V = 0.
*   ROR on memory (extended and indexed): V is always 0.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000 (after RORA) and $0001 (after ROR on
*   memory): $01 means BVS branched (Motorola), $02 means it did not (Wookie).
*
* EXPECTED RESULTS
*@ wookie: memory 0000 02 02
*@ spec:   memory 0000 01 01

	ORG	$C000
	CLC
	LDAA	#$01
	RORA			A = $00, C = 1, N = 0; Motorola: V = 1; Wookie: V = 0
	BVS	V1
	LDAB	#2
	BRA	S1
V1	LDAB	#1
S1	STAB	$0000
	LDAA	#$01
	STAA	$0010
	CLC
	ROR	$0010		$0010 = $00, C = 1; Motorola: V = 1; Wookie: V = 0
	BVS	V2
	LDAB	#2
	BRA	S2
V2	LDAB	#1
S2	STAB	$0001
	STOP
	END
