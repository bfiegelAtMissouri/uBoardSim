* T05a  Second LDS: which SP value counts as the bottom of the stack?

	ORG	$C000
	LDS	#$01FF
	LDS	#$01F0
	PSHA
	PULA
	PULA			pulls from $01F1
	STOP
	END
