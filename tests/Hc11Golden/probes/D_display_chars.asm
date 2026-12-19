* Display: one character at each position; lowercase and bit 7 set (Briefcase mode)
PIOC	EQU	$1002
PORTC	EQU	$1003
PORTB	EQU	$1004
DDRC	EQU	$1007
	ORG	$C000
	CLR	PIOC		simple strobe mode, so the display works
	LDAA	#$03
	STAA	DDRC		PC1-PC0 outputs: they pick the position
	LDAA	#3
	STAA	PORTC		position 3 (leftmost)
	LDAB	#'W'
	STAB	PORTB
	LDAA	#2
	STAA	PORTC		position 2
	LDAB	#$6B		lowercase k
	STAB	PORTB
	LDAA	#1
	STAA	PORTC		position 1
	LDAB	#$C1		A with bit 7 set
	STAB	PORTB
	CLR	PORTC		position 0 (rightmost)
	LDAB	#'7'
	STAB	PORTB
	STOP
