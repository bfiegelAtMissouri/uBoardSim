* T08  Which directives does Wookie accept?
*	Record which line numbers show an error, and the bytes listed for each line

	ORG	$C000
Z1	BSZ	2
Z2	ZMB	2
F1	FILL	$AA,2
	OPT	l
	PAGE
	NAM	TEST
	TTL	TEST
	SPC	1
	IFD	Z1
	NOP
	ENDIF
	STOP
	END
