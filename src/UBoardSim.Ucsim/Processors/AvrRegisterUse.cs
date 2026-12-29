// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>What each AVR instruction does with r0 to r31 (bits 0 to 31) and SREG's flags (from bit 32: C, Z, N, V, S, H, and T).</summary>
internal static class AvrRegisterUse
{
    private const ulong C = 1UL << 32, Z = 1UL << 33, N = 1UL << 34, V = 1UL << 35, S = 1UL << 36, H = 1UL << 37, T = 1UL << 38;

    public const ulong Registers = 0xFFFF_FFFF, Flags = C | Z | N | V | S | H | T;

    private const ulong Arithmetic = C | Z | N | V | S | H, Shift = C | Z | N | V | S, Logic = Z | N | V | S;
    private const ulong X = 3UL << 26, Y = 3UL << 28, ZPointer = 3UL << 30;

    private static ulong R(int number) => 1UL << number;

    public static RegisterUse Of(ushort opcode)
    {
        int d = opcode >> 4 & 31, r = (opcode & 15) | (opcode >> 5 & 16), high = 16 + (opcode >> 4 & 15), constant = (opcode & 15) | (opcode >> 4 & 0xF0);
        ulong both = R(d) | R(r), alike = d == r ? 0 : both;
        switch (opcode >> 12)
        {
            case 0x0 or 0x1:
                switch (opcode >> 10 & 7)
                {
                    case 0:
                        return (opcode >> 8) switch
                        {
                            1 => new RegisterUse(0, 3UL << (opcode >> 3 & 30), Copied: 3UL << ((opcode & 15) << 1)),
                            2 => new RegisterUse(R(high) | R(16 + (opcode & 15)), 3 | C | Z),
                            3 => new RegisterUse(R(16 + (opcode >> 4 & 7)) | R(16 + (opcode & 7)), 3 | C | Z),
                            _ => default,
                        };
                    case 1: return new RegisterUse(both | C, Arithmetic);
                    case 2: return new RegisterUse(alike | C, R(d) | Arithmetic);
                    case 3: return new RegisterUse(both, R(d) | Arithmetic);
                    case 4: return new RegisterUse(both, 0);
                    case 5: return new RegisterUse(both, Arithmetic);
                    case 6: return new RegisterUse(alike, R(d) | Arithmetic);
                    default: return new RegisterUse(both | C, R(d) | Arithmetic);
                }
            case 0x2:
                return (opcode >> 10 & 3) switch
                {
                    1 => new RegisterUse(alike, R(d) | Logic),
                    3 => new RegisterUse(0, R(d), Copied: R(r)),
                    _ => new RegisterUse(both, R(d) | Logic),
                };
            case 0x3: return new RegisterUse(R(high), Arithmetic);
            case 0x4: return new RegisterUse(R(high) | C, R(high) | Arithmetic);
            case 0x5: return new RegisterUse(R(high), R(high) | Arithmetic);
            case 0x6: return new RegisterUse(0xFF == constant ? 0 : R(high), R(high) | Logic);
            case 0x7: return new RegisterUse(0 == constant ? 0 : R(high), R(high) | Logic);
            case 0x8 or 0xA: return Data(0 != (opcode & 0x200), d, 0 != (opcode & 8) ? Y : ZPointer);
            case 0x9: return Nine(opcode, d);
            case 0xB:
                if (0 == (opcode & 0x800)) return new RegisterUse(0, R(d));
                bool status = 0x3F == ((opcode & 15) | (opcode >> 5 & 0x30));
                return new RegisterUse(R(d), status ? Flags : 0);
            case 0xD: return new RegisterUse(0, 0, Flow: InstructionFlow.Call);
            case 0xE: return new RegisterUse(0, R(high));
            case 0xF:
                return (opcode >> 9 & 7) switch
                {
                    <= 3 => new RegisterUse(Flag(opcode & 7), 0),
                    4 => new RegisterUse(R(d) | T, R(d)),
                    5 => new RegisterUse(R(d), T),
                    _ => new RegisterUse(R(d), 0),
                };
            default: return default;
        }
    }

    /// <summary>The flag of a bit of SREG; none for I.</summary>
    private static ulong Flag(int bit) => 7 == bit ? 0 : C << bit;

    private static RegisterUse Data(bool store, int register, ulong pointer) =>
        new(pointer, store ? 0 : R(register), Moved: R(register), Base: pointer);

    private static RegisterUse Nine(ushort opcode, int d)
    {
        switch (opcode >> 8 & 15)
        {
            case <= 3:
                bool store = 0 != (opcode & 0x200);
                switch (opcode & 15)
                {
                    case 0: return Data(store, d, 0);
                    case 1 or 2: return Data(store, d, ZPointer);
                    case 4 or 5 when !store: return new RegisterUse(ZPointer, R(d));
                    case 9 or 10: return Data(store, d, Y);
                    case 12 or 13 or 14: return Data(store, d, X);
                    case 15: return new RegisterUse(0, store ? 0 : R(d), Moved: R(d), ByStack: true);
                    default: return default;
                }
            case 4 or 5:
                switch (opcode & 15)
                {
                    case 0: return new RegisterUse(R(d), R(d) | Shift);
                    case 1: return new RegisterUse(R(d), R(d) | Arithmetic);
                    case 2: return new RegisterUse(R(d), R(d));
                    case 3 or 10: return new RegisterUse(R(d), R(d) | Logic);
                    case 5 or 6: return new RegisterUse(R(d), R(d) | Shift);
                    case 7: return new RegisterUse(R(d) | C, R(d) | Shift);
                    case 8:
                        if (0 == (opcode & 0x100)) return new RegisterUse(0, Flag(opcode >> 4 & 7));
                        return opcode switch
                        {
                            0x9508 => new RegisterUse(0, 0, Flow: InstructionFlow.Return),
                            0x95C8 => new RegisterUse(ZPointer, 1),
                            _ => default,
                        };
                    case 9: return new RegisterUse(ZPointer, 0, Flow: 0 == (opcode & 0x100) ? InstructionFlow.Onward : InstructionFlow.Call);
                    case 14 or 15: return new RegisterUse(0, 0, Flow: InstructionFlow.Call);
                    default: return default;
                }
            case 6 or 7:
                ulong pair = 3UL << (24 + 2 * (opcode >> 4 & 3));
                return new RegisterUse(pair, pair | Shift);
            case >= 12: return new RegisterUse(R(d) | R((opcode & 15) | (opcode >> 5 & 16)), 3 | C | Z);
            default: return default;
        }
    }
}
