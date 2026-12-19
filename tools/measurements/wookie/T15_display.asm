* T15  Display (Briefcase mode): how do port B and port C drive it?
*	Open the Display window and Step through, noting the display after each STAA PORTB

PORTC	EQU	$1003
PORTB	EQU	$1004
DDRC	EQU	$1007

	ORG	$C000
	LDAA	#$FF
	STAA	DDRC
	CLR	PORTC
	LDAA	#'A
	STAA	PORTB		PORTC = 0
	INC	PORTC
	LDAA	#'B
	STAA	PORTB		PORTC = 1
	INC	PORTC
	LDAA	#'C
	STAA	PORTB		PORTC = 2
	INC	PORTC
	LDAA	#'D
	STAA	PORTB		PORTC = 3
	INC	PORTC
	LDAA	#'E
	STAA	PORTB		PORTC = 4
	LDAA	#$80
	STAA	PORTC
	LDAA	#'F
	STAA	PORTB		PORTC = $80
	STOP
	END
