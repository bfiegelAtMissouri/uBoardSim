* T20  Does the timer counter TCNT count? (Briefcase mode)

TCNT	EQU	$100E

	ORG	$D000
T1	RMB	2
T2	RMB	2

	ORG	$C000
	LDD	TCNT
	STD	T1
	NOP
	NOP
	NOP
	LDD	TCNT
	STD	T2
	STOP
	END
