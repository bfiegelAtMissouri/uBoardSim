* T06  FCB lists with and without spaces; Variable Watch sizes

	ORG	$B000
N	FCB	2, 4, 6, 9, 11, $FF
M	FCB	1,2,3
W	FDB	$1234
S	FCC	/AB/

	ORG	$B010
R1	RMB	1
R2	RMB	2
R10	RMB	10

	ORG	$C000
	STOP
	END
