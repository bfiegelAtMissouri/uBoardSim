// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;

namespace UBoardSim.Ucsim.Processors;

/// <summary>What <see cref="ReplayedProcessor{TSelf}"/> needs of the AVR to find common mistakes.</summary>
public sealed partial class AvrProcessor
{
    private bool HasStartup => null != Program && Native(Program).HasStartup;

    /// <summary>The start-up code sets r1 to 0. Reset clears SREG, and the start-up code leaves other flags in it.</summary>
    protected override ulong MissingAtStart => HasStartup ? (AvrRegisterUse.Registers & ~2UL) | AvrRegisterUse.Flags : AvrRegisterUse.Registers;

    protected override (RegisterUse Use, int Length)? UseAt(int address) =>
        ranInstruction ? (AvrRegisterUse.Of(Cpu.ProgramWord(address / 2)), LengthAt(address)) : null;

    private int LengthAt(int address)
    {
        ushort opcode = Cpu.ProgramWord(address / 2);
        return 0x9000 == (opcode & 0xFC0F) || 0x940C == (opcode & 0xFE0C) ? 4 : 2;
    }

    /// <summary>Whether a line of the source made the code at an address, if only as room.</summary>
    private bool IsOfSource(int address) =>
        Program!.LineOfAddress.ContainsKey(address) ||
        Program.AllLines.Any(line => null == line.Instruction && 0 < line.Bytes.Count && line.Address <= address && line.Address + line.Bytes.Count > address);

    protected override void CollectAccesses(List<(int Address, int Size, bool Write)> into)
    {
        foreach (var (address, write) in accesses) into.Add((address, 1, write));
    }

    protected override ulong RegistersAt(int address) => 32 > address ? 1UL << address : 0;

    protected override ulong MaskOf(int index) => index switch
    {
        < 32 => 1UL << index,
        XIndex or YIndex or ZIndex => 3UL << (26 + 2 * (index - XIndex)),
        SregIndex => AvrRegisterUse.Flags,
        _ => 0,
    };

    protected override bool IsFlag(ulong registers) => 0 == (registers & AvrRegisterUse.Registers);

    private static char? PointerIn(ulong registers) => (registers >> 26 & 63) switch { 3 => 'X', 12 => 'Y', 48 => 'Z', _ => null };

    private static readonly string[] FlagNames = ["carry", "zero", "negative", "overflow", "sign", "half-carry", "T"];

    protected override string NameOf(ulong registers)
    {
        int first = BitOperations.TrailingZeroCount(registers);
        return 32 <= first ? $"the {FlagNames[first - 32]} flag" : PointerIn(registers) is char pointer ? $"the pointer {pointer} (r{first + 1}:r{first})" : $"r{first}";
    }

    protected override string LoadExample(ulong registers)
    {
        int first = BitOperations.TrailingZeroCount(registers);
        return 32 == first ? "Start with clc for no carry, or add the lowest bytes with add, which sets the carry." : 32 < first ? "" : 16 > first ? $"clr r{first}" : $"ldi r{first}, 0";
    }

    protected override string AddressExample(ulong registers)
    {
        int first = BitOperations.TrailingZeroCount(registers);
        return $"ldi r{first}, lo8(table) and ldi r{first + 1}, hi8(table)";
    }

    protected override int AddressMask => 0x7F_FFFF;

    protected override string PointerAdvice(ulong registers)
    {
        if (PointerIn(registers) is not char pointer) return "";
        int first = BitOperations.TrailingZeroCount(registers);
        int value = last is { } step ? step.Before[first] | step.Before[first + 1] << 8 : 0;
        return $"{pointer} holds {Hex(value)}. Does it hold the address you meant? ldi r{first}, lo8(table) and ldi r{first + 1}, hi8(table) load a variable's address.";
    }

    protected override string Unfilled(int address)
    {
        if (null == Program || Native(Program).Variables.FirstOrDefault(v => v.Address <= address && v.Address + v.Size > address) is not { } variable) return "";
        return variable.Section switch
        {
            Avr.AvrSection.Data => "nothing has put the values of .data into SRAM. Add the line .global __do_copy_data.",
            Avr.AvrSection.Bss => "nothing has cleared .bss. Add the line .global __do_clear_bss, or store a value first.",
            _ => "store a value there first.",
        };
    }

    protected override string ReturnInstruction => "ret";

    protected override string? LinkRegister => null;

    protected override string ChipName => "A real ATmega328P";

    protected override bool AfterMain => false;
}
