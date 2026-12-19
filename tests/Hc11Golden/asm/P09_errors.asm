* P09 one error per line
	ORG	$C000
	LDAA
	BOGUS	#1
	LDAA	#
	LDAA	UNDEF
DUP	NOP
DUP	NOP
	STAA	#1
	BRA
	LDAA	#1 2
	LDAA	$G0
	FCB
	ORG
	LDAA	1,Z
	STOP
	END
