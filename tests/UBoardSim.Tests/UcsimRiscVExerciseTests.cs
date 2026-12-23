// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Checking;

namespace UBoardSim.Tests;

/// <summary>Exercises for the ESP32-C3: the checker with a program in the RISC-V GNU assembler's syntax.</summary>
public class UcsimRiscVExerciseTests
{
    private const string Exercise = """
        {
          "id": "average", "title": "Average", "processor": "rv32imc",
          "header": { "fields": [ { "name": "Name", "pattern": "Name:\\s*\\S+" } ] },
          "inputs": ["first", "second"],
          "outputs": [ { "label": "average", "bytes": 4 }, { "label": "sum", "bytes": 4 }, { "label": "@a0" } ],
          "stackBalanced": true,
          "noHardcodedAddresses": true,
          "forbiddenMnemonics": ["MUL"],
          "minCommentPercent": 5,
          "subroutine": { "orgPattern": "^halve:", "maxRts": 1, "noStaticVariables": true, "mainDataLabels": ["first", "second"] },
          "cases": [
            { "name": "small", "set": { "first": "2", "second": "4" }, "expect": { "average": "3", "sum": "6", "@a0": "3" } },
            { "name": "large", "set": { "first": "0x7FFFFFFF", "second": "0x80000001" }, "expect": { "average": "0", "sum": "0" } },
            { "name": "top bit", "set": { "first": "0xFFFFFFF0", "second": "0b1110" }, "expect": { "average": "0x7FFFFFFF", "sum": "4294967294" } }
          ]
        }
        """;

    private const string Program = """
        ####################
        # Name: Ada
        ####################
        #include "soc/gpio_reg.h"
                .data
        first:  .word 1; # the first number
        second:                 # the second
                .word 1
                .bss
        sum:    .space 4
        average: .space 4
                .text
                .global main
        main:   addi sp, sp, -16
                sw   ra, 12(sp)
                lw   a0, first          # both numbers
                lw   a1, second
                add  a0, a0, a1
                sw   a0, sum, t0
                jal  halve
                sw   a0, average, t0
                lw   ra, 12(sp)
                addi sp, sp, 16
                ret
        halve:  addi sp, sp, -16
                sw   s0, 0(sp)
                srli a0, a0, 1
                lw   s0, 0(sp)
                addi sp, sp, 16
                ret
        """;

    private static ExerciseReport Check(string source, string exercise = Exercise) =>
        new ExerciseChecker(ExerciseSpec.LoadFile(exercise).Find(null)).Check(source, "average.S");

    private static string Text(ExerciseReport report) => string.Join("\n", report.Checks.Select(check => $"{check.Status} {check.Id}: {string.Join("; ", check.Details)}")
        .Concat(report.Cases.Select(result => $"{result.Passed} {result.Name}: {result.Detail}")));

    [Fact(DisplayName = "Checker, ESP32-C3: a correct program passes, with labels beside and above their data, # comments, and words of 32 bits")]
    public void Passes()
    {
        var report = Check(Program);
        Assert.True(!report.Failed.Any() && 3 == report.Cases.Count && report.Cases.All(result => result.Passed), Text(report));
        Assert.Contains(report.Cases, result => result.Detail.Contains("sum = 0xFFFFFFFE"));
        Assert.Equal("Ada", report.AuthorName);
    }

    [Theory(DisplayName = "Checker, ESP32-C3: each mistake fails its check")]
    [InlineData("srli a0, a0, 1", "nop", CheckIds.Results)]
    [InlineData("lw   a0, first", "li   a0, 0x3FC80000\n        lw   a0, 0(a0)", CheckIds.HardcodedAddresses)]
    [InlineData("add  a0, a0, a1", "add  a0, a0, a1\n        mul  a2, a0, a0", CheckIds.Forbidden)]
    [InlineData("sw   a0, average, t0", "sw   a0, average, t0\n        sw   a0, first, t0", CheckIds.InputsChanged)]
    [InlineData("lw   ra, 12(sp)\n        addi sp, sp, 16", "lw   ra, 12(sp)", CheckIds.StackBalanced)]
    [InlineData("srli a0, a0, 1", "srli a0, a0, 1\n        lw   a3, first", CheckIds.MainDataInSubroutine)]
    [InlineData("srli a0, a0, 1", "srli a0, a0, 1\n        sw   a0, average, t0", CheckIds.StaticVariables)]
    [InlineData("srli a0, a0, 1", "srli a0, a0, 1\n        bnez zero, 1f\n        j 2f\n1:      ret\n2:", CheckIds.MultipleRts)]
    [InlineData("# Name: Ada", "# Ada", CheckIds.Header)]
    [InlineData("# both numbers", "", CheckIds.Comments)]
    public void Fails(string correct, string wrong, string check)
    {
        Assert.Contains(correct, Program);
        var report = Check(Program.Replace(correct, wrong));
        Assert.True(report.Failed.Any(failed => check == failed.Id), Text(report));
        Assert.DoesNotContain("STOP", Text(report));
        Assert.DoesNotContain("$", Text(report));
    }

    [Fact(DisplayName = "Checker, ESP32-C3: a test case changes .equ, = and #define constants, comments and expressions kept")]
    public void Constants()
    {
        const string Source = """
            #define A 8/2 // four
                    .equ B, 1 # one
            C = 'x'
                    .text
                    .global main
            main:   li a0, A
                    li a1, B
                    li a2, C
                    ret
            """;
        var report = Check(Source, """
            { "id": "constants", "processor": "rv32imc", "outputs": [ { "label": "@a0" }, { "label": "@a1" }, { "label": "@a2" } ],
              "cases": [ { "name": "all", "set": { "A": "7", "B": "8", "C": "-9" }, "expect": { "@a0": "7", "@a1": "8", "@a2": "-9" } } ] }
            """);
        Assert.True(!report.Failed.Any() && 1 == report.Cases.Count, Text(report));
    }

    [Fact(DisplayName = "Checker, ESP32-C3: the starter exercise works")]
    public void Starter()
    {
        const string Source = """
                    .data
            first:  .word 1
            second: .word 1
            sum:    .word 0
                    .text
                    .global main
            main:   lw a0, first
                    lw a1, second
                    add a0, a0, a1
                    sw a0, sum, t0
                    ret
            """;
        var report = Check(Source, ExerciseFileFormat.StarterFor("rv32imc"));
        Assert.True(!report.Failed.Any() && 2 == report.Cases.Count, Text(report));
        Assert.Contains("\"rv32imc\"", ExerciseFileFormat.Reference);
    }
}
