* Pins switched from output to input, a port C write while inputs, and STAF written to PIOC with STAI set
	ORG	$0000
R	RMB	8
	ORG	$C000
	LDS	#$01FF
* port D: outputs, write $2A, then all inputs
	LDAA	#$3F
	STAA	$1009
	LDAA	#$2A
	STAA	$1008
	CLR	$1009
	LDAA	$1008
	STAA	R
* PA7: output, write $80, then input
	LDAA	#$80
	STAA	$1026
	STAA	$1000
	CLR	$1026
	LDAA	$1000
	STAA	R+1
* port C: write $C3 while all inputs, read; then all outputs, read
	CLR	$1007
	LDAA	#$C3
	STAA	$1003
	LDAA	$1003
	STAA	R+2
	LDAA	#$FF
	STAA	$1007
	LDAA	$1003
	STAA	R+3
* PIOC: write STAF and STAI ($C0); does an IRQ follow CLI?
	CLR	R+4
	LDAA	#$7E		JMP at the IRQ pseudo-vector
	STAA	$00EE
	LDX	#ISR
	STX	$00EF
	LDAA	#$C0
	STAA	$1002
	LDAA	$1002
	STAA	R+5
	CLI
	NOP
	NOP
	SEI
	LDAA	$1002
	STAA	R+6
	STOP
ISR	INC	R+4		count interrupts
	LDAA	$1002		read PIOC, then PORTCL: clears STAF
	LDAA	$1005
	RTI
