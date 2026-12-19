* T11  STOP: what happens when you press Step after STOP?

	ORG	$C000
	LDAA	#1
	STOP
	LDAA	#2
	STOP
	END
