* T01b  Full Memory mode: are $1000-$103F I/O registers, ordinary memory, or ignored?
*       Run, then record the four Variable Watch values and any lit LEDs in the Port B and C windows.
*       Ordinary memory gives RC $5A, RB $A5, RAD $3C3C, RA $FF.

	ORG	$0000
RC	RMB	1		PORTC read back
RB	RMB	1		PORTB read back
RAD	RMB	2		$1030-$1031 read back
RA	RMB	1		PORTA read back

	ORG	$C000
	LDAA	#$FF
	STAA	$1007		DDRC: all port C bits outputs
	LDAA	#$5A
	STAA	$1003		PORTC
	LDAA	$1003
	STAA	RC
	LDAA	#$A5
	STAA	$1004		PORTB (output only on a real 68HC11)
	LDAA	$1004
	STAA	RB
	LDY	#$3C3C
	STY	$1030		$1030-$1031 are ADCTL and ADR1 on a real 68HC11
	LDY	$1030
	STY	RAD
	LDAA	#$FF
	STAA	$1000		PORTA: bits 0-2 input only, 3-6 output only
	LDAA	$1000
	STAA	RA
	STOP
	END
