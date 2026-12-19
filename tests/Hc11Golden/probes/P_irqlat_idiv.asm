* when is the RTI interrupt taken? TCNT read first thing in the interrupt routine, main loop of IDIV (41 cycles)
	ORG	$FFF0
	FDB	ISR
	ORG	$0000
R	RMB	4
	ORG	$C000
	LDS	#$01FF
	LDAA	#$40
	STAA	$1025		clear RTIF
	STAA	$1024		TMSK2: RTII
	CLI
LOOP	IDIV
	NOP
	NOP
	BRA	LOOP
ISR	LDD	$100E
	STD	R
	TSX
	LDD	7,X		the return address on the stack
	STD	R+2
	STOP
