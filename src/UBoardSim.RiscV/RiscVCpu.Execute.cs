// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: The RISC-V Instruction Set Manual, Volume I: Unprivileged ISA (RV32I, M, A, Zicsr, Zifencei, Zba, Zbb,
// Zbs, Zbkb, and Zcmp) and Volume II: Privileged Architecture (ECALL, EBREAK, MRET, WFI, and CSR access rules).

using System.Buffers.Binary;
using System.Numerics;

namespace UBoardSim.RiscV;

public sealed partial class RiscVCpu
{
    const int OpcodeLoad = 0x03, OpcodeMiscMem = 0x0F, OpcodeOpImm = 0x13, OpcodeAuipc = 0x17, OpcodeStore = 0x23,
        OpcodeAmo = 0x2F, OpcodeOp = 0x33, OpcodeLui = 0x37, OpcodeBranch = 0x63, OpcodeJalr = 0x67, OpcodeJal = 0x6F,
        OpcodeSystem = 0x73, OpcodeCustom0 = 0x0B;

    const uint BlockInstruction = 0x0000_2033, UnblockInstruction = 0x0010_2033;

    static int ImmediateI(uint word) => (int)word >> 20;

    static int ImmediateS(uint word) => ((int)word >> 25 << 5) | (int)((word >> 7) & 0x1F);

    static int ImmediateB(uint word) => ((int)word >> 31 << 12) | (int)((word & 0x80) << 4) |
        (int)((word >> 20) & 0x7E0) |
        (int)((word >> 7) & 0x1E);

    static int ImmediateJ(uint word) => ((int)word >> 31 << 20) | (int)(word & 0xF_F000) | (int)((word >> 9) & 0x800) |
        (int)((word >> 20) & 0x7FE);

    /// <summary>True if the 32-bit instruction <paramref name="word"/> reads register <paramref name="register"/> as a
    /// source other than a store's data (for the load-use stall).</summary>
    static bool ReadsRegister(uint word, int register)
    {
        int rs1 = (int)((word >> 15) & 31), rs2 = (int)((word >> 20) & 31);
        switch ((int)(word & 0x7F))
        {
            case OpcodeCustom0:
                return register == rs1 || (0 == ((word >> 12) & 7) && register == rs2);
            case OpcodeOp: case OpcodeBranch: case OpcodeAmo:
                return register == rs1 || register == rs2;
            case OpcodeLoad: case OpcodeStore: case OpcodeOpImm: case OpcodeJalr:
                return register == rs1;
            case OpcodeSystem:
                return 0 != ((word >> 12) & 3) && 0 == ((word >> 12) & 4) && register == rs1;
        }
        return false;
    }

