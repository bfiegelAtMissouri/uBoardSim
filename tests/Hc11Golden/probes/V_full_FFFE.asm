* is $FFFE set in Full Memory mode?
	ORG	$C100
	LDD	$FFFE
	STD	$0000
	STOP
