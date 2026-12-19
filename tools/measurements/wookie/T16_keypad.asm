* T16  Keypad (Briefcase mode): what does a key press change?
*	Run. Open the Keypad and the port windows, press a few keys (note which), then Stop
*	and record the Variable Watch values and anything that changed in the port windows.

PORTA	EQU	$1000
PIOC	EQU	$1002
PORTC	EQU	$1003
PORTCL	EQU	$1005
PORTD	EQU	$1008
PORTE	EQU	$100A

	ORG	$D000
VA	RMB	1
VPIOC	RMB	1
VC	RMB	1
VCL	RMB	1
VD	RMB	1
VE	RMB	1
IRQS	RMB	2		count of IRQ interrupts

	ORG	$C000
	LDS	#$01FF
	CLR	IRQS
	CLR	IRQS+1
	CLI
WHILE	LDAA	PORTA
	STAA	VA
	LDAA	PIOC
	STAA	VPIOC
	LDAA	PORTC
	STAA	VC
	LDAA	PORTCL
	STAA	VCL
	LDAA	PORTD
	STAA	VD
	LDAA	PORTE
	STAA	VE
	BRA	WHILE

	ORG	$E000
ISR	LDD	IRQS
	ADDD	#1
	STD	IRQS
	RTI

	ORG	$FFF2
	FDB	ISR
	END
