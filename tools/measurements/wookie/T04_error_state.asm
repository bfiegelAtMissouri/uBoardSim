* T04  State after a run-time error: is the failing instruction undone?

	ORG	$C000
	LDS	#$01FF
	LDX	#$1234
	PULX			first byte is above the stack base
	STOP
	END
