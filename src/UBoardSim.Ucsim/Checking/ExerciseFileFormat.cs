// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Checking;

/// <summary>The exercise file format reference and a starter exercise, shown in the app's Exercise file tab.</summary>
public static class ExerciseFileFormat
{
    /// <summary>A small exercise to start from: checks the end values of registers and memory.</summary>
    public const string Starter = """
        // An exercise file for the uCSim checker. Lines starting with // are comments.
        {
          "id": "add",
          "title": "Add FIRST and SECOND",
          "notChecked": "the header, the comments, and the program structure",

          // What the program leaves at STOP: registers (@A @B @D @X @Y @SP @CCR) and memory labels.
          "outputs": [
            { "label": "@A" },
            { "label": "SUM", "bytes": 1 }
          ],

          // Each case gives labeled data lines new values, runs the program to STOP,
          // and compares the outputs with the expected values.
          "cases": [
            { "name": "2 + 3", "set": { "FIRST": "2", "SECOND": "3" }, "expect": { "@A": "5", "SUM": "5" } },
            { "name": "carry", "set": { "FIRST": "$FF", "SECOND": "1" }, "expect": { "@A": "$00", "SUM": "$00" } }
          ]
        }
        """;

    /// <summary>The same exercise for the ATmega328P.</summary>
    public const string AvrStarter = """
        // An exercise file for the uCSim checker. Lines starting with // are comments.
        {
          "id": "add",
          "title": "Add first and second",
          "processor": "avr",
          "notChecked": "the header, the comments, and the program structure",

          // What the program leaves at its end: registers (@R0 to @R31, @X @Y @Z @SP @SREG) and variables.
          "outputs": [
            { "label": "@R16" },
            { "label": "sum", "bytes": 1 }
          ],

          // Each case gives labeled data lines new values, runs the program to its end,
          // and compares the outputs with the expected values.
          "cases": [
            { "name": "2 + 3", "set": { "first": "2", "second": "3" }, "expect": { "@R16": "5", "sum": "5" } },
            { "name": "carry", "set": { "first": "0xFF", "second": "1" }, "expect": { "@R16": "0", "sum": "0" } }
          ]
        }
        """;

    /// <summary>The same exercise for the ESP32-C3.</summary>
    public const string RiscVStarter = """
        // An exercise file for the uCSim checker. Lines starting with // are comments.
        {
          "id": "add",
          "title": "Add first and second",
          "processor": "rv32imc",
          "notChecked": "the header, the comments, and the program structure",

          // What the program leaves at its end: registers (@a0, @s1, @sp, and so on) and variables.
          "outputs": [
            { "label": "@a0" },
            { "label": "sum", "bytes": 4 }
          ],

          // Each case gives labeled data lines new values, runs the program to its end,
          // and compares the outputs with the expected values.
          "cases": [
            { "name": "2 + 3", "set": { "first": "2", "second": "3" }, "expect": { "@a0": "5", "sum": "5" } },
            { "name": "carry", "set": { "first": "0xFFFFFFFF", "second": "1" }, "expect": { "@a0": "0", "sum": "0" } }
          ]
        }
        """;

    /// <summary>The same exercise for the RP2040.</summary>
    public const string ArmStarter = """
        // An exercise file for the uCSim checker. Lines starting with // are comments.
        {
          "id": "add",
          "title": "Add first and second",
          "processor": "cortex-m0plus",
          "notChecked": "the header, the comments, and the program structure",

          // What the program leaves at its end: registers (@r0 to @r12, @sp, @lr) and variables.
          "outputs": [
            { "label": "@r0" },
            { "label": "sum", "bytes": 4 }
          ],

          // Each case gives labeled data lines new values, runs the program to its end,
          // and compares the outputs with the expected values.
          "cases": [
            { "name": "2 + 3", "set": { "first": "2", "second": "3" }, "expect": { "@r0": "5", "sum": "5" } },
            { "name": "carry", "set": { "first": "0xFFFFFFFF", "second": "1" }, "expect": { "@r0": "0", "sum": "0" } }
          ]
        }
        """;

