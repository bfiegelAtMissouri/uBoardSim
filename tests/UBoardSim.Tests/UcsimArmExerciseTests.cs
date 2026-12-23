// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Checking;

namespace UBoardSim.Tests;

/// <summary>Exercises for the RP2040: the checker with a program in the Arm GNU assembler's syntax.</summary>
public class UcsimArmExerciseTests
{
    private const string Exercise = """
        {
          "id": "average", "title": "Average", "processor": "cortex-m0plus",
          "header": { "fields": [ { "name": "Name", "pattern": "Name:\\s*\\S+" } ] },
          "inputs": ["first", "second"],
          "outputs": [ { "label": "average", "bytes": 4 }, { "label": "sum", "bytes": 4 }, { "label": "@r0" } ],
          "stackBalanced": true,
          "noHardcodedAddresses": true,
          "forbiddenMnemonics": ["MULS"],
          "minCommentPercent": 5,
          "subroutine": { "orgPattern": "^halve:", "maxRts": 1, "noStaticVariables": true, "mainDataLabels": ["first", "second"] },
          "cases": [
            { "name": "small", "set": { "first": "2", "second": "4" }, "expect": { "average": "3", "sum": "6", "@r0": "3" } },
            { "name": "large", "set": { "first": "0x7FFFFFFF", "second": "0x80000001" }, "expect": { "average": "0", "sum": "0" } },
            { "name": "top bit", "set": { "first": "0xFFFFFFF0", "second": "0b1110" }, "expect": { "average": "0x7FFFFFFF", "sum": "4294967294" } }
          ]
        }
        """;

    private const string Program = """
        @@@@@@@@@@@@@@@@@@@@
        @ Name: Ada
        @@@@@@@@@@@@@@@@@@@@
        #include "hardware/regs/sio.h"
                .syntax unified
                .data
        first:  .word 1; @ the first number
        second:                 @ the second
                .word 1
                .bss
        sum:    .space 4
        average: .space 4
                .text
                .global main
                .thumb_func
        main:   push {r4, lr}
                ldr  r0, =first         @ both numbers
                ldr  r0, [r0]
                ldr  r1, =second
                ldr  r1, [r1]
                adds r0, r0, r1
                ldr  r1, =sum
                str  r0, [r1]
                bl   halve
                ldr  r1, =average
                str  r0, [r1]
                pop  {r4, pc}
        halve:  push {r4, lr}
                lsrs r0, r0, #1
                pop  {r4, pc}
        """;

    private static ExerciseReport Check(string source, string exercise = Exercise) =>
        new ExerciseChecker(ExerciseSpec.LoadFile(exercise).Find(null)).Check(source, "average.S");

    private static string Text(ExerciseReport report) => string.Join("\n", report.Checks.Select(check => $"{check.Status} {check.Id}: {string.Join("; ", check.Details)}")
        .Concat(report.Cases.Select(result => $"{result.Passed} {result.Name}: {result.Detail}")));

    [Fact(DisplayName = "Checker, RP2040: a correct program passes, with labels beside and above their data, @ comments, and words of 32 bits")]
    public void Passes()
    {
        var report = Check(Program);
        Assert.True(!report.Failed.Any() && 3 == report.Cases.Count && report.Cases.All(result => result.Passed), Text(report));
        Assert.Contains(report.Cases, result => result.Detail.Contains("sum = 0xFFFFFFFE"));
        Assert.Equal("Ada", report.AuthorName);
    }

    [Theory(DisplayName = "Checker, RP2040: each mistake fails its check")]
    [InlineData("lsrs r0, r0, #1", "nop", CheckIds.Results)]
    [InlineData("ldr  r0, =first ", "ldr  r0, =0x200000C0 ", CheckIds.HardcodedAddresses)]
    [InlineData("adds r0, r0, r1", "adds r0, r0, r1\n        movs r2, #1\n        muls r2, r0", CheckIds.Forbidden)]
    [InlineData("str  r0, [r1]\n        pop", "str  r0, [r1]\n        ldr  r1, =first\n        str  r0, [r1]\n        pop", CheckIds.InputsChanged)]
    [InlineData("str  r0, [r1]\n        pop  {r4, pc}", "str  r0, [r1]\nhere:   b    here", CheckIds.StackBalanced)]
    [InlineData("lsrs r0, r0, #1", "lsrs r0, r0, #1\n        ldr  r3, =first\n        ldr  r3, [r3]", CheckIds.MainDataInSubroutine)]
    [InlineData("lsrs r0, r0, #1", "lsrs r0, r0, #1\n        ldr  r3, =average\n        str  r0, [r3]", CheckIds.StaticVariables)]
    [InlineData("lsrs r0, r0, #1", "lsrs r0, r0, #1\n        bne  1f\n        pop  {r4, pc}\n1:", CheckIds.MultipleRts)]
    [InlineData("@ Name: Ada", "@ Ada", CheckIds.Header)]
    [InlineData("@ both numbers", "", CheckIds.Comments)]
    public void Fails(string correct, string wrong, string check)
    {
        Assert.Contains(correct, Program);
        var report = Check(Program.Replace(correct, wrong));
        Assert.True(report.Failed.Any(failed => check == failed.Id), Text(report));
        Assert.DoesNotContain("STOP", Text(report));
        Assert.DoesNotContain("$", Text(report));
    }

    [Fact(DisplayName = "Checker, RP2040: a test case changes .equ, = and #define constants, comments and expressions kept")]
    public void Constants()
    {
        const string Source = """
            #define A 8/2 // four
                    .syntax unified
                    .equ B, 1 @ one
            C = 'x'
                    .text
                    .global main
                    .thumb_func
            main:   movs r0, #A
                    movs r1, #B
                    ldr r2, =C
                    bx lr
            """;
        var report = Check(Source, """
            { "id": "constants", "processor": "cortex-m0plus", "outputs": [ { "label": "@r0" }, { "label": "@r1" }, { "label": "@r2" } ],
              "cases": [ { "name": "all", "set": { "A": "7", "B": "8", "C": "-9" }, "expect": { "@r0": "7", "@r1": "8", "@r2": "-9" } } ] }
            """);
        Assert.True(!report.Failed.Any() && 1 == report.Cases.Count, Text(report));
    }

    [Fact(DisplayName = "Checker, RP2040: the starter exercise works")]
    public void Starter()
    {
        const string Source = """
                    .syntax unified
                    .data
            first:  .word 1
            second: .word 1
            sum:    .word 0
                    .text
                    .global main
                    .thumb_func
            main:   ldr r3, =first
                    ldr r0, [r3]
                    ldr r1, [r3, #4]
                    adds r0, r0, r1
                    str r0, [r3, #8]
                    bx lr
            """;
        var report = Check(Source, ExerciseFileFormat.StarterFor("cortex-m0plus"));
        Assert.True(!report.Failed.Any() && 2 == report.Cases.Count, Text(report));
        Assert.Contains("\"cortex-m0plus\"", ExerciseFileFormat.Reference);
    }
}
