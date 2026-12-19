* stack instruction TSX with no LDS in the program
	ORG	$C000
	TSX
	NOP
	STOP
SUB	RTS
