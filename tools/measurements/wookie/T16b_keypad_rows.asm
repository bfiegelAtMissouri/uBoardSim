* T16b  Keypad rows and columns (Briefcase mode), recorded from Wookie 2.3.6.
*	Open the Keypad window, Reset, Run, hold one key for about half a second, Stop, and read $0000-$001B.
*	Each pass writes the 8 row patterns in PAT to PORTC and reads PORTC back.
*	Recorded (BASE = readings with no key; SEEN = first reading that changed, $AA = none):
*	  Keypad window open, no key:  FE FD FB F7 F0 FF FF F0
*	  Key 5 held, SEEN:            AA DD AA AA D0 AA AA D0   (PC5 low while row PC1 is low)
*	  Key B held, SEEN:            AA AA 7B AA 70 AA AA 70   (PC7 low while row PC2 is low)
*	  NOW after release equals BASE (the key is momentary); STAFS stays 0 (no STAF).
*	  Keypad window closed after reset: 0E 0D 0B 07 00 0F 0F 00 (the column inputs read 0).
*	  With DDRC = $00, $F0, or $1F instead of $0F, a key changes nothing and the Keypad window shows
*	  "DDRC is not set properly!" (as a line of text, not a dialog).
	ORG	$0000
NOW	RMB	8		latest reading for each pattern
SEEN	RMB	8		first reading that differed from BASE ($AA = none)
BASE	RMB	8		readings in the first pass
STAFS	RMB	1		passes that found STAF set
VCL	RMB	1		PORTCL when STAF was set
VPIOC	RMB	1		PIOC when STAF was set
PASSES	RMB	1
	ORG	$0030
PAT	FCB	$FE,$FD,$FB,$F7,$F0,$0F,$FF,$00

	ORG	$C000
	LDS	#$01FF
	LDAA	#$0F
	STAA	$1007		DDRC: bits 0-3 out (rows), 4-7 in (columns)
	CLR	$1002		PIOC = 0
	CLR	STAFS
	CLR	PASSES
	LDX	#0
INIT	LDAA	#$AA
	STAA	SEEN,X
	LDAA	PAT,X
	STAA	$1003
	NOP
	LDAB	$1003
	STAB	BASE,X
	STAB	NOW,X
	INX
	CPX	#8
	BNE	INIT
LOOP	LDX	#0
NEXT	LDAA	PAT,X
	STAA	$1003
	NOP
	LDAB	$1003
	STAB	NOW,X
	CMPB	BASE,X
	BEQ	SAME
	LDAA	SEEN,X
	CMPA	#$AA
	BNE	SAME
	STAB	SEEN,X
SAME	INX
	CPX	#8
	BNE	NEXT
	LDAA	$1002
	BPL	NOSTAF
	STAA	VPIOC
	INC	STAFS
	LDAA	$1005
	STAA	VCL
NOSTAF	INC	PASSES
	BRA	LOOP
