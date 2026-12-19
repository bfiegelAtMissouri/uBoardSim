* W12  DAA after an addition that did not produce two BCD digits
*
* WHAT THE MOTOROLA MANUAL SAYS
*   DAA adjusts A after adding two BCD numbers (ABA, ADD, or ADC), using C, H, and the two hex digits of A. The
*   Reference Manual's DAA table (appendix A) lists the nine combinations a BCD addition can produce, with the
*   correction ($00, $06, $60, or $66) and the new C. The 68HC11 hardware applies the same rules to every value
*   of A, so even an A that cannot come from a BCD addition gets a correction of $06 when the low digit is above 9
*   or H = 1, and $60 when the high digit is above 9 (or above 8 with a low digit above 9) or C = 1.
*
* WHAT WOOKIE 2.3.6 DOES (observed for all 256 values of A with all four combinations of C and H)
*   For the nine combinations in the table, Wookie gives the table's result. For any other combination it adds 1
*   to A and sets C. Examples: A = $35 with C = 1 gives $36 (hardware: $95); A = $04 with H = 1 gives $05
*   (hardware: $0A). N and Z come from the result; Wookie leaves V and H unchanged.
*
* WHY IT MATTERS
*   Correct BCD arithmetic (adding two valid BCD numbers, then DAA) gives the same results in Wookie and on the
*   68HC11. Only DAA on a value that is not the result of a BCD addition differs.
*
* HOW TO SEE IT IN WOOKIE
*   Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000-$0002.
*
* EXPECTED RESULTS
*@ wookie: memory 0000 36 05 45
*@ spec:   memory 0000 95 0A 45

	ORG	$C000
	LDAA	#$35
	SEC			C = 1 with a high digit of 3: not in the DAA table
	DAA
	STAA	$0000
	LDAA	#$0F
	ADDA	#$01		A = $10 would be right in hex; here H = 1 (carry out of the low digit)
	LDAA	#$04		A = $04 with H = 1 (LDAA keeps H): not in the DAA table
	CLC
	DAA
	STAA	$0001
	LDAA	#$27
	ADDA	#$18		a real BCD addition: 27 + 18 = 45
	DAA			both give $45
	STAA	$0002
	STOP
	END
