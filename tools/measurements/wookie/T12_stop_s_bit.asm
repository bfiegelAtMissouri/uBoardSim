* T12  STOP with the S bit cleared (on a real 68HC11 STOP is a NOP when S = 1)

	ORG	$C000
	TPA
	ANDA	#$7F		clear S
	TAP
	LDAA	#1
	STOP
	LDAA	#2
	STOP
	END
