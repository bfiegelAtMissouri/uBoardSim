* Rug Warrior modes: ports B and C, and TEST ($00)
	ORG	$0100
V_B	RMB	1
V_C	RMB	1
V_CL	RMB	1
	ORG	$0000
	LDAA	#$A5
	STAA	$1004
	LDAA	$1004
	STAA	V_B
	LDAA	#$FF
	STAA	$1007
	LDAA	#$5A
	STAA	$1003
	LDAA	$1003
	STAA	V_C
	LDAA	$1005
	STAA	V_CL
	NOP
	STOP
	END
