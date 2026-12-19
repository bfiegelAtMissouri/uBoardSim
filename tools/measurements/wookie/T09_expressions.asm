* T09  Expressions, number formats, and forward references
*	Record the symbol table at the end of the List View, and the bytes of the two LDAA lines

A1	EQU	2+3*4
A3	EQU	%1010
A4	EQU	@17
A5	EQU	'A
A6	EQU	$FF&$0F|$30
	ORG	$C000
	LDAA	FWD		forward reference
	LDAA	A3		backward reference
FWD	EQU	$10
	STOP
	END
