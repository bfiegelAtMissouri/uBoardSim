* Stack in the control registers: run to STOP in Full Memory mode,
* then read ACCA and ACCB in the MCU window.
*   ACCB = $5A: Wookie keeps pushed bytes in memory
*   ACCB = $00: Wookie sends them to PORTC (the chip's behavior)
	ORG	$C000
START	LDS	#$1003
	LDAA	#$5A
	PSHA
	LDAB	#$0F
	STAB	$1007
	PSHB
	PULA
	PULB
	STOP