    /// <summary>Executes the 32-bit instruction <paramref name="word"/> (or the one a 16-bit instruction of
    /// <paramref name="length"/> 2 expands to) at <paramref name="pc"/>, and returns its cycles.</summary>
    int Execute(uint word, uint pc, int length)
    {
        int rd = (int)((word >> 7) & 31);
        int rs1 = (int)((word >> 15) & 31);
        int rs2 = (int)((word >> 20) & 31);
        int funct3 = (int)((word >> 12) & 7);
        uint funct7 = word >> 25;
        uint next = pc + (uint)length;
        uint a = x[rs1], b = x[rs2];
        int cycles = timing.Basic;
        switch ((int)(word & 0x7F))
        {
            case OpcodeLui:
                x[rd] = word & 0xFFFF_F000;
                break;

            case OpcodeAuipc:
                x[rd] = pc + (word & 0xFFFF_F000);
                break;

            case OpcodeJal:
            {
                uint target = pc + (uint)ImmediateJ(word);
                if (!compressed && 0 != (target & 3)) return RaiseException(InstructionAddressMisaligned, target, pc);
                x[rd] = next;
                x[0] = 0;
                Pc = target;
                redirected = true;
                return JumpCycles(pc);
            }

            case OpcodeJalr:
            {
                if (0 != funct3) return RaiseIllegalInstruction(pc);
                uint target = (a + (uint)ImmediateI(word)) & ~1u;
                if (!compressed && 0 != (target & 3)) return RaiseException(InstructionAddressMisaligned, target, pc);
                x[rd] = next;
                x[0] = 0;
                Pc = target;
                redirected = true;
                return timing.JumpRegister ?? timing.Jump;
            }

            case OpcodeBranch:
            {
                bool taken;
                switch (funct3)
                {
                    case 0: taken = a == b; break;
                    case 1: taken = a != b; break;
                    case 4: taken = (int)a < (int)b; break;
                    case 5: taken = (int)a >= (int)b; break;
                    case 6: taken = a < b; break;
                    case 7: taken = a >= b; break;
                    default: return RaiseIllegalInstruction(pc);
                }
                int offset = ImmediateB(word);
                uint target = pc + (uint)offset;
                if (taken && !compressed && 0 != (target & 3))
                    return RaiseException(InstructionAddressMisaligned, target, pc);
                cycles = BranchCycles(pc, taken, 0 > offset);
                if (taken)
                {
                    Pc = target;
                    redirected = true;
                    return cycles;
                }
                break;
            }

            case OpcodeLoad:
            {
                uint address = a + (uint)ImmediateI(word);
                uint value;
                switch (funct3)
                {
                    case 0:
                        value = (uint)(sbyte)bus.Read8(address);
                        break;
                    case 4:
                        value = bus.Read8(address);
                        break;
                    case 1:
                    case 5:
                        if (0 != (address & 1))
                        {
                            if (!configuration.MisalignedAccesses)
                                return RaiseException(LoadAddressMisaligned, address, pc);
                            value = (uint)(bus.Read8(address) | (bus.Read8(address + 1) << 8));
                        }
                        else value = bus.Read16(address);
                        if (1 == funct3) value = (uint)(short)value;
                        break;
                    case 2:
                        if (0 != (address & 3))
                        {
                            if (!configuration.MisalignedAccesses)
                                return RaiseException(LoadAddressMisaligned, address, pc);
                            value = ReadMisaligned32(address);
                        }
                        else value = bus.Read32(address);
                        break;
                    default:
                        return RaiseIllegalInstruction(pc);
                }
                x[rd] = value;
                loadDestination = rd;
                cycles = timing.Load + (null == memoryTiming ? 0 : LoadTime(address, rd));
                if (IsMisaligned(address, funct3)) cycles += timing.MisalignedAccess;
                break;
            }

            case OpcodeStore:
            {
                uint address = a + (uint)ImmediateS(word);
                switch (funct3)
                {
                    case 0:
                        bus.Write8(address, (byte)b);
                        break;
                    case 1:
                        if (0 != (address & 1))
                        {
                            if (!configuration.MisalignedAccesses)
                                return RaiseException(StoreAddressMisaligned, address, pc);
                            bus.Write8(address, (byte)b);
                            bus.Write8(address + 1, (byte)(b >> 8));
                        }
                        else bus.Write16(address, (ushort)b);
                        break;
                    case 2:
                        if (0 != (address & 3))
                        {
                            if (!configuration.MisalignedAccesses)
                                return RaiseException(StoreAddressMisaligned, address, pc);
                            for (int i = 0; 4 > i; ++i) bus.Write8(address + (uint)i, (byte)(b >> (8 * i)));
                        }
                        else bus.Write32(address, b);
                        break;
                    default:
                        return RaiseIllegalInstruction(pc);
                }
                cycles = timing.Store + (null == memoryTiming ? 0 : AccessWait() + memoryTiming.Store(address));
                if (IsMisaligned(address, funct3)) cycles += timing.MisalignedAccess;
                break;
            }

            case OpcodeOpImm:
            {
                int immediate = ImmediateI(word);
                uint result;
                switch (funct3)
                {
                    case 0: result = a + (uint)immediate; break;
                    case 2: result = (int)a < immediate ? 1u : 0; break;
                    case 3: result = a < (uint)immediate ? 1u : 0; break;
                    case 4: result = a ^ (uint)immediate; break;
                    case 6: result = a | (uint)immediate; break;
                    case 7: result = a & (uint)immediate; break;
                    case 1:
                        if (!ShiftLeftImmediate(word, a, rs2, out result)) return RaiseIllegalInstruction(pc);
                        break;
                    default:
                        if (!ShiftRightImmediate(word, a, rs2, out result)) return RaiseIllegalInstruction(pc);
                        break;
                }
                x[rd] = result;
                break;
            }

            case OpcodeOp:
            {
                if (0 == rd && word is BlockInstruction or UnblockInstruction && Has(RiscVExtensions.Hazard3Power))
                    return BlockOrUnblock(BlockInstruction == word, pc, next);
                uint result;
                if (1 == funct7)
                {
                    if (!Has(RiscVExtensions.Multiply)) return RaiseIllegalInstruction(pc);
                    result = MultiplyDivide(funct3, a, b, out cycles);
                }
                else if (!Operate(funct3, funct7, a, b, rs2, out result)) return RaiseIllegalInstruction(pc);
                x[rd] = result;
                break;
            }

            case OpcodeCustom0:
            {
                // Hazard3 documentation, Xh3bextm: bits 28 to 26 hold the number of bits less one; bits 31 to 29 and 25
                // must be 0.
                if (!Has(RiscVExtensions.Hazard3BitExtract) || 0 != (word & 0xE200_0000) || 0 != (funct3 & 3))
                    return RaiseIllegalInstruction(pc);
                int shift = 0 == funct3 ? (int)(b & 31) : rs2;
                x[rd] = (a >> shift) & ((2u << (int)((word >> 26) & 7)) - 1);
                break;
            }

            case OpcodeMiscMem:
                // FENCE orders nothing here, since the core completes each access before the next. Its reserved
                // fields are ignored, as the specification asks. FENCE.I needs no action either: the core fetches
                // each instruction from memory as it runs it.
                cycles = timing.Fence;
                if (0 == funct3) break;
                if (1 == funct3 && Has(RiscVExtensions.InstructionFence)) break;
                return RaiseIllegalInstruction(pc);

            case OpcodeSystem:
                if (0 == funct3) return ExecuteSystem(word, pc, next);
                if (4 == funct3) return RaiseIllegalInstruction(pc);
                return ExecuteCsr(word, pc, next);

            case OpcodeAmo:
                if (2 != funct3 || !Has(RiscVExtensions.Atomic)) return RaiseIllegalInstruction(pc);
                return ExecuteAtomic(word, rd, a, b, rs2, pc, next);

            default:
                return RaiseIllegalInstruction(pc);
        }
        x[0] = 0;
        Pc = next;
        return cycles;
    }

