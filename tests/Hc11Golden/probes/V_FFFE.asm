* is $FFFE initialized in Briefcase mode?
	ORG	$C100
	LDD	$FFFE
	STD	$0000
	STOP
