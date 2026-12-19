* W15  Wookie takes interrupts with different timing from the Motorola manual
*
* WHAT THE MOTOROLA MANUAL SAYS
*   Entering an interrupt routine (stacking the 9 register bytes and fetching the vector) takes 12 E cycles. After
*   WAI, the registers are already stacked, so only the vector fetch and its overhead remain, but the manual
*   still counts 12 cycles from the interrupt to the first instruction of the routine (M68HC11 Reference Manual,
*   section 5, and the WAI entry of the instruction set). RTIF is set when the real-time interrupt period
*   (8,192 E cycles with RTR1:RTR0 = 00) ends.
*
* WHAT WOOKIE 2.3.6 DOES (measured with 48 RTI interrupts, 16 OC2 interrupts, and 16 TOF interrupts, during NOP
*   loops, IDIV loops, and WAI; tests/HC11Sim.Tests/Golden/probes/P_lat_*)
*   1. Interrupt entry takes 11 E cycles instead of 12.
*   2. RTIF is set 8 E cycles before the end of each period.
*   3. An interrupt that ends WAI takes 2 E cycles to reach the first instruction of the routine.
*   TOF and the output-compare flags are set at the correct cycle, and when several interrupts are pending,
*   Wookie takes them in the manual's priority order.
*
* WHY IT MATTERS
*   Programs that measure time with TCNT inside an interrupt routine read values a few cycles smaller in Wookie.
*   Programs whose results do not depend on exact cycle counts give the same results.
*
* THIS PROGRAM
*   Clears RTIF, enables the RTI interrupt, and waits with WAI. The routine records TCNT, and the main program
*   records TCNT after the return. $0001-$0002: TCNT before WAI; $0003-$0004: TCNT after the return;
*   $0005-$0006: TCNT at the start of the routine.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Start Wookie fresh, Load, Assemble, Run (F10), and look at $0000-$0006.
*
* EXPECTED RESULTS
*@ both:   stop Stopped
*@ wookie: memory 0000 01 00 14 20 22 20 01
*@ spec:   memory 0000 01 00 14 20 34 20 13

	ORG	$FFF0
	FDB	ISR		RTI interrupt vector
	ORG	$0000
CNT	FCB	0
T0	FDB	0
T1	FDB	0
T2	FDB	0
	ORG	$C000
	LDS	#$01FF
	LDAA	#$40
	STAA	$1025		clear RTIF (TFLG2)
	STAA	$1024		enable the RTI interrupt (TMSK2)
	LDD	$100E
	STD	T0
	CLI
	WAI
	LDD	$100E
	STD	T1		TCNT after the return
	SEI
	STOP
ISR	LDD	$100E
	STD	T2		TCNT at the start of the routine
	LDAA	#$40
	STAA	$1025		clear RTIF
	INC	CNT
	RTI
	END
