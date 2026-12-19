* W01  Wookie takes the stack base from the LAST "LDS #value" line in the program
*
* WHAT THE MOTOROLA MANUAL SAYS
*   The 68HC11 has no idea of a "defined" stack. LDS loads SP, and PSHA stores A at the address in SP and then
*   decrements SP (M68HC11 Reference Manual, section 6 and the PSHA entry in appendix A). A real 68HC11 runs this
*   program to the end: A = $05 and SP = $0FF0 at STOP.
*
* WHAT WOOKIE 2.3.6 DOES (observed by running this program)
*   Before it runs a program, Wookie looks through the program text for "LDS #value" lines and keeps the value
*   from the LAST one ($0FF0 here). The stack counts as "defined" only after SP has been loaded with exactly that
*   value. Here the first LDS loads $0FFF, so the PSHA after it stops the run with
*       "Stack-related instruction fetched at c003, but stack undefined."
*   The second LDS has not even run yet. Removing the second LDS (or making both #$0FFF) makes the error go away.
*   Related observations (programs W02 and W03):
*     - an LDS that loads a value above that base, once the stack is defined, gives "Stack underflow";
*     - TXS with no "LDS #value" anywhere in the program never defines the stack;
*     - "LDS label" (extended or direct) does not set the base, but it defines the stack if it loads the base value.
*
* WHY IT MATTERS
*   A program that moves the stack (two LDS instructions, or LDS #... after a subroutine call) stops with
*   "stack undefined" in Wookie even though it is correct.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10).
*
* EXPECTED RESULTS (read by tests/HC11Sim.Tests/WookieQuirkTests.cs)
*@ wookie: stop Error Stack-related instruction fetched at c003, but stack undefined
*@ spec:   stop Stopped
*@ spec:   register A 05
*@ spec:   register SP 0FF0

	ORG	$C000
	LDS	#$0FFF		SP = $0FFF; Wookie's stack base is $0FF0 (from the LDS below)
	PSHA			Wookie: "stack undefined"
	PULA
	LDAA	#5
	LDS	#$0FF0		the last LDS #value line in the program
	STOP
	END
