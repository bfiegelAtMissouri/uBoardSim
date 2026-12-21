// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

public sealed partial class Hc11Cpu
{
    // ------------------------------------------------------------------ flag helpers

    private void NZ8(int r)
    {
        SetFlag(Hc11Ccr.N, 0 != (r & 0x80));
        SetFlag(Hc11Ccr.Z, 0 == (r & 0xFF));
    }

    private void NZ16(int r)
    {
        SetFlag(Hc11Ccr.N, 0 != (r & 0x8000));
        SetFlag(Hc11Ccr.Z, 0 == (r & 0xFFFF));
    }

    private void Logic8(int r) { NZ8(r); SetFlag(Hc11Ccr.V, false); }

    private void Logic16(int r) { NZ16(r); SetFlag(Hc11Ccr.V, false); }

    /// <summary>
    /// EORA/EORB flags. Wookie 2.3.6 sets N when the result is negative but never clears it, in every addressing mode
    /// except EORB n,Y, which follows the manual (tools/measurements/wookie/WookieQuirks.md).
    /// </summary>
    private void EorFlags(int r)
    {
        bool n = Flag(Hc11Ccr.N);
        Logic8(r);
        if (WookieMode && n) SetFlag(Hc11Ccr.N, true);
    }

    /// <summary>TAB/TBA flags. Wookie 2.3.6 sets N and Z from the value but never clears them (tools/measurements/wookie/WookieQuirks.md).</summary>
    private void TransferFlags(int r)
    {
        bool n = Flag(Hc11Ccr.N), z = Flag(Hc11Ccr.Z);
        Logic8(r);
        if (!WookieMode) return;
        if (n) SetFlag(Hc11Ccr.N, true);
        if (z) SetFlag(Hc11Ccr.Z, true);
    }

    private byte Add8(byte a, byte m, bool withCarry)
    {
        int c = withCarry && Flag(Hc11Ccr.C) ? 1 : 0;
        int r = a + m + c;
        SetFlag(Hc11Ccr.H, 0 != ((a ^ m ^ r) & 0x10));
        SetFlag(Hc11Ccr.V, 0 != ((a ^ r) & (m ^ r) & 0x80));
        SetFlag(Hc11Ccr.C, 0xFF < r);
        NZ8(r);
        return (byte)r;
    }

    private byte Sub8(byte a, byte m, bool withCarry)
    {
        int c = withCarry && Flag(Hc11Ccr.C) ? 1 : 0;
        int r = a - m - c;
        SetFlag(Hc11Ccr.V, 0 != ((a ^ m) & (a ^ r) & 0x80));
        SetFlag(Hc11Ccr.C, 0 > r);
        NZ8(r);
        return (byte)r;
    }

    /// <summary>
    /// SBCA/SBCB. Motorola: A - M - C, with V and C from that 9-bit subtraction. Wookie 2.3.6 first adds C to M in
    /// 8 bits and then subtracts, so M = $FF with C = 1 subtracts 0 (C = 0), and V comes out wrong when M + C = $80.
    /// The result is the same either way (tools/measurements/wookie/WookieQuirks.md).
    /// </summary>
    private byte Sbc(byte a, byte m) =>
        WookieMode ? Sub8(a, (byte)(m + (Flag(Hc11Ccr.C) ? 1 : 0)), false) : Sub8(a, m, true);

    private ushort Add16(ushort a, ushort m)
    {
        int r = a + m;
        SetFlag(Hc11Ccr.V, 0 != ((a ^ r) & (m ^ r) & 0x8000));
        SetFlag(Hc11Ccr.C, 0xFFFF < r);
        NZ16(r);
        return (ushort)r;
    }

    private ushort Sub16(ushort a, ushort m)
    {
        int r = a - m;
        SetFlag(Hc11Ccr.V, 0 != ((a ^ m) & (a ^ r) & 0x8000));
        SetFlag(Hc11Ccr.C, 0 > r);
        NZ16(r);
        return (ushort)r;
    }

