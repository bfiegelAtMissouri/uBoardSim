// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Immutable;
using UBoardSim.Hc11;

namespace UBoardSim.Mc68hc11;

/// <summary>
/// Which registers and condition codes the program has given a value. A 68HC11's reset sets only S, X, I, and PC; A, B, X, Y,
/// and the other condition codes hold anything (M68HC11 Reference Manual, section 5.2). The simulator starts them at 0, so
/// a program that forgets to set one could work here by luck. This finds the first use of such a value.
/// Pushing and pulling, and exchanging with XGDX and XGDY, move a register without a value and are no use of it, so a subroutine may
/// save and restore registers its caller never set.
/// </summary>
internal sealed class RegisterValues
{
    private const int C = (int)Hc11Ccr.C, V = (int)Hc11Ccr.V, Z = (int)Hc11Ccr.Z, N = (int)Hc11Ccr.N, H = (int)Hc11Ccr.H;
    private const int Codes = C | V | Z | N | H, A = 0x100, B = 0x200, X = 0x400, Y = 0x800;

    /// <summary>The order of the opcode table's condition codes.</summary>
    private static readonly int[] TableOrder = [0, 0, H, 0, N, Z, V, C];

    /// <summary>The registers and condition codes without a value, and the pushed bytes that hold one of them.</summary>
    internal readonly record struct State(int Missing, ImmutableDictionary<ushort, int> Pushed);

    public State Current { get; set; } = new(Codes | A | B | X | Y, ImmutableDictionary<ushort, int>.Empty);

    private CpuState known;

    public void Reset(CpuState registers)
    {
        Current = new State(Codes | A | B | X | Y, ImmutableDictionary<ushort, int>.Empty);
        known = registers;
    }

    /// <summary>Takes registers changed from outside the program (by a person or a debugger) as set.</summary>
    public void Changed(CpuState now)
    {
        int set = (now.A != known.A ? A : 0) | (now.B != known.B ? B : 0) | (now.X != known.X ? X : 0) | (now.Y != known.Y ? Y : 0) | (now.CCR ^ known.CCR);
        Define(set);
        known = now;
    }

    /// <summary>A person typed a value in a register: A, B, D, X, Y, SP, PC, or CCR, by its place in that list.</summary>
    public void Set(int index) => Define(index switch { 0 => A, 1 => B, 2 => A | B, 3 => X, 4 => Y, 7 => Codes, _ => 0 });

    private void Define(int set) => Current = Current with { Missing = Current.Missing & ~set };

    /// <summary>A byte in memory got a new value.</summary>
    public void Written(ushort address)
    {
        if (Current.Pushed.ContainsKey(address)) Current = Current with { Pushed = Current.Pushed.Remove(address) };
    }

    /// <summary>Follows an interrupt's (or SWI's or WAI's) nine pushed bytes, up from the new SP.</summary>
    public void AllPushed(ushort sp, CpuState now)
    {
        known = now;
        int missing = Current.Missing;
        if (0 == missing) return;
        Mark(sp + 1, missing & Codes);
        Mark(sp + 2, missing & B);
        Mark(sp + 3, missing & A);
        Mark(sp + 4, missing & X);
        Mark(sp + 5, missing & X);
        Mark(sp + 6, missing & Y);
        Mark(sp + 7, missing & Y);
    }

    private void Mark(int address, int what)
    {
        if (0 != what) Current = Current with { Pushed = Current.Pushed.SetItem((ushort)address, what) };
    }

    private int At(int address) => Current.Pushed.GetValueOrDefault((ushort)address);

