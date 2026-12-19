	ORG	$C000
	NOP
	; comment after a tab
LOOP	; comment after a label
	NOP	; comment after an instruction
NEXT	;no space
  ; after spaces
	LDX	#LOOP
	LDY	#NEXT
	BRA	LOOP