    // A halfword at an odd address, or a word not at a multiple of 4: function 0 is a byte, 1 a halfword, and 2 a word.
    static bool IsMisaligned(uint address, int function) => 0 != (address & (1u << (function & 3)) - 1);

    uint ReadMisaligned32(uint address) =>
        (uint)(bus.Read8(address) | (bus.Read8(address + 1) << 8) | (bus.Read8(address + 2) << 16) |
            (bus.Read8(address + 3) << 24));

    int BranchCycles(uint pc, bool taken, bool backward)
    {
        if (timing.PredictsByDirection)
        {
            int cycles = taken == backward ? timing.BranchNotTaken : timing.BranchTaken;
            if (!backward) return cycles;
            if (followsPrediction) ++cycles;
            predictedRedirect = taken;
            return cycles;
        }
        if (!timing.PredictsBackwardBranches) return taken ? timing.BranchTaken : timing.BranchNotTaken;
        bool predictedTaken = predictionValid && predictedBranch == pc;
        if (taken)
        {
            if (backward)
            {
                predictionValid = true;
                predictedBranch = pc;
            }
            return predictedTaken ? timing.BranchNotTaken : timing.BranchTaken;
        }
        if (predictedTaken)
        {
            predictionValid = false;
            return timing.BranchTaken;
        }
        return timing.BranchNotTaken;
    }

