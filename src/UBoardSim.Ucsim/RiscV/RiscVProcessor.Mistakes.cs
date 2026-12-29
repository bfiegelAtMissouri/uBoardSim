// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;
using UBoardSim.RiscV;

namespace UBoardSim.Ucsim.Processors;

/// <summary>What <see cref="ReplayedProcessor{TSelf}"/> needs of the ESP32-C3 to find common mistakes.</summary>
public sealed partial class RiscVProcessor
{
    private bool ranInstruction;

    /// <summary>The start-up code sets ra, sp, gp, and tp.</summary>
    protected override ulong MissingAtStart => 0xFFFF_FFE0;

    protected override (RegisterUse Use, int Length)? UseAt(int address)
    {
        if (!ranInstruction) return null;
        uint word = WordAt((uint)address);
        return 3 == (word & 3) ? (RiscVRegisterUse.Of(word), 4) : (RiscVRegisterUse.Of(RiscVCompressed.Decode((ushort)word).Expanded), 2);
    }

    protected override ulong MaskOf(int index) => index is > 0 and < 32 ? 1UL << index : 0;

    protected override bool IsFlag(ulong registers) => false;

    protected override string NameOf(ulong registers) => RiscVDisassembler.RegisterName(BitOperations.TrailingZeroCount(registers));

    protected override string LoadExample(ulong registers) => $"li {NameOf(registers)}, 0";

    protected override string AddressExample(ulong registers) => $"la {NameOf(registers)}, table";

    protected override string PointerAdvice(ulong registers)
    {
        string name = NameOf(registers);
        return $"{name} holds {Hex(registersBefore[BitOperations.TrailingZeroCount(registers)])}. Does it hold the address you meant? la {name}, table loads a variable's address; lw {name}, table loads what is in it.";
    }

    protected override string ReturnInstruction => "ret";

    protected override string? LinkRegister => "ra";

    protected override string LinkAdvice => "Save it before the call (addi sp, sp, -16 and sw ra, 12(sp)), and restore it before ret (lw ra, 12(sp) and addi sp, sp, 16).";

    protected override string StackAdvice => "sp starts at the end of SRAM. Take room from it before a store: addi sp, sp, -16, and give it back at the end: addi sp, sp, 16.";

    protected override string ChipName => "A real ESP32-C3";

    protected override bool AfterMain => Epilogue == Core.Pc;
}
