* unlabeled data rows
	ORG	$B000
	RMB	1
	RMB	4
	FCB	1,2
	FCB	3
	FDB	$1234
NAMED	RMB	1
	FCC	/AB/
	ORG	$C000
	STOP
	END
