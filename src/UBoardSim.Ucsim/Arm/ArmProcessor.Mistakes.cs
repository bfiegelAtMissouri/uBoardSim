// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Ucsim.Processors;

/// <summary>What <see cref="ReplayedProcessor{TSelf}"/> needs of the RP2040 to find common mistakes.</summary>
public sealed partial class ArmProcessor
{
    /// <summary>What had no value when each exception came that has not returned, with the stack pointer after it.</summary>
    private readonly Stack<(uint StackPointer, ulong Missing)> exceptions = new();

    private bool returnedFromException;

    /// <summary>The start-up code sets sp and lr.</summary>
    protected override ulong MissingAtStart
    {
        get
        {
            exceptions.Clear();
            return 0x1FFF | ArmRegisterUse.Flags;
        }
    }

    /// <summary>An exception's hardware saves r0 to r3, r12, and the flags, and its return restores them.</summary>
    private void FollowException(bool came)
    {
        uint pointer = core.GetRegister(StackPointerNumber);
        if (came)
        {
            exceptions.Push((pointer, Values.Missing));
        }
        else if (exceptions.TryPeek(out var frame) && frame.StackPointer != pointer) // equal: another exception came at once
        {
            exceptions.Pop();
            Values.Restore(ArmRegisterUse.SavedByExceptions, frame.Missing);
        }
    }

    protected override (RegisterUse Use, int Length)? UseAt(int address)
    {
        if (!fetched) return null;
        ushort opcode = HalfwordAt((uint)address);
        int length = LengthOf(opcode);
        var use = ArmRegisterUse.Of(opcode, 4 == length ? HalfwordAt((uint)address + 2) : (ushort)0);
        return (returnedFromException ? use with { Flow = InstructionFlow.Onward } : use, length);
    }

    protected override ulong MaskOf(int index) => index is < 13 or LinkNumber ? 1UL << index : FlagsIndex == index ? ArmRegisterUse.Flags : 0;

    protected override bool IsFlag(ulong registers) => 0 == (registers & 0xFFFF);

    private static readonly string[] FlagNames = ["negative", "zero", "carry", "overflow"];

    protected override string NameOf(ulong registers)
    {
        int first = BitOperations.TrailingZeroCount(registers);
        return 16 <= first ? $"the {FlagNames[first - 16]} flag" : LinkNumber == first ? "lr" : $"r{first}";
    }

    protected override string LoadExample(ulong registers) =>
        IsFlag(registers) ? (18 == BitOperations.TrailingZeroCount(registers) ? "Add or subtract the lowest words with adds or subs first, which sets the carry." : "") : 8 > BitOperations.TrailingZeroCount(registers) ? $"movs {NameOf(registers)}, #0" : $"mov {NameOf(registers)}, r0";

    protected override string AddressExample(ulong registers) => 1 == BitOperations.PopCount(registers) ? $"ldr {NameOf(registers)}, =table" : LoadExample(registers);

    protected override string PointerAdvice(ulong registers)
    {
        if (1 != BitOperations.PopCount(registers)) return "";
        string name = NameOf(registers);
        return $"{name} holds {Hex(registersBefore[BitOperations.TrailingZeroCount(registers)])}. Does it hold the address you meant? ldr {name}, =table loads a variable's address, and ldr r1, [{name}] then loads what is in it.";
    }

    protected override string ReturnInstruction => "bx lr";

    protected override string? LinkRegister => "lr";

    protected override string LinkAdvice => "Save it at the start of the routine that calls (push {lr}), and return from that routine with pop {pc}.";

    protected override string StackAdvice => "sp starts at the end of SRAM. Take room from it before a store: push {r4, lr}, or sub sp, #8, and give it back at the end.";

    protected override string ChipName => "A real RP2040";

    protected override bool AfterMain => EndLoop == core.Pc;
}