    // Read-modify-write helpers (shared by memory and accumulator forms). V = N xor C for shifts and rotates.
    private byte Asl(byte m) { int r = m << 1; SetFlag(Hc11Ccr.C, 0 != (m & 0x80)); NZ8(r); ShiftV(); return (byte)r; }
    private byte Asr(byte m) { int r = (m >> 1) | (m & 0x80); SetFlag(Hc11Ccr.C, 0 != (m & 1)); NZ8(r); RightShiftV(m, r); return (byte)r; }
    private byte Lsr(byte m) { int r = m >> 1; SetFlag(Hc11Ccr.C, 0 != (m & 1)); NZ8(r); RightShiftV(m, r); return (byte)r; }
    private byte Rol(byte m) { int r = (m << 1) | (Flag(Hc11Ccr.C) ? 1 : 0); SetFlag(Hc11Ccr.C, 0 != (m & 0x80)); NZ8(r); ShiftV(); return (byte)r; }
    private byte Ror(byte m) { int r = (m >> 1) | (Flag(Hc11Ccr.C) ? 0x80 : 0); SetFlag(Hc11Ccr.C, 0 != (m & 1)); NZ8(r); RightShiftV(m, r); return (byte)r; }
    private void ShiftV() => SetFlag(Hc11Ccr.V, Flag(Hc11Ccr.N) ^ Flag(Hc11Ccr.C));

    /// <summary>
    /// V after a right shift or rotate. Motorola: V = N xor C (after the shift). Wookie 2.3.6: V = bit 7 of the
    /// operand xor bit 7 of the result, which is the same for left shifts but not for right shifts (tools/measurements/wookie/WookieQuirks.md).
    /// </summary>
    private void RightShiftV(int operand, int result)
    {
        if (WookieMode) SetFlag(Hc11Ccr.V, 0 != ((operand ^ result) & 0x80));
        else ShiftV();
    }

    private byte Com(byte m) { int r = ~m & 0xFF; Logic8(r); SetFlag(Hc11Ccr.C, true); return (byte)r; }
    private byte Neg(byte m) { int r = (0 - m) & 0xFF; NZ8(r); SetFlag(Hc11Ccr.V, 0x80 == r); SetFlag(Hc11Ccr.C, 0 != r); return (byte)r; }
    private byte Inc(byte m) { int r = (m + 1) & 0xFF; NZ8(r); SetFlag(Hc11Ccr.V, 0x7F == m); return (byte)r; }
    private byte Dec(byte m) { int r = (m - 1) & 0xFF; NZ8(r); SetFlag(Hc11Ccr.V, 0x80 == m); return (byte)r; }
    private byte Clr() { CCR = (byte)((CCR & 0xF0) | (byte)Hc11Ccr.Z); return 0; }
    private void Tst(byte m) { Logic8(m); SetFlag(Hc11Ccr.C, false); }

    // ------------------------------------------------------------------ execute

    private static Hc11Mnemonic MnemonicOf(Hc11Opcode info) => mnemonicOf[Hc11OpcodeTable.PageOf(info.Prebyte) * 256 + info.Opcode];

