* Pulse accumulator: count falling edges on PA7 (click PA7 on and off three times) (Briefcase)
	ORG	$0000
V	RMB	1
	ORG	$C000
	LDAA	#$40
	STAA	$1026
	CLR	$1027
W	LDAA	$1027
	CMPA	#3
	BNE	W
	STAA	V
	STOP
	END
