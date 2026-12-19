* T17  XIRQ (Briefcase mode): is the X bit set after Assemble, and can TAP clear it?
*	Run, press XIRQ twice (on, off), Stop, and record COUNT. Then see the checklist.

	ORG	$D000
COUNT	RMB	1

	ORG	$C000
	LDS	#$01FF
	CLR	COUNT
	CLI
WHILE	BRA	WHILE

	ORG	$E000
XISR	INC	COUNT
	RTI

	ORG	$FFF4
	FDB	XISR
	END
