* output compare 2 flag timing: set TOC2 ahead of TCNT, poll OC2F, and record TCNT when it is seen
	ORG	$0000
R	RMB	8
	ORG	$C000
	LDAA	#$40
	STAA	$1023		clear OC2F
	LDD	$100E
	ADDD	#100
	STD	R		the compare value
	STD	$1018		TOC2
POLL	LDAA	$1023
	ANDA	#$40
	BEQ	POLL
	LDD	$100E
	STD	R+2		TCNT just after the flag was seen
	STOP
