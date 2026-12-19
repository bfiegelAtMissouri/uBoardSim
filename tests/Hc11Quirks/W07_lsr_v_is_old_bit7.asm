* W07  LSR, LSRA, LSRB, and LSRD set V from the old bit 7 (bit 15 for LSRD) in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   After a logical shift right, N = 0 and V = N exclusive-OR C, so V equals the bit shifted out into C
*   (M68HC11 Reference Manual, appendix A, LSR and LSRD). LSRA on $80 gives $40 with C = 0, so V = 0.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values with 8 condition-code patterns, LSRA, LSR memory, and LSRD)
*   Wookie sets V when bit 7 changes during the shift (bit 15 for LSRD). A logical right shift puts 0 in bit 7, so
*   V becomes the operand's old bit 7. For $80, Wookie sets V = 1.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000: $01 means BVS branched (Wookie),
*   $02 means it did not (Motorola).
*
* EXPECTED RESULTS
*@ both:   register A 40
*@ wookie: memory 0000 01
*@ spec:   memory 0000 02

	ORG	$C000
	LDAA	#$80
	LSRA			A = $40, C = 0; Motorola: V = 0; Wookie: V = 1 (old bit 7)
	BVS	VSET
	LDAB	#2
	STAB	$0000
	STOP
VSET	LDAB	#1
	STAB	$0000
	STOP
	END