    // A jump that the core remembers takes 1 cycle.
    int JumpCycles(uint pc)
    {
        if (0 == timing.RememberedJumps) return timing.Jump;
        rememberedJumps ??= NoJumps(timing.RememberedJumps);
        if (0 <= Array.IndexOf(rememberedJumps, pc))
        {
            predictedRedirect = true;
            return followsPrediction ? 2 : 1;
        }
        rememberedJumps[oldestJump] = pc;
        oldestJump = (oldestJump + 1) % rememberedJumps.Length;
        return timing.Jump;
    }

    static uint[] NoJumps(int count)
    {
        var none = new uint[count];
        Array.Fill(none, uint.MaxValue);
        return none;
    }

    bool HasBitManipulation(RiscVExtensions either) => 0 != (extensions & either);

    const RiscVExtensions BasicOrCryptography =
        RiscVExtensions.BasicBitManipulation | RiscVExtensions.CryptographyBitManipulation;

    /// <summary>SLLI and the immediate instructions that share its funct3 (Zbb's counts and sign extensions, Zbs's
    /// BSETI, BCLRI, and BINVI, and Zbkb's ZIP).</summary>
    bool ShiftLeftImmediate(uint word, uint a, int shamt, out uint result)
    {
        result = 0;
        uint funct7 = word >> 25;
        switch (funct7)
        {
            case 0x00:
                result = a << shamt;
                return true;
            case 0x14:
                if (!Has(RiscVExtensions.SingleBitManipulation)) return false;
                result = a | (1u << shamt);
                return true;
            case 0x24:
                if (!Has(RiscVExtensions.SingleBitManipulation)) return false;
                result = a & ~(1u << shamt);
                return true;
            case 0x34:
                if (!Has(RiscVExtensions.SingleBitManipulation)) return false;
                result = a ^ (1u << shamt);
                return true;
            case 0x30:
                if (!Has(RiscVExtensions.BasicBitManipulation)) return false;
                switch (shamt)
                {
                    case 0: result = (uint)BitOperations.LeadingZeroCount(a); return true;
                    case 1: result = (uint)BitOperations.TrailingZeroCount(a); return true;
                    case 2: result = (uint)BitOperations.PopCount(a); return true;
                    case 4: result = (uint)(sbyte)a; return true;
                    case 5: result = (uint)(short)a; return true;
                }
                return false;
            case 0x04:
                if (15 != shamt || !Has(RiscVExtensions.CryptographyBitManipulation)) return false;
                result = Zip(a);
                return true;
        }
        return false;
    }

    /// <summary>SRLI, SRAI, and the immediate instructions that share their funct3 (RORI, BEXTI, ORC.B, REV8, BREV8,
    /// and UNZIP).</summary>
    bool ShiftRightImmediate(uint word, uint a, int shamt, out uint result)
    {
        result = 0;
        uint funct7 = word >> 25;
        switch (funct7)
        {
            case 0x00:
                result = a >> shamt;
                return true;
            case 0x20:
                result = (uint)((int)a >> shamt);
                return true;
            case 0x30:
                if (!HasBitManipulation(BasicOrCryptography)) return false;
                result = BitOperations.RotateRight(a, shamt);
                return true;
            case 0x24:
                if (!Has(RiscVExtensions.SingleBitManipulation)) return false;
                result = (a >> shamt) & 1;
                return true;
            case 0x14:
                if (7 != shamt || !Has(RiscVExtensions.BasicBitManipulation)) return false;
                result = OrCombineBytes(a);
                return true;
            case 0x34:
                if (24 == shamt && HasBitManipulation(BasicOrCryptography))
                {
                    result = BinaryPrimitives.ReverseEndianness(a);
                    return true;
                }
                if (7 == shamt && Has(RiscVExtensions.CryptographyBitManipulation))
                {
                    result = ReverseBitsInBytes(a);
                    return true;
                }
                return false;
            case 0x04:
                if (15 != shamt || !Has(RiscVExtensions.CryptographyBitManipulation)) return false;
                result = Unzip(a);
                return true;
        }
        return false;
    }

