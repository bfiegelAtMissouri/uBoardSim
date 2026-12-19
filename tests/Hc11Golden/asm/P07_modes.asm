* P07 direct versus extended and immediate sizes
	ORG	$C000
	LDAA	$FF
	LDAA	$100
	LDAA	$0
	LDAA	<$100
	LDAA	>$10
	LDAA	#$FF
	LDAA	#$100
	LDAA	#-1
	LDD	#$10000
	LDX	#-1
	JMP	$10
	JSR	$10
	LDAA	255,X
	LDAA	256,X
	LDAA	-1,X
	BSET	$10,X $01
	BSET	$10,X,$01
	BSET	$10 #$01
	BRSET	$10 $01 HERE
HERE	BRCLR	$10,$01,HERE
	STOP
	END
