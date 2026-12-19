* Display: a write while PIOC is $03 (its reset value), then PIOC cleared and another write (Briefcase mode)
PIOC	EQU	$1002
PORTC	EQU	$1003
PORTB	EQU	$1004
DDRC	EQU	$1007
	ORG	$C000
	LDAA	#$03
	STAA	DDRC
	LDAA	#2
	STAA	PORTC		position 2
	LDAB	#'Z'
	STAB	PORTB		written while PIOC = $03
	CLR	PIOC
	CLR	PORTC		position 0
	LDAB	#'Y'
	STAB	PORTB
	STOP
