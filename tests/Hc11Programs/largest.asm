***********************************************************
* Author: Ada Example
* Largest value
*
* Program description: finds the largest of the COUNT
* unsigned bytes in TABLE and stores it in BIGGEST.
*
* Pseudocode:
*   biggest = 0
*   repeat COUNT times:
*     if TABLE[i] > biggest then biggest = TABLE[i]
*     i = i + 1
*   BIGGEST = biggest
***********************************************************

	ORG	$B000
TABLE	FCB	23,7,91,42,64	the values
COUNT	EQU	5		number of values
BIGGEST	RMB	1		the result

	ORG	$C000
	LDX	#TABLE		X points at the first value
	LDAB	#COUNT		B counts the values left
	CLRA			A holds the largest so far
NEXT	CMPA	0,X		is this value larger?
	BHS	KEEP		no: keep A
	LDAA	0,X		yes: take it
KEEP	INX			next value
	DECB			one value fewer
	BNE	NEXT		more values?
	STAA	BIGGEST		store the result
	STOP
	END
