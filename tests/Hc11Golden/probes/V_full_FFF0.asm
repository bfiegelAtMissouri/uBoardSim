* is $FFF0 set in Full Memory mode?
	ORG	$C100
	LDD	$FFF0
	STD	$0000
	STOP
