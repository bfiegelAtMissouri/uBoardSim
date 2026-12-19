* Port registers: values at reset, then each port written and read back
	ORG	$0000
R	RMB	24
	ORG	$C000
* values at reset
	LDAA	$1000		PORTA
	STAA	R
	LDAA	$1004		PORTB
	STAA	R+1
	LDAA	$1003		PORTC
	STAA	R+2
	LDAA	$1005		PORTCL
	STAA	R+3
	LDAA	$1007		DDRC
	STAA	R+4
	LDAA	$1002		PIOC
	STAA	R+5
	LDAA	$1008		PORTD
	STAA	R+6
	LDAA	$1009		DDRD
	STAA	R+7
	LDAA	$100A		PORTE
	STAA	R+8
	LDAA	$1026		PACTL
	STAA	R+9
* port B: write $A5, read back
	LDAA	#$A5
	STAA	$1004
	LDAA	$1004
	STAA	R+10
* port C all outputs: write $3C, read PORTC, PORTCL, DDRC
	LDAA	#$FF
	STAA	$1007
	LDAA	#$3C
	STAA	$1003
	LDAA	$1003
	STAA	R+11
	LDAA	$1005
	STAA	R+12
	LDAA	$1007
	STAA	R+13
* port C low half outputs (DDRC $0F): write $F5, read back
	LDAA	#$0F
	STAA	$1007
	LDAA	#$F5
	STAA	$1003
	LDAA	$1003
	STAA	R+14
* all outputs again: what the latch holds
	LDAA	#$FF
	STAA	$1007
	LDAA	$1003
	STAA	R+15
* all inputs
	CLR	$1007
	LDAA	$1003
	STAA	R+16
* port A: write $78 (PA3-PA6 are outputs)
	LDAA	#$78
	STAA	$1000
	LDAA	$1000
	STAA	R+17
* port D: DDRD $3F, write $2A
	LDAA	#$3F
	STAA	$1009
	LDAA	#$2A
	STAA	$1008
	LDAA	$1008
	STAA	R+18
* PA7 as an output (DDRA7 in PACTL), write $80
	LDAA	#$80
	STAA	$1026
	STAA	$1000
	LDAA	$1000
	STAA	R+19
* PIOC: write $FF, read back
	LDAA	#$FF
	STAA	$1002
	LDAA	$1002
	STAA	R+20
* port B written last: $5A
	LDAA	#$5A
	STAA	$1004
	LDAA	$1004
	STAA	R+21
	STOP
