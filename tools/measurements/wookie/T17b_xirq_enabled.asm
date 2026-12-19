* T17b  XIRQ after clearing the X bit with TAP

	ORG	$D000
COUNT	RMB	1

	ORG	$C000
	LDS	#$01FF
	CLR	COUNT
	TPA
	ANDA	#$BF		clear X
	TAP
WHILE	BRA	WHILE

	ORG	$E000
XISR	INC	COUNT
	RTI

	ORG	$FFF4
	FDB	XISR
	END
