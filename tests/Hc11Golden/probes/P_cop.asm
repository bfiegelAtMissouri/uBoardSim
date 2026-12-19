* COP watchdog: enable it and never service it. A real 68HC11 with COP enabled resets through $FFFA.
	ORG	$FFFA
	FDB	COPRST
	ORG	$0000
STATE	FCB	0
	ORG	$C000
	LDS	#$01FF
	CLR	$103F		CONFIG: NOCOP = 0 (only takes effect after a reset on real hardware)
	LDAA	#$03
	STAA	$1039		OPTION: CR1:CR0 = 11 (longest timeout), within the first 64 cycles
	LDX	#0
LOOP	DEX
	BNE	LOOP		about 393,000 cycles
	LDAA	#1
	STAA	STATE
	STOP
COPRST	LDAA	#$C0
	STAA	STATE
	STOP
