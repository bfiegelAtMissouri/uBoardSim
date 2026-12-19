* T01  Full Memory mode: registers after Assemble, and the memory map
*	PORTC address $1003 is used here as ordinary memory

	ORG	$C000
	NOP
	LDAA	#$11
	STAA	$0300		outside $0000-$01FF
	STAA	$8000
	STAA	$1003		register area in Full Memory mode
	LDAB	$1003
	STOP
	END
