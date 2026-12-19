* illegal opcode with the vector set (Full Memory)
	ORG	$C000
	LDS	#$01FF
	CLI
	LDAA	#$55
BAD	FCB	$41
	STOP
HANDLER	TSX
	LDY	7,X
	STOP
	ORG	$FFF8
	FDB	HANDLER
	END