    private Hc11StepOutcome Execute(Hc11Opcode info, ushort start)
    {
        ushort ea = 0;
        sbyte rel = 0;
        byte mask = 0;

        switch (info.Mode)
        {
            case Hc11AddressingMode.Immediate:
                ea = PC;
                PC = (ushort)(PC + (info.Immediate16 ? 2 : 1));
                break;
            case Hc11AddressingMode.Direct: ea = Fetch8(); break;
            case Hc11AddressingMode.Extended: ea = Fetch16(); break;
            case Hc11AddressingMode.IndexedX: ea = (ushort)(X + Fetch8()); break;
            case Hc11AddressingMode.IndexedY: ea = (ushort)(Y + Fetch8()); break;
            case Hc11AddressingMode.Relative: rel = (sbyte)Fetch8(); break;
        }
        if (Hc11BitOperand.None != info.Bit) mask = Fetch8();
        if (Hc11BitOperand.BitBranch == info.Bit) rel = (sbyte)Fetch8();

        bool immediate = Hc11AddressingMode.Immediate == info.Mode;
        byte M8() => immediate ? Bus.Fetch8(ea) : Bus.Read8(ea);
        ushort M16() => immediate
            ? (ushort)((Bus.Fetch8(ea) << 8) | Bus.Fetch8((ushort)(ea + 1)))
            : Read16(ea);
        void Branch(bool cond) { if (cond) PC = (ushort)(PC + rel); }
        bool C() => Flag(Hc11Ccr.C);
        bool Z() => Flag(Hc11Ccr.Z);
        bool N() => Flag(Hc11Ccr.N);
        bool V() => Flag(Hc11Ccr.V);

        var mn = MnemonicOf(info);
        switch (mn)
        {
            // ---- loads and stores
            case Hc11Mnemonic.LDAA: A = M8(); Logic8(A); break;
            case Hc11Mnemonic.LDAB: B = M8(); Logic8(B); break;
            case Hc11Mnemonic.LDD: D = M16(); Logic16(D); break;
            case Hc11Mnemonic.LDX: X = M16(); Logic16(X); break;
            case Hc11Mnemonic.LDY: Y = M16(); Logic16(Y); break;
            case Hc11Mnemonic.LDS:
                SP = M16(); Logic16(SP);
                Observer?.StackPointerLoaded(SP, setsBase: true);
                break;
            case Hc11Mnemonic.STAA: Bus.Write8(ea, A); Logic8(A); break;
            case Hc11Mnemonic.STAB: Bus.Write8(ea, B); Logic8(B); break;
            case Hc11Mnemonic.STD: Write16(ea, D); Logic16(D); break;
            case Hc11Mnemonic.STX: Write16(ea, X); Logic16(X); break;
            case Hc11Mnemonic.STY: Write16(ea, Y); Logic16(Y); break;
            case Hc11Mnemonic.STS: Write16(ea, SP); Logic16(SP); break;

            // ---- arithmetic
            case Hc11Mnemonic.ADDA: A = Add8(A, M8(), false); break;
            case Hc11Mnemonic.ADDB: B = Add8(B, M8(), false); break;
            case Hc11Mnemonic.ADCA: A = Add8(A, M8(), true); break;
            case Hc11Mnemonic.ADCB: B = Add8(B, M8(), true); break;
            case Hc11Mnemonic.ABA: A = Add8(A, B, false); break;
            case Hc11Mnemonic.ADDD: D = Add16(D, M16()); break;
            case Hc11Mnemonic.SUBA: A = Sub8(A, M8(), false); break;
            case Hc11Mnemonic.SUBB: B = Sub8(B, M8(), false); break;
            case Hc11Mnemonic.SBCA: A = Sbc(A, M8()); break;
            case Hc11Mnemonic.SBCB: B = Sbc(B, M8()); break;
            case Hc11Mnemonic.SBA: A = Sub8(A, B, false); break;
            case Hc11Mnemonic.SUBD: D = Sub16(D, M16()); break;
            case Hc11Mnemonic.CMPA: Sub8(A, M8(), false); break;
            case Hc11Mnemonic.CMPB: Sub8(B, M8(), false); break;
            case Hc11Mnemonic.CBA: Sub8(A, B, false); break;
            case Hc11Mnemonic.CPD: Sub16(D, M16()); break;
            case Hc11Mnemonic.CPX: Sub16(X, M16()); break;
            case Hc11Mnemonic.CPY: Sub16(Y, M16()); break;
            case Hc11Mnemonic.ABX: X = (ushort)(X + B); break;
            case Hc11Mnemonic.ABY: Y = (ushort)(Y + B); break;
            case Hc11Mnemonic.MUL:
                D = (ushort)(A * B);
                SetFlag(Hc11Ccr.C, 0 != (B & 0x80));
                break;
            case Hc11Mnemonic.IDIV:
                if (0 == X)
                {
                    X = 0xFFFF; // remainder in D is indeterminate per the Reference Manual; D is left unchanged
                    SetFlag(Hc11Ccr.C, true);
                }
                else
                {
                    ushort q = (ushort)(D / X), r = (ushort)(D % X);
                    X = q; D = r;
                    SetFlag(Hc11Ccr.C, false);
                }
                SetFlag(Hc11Ccr.Z, 0 == X);
                SetFlag(Hc11Ccr.V, false);
                break;
            case Hc11Mnemonic.FDIV:
            {
                bool divZero = 0 == X, overflow = X <= D;
                if (overflow)
                {
                    X = 0xFFFF; // remainder indeterminate; D left unchanged
                }
                else
                {
                    uint num = (uint)D << 16;
                    ushort q = (ushort)(num / X), r = (ushort)(num % X);
                    X = q; D = r;
                }
                SetFlag(Hc11Ccr.Z, 0 == X);
                SetFlag(Hc11Ccr.V, overflow);
                SetFlag(Hc11Ccr.C, divZero);
                break;
            }
            case Hc11Mnemonic.DAA when WookieMode:
                WookieDaa();
                break;
            case Hc11Mnemonic.DAA:
            {
                int a = A, hi = a >> 4, lo = a & 0x0F, corr = 0;
                bool carry = C();
                if (Flag(Hc11Ccr.H) || 9 < lo) corr |= 0x06;
                if (carry || 9 < hi || (8 < hi && 9 < lo)) { corr |= 0x60; carry = true; }
                int r = a + corr;
                A = (byte)r;
                NZ8(r);
                SetFlag(Hc11Ccr.C, carry);
                // V is not defined for DAA; it is left as computed by the binary add of the correction.
                SetFlag(Hc11Ccr.V, 0 != ((a ^ r) & (corr ^ r) & 0x80));
                break;
            }

            // ---- logic
            case Hc11Mnemonic.ANDA: A &= M8(); Logic8(A); break;
            case Hc11Mnemonic.ANDB: B &= M8(); Logic8(B); break;
            case Hc11Mnemonic.ORAA: A |= M8(); Logic8(A); break;
            case Hc11Mnemonic.ORAB: B |= M8(); Logic8(B); break;
            case Hc11Mnemonic.EORA: A ^= M8(); EorFlags(A); break;
            case Hc11Mnemonic.EORB when Hc11AddressingMode.IndexedY == info.Mode: B ^= M8(); Logic8(B); break;   // Wookie: as the manual here
            case Hc11Mnemonic.EORB: B ^= M8(); EorFlags(B); break;
            case Hc11Mnemonic.BITA: Logic8(A & M8()); break;
            case Hc11Mnemonic.BITB: Logic8(B & M8()); break;

            // ---- read-modify-write on memory
            case Hc11Mnemonic.ASL: case Hc11Mnemonic.LSL: Bus.Write8(ea, Asl(Bus.Read8(ea))); break;
            case Hc11Mnemonic.ASR when WookieMode && Hc11AddressingMode.IndexedY == info.Mode:
                // Wookie 2.3.6 reads the operand at Y + offset but writes the result to X + offset (tools/measurements/wookie/WookieQuirks.md).
                Bus.Write8((ushort)(X + Bus.Fetch8((ushort)(PC - 1))), Asr(Bus.Read8(ea)));
                break;
            case Hc11Mnemonic.ASR: Bus.Write8(ea, Asr(Bus.Read8(ea))); break;
            case Hc11Mnemonic.LSR: Bus.Write8(ea, Lsr(Bus.Read8(ea))); break;
            case Hc11Mnemonic.ROL: Bus.Write8(ea, Rol(Bus.Read8(ea))); break;
            case Hc11Mnemonic.ROR:
            {
                byte r = Ror(Bus.Read8(ea));
                if (WookieMode) SetFlag(Hc11Ccr.V, false);    // Wookie 2.3.6 clears V for ROR on memory (tools/measurements/wookie/WookieQuirks.md)
                Bus.Write8(ea, r);
                break;
            }
            case Hc11Mnemonic.COM: Bus.Write8(ea, Com(Bus.Read8(ea))); break;
            case Hc11Mnemonic.NEG: Bus.Write8(ea, Neg(Bus.Read8(ea))); break;
            case Hc11Mnemonic.INC: Bus.Write8(ea, Inc(Bus.Read8(ea))); break;
            case Hc11Mnemonic.DEC: Bus.Write8(ea, Dec(Bus.Read8(ea))); break;
            case Hc11Mnemonic.CLR: Bus.Write8(ea, Clr()); break;
            case Hc11Mnemonic.TST: Tst(Bus.Read8(ea)); break;

            // ---- accumulator forms
            case Hc11Mnemonic.ASLA: case Hc11Mnemonic.LSLA: A = Asl(A); break;
            case Hc11Mnemonic.ASLB: case Hc11Mnemonic.LSLB: B = Asl(B); break;
            case Hc11Mnemonic.ASRA: A = Asr(A); break;
            case Hc11Mnemonic.ASRB: B = Asr(B); break;
            case Hc11Mnemonic.LSRA: A = Lsr(A); break;
            case Hc11Mnemonic.LSRB: B = Lsr(B); break;
            case Hc11Mnemonic.ROLA: A = Rol(A); break;
            case Hc11Mnemonic.ROLB: B = Rol(B); break;
            case Hc11Mnemonic.RORA: A = Ror(A); break;
            case Hc11Mnemonic.RORB: B = Ror(B); break;
            case Hc11Mnemonic.COMA: A = Com(A); break;
            case Hc11Mnemonic.COMB: B = Com(B); break;
            case Hc11Mnemonic.NEGA: A = Neg(A); break;
            case Hc11Mnemonic.NEGB: B = Neg(B); break;
            case Hc11Mnemonic.INCA: A = Inc(A); break;
            case Hc11Mnemonic.INCB: B = Inc(B); break;
            case Hc11Mnemonic.DECA: A = Dec(A); break;
            case Hc11Mnemonic.DECB: B = Dec(B); break;
            case Hc11Mnemonic.CLRA: A = Clr(); break;
            case Hc11Mnemonic.CLRB: B = Clr(); break;
            case Hc11Mnemonic.TSTA: Tst(A); break;
            case Hc11Mnemonic.TSTB: Tst(B); break;
            case Hc11Mnemonic.ASLD: case Hc11Mnemonic.LSLD:
            {
                int d = D, r = d << 1;
                SetFlag(Hc11Ccr.C, 0 != (d & 0x8000));
                D = (ushort)r; NZ16(r); ShiftV();
                break;
            }
            case Hc11Mnemonic.LSRD:
            {
                int d = D, r = d >> 1;
                SetFlag(Hc11Ccr.C, 0 != (d & 1));
                D = (ushort)r; NZ16(r);
                if (WookieMode) SetFlag(Hc11Ccr.V, 0 != ((d ^ r) & 0x8000));   // Wookie: bit 15 changed (tools/measurements/wookie/WookieQuirks.md)
                else ShiftV();
                break;
            }

            // ---- index registers and transfers
            case Hc11Mnemonic.INX: ++X; SetFlag(Hc11Ccr.Z, 0 == X); break;
            case Hc11Mnemonic.DEX: --X; SetFlag(Hc11Ccr.Z, 0 == X); break;
            case Hc11Mnemonic.INY: ++Y; SetFlag(Hc11Ccr.Z, 0 == Y); break;
            case Hc11Mnemonic.DEY: --Y; SetFlag(Hc11Ccr.Z, 0 == Y); break;
            case Hc11Mnemonic.XGDX: (D, X) = (X, D); break;
            case Hc11Mnemonic.XGDY: (D, Y) = (Y, D); break;
            case Hc11Mnemonic.TAB: B = A; TransferFlags(B); break;
            case Hc11Mnemonic.TBA: A = B; TransferFlags(A); break;
            case Hc11Mnemonic.TPA: A = CCR; break;
            case Hc11Mnemonic.TAP: CCR = ClampX(A); break;

            // ---- stack
            case Hc11Mnemonic.INS:
                Observer?.StackInstruction(start);
                Observer?.StackPointerAdjusted(SP, (ushort)(SP + 1));
                ++SP;
                break;
            case Hc11Mnemonic.DES:
                Observer?.StackInstruction(start);
                Observer?.StackPointerAdjusted(SP, (ushort)(SP - 1));
                --SP;
                break;
            case Hc11Mnemonic.TSX: WookieUncheckedStack(start); X = (ushort)(SP + 1); break;
            case Hc11Mnemonic.TSY: WookieUncheckedStack(start); Y = (ushort)(SP + 1); break;
            case Hc11Mnemonic.TXS: SP = (ushort)(X - 1); Observer?.StackPointerLoaded(SP, setsBase: false); break;
            case Hc11Mnemonic.TYS: SP = (ushort)(Y - 1); Observer?.StackPointerLoaded(SP, setsBase: false); break;
            case Hc11Mnemonic.PSHA: Observer?.StackInstruction(start); Push8(A, "A"); break;
            case Hc11Mnemonic.PSHB: Observer?.StackInstruction(start); Push8(B, "B"); break;
            case Hc11Mnemonic.PSHX: Observer?.StackInstruction(start); Push16(X, "XH", "XL"); break;
            case Hc11Mnemonic.PSHY: Observer?.StackInstruction(start); Push16(Y, "YH", "YL"); break;
            case Hc11Mnemonic.PULA: Observer?.StackInstruction(start); A = Pull8(); break;
            case Hc11Mnemonic.PULB: Observer?.StackInstruction(start); B = Pull8(); break;
            case Hc11Mnemonic.PULX: Observer?.StackInstruction(start); X = Pull16(); break;
            case Hc11Mnemonic.PULY: Observer?.StackInstruction(start); Y = Pull16(); break;

            // ---- jumps, subroutines, interrupts
            case Hc11Mnemonic.JMP: PC = ea; break;
            case Hc11Mnemonic.JSR:
                Observer?.StackInstruction(start);
                Push16(PC, "RetH", "RetL");
                PC = ea;
                break;
            case Hc11Mnemonic.BSR:
                Observer?.StackInstruction(start);
                Push16(PC, "RetH", "RetL");
                PC = (ushort)(PC + rel);
                break;
            case Hc11Mnemonic.RTS: Observer?.StackInstruction(start); PC = Pull16(); break;
            case Hc11Mnemonic.RTI:
            {
                WookieUncheckedStack(start);
                byte ccr = Pull8();
                B = Pull8();
                A = Pull8();
                X = Pull16();
                Y = Pull16();
                PC = Pull16();
                CCR = ClampX(ccr);
                break;
            }
            case Hc11Mnemonic.SWI:
                WookieUncheckedStack(start);
                StackAll();
                SetFlag(Hc11Ccr.I, true);
                PC = Read16(VectorAddress(VectorSwi));
                break;
            case Hc11Mnemonic.WAI:
                WookieUncheckedStack(start);
                StackAll();
                Waiting = true;
                return Hc11StepOutcome.Waiting;
            case Hc11Mnemonic.STOP:
                if (StopEndsProgram || !Flag(Hc11Ccr.S)) return Hc11StepOutcome.Stopped;
                break;
            case Hc11Mnemonic.NOP: break;

            // ---- condition code operations
            case Hc11Mnemonic.CLC: SetFlag(Hc11Ccr.C, false); break;
            case Hc11Mnemonic.SEC: SetFlag(Hc11Ccr.C, true); break;
            case Hc11Mnemonic.CLV: SetFlag(Hc11Ccr.V, false); break;
            case Hc11Mnemonic.SEV: SetFlag(Hc11Ccr.V, true); break;
            case Hc11Mnemonic.CLI: SetFlag(Hc11Ccr.I, false); break;
            case Hc11Mnemonic.SEI: SetFlag(Hc11Ccr.I, true); break;

            // ---- branches
            case Hc11Mnemonic.BRA: Branch(true); break;
            case Hc11Mnemonic.BRN: break;
            case Hc11Mnemonic.BCC: case Hc11Mnemonic.BHS: Branch(!C()); break;
            case Hc11Mnemonic.BCS: case Hc11Mnemonic.BLO: Branch(C()); break;
            case Hc11Mnemonic.BEQ: Branch(Z()); break;
            case Hc11Mnemonic.BNE: Branch(!Z()); break;
            case Hc11Mnemonic.BMI: Branch(N()); break;
            case Hc11Mnemonic.BPL: Branch(!N()); break;
            case Hc11Mnemonic.BVS: Branch(V()); break;
            case Hc11Mnemonic.BVC: Branch(!V()); break;
            case Hc11Mnemonic.BHI: Branch(!C() && !Z()); break;
            case Hc11Mnemonic.BLS: Branch(C() || Z()); break;
            case Hc11Mnemonic.BGE: Branch(N() == V()); break;
            case Hc11Mnemonic.BLT: Branch(N() != V()); break;
            case Hc11Mnemonic.BGT: Branch(!Z() && N() == V()); break;
            case Hc11Mnemonic.BLE: Branch(Z() || N() != V()); break;

            // ---- bit manipulation
            case Hc11Mnemonic.BSET: { byte r = (byte)(Bus.Read8(ea) | mask); Bus.Write8(ea, r); Logic8(r); break; }
            case Hc11Mnemonic.BCLR:
            {
                byte r = (byte)(Bus.Read8(ea) & ~mask);
                Bus.Write8(ea, r);
                if (WookieMode) NZ8(r);       // Wookie 2.3.6 leaves V unchanged; Motorola clears it (tools/measurements/wookie/WookieQuirks.md)
                else Logic8(r);
                break;
            }
            case Hc11Mnemonic.BRSET: Branch(0 == (~Bus.Read8(ea) & mask)); break;
            case Hc11Mnemonic.BRCLR: Branch(0 == (Bus.Read8(ea) & mask)); break;

            default:
                throw new Hc11BusException($"Illegal opcode fetched at {start:x4}", start);
        }
        return Hc11StepOutcome.Executed;
    }

