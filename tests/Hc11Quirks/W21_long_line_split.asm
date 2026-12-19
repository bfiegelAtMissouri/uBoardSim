* W21  Wookie reads at most 510 characters of a line; the rest becomes another line
*
* WHAT THE MOTOROLA MANUAL SAYS
*   The Motorola assemblers (AS11) treat everything on a line after the operand as a comment, however long the
*   line is.
*
* WHAT WOOKIE 2.3.6 DOES (observed with lines of 505 to 520 characters)
*   Wookie reads a line 510 characters at a time. Characters 511 and on are read as a separate line, which is
*   assembled like any other line: usually an error ("Unrecognized Mnemonic"), but here the rest of the long comment
*   is a tab and LDAA #2, so Wookie assembles a second LDAA. A line of exactly 510 characters only adds an empty
*   line to the listing, which shifts Wookie's line numbers by one from there on.
*   HC11Sim warns about any line longer than 510 characters. With Wookie behavior it also reads the rest as a line
*   of its own, as Wookie does.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, and look at the List View: the long line is split in two.
*   Run (F10) and look at ACCA in the MCU window.
*
* EXPECTED RESULTS
*@ wookie: register A 02
*@ spec:   register A 01

	ORG	$C000
	LDAA	#1	this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is long this comment is lo	LDAA	#2
	STOP
	END
