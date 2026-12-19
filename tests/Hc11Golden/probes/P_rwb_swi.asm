* Rug Warrior Bootstrap mode: does SWI use the vector at $BFF6 (pseudo-vector $00F4)?
	ORG	$0000
	LDS	#$01FF
	LDAA	#$7E		JMP at the SWI pseudo-vector
	STAA	$00F4
	LDX	#HANDLER
	STX	$00F5
	CLR	$0100
	SWI
	LDAB	$0100		B = handler runs
	STOP
	ORG	$8000
HANDLER	INC	$0100
	RTI
