* unlabeled continuation rows
	ORG	$B000
A1	FCB	1,2
	FCB	3,4
	FCB	5
	FDB	$1234
B1	RMB	2
	RMB	2
C1	FCB	7
	FCB	8,9
D1	FCB	1,2,3,4
	FCB	6
	ORG	$C000
	STOP
	END
