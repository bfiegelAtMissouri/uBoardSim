* is $FFF8 initialized in Briefcase mode?
	ORG	$C100
	LDD	$FFF8
	STD	$0000
	STOP
