// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>What each RV32IM instruction does with x1 to x31 (bits 1 to 31).</summary>
internal static class RiscVRegisterUse
{
    private const int Ra = 1, Sp = 2;

    private static ulong X(uint number) => 0 == number ? 0 : 1UL << (int)number;

    /// <param name="word">A 32-bit instruction; a compressed one's expansion.</param>
    public static RegisterUse Of(uint word)
    {
        uint d = word >> 7 & 31, a = word >> 15 & 31, b = word >> 20 & 31, kind = word >> 12 & 7;
        switch (word & 0x7F)
        {
            case 0x37 or 0x17: return new RegisterUse(0, X(d));
            case 0x6F: return new RegisterUse(0, X(d), Flow: 0 == d ? InstructionFlow.Onward : InstructionFlow.Call);
            case 0x67: return new RegisterUse(X(a), X(d), Flow: 0 == d ? InstructionFlow.Return : InstructionFlow.Call);
            case 0x63: return new RegisterUse(X(a) | X(b), 0);
            case 0x03: return new RegisterUse(X(a), X(d), Moved: X(d), ByStack: Sp == a, Base: X(a));
            case 0x23: return new RegisterUse(X(a), 0, Moved: X(b), ByStack: Sp == a, Base: X(a));
            case 0x13:
                if (0 == kind && 0 == word >> 20) return new RegisterUse(0, X(d), Copied: X(a));
                return new RegisterUse(7 == kind && 0 == word >> 20 ? 0 : X(a), X(d));
            case 0x33:
                bool cancels = a == b && (0x4000_0000 == (word & 0xFE00_7000) || 0x4000 == (word & 0xFE00_7000)); // sub and xor
                if (0 == (word & 0xFE00_7000) && (0 == a || 0 == b)) return new RegisterUse(0, X(d), Copied: X(a) | X(b));
                return new RegisterUse(cancels ? 0 : X(a) | X(b), X(d));
            case 0x73: return new RegisterUse(1 == kind || 3 < kind || 0 == kind ? 0 : X(a), 0 == kind ? 0 : X(d));
            default: return default;
        }
    }
}