    /// <summary>The register-register instructions other than M's: RV32I's, Zba's, Zbb's, Zbs's, and Zbkb's.</summary>
    bool Operate(int funct3, uint funct7, uint a, uint b, int rs2, out uint result)
    {
        int shift = (int)(b & 31);
        result = 0;
        switch (funct7)
        {
            case 0x00:
                result = funct3 switch
                {
                    0 => a + b,
                    1 => a << shift,
                    2 => (int)a < (int)b ? 1u : 0,
                    3 => a < b ? 1u : 0,
                    4 => a ^ b,
                    5 => a >> shift,
                    6 => a | b,
                    _ => a & b,
                };
                return true;
            case 0x20:
                switch (funct3)
                {
                    case 0: result = a - b; return true;
                    case 5: result = (uint)((int)a >> shift); return true;
                }
                if (!HasBitManipulation(BasicOrCryptography)) return false;
                switch (funct3)
                {
                    case 4: result = ~(a ^ b); return true;
                    case 6: result = a | ~b; return true;
                    case 7: result = a & ~b; return true;
                }
                return false;
            case 0x10:
                if (!Has(RiscVExtensions.AddressGeneration) || 0 != (funct3 & 1) || 0 == funct3) return false;
                result = (a << (funct3 >> 1)) + b;
                return true;
            case 0x05:
                if (!Has(RiscVExtensions.BasicBitManipulation)) return false;
                switch (funct3)
                {
                    case 4: result = (int)a < (int)b ? a : b; return true;
                    case 5: result = a < b ? a : b; return true;
                    case 6: result = (int)a < (int)b ? b : a; return true;
                    case 7: result = a < b ? b : a; return true;
                }
                return false;
            case 0x30:
                if (!HasBitManipulation(BasicOrCryptography)) return false;
                switch (funct3)
                {
                    case 1: result = BitOperations.RotateLeft(a, shift); return true;
                    case 5: result = BitOperations.RotateRight(a, shift); return true;
                }
                return false;
            case 0x24:
                if (!Has(RiscVExtensions.SingleBitManipulation)) return false;
                switch (funct3)
                {
                    case 1: result = a & ~(1u << shift); return true;
                    case 5: result = (a >> shift) & 1; return true;
                }
                return false;
            case 0x14:
                if (1 != funct3 || !Has(RiscVExtensions.SingleBitManipulation)) return false;
                result = a | (1u << shift);
                return true;
            case 0x34:
                if (1 != funct3 || !Has(RiscVExtensions.SingleBitManipulation)) return false;
                result = a ^ (1u << shift);
                return true;
            case 0x04:
                // PACK with rs2 = x0 is Zbb's ZEXT.H.
                if (4 == funct3 && (Has(RiscVExtensions.CryptographyBitManipulation) ||
                    (0 == rs2 && Has(RiscVExtensions.BasicBitManipulation))))
                {
                    result = (a & 0xFFFF) | (b << 16);
                    return true;
                }
                if (7 == funct3 && Has(RiscVExtensions.CryptographyBitManipulation))
                {
                    result = (a & 0xFF) | ((b & 0xFF) << 8);
                    return true;
                }
                return false;
        }
        return false;
    }

