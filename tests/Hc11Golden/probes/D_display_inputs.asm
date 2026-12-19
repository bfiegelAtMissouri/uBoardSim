* Display: PC1-PC0 left as inputs, so the position comes from their input levels (Briefcase mode)
PIOC	EQU	$1002
PORTC	EQU	$1003
PORTB	EQU	$1004
	ORG	$C000
	CLR	PIOC
	LDAA	#$03
	STAA	PORTC		ignored: PC1-PC0 are inputs
	LDAB	#'Q'
	STAB	PORTB
	STOP
