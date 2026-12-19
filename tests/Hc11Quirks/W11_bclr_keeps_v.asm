* W11  BCLR leaves V unchanged in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   BCLR clears the masked bits, sets N and Z from the result, and clears V (M68HC11 Reference Manual, appendix A,
*   BCLR; CCR effects "- - - - * * 0 -"). BSET does the same and Wookie gets BSET right.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values with 8 condition-code patterns, direct and indexed)
*   N and Z are correct, but V keeps its old value.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000: $01 means BVS branched (Wookie),
*   $02 means it did not (Motorola).
*
* EXPECTED RESULTS
*@ wookie: memory 0000 01
*@ spec:   memory 0000 02
*@ both:   memory 0010 F0

	ORG	$C000
	LDAA	#$FF
	STAA	$0010
	SEV			V = 1
	BCLR	$10 $0F		$0010 = $F0; Motorola: V = 0; Wookie: V stays 1
	BVS	VSET
	LDAB	#2
	STAB	$0000
	STOP
VSET	LDAB	#1
	STAB	$0000
	STOP
	END