    /// <summary>
    /// DAA as Wookie 2.3.6 does it: the nine rows of the Motorola DAA table (Reference Manual, DAA in appendix A) give
    /// the correction and the new C. For any other combination of C, H, and the two digits (which a BCD addition
    /// cannot produce), Wookie adds 1 and sets C. N and Z come from the result; H and V are unchanged.
    /// </summary>
    private void WookieDaa()
    {
        int a = A, hi = a >> 4, lo = a & 0x0F;
        bool c = Flag(Hc11Ccr.C), h = Flag(Hc11Ccr.H);
        int add; bool carry;
        if (!c && !h && 9 >= hi && 9 >= lo) { add = 0x00; carry = false; }
        else if (!c && !h && 8 >= hi && 10 <= lo) { add = 0x06; carry = false; }
        else if (!c && h && 9 >= hi && 3 >= lo) { add = 0x06; carry = false; }
        else if (!c && !h && 10 <= hi && 9 >= lo) { add = 0x60; carry = true; }
        else if (!c && !h && 9 <= hi && 10 <= lo) { add = 0x66; carry = true; }
        else if (!c && h && 10 <= hi && 3 >= lo) { add = 0x66; carry = true; }
        else if (c && !h && 2 >= hi && 9 >= lo) { add = 0x60; carry = true; }
        else if (c && !h && 2 >= hi && 10 <= lo) { add = 0x66; carry = true; }
        else if (c && h && 3 >= hi && 3 >= lo) { add = 0x66; carry = true; }
        else { add = 0x01; carry = true; }
        A = (byte)(a + add);
        NZ8(A);
        SetFlag(Hc11Ccr.C, carry);
    }

