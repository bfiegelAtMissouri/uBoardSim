* T07  Which alternate mnemonics does Wookie accept?
*	Record which line numbers show an error

	ORG	$C000
	LDA	#1
	LDB	#1
	STA	$10
	STB	$10
	CMPD	#1
	CMPX	#1
	CMPY	#1
	ORA	#1
	ORB	#1
	LDAD	#1
	STAD	$10
	LSL	$10
	LSLD
	BHS	*
	BLO	*
	STOP
	END
