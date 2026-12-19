* W17  In Wookie, TFLG1 and TFLG2 are not zero when a program starts
*
* WHAT THE MOTOROLA MANUAL SAYS
*   Reset clears TFLG1 ($1023) and TFLG2 ($1025) (M68HC11 Reference Manual, section 10, register descriptions:
*   "RESET: 0 0 0 0 0 0 0 0").
*
* WHAT WOOKIE 2.3.6 DOES (observed in a freshly started Wookie, in Full Memory and Briefcase modes;
*   tests/HC11Sim.Tests/Golden/probes/P_tflg_*)
*   The flags start with values that are not zero and not always the same. In three sets of fresh starts,
*   (TFLG2, TFLG1) was ($69, $6F), ($73, $2D), and ($6E, $75); within each set the values repeated. The bits that
*   were the same every time: in TFLG2, RTIF and PAOVF set and TOF clear; in TFLG1, OC1F clear and OC3F, IC1F,
*   and IC3F set. Wookie's Reset does not clear the flags. HC11Sim's Wookie mode starts every run with
*   TFLG2 = $69 and TFLG1 = $6F, the first values seen. This program keeps only the bits that were the same
*   every time (TFLG2 AND $E0, TFLG1 AND $A5).
*
* WHY IT MATTERS
*   A program that enables an interrupt without first clearing its flag is interrupted at once in Wookie, but not
*   on an EVB just after reset. A program that polls a flag without clearing it first finds it set at once.
*   Clearing a flag (writing 1 to it) before waiting for it is correct in both.
*
* HOW TO SEE IT IN WOOKIE
*   Start Wookie fresh. Processor Mode: Full Memory. Load, Assemble, Run (F10), and look at $0000-$0001.
*
* EXPECTED RESULTS
*@ both:   stop Stopped
*@ wookie: memory 0000 60 25
*@ spec:   memory 0000 00 00

	ORG	$0000
R	RMB	2
	ORG	$C000
	LDAA	$1025		TFLG2
	ANDA	#$E0		TOF, RTIF, PAOVF
	STAA	R
	LDAA	$1023		TFLG1
	ANDA	#$A5		OC1F, OC3F, IC1F, IC3F
	STAA	R+1
	STOP
	END
