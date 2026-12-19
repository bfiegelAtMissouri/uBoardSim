* T01b  Full Memory mode: are $1000-$103F I/O registers, ordinary memory, or ignored?
*       Run, then record ACCA, ACCB, IX, IY (MCU window) and any lit LEDs in the Port B and C windows.
*       Ordinary memory gives A=$FF B=$5A X=$A5A5 Y=$3C3C.

	ORG	$C000
	LDAA	#$FF
	STAA	$1007		DDRC: all port C bits outputs
	LDAA	#$5A
	STAA	$1003		PORTC
	LDAB	$1003		ACCB = PORTC read back
	LDAA	#$A5
	STAA	$1004		PORTB (output only on a real 68HC11)
	LDX	$1004		IX high byte = PORTB read back
	LDY	#$3C3C
	STY	$1030		$1030 is ADCTL on a real 68HC11
	LDY	$1030		IY = read back
	LDAA	#$FF
	STAA	$1000		PORTA: bits 0-2 input only, 3-6 output only
	LDAA	$1000		ACCA = PORTA read back
	STOP
	END
