***********************************************************
* Author: Ada Example
* Bit count
*
* Program description: for each byte in VALS (a table that
* ends with 0), stores the number of one bits in BITS.
*
* Pseudocode:
*   i = 0
*   while VALS[i] != 0:
*     BITS[i] = ones(VALS[i])
*     i = i + 1
*   ones(v): count = 0; repeat 8 times: count = count + (v & 1); v = v >> 1
***********************************************************

	ORG	$B000
VALS	FCB	5,255,128,$AA,1,0	the values; 0 ends the table
	ORG	$B100
BITS	RMB	5		one count per value

	ORG	$C000
	LDS	#$01FF		stack at the top of internal RAM
	LDX	#VALS		X points at the values
	LDY	#BITS		Y points at the counts
LOOP	LDAA	0,X		next value
	BEQ	DONE		0 ends the table
	JSR	ONES		B = number of one bits in A
	STAB	0,Y		store the count
	INX			next value
	INY			next count
	BRA	LOOP
DONE	STOP

* ones: A = value; returns B = number of one bits. Uses a stack local.
	ORG	$E000
ONES	PSHX			keep the caller's X
	LDAB	#8
	PSHB			local: bits left to look at
	TSX			X points at the local
	CLRB			B counts the ones
SHIFT	LSRA			next bit into C
	ADCB	#0		add it to the count
	DEC	0,X		one bit fewer
	BNE	SHIFT
	INS			drop the local
	PULX			restore the caller's X
	RTS
	END
