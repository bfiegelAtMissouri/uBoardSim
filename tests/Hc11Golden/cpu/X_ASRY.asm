* X_ASRY: where does ASR n,Y write in Wookie?
	ORG	$3000
	LDS	#$0FF0
	LDAA	#$8D
	STAA	$0320
	LDAA	#$81
	STAA	$0405
	LDX	#$5180
	LDY	#$0300
	ASR	$20,Y
	LDX	#$5800
	LDY	#$0400
	ASR	$05,Y
	STOP
