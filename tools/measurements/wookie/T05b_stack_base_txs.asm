* T05b  TXS after LDS: which SP value counts as the bottom of the stack?

	ORG	$C000
	LDS	#$01FF
	LDAA	#$77
	STAA	$01F0		so the byte pulled below is written
	LDX	#$01F0
	TXS			SP = $01EF
	PULA			pulls from $01F0
	PULA			pulls from $01F1 (never written)
	STOP
	END
