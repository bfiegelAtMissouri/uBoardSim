* stack instruction PSHA with no LDS in the program
	ORG	$C000
	PSHA
	NOP
	STOP
SUB	RTS
