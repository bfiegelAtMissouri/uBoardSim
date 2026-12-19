* W02  In Wookie, an LDS that loads SP above the stack base is a "Stack underflow"
*
* WHAT THE MOTOROLA MANUAL SAYS
*   LDS only loads SP. Nothing is pulled, so nothing can underflow. A real 68HC11 runs this program to STOP with
*   SP = $0FFF.
*
* WHAT WOOKIE 2.3.6 DOES (observed by running this program)
*   The stack base is $0FF0 (the last "LDS #value" line, see W01). After the stack is defined, loading SP above
*   the base stops the run after the LDS with "Instruction at c003: Stack underflow." The same happens for TXS
*   (W03).
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10).
*
* EXPECTED RESULTS
*@ wookie: stop Error Instruction at c003: Stack underflow
*@ spec:   stop Stopped
*@ spec:   register SP 0FFF

	ORG	$C000
	LDS	#$0FF0		stack base and stack defined
	LDS	FFF		SP = $0FFF, above the base: Wookie "Stack underflow"
	NOP
	STOP
FFF	FDB	$0FFF
	END
