* stack instruction JSR with no LDS in the program
	ORG	$C000
	JSR	SUB
	NOP
	STOP
SUB	RTS