    /// <summary>
    /// Follows an instruction that ran, and returns what it used without a value ("the carry flag"), or null. What it used
    /// counts as set from then on, so that each is reported once.
    /// </summary>
    public string? Executed(Hc11Opcode instruction, CpuState before, CpuState after, IReadOnlyList<(ushort Address, byte Value)> reads)
    {
        known = after;
        if (0 == Current.Missing && Current.Pushed.IsEmpty) return null;
        string name = instruction.Mnemonic;
        switch (name)
        {
            case "PSHA": Mark(before.SP, Current.Missing & A); return null;
            case "PSHB": Mark(before.SP, Current.Missing & B); return null;
            case "PSHX": Mark(before.SP, Current.Missing & X); Mark(before.SP - 1, Current.Missing & X); return null;
            case "PSHY": Mark(before.SP, Current.Missing & Y); Mark(before.SP - 1, Current.Missing & Y); return null;
            case "SWI" or "WAI": AllPushed(after.SP, after); return null;
            case "PULA": Pulled(A, At(after.SP)); return null;
            case "PULB": Pulled(B, At(after.SP)); return null;
            case "PULX": Pulled(X, At(after.SP) | At(after.SP - 1)); return null;
            case "PULY": Pulled(Y, At(after.SP) | At(after.SP - 1)); return null;
            case "RTI":
                int codes = At(before.SP + 1);
                Define(Codes);
                Current = Current with { Missing = Current.Missing | (codes & Codes) };
                Pulled(B, At(before.SP + 2));
                Pulled(A, At(before.SP + 3));
                Pulled(X, At(before.SP + 4) | At(before.SP + 5));
                Pulled(Y, At(before.SP + 6) | At(before.SP + 7));
                return null;
            case "XGDX": Exchange(X); return null;
            case "XGDY": Exchange(Y); return null;
        }
        int used = Current.Missing & Uses(instruction);
        string? problem = 0 != used ? Named(used) : null;
        if (null == problem && !Current.Pushed.IsEmpty)
        {
            foreach (var (address, _) in reads)
            {
                if (0 == (At(address) & ~Codes)) continue; // a program may look at stacked condition codes
                problem = Named(At(address)) + ", pushed at $" + address.ToString("X4");
                Written(address);
                break;
            }
        }
        Define(used | Sets(instruction));
        return problem;
    }

    private void Pulled(int register, int source)
    {
        Define(register);
        if (0 != source) Current = Current with { Missing = Current.Missing | register };
    }

    private void Exchange(int index)
    {
        int missing = Current.Missing;
        int swapped = (missing & ~(A | B | index)) | (0 != (missing & index) ? A | B : 0) | (0 != (missing & (A | B)) ? index : 0);
        Current = Current with { Missing = swapped };
    }

    private static string Named(int used) =>
        A == (used & (A | B)) ? "register A" : B == (used & (A | B)) ? "register B" : 0 != (used & (A | B)) ? "register D"
        : 0 != (used & X) ? "register X" : 0 != (used & Y) ? "register Y"
        : 0 != (used & C) ? "the carry flag" : 0 != (used & Z) ? "the zero flag" : 0 != (used & N) ? "the negative flag"
        : 0 != (used & V) ? "the overflow flag" : "the half-carry flag";

    private static int Uses(Hc11Opcode instruction)
    {
        int index = instruction.Mode switch { Hc11AddressingMode.IndexedX => X, Hc11AddressingMode.IndexedY => Y, _ => 0 };
        return index | instruction.Mnemonic switch
        {
            "STAA" or "ADDA" or "SUBA" or "CMPA" or "ANDA" or "ORAA" or "EORA" or "BITA" or "ASLA" or "LSLA" or "ASRA" or "LSRA" or "COMA"
                or "NEGA" or "INCA" or "DECA" or "TSTA" or "TAB" or "TAP" => A,
            "STAB" or "ADDB" or "SUBB" or "CMPB" or "ANDB" or "ORAB" or "EORB" or "BITB" or "ASLB" or "LSLB" or "ASRB" or "LSRB" or "COMB"
                or "NEGB" or "INCB" or "DECB" or "TSTB" or "TBA" => B,
            "ADCA" or "SBCA" or "ROLA" or "RORA" => A | C,
            "ADCB" or "SBCB" or "ROLB" or "RORB" => B | C,
            "DAA" => A | C | H,
            "ABA" or "SBA" or "CBA" or "MUL" or "STD" or "ADDD" or "SUBD" or "CPD" or "ASLD" or "LSLD" or "LSRD" => A | B,
            "IDIV" or "FDIV" => A | B | X,
            "STX" or "CPX" or "INX" or "DEX" or "TXS" => X,
            "STY" or "CPY" or "INY" or "DEY" or "TYS" => Y,
            "ABX" => B | X,
            "ABY" => B | Y,
            "ROL" or "ROR" or "BCC" or "BHS" or "BCS" or "BLO" => C,
            "BEQ" or "BNE" => Z,
            "BMI" or "BPL" => N,
            "BVS" or "BVC" => V,
            "BHI" or "BLS" => C | Z,
            "BGE" or "BLT" => N | V,
            "BGT" or "BLE" => N | V | Z,
            _ => 0,
        };
    }

    private static int Sets(Hc11Opcode instruction)
    {
        int set = 0;
        for (int i = 0; TableOrder.Length > i; ++i)
        {
            if ('-' != instruction.Flags[i]) set |= TableOrder[i];
        }
        return set | instruction.Mnemonic switch
        {
            "LDAA" or "CLRA" or "TBA" or "TPA" => A,
            "LDAB" or "CLRB" or "TAB" => B,
            "LDD" => A | B,
            "LDX" or "TSX" => X,
            "LDY" or "TSY" => Y,
            _ => 0,
        };
    }
}