    uint MultiplyDivide(int funct3, uint a, uint b, out int cycles)
    {
        cycles = timing.MultiplyHigh;
        switch (funct3)
        {
            case 0:
                cycles = timing.Multiply;
                return a * b;
            case 1:
                return (uint)(((long)(int)a * (int)b) >> 32);
            case 2:
                return (uint)(((long)(int)a * (long)b) >> 32);
            case 3:
                return (uint)(((ulong)a * b) >> 32);
        }
        bool signed = 0 == (funct3 & 1);
        cycles = signed && (0 > (int)a || 0 > (int)b) ? timing.DivideSigned : timing.Divide;
        if (timing.DividesByDivisorLength)
            cycles -= signed && 0 > (int)b ? 33 - BitOperations.LeadingZeroCount((uint)-(int)b) : 32 - BitOperations.LeadingZeroCount(b);
        switch (funct3)
        {
            case 4:
                if (0 == b) return uint.MaxValue;
                if (0x8000_0000 == a && uint.MaxValue == b) return a;
                return (uint)((int)a / (int)b);
            case 5:
                return 0 == b ? uint.MaxValue : a / b;
            case 6:
                if (0 == b) return a;
                if (0x8000_0000 == a && uint.MaxValue == b) return 0;
                return (uint)((int)a % (int)b);
            default:
                return 0 == b ? a : a % b;
        }
    }

    static uint OrCombineBytes(uint a)
    {
        uint result = 0;
        for (int i = 0; 32 > i; i += 8)
        {
            if (0 != ((a >> i) & 0xFF)) result |= 0xFFu << i;
        }
        return result;
    }

    static uint ReverseBitsInBytes(uint a)
    {
        uint result = 0;
        for (int i = 0; 32 > i; ++i)
        {
            if (0 != (a & (1u << i))) result |= 1u << ((i & ~7) | (7 - (i & 7)));
        }
        return result;
    }

    /// <summary>ZIP: bit i of the low half goes to bit 2i, and bit i of the high half to bit 2i + 1.</summary>
    static uint Zip(uint a)
    {
        uint result = 0;
        for (int i = 0; 16 > i; ++i)
        {
            result |= ((a >> i) & 1) << (2 * i);
            result |= ((a >> (i + 16)) & 1) << (2 * i + 1);
        }
        return result;
    }

    /// <summary>UNZIP: the inverse of <see cref="Zip"/>.</summary>
    static uint Unzip(uint a)
    {
        uint result = 0;
        for (int i = 0; 16 > i; ++i)
        {
            result |= ((a >> (2 * i)) & 1) << i;
            result |= ((a >> (2 * i + 1)) & 1) << (i + 16);
        }
        return result;
    }

    /// <summary>H3.BLOCK and H3.UNBLOCK (Hazard3 documentation, Xh3power).</summary>
    int BlockOrUnblock(bool block, uint pc, uint next)
    {
        if (RiscVPrivilege.Machine != Privilege && timeoutWait) return RaiseIllegalInstruction(pc);
        Pc = next;
        if (!block)
        {
            UnblockSent?.Invoke();
            return timing.Basic;
        }
        if (unblocked) unblocked = false;
        else if (0 == PendingEnabled) Waiting = blocked = true;
        return timing.WaitForInterrupt;
    }

    /// <summary>ECALL, EBREAK, MRET, and WFI.</summary>
    int ExecuteSystem(uint word, uint pc, uint next)
    {
        switch (word)
        {
            case 0x0000_0073:
                if (null != EnvironmentCall && EnvironmentCall(this)) break;
                trapRetires = configuration.TrapInstructionsRetire;
                return RaiseException(UserEnvironmentCall + (int)Privilege, 0, pc);
            case 0x0010_0073:
                if (null != Break && Break(this)) break;
                trapRetires = configuration.TrapInstructionsRetire;
                return RaiseException(Breakpoint, pc, pc);
            case 0x3020_0073:
                if (RiscVPrivilege.Machine != Privilege) return RaiseIllegalInstruction(pc);
                Privilege = previousPrivilege;
                interruptEnable = previousInterruptEnable;
                previousInterruptEnable = true;
                previousPrivilege = Has(RiscVExtensions.UserMode) ? RiscVPrivilege.User : RiscVPrivilege.Machine;
                if (RiscVPrivilege.Machine != Privilege) modifyPrivilege = false;
                Pc = exceptionPc & (compressed ? ~1u : ~3u);
                redirected = true;
                CustomCsrs?.TrapReturned();
                return timing.TrapReturn;
            case 0x1050_0073:
                if (RiscVPrivilege.Machine != Privilege && timeoutWait) return RaiseIllegalInstruction(pc);
                Pc = next;
                if (0 == PendingEnabled) Waiting = true;
                return timing.WaitForInterrupt;
            default:
                return RaiseIllegalInstruction(pc);
        }
        Pc = next;
        return timing.Basic;
    }

