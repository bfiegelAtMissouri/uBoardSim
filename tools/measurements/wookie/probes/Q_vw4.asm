* Variable Watch: RMB with odd counts, and the Add/Modify/Delete/Base buttons
	ORG	$B000
R3	RMB	3
R5	RMB	5
W	FDB	$1234
B	FCB	$41
	ORG	$C000
	LDAA	#$55
	STAA	$B100
	STOP
	END
