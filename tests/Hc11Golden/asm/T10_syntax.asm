* T10  Labels, comments, bit instructions, and forced addressing
*	Record which line numbers show an error, and the bytes for each line

	ORG	$C000
loop	NOP
LOOP	NOP
COLON:	NOP
ALONE
ABCDEFGHIJKLMNOPQRST	NOP
	NOP		; semicolon comment
; semicolon in column 1
	BSET	$10 $80
	BSET	$10,$80
	BSET	$10,#$80
	BRSET	0,X $80 LOOP
	BRSET	0,X,#$80,LOOP
	LDAA	<$10
	LDAA	>$10
	LDAA	,X
	LDAA	ALONE
	STOP
	END
