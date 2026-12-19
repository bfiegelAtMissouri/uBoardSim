* SWI in Briefcase mode through the pseudo-vector at $00F4
	ORG	$0000
HIT	FCB	0
	ORG	$C000
	LDS	#$01FF
	SWI
	STOP
HANDLER	INC	HIT
	RTI
	ORG	$00F4
	JMP	HANDLER
