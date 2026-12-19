* P05 mnemonic and register case
	ORG	$C000
	ldaa	#1
	LdAa	#2
	ldaa	0,x
	LDAA	0,x
	ldaa	0,X
	LDAA	,X
	LDAA	X
	LDAA	0,Y
	org	$C100
	nop
	stop
	end