    /// <summary>CSRRW, CSRRS, CSRRC, CSRRWI, CSRRSI, and CSRRCI, with the access rules of the privileged
    /// specification: a CSR that does not exist, one above the current privilege level, a write to a read-only CSR,
    /// and a counter that mcounteren does not give user mode raise the illegal instruction exception.</summary>
    int ExecuteCsr(uint word, uint pc, uint next)
    {
        if (!Has(RiscVExtensions.CsrInstructions) || !AccessCsr(word, out uint old)) return RaiseIllegalInstruction(pc);
        x[(int)((word >> 7) & 31)] = old;
        x[0] = 0;
        Pc = next;
        return Mstatus == (int)(word >> 20) ? timing.StatusRegister : timing.Basic;
    }

    /// <summary>The read and the write of CSR instruction <paramref name="word"/>: <paramref name="old"/> is the value
    /// read (0 for an instruction that does not read). False if the access is illegal.</summary>
    bool AccessCsr(uint word, out uint old)
    {
        old = 0;
        int funct3 = (int)((word >> 12) & 7), rd = (int)((word >> 7) & 31), rs1 = (int)((word >> 15) & 31);
        int number = (int)(word >> 20);
        uint operand = 0 != (funct3 & 4) ? (uint)rs1 : x[rs1];
        int operation = funct3 & 3;
        bool writes = 1 == operation || 0 != rs1;
        bool reads = 1 != operation || 0 != rd;
        if (!CsrExists(number) || ((number >> 8) & 3) > (int)Privilege || (writes && 3 == ((number >> 10) & 3)))
            return false;
        if (RiscVPrivilege.User == Privilege && 0xC00 <= number && 0xC9F >= number && !CounterEnabledForUser(number))
            return false;
        if (reads) old = ReadCsr(number, writes ? operand : 0, (RiscVCsrOperation)operation);
        if (writes)
        {
            uint value = operation switch
            {
                1 => operand,
                2 => old | operand,
                _ => old & ~operand,
            };
            WriteCsr(number, value, operand, (RiscVCsrOperation)operation);
        }
        return true;
    }

    /// <summary>LR.W, SC.W, and the AMOs. A misaligned address raises the address misaligned exception (load for LR.W,
    /// store/AMO otherwise), and a refused AMO read raises the store/AMO access fault.</summary>
    int ExecuteAtomic(uint word, int rd, uint address, uint b, int rs2, uint pc, uint next)
    {
        int funct5 = (int)(word >> 27);
        if (2 == funct5)
        {
            if (0 != rs2) return RaiseIllegalInstruction(pc);
            if (0 != (address & 3)) return RaiseException(LoadAddressMisaligned, address, pc);
            uint value = bus.Read32(address);
            reserved = null == ExclusiveRead || ExclusiveRead(address);
            reservationAddress = address;
            x[rd] = value;
            x[0] = 0;
            if (null == timing.LoadReserved) loadDestination = rd;
            Pc = next;
            return timing.LoadReserved ?? timing.Load;
        }
        if (funct5 is not (0x00 or 0x01 or 0x03 or 0x04 or 0x08 or 0x0C or 0x10 or 0x14 or 0x18 or 0x1C))
            return RaiseIllegalInstruction(pc);
        if (0 != (address & 3)) return RaiseException(StoreAddressMisaligned, address, pc);
        if (3 == funct5)
        {
            bool success = reserved
                && (null == ExclusiveWrite ? reservationAddress == address : ExclusiveWrite(address));
            reserved = false;
            if (success) bus.Write32(address, b);
            x[rd] = success ? 0u : 1u;
            x[0] = 0;
            Pc = next;
            return timing.StoreConditional ?? timing.Store;
        }
        uint old;
        try
        {
            old = bus.Read32(address);
        }
        catch (RiscVBusException)
        {
            throw new RiscVBusException(address, true);
        }
        if (null != ExclusiveRead)
        {
            // The AMO's own exclusive pair replaces a reservation, and fails where the memory takes no exclusive access.
            reserved = false;
            if (!ExclusiveRead(address)) return RaiseException(StoreAccessFault, address, pc);
            ExclusiveWrite?.Invoke(address);
        }
        uint result = funct5 switch
        {
            0x01 => b,
            0x00 => old + b,
            0x04 => old ^ b,
            0x0C => old & b,
            0x08 => old | b,
            0x10 => (int)old < (int)b ? old : b,
            0x14 => (int)old < (int)b ? b : old,
            0x18 => old < b ? old : b,
            _ => old < b ? b : old,
        };
        bus.Write32(address, result);
        x[rd] = old;
        x[0] = 0;
        Pc = next;
        return timing.AtomicMemoryOperation;
    }

