* stack instruction BSR with no LDS in the program
	ORG	$C000
	BSR	SUB
	NOP
	STOP
SUB	RTS
