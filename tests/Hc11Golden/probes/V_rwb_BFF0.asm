* Rug Warrior Bootstrap mode: is the bootstrap vector area ($BFC0-$BFFF) set?
	ORG	$0000
	LDD	$BFF0
	STD	$0100
	STOP
