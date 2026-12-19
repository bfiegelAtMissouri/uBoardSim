* W03  In Wookie, TXS does not define the stack when the program has no "LDS #value" line
*
* WHAT THE MOTOROLA MANUAL SAYS
*   TXS loads SP with X - 1. Afterwards PSHA stores A at SP, as after LDS. A real 68HC11 runs this program to STOP
*   with A = $00 and SP = $0FF0.
*
* WHAT WOOKIE 2.3.6 DOES (observed by running this program)
*   With no "LDS #value" line anywhere in the program, Wookie has no stack base, so no instruction can define the
*   stack. The PSHA stops the run with "Stack-related instruction fetched at c004, but stack undefined."
*   (In HC11Sim's Motorola spec mode, TXS defines the stack when it was undefined, so the run reaches STOP.)
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10).
*
* EXPECTED RESULTS
*@ wookie: stop Error Stack-related instruction fetched at c004, but stack undefined
*@ spec:   stop Stopped
*@ spec:   register SP 0FF0

	ORG	$C000
	LDX	#$0FF1
	TXS			SP = $0FF0
	PSHA			Wookie: "stack undefined"
	PULA
	STOP
	END
