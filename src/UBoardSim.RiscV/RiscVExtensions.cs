// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: The RISC-V Instruction Set Manual, Volume I: Unprivileged ISA (RV32I, M, A, C, Zicsr, Zifencei, Zba,
// Zbb, Zbs, Zbkb, Zcb, Zcmp) and Volume II: Privileged Architecture (machine and user mode).

namespace UBoardSim.RiscV;

/// <summary>
/// The instruction set extensions a chip's RV32I core implements. An instruction of an extension the core lacks raises
/// the illegal instruction exception. RV32I and machine mode are always present.
/// </summary>
[Flags]
public enum RiscVExtensions
{
    /// <summary>RV32I and machine mode only.</summary>
    None = 0,

    /// <summary>M: MUL, MULH, MULHSU, MULHU, DIV, DIVU, REM, and REMU.</summary>
    Multiply = 1 << 0,

    /// <summary>A: LR.W, SC.W, and the AMO instructions.</summary>
    Atomic = 1 << 1,

    /// <summary>C: the 16-bit instructions, which also allow 32-bit instructions at 2-byte aligned addresses.</summary>
    Compressed = 1 << 2,

    /// <summary>Zicsr: CSRRW, CSRRS, CSRRC, and their immediate forms.</summary>
    CsrInstructions = 1 << 3,

    /// <summary>Zifencei: FENCE.I.</summary>
    InstructionFence = 1 << 4,

    /// <summary>Zba: SH1ADD, SH2ADD, and SH3ADD.</summary>
    AddressGeneration = 1 << 5,

    /// <summary>Zbb: ANDN, ORN, XNOR, CLZ, CTZ, CPOP, MAX, MAXU, MIN, MINU, SEXT.B, SEXT.H, ZEXT.H, ROL, ROR, RORI,
    /// ORC.B, and REV8.</summary>
    BasicBitManipulation = 1 << 6,

    /// <summary>Zbs: BCLR, BEXT, BINV, BSET, and their immediate forms.</summary>
    SingleBitManipulation = 1 << 7,

    /// <summary>Zbkb: PACK, PACKH, BREV8, ZIP, and UNZIP, with ANDN, ORN, XNOR, ROL, ROR, RORI, and REV8, which it
    /// shares with Zbb.</summary>
    CryptographyBitManipulation = 1 << 8,

    /// <summary>Zcb: C.LBU, C.LHU, C.LH, C.SB, C.SH, C.ZEXT.B, C.NOT, and, with Zbb, C.SEXT.B, C.ZEXT.H, and C.SEXT.H,
    /// and with M, C.MUL. Requires <see cref="Compressed"/>.</summary>
    CompressedBasic = 1 << 9,

    /// <summary>Zcmp: CM.PUSH, CM.POP, CM.POPRET, CM.POPRETZ, CM.MVSA01, and CM.MVA01S. Requires
    /// <see cref="Compressed"/>.</summary>
    CompressedPushPop = 1 << 10,

    /// <summary>U: user mode, with mstatus.MPP, mstatus.MPRV, mstatus.TW, and mcounteren.</summary>
    UserMode = 1 << 11,

    /// <summary>Xh3bextm: H3.BEXTM and H3.BEXTMI, Hazard3's multiple-bit extracts.</summary>
    Hazard3BitExtract = 1 << 12,

    /// <summary>Xh3power's instructions, H3.BLOCK and H3.UNBLOCK (SLT x0, x0, x0 and SLT x0, x0, x1).</summary>
    Hazard3Power = 1 << 13,

    /// <summary>The ESP32-C3's core: RV32IMC with Zicsr, Zifencei, and user mode (ESP32-C3 Technical Reference Manual,
    /// section 1.1 and Register 1.6, misa). Zifencei is assumed (unverified): the manual does not list it, and
    /// ESP-IDF's compiler options for the chip include it.</summary>
    Esp32C3 = Multiply | Compressed | CsrInstructions | InstructionFence | UserMode,

    /// <summary>The ESP32-C6's high-performance core: RV32IMAC with Zicsr, Zifencei, and user mode (ESP32-C6 Technical
    /// Reference Manual, section 1.2 and Register 1.6, misa). Zifencei is assumed (unverified): the manual does not
    /// list it, and ESP-IDF's compiler options for the chip include it.</summary>
    Esp32C6 = Esp32C3 | Atomic,

    /// <summary>The ESP32-C6's low-power core: RV32IMAC with Zicsr and Zifencei, without user mode (ESP32-C6 Technical
    /// Reference Manual, chapter 3 and Register 3.3, misa). Zifencei is assumed (unverified).</summary>
    Esp32C6Lp = Multiply | Atomic | Compressed | CsrInstructions | InstructionFence,

    /// <summary>The RP2350's Hazard3 cores: RV32IMAC with Zicsr, Zifencei, Zba, Zbb, Zbs, Zbkb, Zcb, Zcmp, and user
    /// mode, with the instructions of Xh3bextm and Xh3power. The CSRs of Hazard3's custom extensions are in
    /// <see cref="Hazard3Csrs"/>.</summary>
    Hazard3 = Esp32C6 | AddressGeneration | BasicBitManipulation | SingleBitManipulation | CryptographyBitManipulation |
        CompressedBasic | CompressedPushPop | Hazard3BitExtract | Hazard3Power,

    /// <summary>Every extension the core implements.</summary>
    All = Hazard3,
}