    /// <summary>Zcmp: CM.PUSH, CM.POP, CM.POPRET, CM.POPRETZ, CM.MVSA01, and CM.MVA01S. The stack pointer changes only
    /// after every access has completed, so an access fault leaves it as it was.</summary>
    int ExecutePushPop(ushort parcel, uint pc)
    {
        uint next = pc + 2;
        if (3 == ((parcel >> 10) & 7))
        {
            int first = RiscVCompressed.SavedRegister((parcel >> 7) & 7);
            int second = RiscVCompressed.SavedRegister((parcel >> 2) & 7);
            if (1 == ((parcel >> 5) & 3))
            {
                x[first] = x[10];
                x[second] = x[11];
            }
            else
            {
                uint firstValue = x[first], secondValue = x[second];
                x[10] = firstValue;
                x[11] = secondValue;
            }
            Pc = next;
            return timing.DoubleMove;
        }
        int registerList = (parcel >> 4) & 0xF;
        var registers = RiscVCompressed.PushPopRegisters(registerList);
        uint adjustment = (uint)RiscVCompressed.PushPopStackAdjustment(parcel);
        uint sp = x[2];
        int kind = (parcel >> 8) & 0x1F;
        if (0x18 == kind)
        {
            uint address = sp - 4;
            if (0 != (sp & 3)) return RaiseException(StoreAddressMisaligned, address, pc);
            foreach (int register in registers)
            {
                bus.Write32(address, x[register]);
                address -= 4;
            }
            x[2] = sp - adjustment;
            Pc = next;
            return timing.PushPopBase + registers.Count;
        }
        const int popReturn = 0x1E;
        uint top = sp + adjustment - 4;
        if (0 != (sp & 3)) return RaiseException(LoadAddressMisaligned, top, pc);
        // Upward from ra. A fault leaves the registers loaded before it with their new values, as Hazard3 does.
        for (int i = registers.Count - 1; 0 <= i; --i)
        {
            try
            {
                x[registers[i]] = bus.Read32(top - 4 * (uint)i);
            }
            catch (RiscVBusException error) when (0 == i && popReturn == kind && 1 < registers.Count && !error.Protection
                && configuration.PopReturnFaultsAtReturnAddress)
            {
                // The core has jumped by the time the last load fails.
                return RaiseException(LoadAccessFault, error.Address, x[1] & ~1u);
            }
        }
        x[2] = sp + adjustment;
        switch (kind)
        {
            case 0x1A:
                Pc = next;
                loadDestination = 1;
                return timing.PushPopBase + registers.Count;
            case 0x1C:
                x[10] = 0;
                Pc = x[1] & ~1u;
                redirected = true;
                return timing.PopReturnZeroBase + registers.Count;
            default:
                Pc = x[1] & ~1u;
                redirected = true;
                return Math.Max(4, timing.PopReturnBase + registers.Count);
        }
    }
}
