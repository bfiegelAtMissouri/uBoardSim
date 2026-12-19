* is $FFF0 initialized in Briefcase mode?
	ORG	$C100
	LDD	$FFF0
	STD	$0000
	STOP
