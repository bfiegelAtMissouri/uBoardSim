// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>What each instruction of the Cortex-M0+ does with r0 to r14 (bits 0 to 14) and the flags N, Z, C, and V (from bit 16).</summary>
internal static class ArmRegisterUse
{
    private const ulong N = 1UL << 16, Z = 1UL << 17, C = 1UL << 18, V = 1UL << 19;

    public const ulong Flags = N | Z | C | V;

    /// <summary>r0 to r3, r12, and the flags, which an exception saves and its return restores.</summary>
    public const ulong SavedByExceptions = 0x100F | Flags;

    private const int Lr = 14, Pc = 15;

    private static ulong R(int number) => Pc == number ? 0 : 1UL << number;

    /// <param name="second">The second half of a 32-bit instruction.</param>
    public static RegisterUse Of(ushort opcode, ushort second)
    {
        int d = opcode & 7, n = opcode >> 3 & 7, m = opcode >> 6 & 7, large = opcode >> 8 & 7;
        switch (opcode >> 11)
        {
            case 0 when 0 == (opcode & 0x7C0): return new RegisterUse(0, R(d) | N | Z, Copied: R(n));
            case <= 2: return new RegisterUse(R(n), R(d) | N | Z | C);
            case 3:
                ulong set = R(d) | Flags;
                return (opcode >> 9 & 3) switch
                {
                    0 => new RegisterUse(R(n) | R(m), set),
                    1 => new RegisterUse(n == m ? 0 : R(n) | R(m), set),
                    _ => new RegisterUse(R(n), set),
                };
            case 4: return new RegisterUse(0, R(large) | N | Z);
            case 5: return new RegisterUse(R(large), Flags);
            case 6 or 7: return new RegisterUse(R(large), R(large) | Flags);
            case 8:
                if (0 != (opcode & 0x400)) return High(opcode);
                return (opcode >> 6 & 15) switch
                {
                    1 or 14 when d == n => new RegisterUse(0, R(d) | N | Z),
                    0 or 1 or 12 or 13 or 14 => new RegisterUse(R(d) | R(n), R(d) | N | Z),
                    2 or 3 or 4 or 7 => new RegisterUse(R(d) | R(n), R(d) | N | Z | C),
                    6 when d == n => new RegisterUse(C, R(d) | Flags),
                    5 or 6 => new RegisterUse(R(d) | R(n) | C, R(d) | Flags),
                    8 => new RegisterUse(R(d) | R(n), N | Z),
                    9 => new RegisterUse(R(n), R(d) | Flags),
                    15 => new RegisterUse(R(n), R(d) | N | Z),
                    _ => new RegisterUse(R(d) | R(n), Flags),
                };
            case 9: return new RegisterUse(0, R(large));
            case 10 or 11:
                bool stores = 3 > (opcode >> 9 & 7);
                return new RegisterUse(R(n) | R(m), stores ? 0 : R(d), Moved: R(d), Base: R(n) | R(m));
            case >= 12 and <= 17:
                return new RegisterUse(R(n), 0 == (opcode & 0x800) ? 0 : R(d), Moved: R(d), Base: R(n));
            case 18: return new RegisterUse(0, 0, Moved: R(large), ByStack: true);
            case 19: return new RegisterUse(0, R(large), Moved: R(large), ByStack: true);
            case 20 or 21: return new RegisterUse(0, R(large));
            case 22 or 23: return Miscellaneous(opcode, d, n);
            case 24: return new RegisterUse(R(large), 0, Moved: (ulong)(opcode & 0xFF), Base: R(large));
            case 25: return new RegisterUse(R(large), (ulong)(opcode & 0xFF), Moved: (ulong)(opcode & 0xFF), Base: R(large));
            case 26 or 27:
                return new RegisterUse((opcode >> 8 & 15) switch
                {
                    0 or 1 => Z, 2 or 3 => C, 4 or 5 => N, 6 or 7 => V, 8 or 9 => C | Z, 10 or 11 => N | V, 12 or 13 => N | Z | V, _ => 0,
                }, 0);
            case 30:
                if (0xD000 == (second & 0xD000)) return new RegisterUse(0, R(Lr), Flow: InstructionFlow.Call);
                if (0xF3EF == opcode) return new RegisterUse(0, R(second >> 8 & 15));
                return 0xF380 == (opcode & 0xFFE0) ? new RegisterUse(R(opcode & 15), 4 > (second & 0xFF) ? Flags : 0) : default;
            default: return default;
        }
    }

    /// <summary>ADD, CMP, MOV, BX, and BLX, which reach r8 to r15.</summary>
    private static RegisterUse High(ushort opcode)
    {
        int d = (opcode & 7) | (opcode >> 4 & 8), m = opcode >> 3 & 15;
        return (opcode >> 8 & 3) switch
        {
            0 => new RegisterUse(R(d) | R(m), R(d)),
            1 => new RegisterUse(R(d) | R(m), Flags),
            2 when Pc == d => new RegisterUse(R(m), 0, Flow: InstructionFlow.Return),
            2 => new RegisterUse(0, R(d), Copied: R(m)),
            _ => 0 == (opcode & 0x80) ? new RegisterUse(R(m), 0, Flow: InstructionFlow.Return) : new RegisterUse(R(m), R(Lr), Flow: InstructionFlow.Call),
        };
    }

    private static RegisterUse Miscellaneous(ushort opcode, int d, int n)
    {
        ulong list = (ulong)(opcode & 0xFF);
        return (opcode >> 8 & 15) switch
        {
            2 or 10 => new RegisterUse(R(n), R(d)),
            4 => new RegisterUse(0, 0, Moved: list, ByStack: true),
            5 => new RegisterUse(0, 0, Moved: list | R(Lr), ByStack: true),
            12 => new RegisterUse(0, list, Moved: list, ByStack: true),
            13 => new RegisterUse(0, list, Moved: list, ByStack: true, Flow: InstructionFlow.Return),
            _ => default,
        };
    }
}
