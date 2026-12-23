// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Checking;

namespace UBoardSim.Tests;

/// <summary>Exercises for the ATmega328P: the checker with a program in GNU assembler syntax.</summary>
public class UcsimAvrExerciseTests
{
    private const string Exercise = """
        {
          "id": "average", "title": "Average", "processor": "avr",
          "header": { "fields": [ { "name": "Name", "pattern": "Name:\\s*\\S+" } ] },
          "inputs": ["first", "second"],
          "outputs": [ { "label": "average", "bytes": 1 }, { "label": "sum", "bytes": 2 }, { "label": "@R24" } ],
          "stackBalanced": true,
          "noHardcodedAddresses": true,
          "forbiddenMnemonics": ["MUL"],
          "subroutine": { "orgPattern": "^halve:", "maxRts": 1, "noStaticVariables": true, "mainDataLabels": ["first", "second"] },
          "cases": [
            { "name": "small", "set": { "first": "2", "second": "4" }, "expect": { "average": "3", "sum": "6", "@R24": "3" } },
            { "name": "carry", "set": { "first": "0xFF", "second": "0b11111111" }, "expect": { "average": "0xFF", "sum": "0x1FE" } }
          ]
        }
        """;

    private const string Program = """
        /*******************
         * Name: Ada
         *******************/
        #include <avr/io.h>
                .global __do_copy_data
                .global __do_clear_bss
                .data
        first:  .byte 1         ; the first number
        second:
                .byte 1
                .section .bss
        sum:    .space 2
        average: .space 1
                .text
                .global main
        main:   lds  r24, first
                lds  r18, second
                clr  r25
                add  r24, r18
                adc  r25, r1
                sts  sum, r24
                sts  sum+1, r25
                rcall halve
                sts  average, r24
                ret
        halve:  lsr  r25
                ror  r24
                ret
        """;

    private static ExerciseReport Check(string source, string exercise = Exercise)
    {
        var spec = ExerciseSpec.LoadFile(exercise).Find(null);
        return new ExerciseChecker(spec).Check(source, "average.S");
    }

    private static string Text(ExerciseReport report) => string.Join("\n", report.Checks.Select(check => $"{check.Status} {check.Id}: {string.Join("; ", check.Details)}")
        .Concat(report.Cases.Select(result => $"{result.Passed} {result.Name}: {result.Detail}")));

    [Fact(DisplayName = "Checker, ATmega328P: a correct program passes, with labels beside and above their data and words low byte first")]
    public void Passes()
    {
        var report = Check(Program);
        Assert.True(!report.Failed.Any() && 2 == report.Cases.Count && report.Cases.All(result => result.Passed), Text(report));
        Assert.Contains(report.Cases, result => result.Detail.Contains("sum = 0x01FE"));
    }

    [Fact(DisplayName = "Checker, ATmega328P: main may end in a loop, with its return address still on the stack")]
    public void EndsInLoop()
    {
        var report = Check(Program.Replace("average, r24\n        ret", "average, r24\ndone:   rjmp done"));
        Assert.True(!report.Failed.Any(), Text(report));
    }

    [Theory(DisplayName = "Checker, ATmega328P: each mistake fails its check")]
    [InlineData("ror  r24", "nop", CheckIds.Results)]
    [InlineData("lds  r24, first", "lds  r24, 0x0100", CheckIds.HardcodedAddresses)]
    [InlineData("clr  r25", "mul  r25, r25", CheckIds.Forbidden)]
    [InlineData("sts  average, r24", "sts  average, r24\n        sts  first, r24", CheckIds.InputsChanged)]
    [InlineData("sts  average, r24\n        ret", "sts  average, r24\n        push r24\ndone:   rjmp done", CheckIds.StackBalanced)]
    [InlineData("ror  r24", "ror  r24\n        lds  r19, first", CheckIds.MainDataInSubroutine)]
    [InlineData("ror  r24", "ror  r24\n        sts  average, r24", CheckIds.StaticVariables)]
    [InlineData("ror  r24", "ror  r24\n        brcc 1f\n        ret\n1:", CheckIds.MultipleRts)]
    [InlineData(" * Name: Ada", " * Ada", CheckIds.Header)]
    public void Fails(string correct, string wrong, string check)
    {
        Assert.Contains(correct, Program);
        var report = Check(Program.Replace(correct, wrong));
        Assert.True(report.Failed.Any(failed => check == failed.Id), Text(report));
        Assert.DoesNotContain("STOP", Text(report));
        Assert.DoesNotContain("$", Text(report));
    }

    [Fact(DisplayName = "Checker, ATmega328P: a test case changes .equ, = and #define constants, comments and expressions kept")]
    public void Constants()
    {
        const string Source = """
            #define A 8/2 // four
                    .equ B, 1 ; one
            C = 'x'
                    .text
                    .global main
            main:   ldi r16, A
                    ldi r17, B
                    ldi r18, C
                    ret
            """;
        var report = Check(Source, """
            { "id": "constants", "processor": "avr", "outputs": [ { "label": "@R16" }, { "label": "@R17" }, { "label": "@R18" } ],
              "cases": [ { "name": "all", "set": { "A": "7", "B": "8", "C": "9" }, "expect": { "@R16": "7", "@R17": "8", "@R18": "9" } } ] }
            """);
        Assert.True(!report.Failed.Any() && 1 == report.Cases.Count, Text(report));
    }

    [Fact(DisplayName = "Checker, ATmega328P: the starter exercise works, and the format reference describes the processor field")]
    public void Starter()
    {
        const string Source = """
                    .global __do_copy_data
                    .data
            first:  .byte 1
            second: .byte 1
            sum:    .byte 0
                    .text
                    .global main
            main:   lds r16, first
                    lds r17, second
                    add r16, r17
                    sts sum, r16
                    ret
            """;
        var report = Check(Source, ExerciseFileFormat.StarterFor("avr"));
        Assert.True(!report.Failed.Any() && 2 == report.Cases.Count, Text(report));
        Assert.Contains("THE PROCESSOR", ExerciseFileFormat.Reference);
    }

    [Theory(DisplayName = "Exercise files: an unknown processor, and the 68HC11's rules for another processor, are errors")]
    [InlineData("""{ "id": "x", "processor": "z80" }""", "there is no processor \"z80\"")]
    [InlineData("""{ "id": "x", "processor": "cortex-m0plus" }""", "there is no processor")]
    [InlineData("""{ "id": "x", "processor": "avr", "maxStop": 1 }""", "maxStop")]
    [InlineData("""{ "exercises": [ { "id": "x", "processor": "avr", "subroutine": { "orgPattern": "a", "insDesOnlyInSubroutine": true } } ] }""", "insDesOnlyInSubroutine")]
    public void Refused(string json, string message) =>
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => ExerciseSpec.LoadFile(json)).Message);

    [Fact(DisplayName = "Exercise files: an exercise that names no processor is for the 68HC11")]
    public void DefaultProcessor() => Assert.True(ExerciseSpec.LoadFile("""{ "id": "x" }""").Find(null).IsFor68HC11);
}
