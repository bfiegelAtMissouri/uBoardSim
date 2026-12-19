* W09  ASR n,Y writes its result to n,X in Wookie
*
* WHAT THE MOTOROLA MANUAL SAYS
*   ASR n,Y (opcode $18 $67 n) shifts the byte at Y + n right arithmetically and stores the result back at Y + n
*   (M68HC11 Reference Manual, appendix A, ASR).
*
* WHAT WOOKIE 2.3.6 DOES (observed with several X, Y, and offset values)
*   Wookie reads the byte at Y + n and sets the flags correctly, but stores the result at X + n, the address
*   ASR n,X would use. The byte at Y + n is unchanged, and whatever is at X + n is overwritten.
*   The other n,Y read-modify-write instructions (ASL, LSR, ROL, ROR, INC, DEC, NEG, COM, CLR) work as the manual
*   says.
*
* WHY IT MATTERS
*   A program that divides a table entry by 2 with ASR 0,Y leaves the entry unchanged and corrupts the memory X
*   points to.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0020 (Y + 0) and $0040 (X + 0) in the
*   Memory window.
*
* EXPECTED RESULTS
*@ wookie: memory 0020 84
*@ wookie: memory 0040 C2
*@ spec:   memory 0020 C2
*@ spec:   memory 0040 77

	ORG	$C000
	LDAA	#$84
	STAA	$0020		the byte to shift, at Y + 0
	LDAA	#$77
	STAA	$0040		an unrelated byte, at X + 0
	LDY	#$0020
	LDX	#$0040
	ASR	0,Y		Motorola: $0020 = $C2; Wookie: $0040 = $C2 and $0020 unchanged
	STOP
	END
