* Display: PIOC left at its reset value $03 (Briefcase mode)
PORTC	EQU	$1003
PORTB	EQU	$1004
DDRC	EQU	$1007
	ORG	$C000
	LDAA	#$03
	STAA	DDRC
	LDAA	#2
	STAA	PORTC		position 2
	LDAB	#'Z'
	STAB	PORTB
	STOP
