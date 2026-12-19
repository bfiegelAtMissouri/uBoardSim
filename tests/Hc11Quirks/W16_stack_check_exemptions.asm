* W16  Wookie does not check that the stack is defined for RTI, SWI, WAI, TSX, and TSY
*
* WHAT THE MOTOROLA MANUAL SAYS
*   A real 68HC11 has no "stack undefined" check: every instruction uses whatever value SP holds. The check is a
*   Wookie feature that catches a missing LDS. HC11Sim's specification mode keeps the check and applies it to every
*   instruction that uses the stack.
*
* WHAT WOOKIE 2.3.6 DOES (observed by running one program for each stack instruction, each with no LDS;
*   tests/HC11Sim.Tests/Golden/probes/S_*)
*   JSR, BSR, RTS, PSHx, PULx, INS, and DES stop with "Stack-related instruction fetched at c000, but stack
*   undefined". RTI, SWI, WAI, TSX, and TSY are not checked:
*     RTI pulls 9 bytes from $0001-$0009 and stops with "Reading from uninitialized memory at 9" (the last of the
*       uninitialized bytes it read, see W18).
*     SWI stacks the registers at $FFF7-$FFFF (SP = 0) and stops at the unset SWI vector ("... at fff7").
*     WAI stacks the registers and waits.
*     TSX and TSY load SP + 1, here $0001.
*
* WHY IT MATTERS
*   A program that forgets LDS is told so by Wookie when it calls a subroutine, but not when it first uses TSX,
*   TSY, or SWI.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at X.
*
* EXPECTED RESULTS
*@ wookie: stop Stopped
*@ wookie: register X 0001
*@ spec:   stop Error Stack-related instruction fetched at c000, but stack undefined

	ORG	$C000
	TSX			no LDS before this: Wookie loads X = SP + 1 = $0001
	STOP
	END
