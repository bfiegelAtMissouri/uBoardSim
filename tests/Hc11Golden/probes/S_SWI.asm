* stack instruction SWI with no LDS in the program
	ORG	$C000
	SWI
	NOP
	STOP
SUB	RTS
