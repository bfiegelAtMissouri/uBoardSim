* T03b  Read a variable that was never written (Full Memory mode)

	ORG	$B000
VAR	RMB	1

	ORG	$C000
	LDAA	#$55
	LDAA	VAR
	STOP
	END