    /// <summary>
    /// The "stack undefined" check for RTI, SWI, WAI, TSX, and TSY. Wookie 2.3.6 does not check these (it checks JSR,
    /// BSR, RTS, PSH, PUL, INS, and DES), so with Hc11Behavior.Wookie they run with an undefined stack
    /// (tests/Hc11Quirks/W16).
    /// </summary>
    private void WookieUncheckedStack(ushort start)
    {
        if (!WookieMode) Observer?.StackInstruction(start);
    }

    /// <summary>The X bit can be cleared by TAP or RTI but cannot be set by software.</summary>
    private byte ClampX(byte newCcr)
    {
        if (!Flag(Hc11Ccr.X)) newCcr &= (byte)~Hc11Ccr.X;
        return newCcr;
    }

    /// <summary>Mnemonic per (prebyte page, opcode). Shared opcodes (ASL/LSL, BCC/BHS, BCS/BLO) keep the first entry; they execute identically.</summary>
    private static Hc11Mnemonic[] BuildMnemonicMap()
    {
        var map = new Hc11Mnemonic[4 * 256];
        var seen = new bool[4 * 256];
        foreach (var o in Hc11OpcodeTable.All)
        {
            int k = Hc11OpcodeTable.PageOf(o.Prebyte) * 256 + o.Opcode;
            if (seen[k]) continue;
            seen[k] = true;
            map[k] = Enum.Parse<Hc11Mnemonic>(o.Mnemonic);
        }
        return map;
    }
}
