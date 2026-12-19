* A/D converter registers: start a conversion and read the status and results
	ORG	$0000
R	RMB	8
	ORG	$C000
	LDAA	#$80
	STAA	$1039		OPTION: ADPU = 1 (A/D powered)
	LDAA	$1030
	STAA	R
	LDAA	#$30		ADCTL: SCAN = 1, MULT = 1, channels 0-3
	STAA	$1030
	LDAB	#40
DLY	DECB
	BNE	DLY
	LDAA	$1030
	STAA	R+1
	LDAA	$1031
	STAA	R+2
	LDAA	$1032
	STAA	R+3
	LDAA	$1033
	STAA	R+4
	LDAA	$1034
	STAA	R+5
	LDAA	$1039
	STAA	R+6
	LDAA	$103F
	STAA	R+7
	STOP
