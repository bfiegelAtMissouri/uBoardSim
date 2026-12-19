* W18  Wookie names the last uninitialized byte an instruction read, not the first
*
* WHAT THE MOTOROLA MANUAL SAYS
*   Nothing: a real 68HC11 has no uninitialized-memory check. It is a Wookie feature. HC11Sim's specification
*   mode reports the first such byte, which is where the mistake begins.
*
* WHAT WOOKIE 2.3.6 DOES (observed with RTI, SWI, and unset interrupt vectors; tests/HC11Sim.Tests/Golden/probes)
*   When one instruction reads several uninitialized bytes, the message names the last one. Here LDX reads $0010
*   and $0011, and Wookie reports $0011. When an RTI or a pull also goes past the stack base, the message is
*   "Stack underflow" instead.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and read the message.
*
* EXPECTED RESULTS
*@ wookie: stop Error Instruction at c000: Reading from uninitialized memory at 11
*@ spec:   stop Error Instruction at c000: Reading from uninitialized memory at 10

	ORG	$C000
	LDX	$0010		neither $0010 nor $0011 has a value
	STOP
	END