    /// <summary>A small exercise to start from, for a processor.</summary>
    public static string StarterFor(string processorId) => processorId switch
    {
        Processors.AvrProcessor.Id => AvrStarter,
        Processors.RiscVProcessor.Id => RiscVStarter,
        Processors.ArmProcessor.Id => ArmStarter,
        _ => Starter,
    };

    /// <summary>The format reference, as plain text.</summary>
    public const string Reference = """
        EXERCISE FILE FORMAT

        An exercise file is JSON text. Comments (// to the end of the line) and a trailing comma are allowed.
        A misspelled field name is an error, so a typo does not silently turn a check off.

        The file holds one exercise:   { "id": "largest", "title": "...", ... }
        or a set of exercises:         { "title": "Tables", "exercises": [ { exercise }, { exercise } ] }

        Every field except "id" is optional. A check runs only when its field is set. The checker reports
        what passes; passing every check does not mean an exercise is complete or correct.


        IDENTIFYING THE EXERCISE

        id               short name, for example "largest"
        title            shown in the exercise list and in results
        detect           regular expression; when it matches a line of the program, the app selects this exercise
                         (for example "^\\s*\\*\\s*Largest\\b" matches a header line "* Largest value")
        notChecked       text shown with every result: what the exercise requires that this file does not check


        THE PROCESSOR

        processor        "hc11" (default; the 68HC11), "avr" (the ATmega328P), "rv32imc" (the ESP32-C3), or
                         "cortex-m0plus" (the RP2040). For all but "hc11":
                           a program ends when main returns, or at a loop that nothing interrupts, where the
                           text below says STOP; "mode" and "maxStop" do not apply
                           registers of "avr" are @R0 to @R31, @X, @Y, @Z, @SP, and @SREG; those of
                           "rv32imc" are @a0 to @a7, @t0 to @t6, @s0 to @s11, @ra, and @sp, of 4 bytes; and
                           those of "cortex-m0plus" are @r0 to @r12, @sp, @lr, and @xPSR, of 4 bytes
                           "set" changes NAME: .byte (or .half, .word, .space, .ascii), .equ NAME, NAME =, and
                           #define NAME lines, with values as the GNU assembler writes them (0xFF)
                           a value of 2 or 4 "bytes" has its lowest byte first in memory; "expect" gives the number
                           header lines start with ; ("avr" only), @ ("cortex-m0plus" only), #, or // or are in
                           a /* comment */
                           "subroutine": "orgPattern" matches the subroutine's label line, for example
                           "^average:"; the subroutine goes on to the next .global, .text, .data, or
                           .section, or to a line that "endPattern" matches; "maxRts" counts RET, or for
                           "cortex-m0plus" BX LR and POP {PC}


        RUNNING THE PROGRAM

        mode             "FullMemory" (default; all 64K is memory), "Briefcase" (Wookie's Briefcase map with I/O),
                         "RugWarriorBootstrap", or "RugWarriorExpanded"
        maxInstructions  a run longer than this counts as "did not reach STOP" (default 5000000)


        RESULTS AT STOP

        outputs          what each test case compares, a list of:
                           { "label": "@A" }                 a register: @A @B @D @X @Y @SP @CCR
                           { "label": "SUM", "bytes": 2 }    memory at a label, "bytes" per value (default 1)
                           { "label": "SQUARES", "bytes": 2, "countFrom": "VALS", "countOffset": -1 }
                                                              one value per value on the VALS line, less one
                                                              (for a table that ends with a sentinel)
        inputs           labels whose bytes the program must not change, for example [ "FIRST", "SECOND" ]
        stackBalanced    true: SP must be back at the value the program loaded with LDS
        noClosedStack    true: no instruction may read or write a byte of the stack that was already pulled or closed
                         with INS, TXS, or the like (68HC11 only)


        TEST CASES

        cases            a list of test cases; each runs the program once (or "repeat" times):
          name           shown in the results
          set            new values for labeled FCB, FDB, EQU, or RMB lines, for example
                           "set": { "FIRST": "255", "VALS": "3,9,$FF" }
          replace        regular-expression edits applied to every line before the run, for example
                           "replace": [ { "find": "ORG(\\s+)\\$B000", "with": "ORG${1}$$A000" } ]
                         ("$$" writes a "$"; "${1}" inserts the first group)
          expect         expected values per output, for example "expect": { "@A": "5", "SUM": "$0105" }
                         Values are decimal, $hex (or 0xhex), or %binary (or 0bbinary). A list of several values is separated by
                         commas, one value per item ("bytes" each).
          repeat         run this many times (with new random values each time)
          group          the check this case belongs to (default "results"); give a set of related cases a
                         group, such as "moved", and a title in "checks"

        Values in "set" and "expect" can use:
          rand(lo,hi)              one random number, for example "rand(0,255)"
          randlist(count,lo,hi)    a list of random numbers, for example "randlist(5,0,12),$FF"
          rep(count,value)         a value repeated, for example "rep(400,2),$FF"
        A case with random values has no fixed "expect"; it runs only when a reference solution is loaded
        (Check many programs), and the outputs are compared with the reference's.


        SOURCE CHECKS

        header           the comment block at the top of the program:
          fields                 list of { "name": "Name", "pattern": "^\\s*Name\\s*:\\s*\\S" }; each pattern
                                 must match a header line
          nameField, idField     field names whose text (after ':') is shown as the run's name and ID
                                 (default "Name" and "ID")
          requireDescription     true: text under the description heading
          descriptionHeading     regular expression (default "program\\s+description")
          minDescriptionWords    default 4
          requirePseudocode      true: lines under the pseudocode heading
          pseudocodeHeading      regular expression (default "pseudo\\s*-?\\s*code")
          minPseudocodeLines     default 3
          forbiddenInPseudocode  regular expressions that must not match a pseudocode line, for example "\\bgoto\\b"
        minCommentPercent        share of instructions that must have a comment
        countGroupComments       true: a comment on the instruction line just above or below also counts
        branchLabelPattern       regular expression every branch and JMP target must match (JSR and BSR targets
                                 are not checked), for example "^(LOOP|SKIP|DONE)\\d*$"
        forbiddenMnemonics       instructions the program must not use, for example [ "IDIV" ]
        requiredMnemonics        instructions the program must use, for example [ "JSR" ]
        maxStop                  at most this many STOP instructions (and at least one)
        noHardcodedAddresses     true: no number as a direct or extended operand (LDAA $B000), and no number
                                 of $0100 or more loaded into X or Y; for "avr", no number in LDS or STS; for
                                 "rv32imc", no address of SRAM in LI or LUI; for "cortex-m0plus", none after
                                 LDR's =
        requiredLines            lines that must stay as provided: list of { "pattern": "...", "description": "..." }
        subroutine               rules for the code after an ORG line:
          orgPattern             regular expression for that ORG line, for example "^\\s+ORG\\s+\\$E000\\b"
          maxRts                 exactly this many RTS instructions in the subroutine
          mainDataLabels         labels the subroutine must not read or write
          noStaticVariables      true: the subroutine writes only to the stack
          insDesOnlyInSubroutine true: INS and DES appear only in the subroutine
          resultBytesOnStack     each call leaves exactly this many bytes, its result, on top of the stack after RTS
                                 (68HC11 only)


        TITLES AND HINTS

        checks           per check id: { "title": "...", "hint": "..." }
                         title replaces the default title; hint is shown when the check does not pass.
        Check ids:       assemblerErrors, simulatorErrors, results, inputsChanged, stackBalanced, header,
                         description, pseudocode, pseudocodeWords, comments, branchLabels, forbiddenMnemonics,
                         requiredMnemonics, multipleStop, hardcodedAddresses, requiredLines, multipleRts,
                         mainDataInSubroutine, staticVariables, insDesInMain, closedStack, resultOnStack, and
                         each case group.

        """;
}
