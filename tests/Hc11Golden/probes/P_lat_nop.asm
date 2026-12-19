* RTI interrupt timing: 16 interrupts; each records TCNT (first instruction of the routine) and the return address
	ORG	$FFF0
	FDB	ISR
	ORG	$0000
PTR	FDB	TAB
N	FCB	0
	ORG	$0100
TAB	RMB	64
	ORG	$C000
	LDS	#$01FF
	LDAA	#$40
	STAA	$1025
	STAA	$1024
	CLI
LOOP	NOP
	NOP
	NOP
	BRA	LOOP
ISR	LDD	$100E
	LDX	PTR
	STD	0,X
	TSY
	LDD	7,Y
	STD	2,X
	INX
	INX
	INX
	INX
	STX	PTR
	LDAA	#$40
	STAA	$1025
	INC	N
	LDAA	N
	CMPA	#16
	BNE	OUT
	STOP
OUT	RTI
