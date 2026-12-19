* FCB/FDB rows with and without spaces
	ORG	$B000
P1	FCB	1, 2
P2	FCB	1,2
P3	FCB	1, 2, 3
P4	FCB	1,2,3
P5	FCB	1, 2, 3, 4
P6	FDB	1, 2
P7	FDB	1,2
P8	FCB	1,2,3,4,5,6
	ORG	$C000
	STOP
	END
