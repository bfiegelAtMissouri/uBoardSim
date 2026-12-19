* W20  BSET, BCLR, BRSET, and BRCLR operands written with commas
*
* WHAT THE MOTOROLA MANUAL SAYS
*   The address, mask, and branch target of the bit instructions are separate operands (M68HC11 Reference Manual,
*   appendix A, BSET and BRSET). Written with spaces between them, as Wookie expects: BSET $10 $80
*   (direct), BSET 4,X $80 (indexed), BRSET $10 $01 LABEL. Wookie reads that form correctly.
*
* WHAT WOOKIE 2.3.6 DOES (observed with 24 variations)
*   Wookie splits the operands only at spaces. When the first operand contains a comma, Wookie takes the
*   instruction as indexed: the character right after the comma picks the index register (Y or y for Y, any other
*   character for X), and any text after that character is the mask. So:
*     BSET $10,$80      is BSET $10,X with mask 80 (decimal), that is $50   (bytes 1C 10 50)
*     BSET $10,#$80     is BSET $10,X with mask $80                          (bytes 1C 10 80)
*     BSET $10,X,$01    is BSET $10,X with mask 0 (",$01" cannot be read)    (bytes 1C 10 00)
*     BCLR $20,%101     is BCLR $20,X with mask 101 (decimal), that is $65   (bytes 1D 20 65)
*     BRSET $10,$01,L   has no branch target: "Branch out of Range"
*   Wookie gives no warning for any of these.
*
* WHAT HC11SIM DOES
*   Wookie behavior: the same bytes as Wookie, with a warning that shows how Wookie reads the line.
*   Motorola spec behavior (and Strict Motorola syntax): an error that asks for spaces between the operands.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, and look at the bytes in the List View.
*
* EXPECTED RESULTS
*@ wookie: memory C000 1C 10 50 1C 10 80 1C 10 00 1D 20 65
*@ spec:   assembles no

	ORG	$C000
	BSET	$10,$80
	BSET	$10,#$80
	BSET	$10,X,$01
	BCLR	$20,%101
	STOP
	END
