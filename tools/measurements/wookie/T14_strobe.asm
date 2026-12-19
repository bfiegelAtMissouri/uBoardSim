* T14  Strobe A (Briefcase mode): STRA, STAF, PORTCL
*	Run. While it runs, set port C input LEDs to some pattern, then apply STRA if the Port C window has a way to
*	do so. The loop ends when STAF is set.

PIOC	EQU	$1002
PORTCL	EQU	$1005

	ORG	$D000
LATCH	RMB	1
AFTER	RMB	1

	ORG	$C000
WHILE	LDAA	PIOC		while (STAF == 0)
	BPL	WHILE
	LDAA	PORTCL
	STAA	LATCH
	LDAA	PIOC
	STAA	AFTER		STAF should now be 0
	STOP
	END
