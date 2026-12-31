// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;

namespace UBoardSim.Avr;

/// <summary>
/// What avr-gcc links around an assembly program that has a global main, as machine code of the same bytes
/// (avr-libc's gcrt1.S and libgcc's _exit, __do_copy_data, and __do_clear_bss): the interrupt vectors, the code that
/// clears r1 and SREG, sets the stack pointer, and calls main, the handler of an interrupt the program has no routine
/// for, which starts the program again, and, after the program, what main returns to: CLI and an endless loop. The
/// copy of .data's values from flash and the clearing of .bss are linked only when something refers to them, as the C
/// compiler's output does and an assembly program can with .global __do_copy_data and .global __do_clear_bss.
/// </summary>
internal sealed class AvrStartup(AvrDeviceNames device, int flashBytes, AvrInstructionGroups instructions, string chipName,
    bool copyData, bool clearBss)
{
    /// <summary>CLI and RJMP to itself.</summary>
    public const int ExitBytes = 4;

    /// <summary>The number of interrupt vectors, the reset vector included.</summary>
    public int Vectors { get; } = (int)Number(device, "_VECTORS_SIZE") / (LongJumps(flashBytes) ? 4 : 2);

    /// <summary>The address after the vectors.</summary>
    public int VectorsEnd => (int)Number(device, "_VECTORS_SIZE");

    private static bool LongJumps(int flashBytes) => 8 * 1024 < flashBytes;

    public static long Number(AvrDeviceNames device, string macro) =>
        new ExpressionEvaluator(name => device.Macros.ContainsKey(name) ? Number(device, name) : null, (_, _) => null, 0)
            .Evaluate(device.Macros[macro]);

    /// <summary>The start-up code, from address 0. <paramref name="vector"/> gives the address of the program's routine
    /// for an interrupt vector, or null; the data addresses are without avr-ld's 0x800000. Room of
    /// <paramref name="tablesLength"/> bytes is left after the vectors.</summary>
    public byte[] Code(int main, int exit, Func<int, int?> vector, int dataStart, int dataEnd, int dataLoad, int bssStart, int bssEnd, int tablesLength)
    {
        bool large = 64 * 1024 < flashBytes;
        string jump = LongJumps(flashBytes) ? "jmp" : "rjmp", call = LongJumps(flashBytes) ? "call" : "rcall";
        int ramEnd = (int)Number(device, "RAMEND");
        var text = new StringBuilder();
        void Add(FormattableString line) => text.Append(FormattableString.Invariant(line)).Append('\n');
        Add($"vectors: {jump} init");
        for (int number = 1; Vectors > number; ++number)
        {
            if (vector(number) is int routine) Add($"{jump} {routine}");
            else Add($"{jump} bad_interrupt");
        }
        Add($".space {tablesLength}");
        Add($"init: eor r1, r1");
        Add($"out 0x3f, r1");
        Add($"ldi r28, lo8({ramEnd})");
        if (0xFF < ramEnd)
        {
            Add($"ldi r29, hi8({ramEnd})");
            Add($"out 0x3e, r29");
        }
        Add($"out 0x3d, r28");
        if (128 * 1024 < flashBytes)
        {
            Add($"ldi r16, 0");
            Add($"out 0x3c, r16");
        }
        if (copyData)
        {
            Add($"ldi r17, hi8({dataEnd})");
            Add($"ldi r26, lo8({dataStart})");
            Add($"ldi r27, hi8({dataStart})");
            Add($"ldi r30, lo8({dataLoad})");
            Add($"ldi r31, hi8({dataLoad})");
            if (large)
            {
                Add($"ldi r16, hh8({dataLoad})");
                Add($"out 0x3b, r16");
            }
            Add($"rjmp 2f");
            text.Append(large ? "1: elpm r0, Z+\n" : "1: lpm r0, Z+\n");
            Add($"st X+, r0");
            Add($"2: cpi r26, lo8({dataEnd})");
            Add($"cpc r27, r17");
            Add($"brne 1b");
        }
        if (clearBss)
        {
            Add($"ldi r18, hi8({bssEnd})");
            Add($"ldi r26, lo8({bssStart})");
            Add($"ldi r27, hi8({bssStart})");
            Add($"rjmp 2f");
            Add($"1: st X+, r1");
            Add($"2: cpi r26, lo8({bssEnd})");
            Add($"cpc r27, r18");
            Add($"brne 1b");
        }
        Add($"{call} {main}");
        Add($"{jump} {exit}");
        Add($"bad_interrupt: {jump} vectors");
        // RJMP and RCALL to a number: from the instruction itself, as to a label there.
        var result = AvrAssembler.Assemble(text.ToString(), flashBytes, instructions, chipName);
        if (!result.Succeeded)
        {
            throw new AssemblerException("the start-up code cannot reach the program: " + result.Errors[0].Text);
        }
        return result.ToBinary();
    }

    /// <summary>The start-up code's length, whatever the addresses in it.</summary>
    public int Length => Code(0, 0, _ => null, 0, 0, 0, 0, 0, 0).Length;
}
