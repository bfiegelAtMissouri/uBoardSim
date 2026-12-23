// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: The RISC-V Instruction Set Manual, Volume I (instruction formats, the RV32I, M, Zicsr, and Zifencei
// listings) and Volume II (MRET and WFI).

using UBoardSim.RiscV;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The bits of RV32IMC instructions, and the 16-bit instruction GNU as writes for a 32-bit one.</summary>
internal static class RiscVEncoder
{
    /// <summary>The operands an instruction has, as they are written.</summary>
    public enum Form
    {
        /// <summary>rd, rs1, rs2.</summary>
        Register,

        /// <summary>rd, rs1, immediate.</summary>
        Immediate,

        /// <summary>rd, rs1, shift amount.</summary>
        Shift,

        /// <summary>rd, offset(rs1).</summary>
        Load,

        /// <summary>rs2, offset(rs1).</summary>
        Store,

        /// <summary>rs1, rs2, target.</summary>
        Branch,

        /// <summary>rd, the upper 20 bits.</summary>
        Upper,

        /// <summary>rd, CSR, rs1.</summary>
        Csr,

        /// <summary>rd, CSR, a 5-bit constant.</summary>
        CsrImmediate,

        /// <summary>None.</summary>
        None,
    }

    /// <summary>An instruction with the bits that are the same in every one of its uses.</summary>
    public sealed record Definition(Form Form, uint Bits);

    private const uint Op = 0x33, OpImmediate = 0x13, LoadOpcode = 0x03, StoreOpcode = 0x23, BranchOpcode = 0x63, SystemOpcode = 0x73;

    private static uint Bits(uint opcode, uint function3, uint function7 = 0) => opcode | function3 << 12 | function7 << 25;

    /// <summary>The instructions of the core, without the jumps (which <see cref="RiscVAssembler"/> writes) and the
    /// pseudo-instructions.</summary>
    public static IReadOnlyDictionary<string, Definition> Instructions { get; } = new Dictionary<string, Definition>
    {
        ["lui"] = new(Form.Upper, 0x37), ["auipc"] = new(Form.Upper, 0x17),
        ["beq"] = new(Form.Branch, Bits(BranchOpcode, 0)), ["bne"] = new(Form.Branch, Bits(BranchOpcode, 1)),
        ["blt"] = new(Form.Branch, Bits(BranchOpcode, 4)), ["bge"] = new(Form.Branch, Bits(BranchOpcode, 5)),
        ["bltu"] = new(Form.Branch, Bits(BranchOpcode, 6)), ["bgeu"] = new(Form.Branch, Bits(BranchOpcode, 7)),
        ["lb"] = new(Form.Load, Bits(LoadOpcode, 0)), ["lh"] = new(Form.Load, Bits(LoadOpcode, 1)),
        ["lw"] = new(Form.Load, Bits(LoadOpcode, 2)), ["lbu"] = new(Form.Load, Bits(LoadOpcode, 4)),
        ["lhu"] = new(Form.Load, Bits(LoadOpcode, 5)),
        ["sb"] = new(Form.Store, Bits(StoreOpcode, 0)), ["sh"] = new(Form.Store, Bits(StoreOpcode, 1)),
        ["sw"] = new(Form.Store, Bits(StoreOpcode, 2)),
        ["addi"] = new(Form.Immediate, Bits(OpImmediate, 0)), ["slti"] = new(Form.Immediate, Bits(OpImmediate, 2)),
        ["sltiu"] = new(Form.Immediate, Bits(OpImmediate, 3)), ["xori"] = new(Form.Immediate, Bits(OpImmediate, 4)),
        ["ori"] = new(Form.Immediate, Bits(OpImmediate, 6)), ["andi"] = new(Form.Immediate, Bits(OpImmediate, 7)),
        ["slli"] = new(Form.Shift, Bits(OpImmediate, 1)), ["srli"] = new(Form.Shift, Bits(OpImmediate, 5)),
        ["srai"] = new(Form.Shift, Bits(OpImmediate, 5, 0x20)),
        ["add"] = new(Form.Register, Bits(Op, 0)), ["sub"] = new(Form.Register, Bits(Op, 0, 0x20)),
        ["sll"] = new(Form.Register, Bits(Op, 1)), ["slt"] = new(Form.Register, Bits(Op, 2)),
        ["sltu"] = new(Form.Register, Bits(Op, 3)), ["xor"] = new(Form.Register, Bits(Op, 4)),
        ["srl"] = new(Form.Register, Bits(Op, 5)), ["sra"] = new(Form.Register, Bits(Op, 5, 0x20)),
        ["or"] = new(Form.Register, Bits(Op, 6)), ["and"] = new(Form.Register, Bits(Op, 7)),
        ["mul"] = new(Form.Register, Bits(Op, 0, 1)), ["mulh"] = new(Form.Register, Bits(Op, 1, 1)),
        ["mulhsu"] = new(Form.Register, Bits(Op, 2, 1)), ["mulhu"] = new(Form.Register, Bits(Op, 3, 1)),
        ["div"] = new(Form.Register, Bits(Op, 4, 1)), ["divu"] = new(Form.Register, Bits(Op, 5, 1)),
        ["rem"] = new(Form.Register, Bits(Op, 6, 1)), ["remu"] = new(Form.Register, Bits(Op, 7, 1)),
        ["csrrw"] = new(Form.Csr, Bits(SystemOpcode, 1)), ["csrrs"] = new(Form.Csr, Bits(SystemOpcode, 2)),
        ["csrrc"] = new(Form.Csr, Bits(SystemOpcode, 3)), ["csrrwi"] = new(Form.CsrImmediate, Bits(SystemOpcode, 5)),
        ["csrrsi"] = new(Form.CsrImmediate, Bits(SystemOpcode, 6)), ["csrrci"] = new(Form.CsrImmediate, Bits(SystemOpcode, 7)),
        ["ecall"] = new(Form.None, SystemOpcode), ["ebreak"] = new(Form.None, 0x0010_0073),
        ["mret"] = new(Form.None, 0x3020_0073), ["wfi"] = new(Form.None, 0x1050_0073),
        ["fence.i"] = new(Form.None, 0x0000_100F),
    };

    public static uint Register(uint bits, int destination, int first, int second) =>
        bits | (uint)destination << 7 | (uint)first << 15 | (uint)second << 20;

    public static uint Immediate(uint bits, int destination, int first, long value) =>
        bits | (uint)destination << 7 | (uint)first << 15 | (uint)(value & 0xFFF) << 20;

    public static uint Store(uint bits, int source, int address, long offset) =>
        bits | (uint)(offset & 0x1F) << 7 | (uint)address << 15 | (uint)source << 20 | (uint)(offset >> 5 & 0x7F) << 25;

    public static uint Branch(uint bits, int first, int second, long offset) =>
        bits | (uint)first << 15 | (uint)second << 20 | (uint)(offset >> 11 & 1) << 7 | (uint)(offset >> 1 & 0xF) << 8
        | (uint)(offset >> 5 & 0x3F) << 25 | (uint)(offset >> 12 & 1) << 31;

    public static uint Jump(int destination, long offset) =>
        0x6F | (uint)destination << 7 | (uint)(offset >> 12 & 0xFF) << 12 | (uint)(offset >> 11 & 1) << 20
        | (uint)(offset >> 1 & 0x3FF) << 21 | (uint)(offset >> 20 & 1) << 31;

    /// <summary>C.J, or C.JAL when <paramref name="links"/>.</summary>
    public static ushort CompressedJump(bool links, long offset)
    {
        int distance = (int)offset;
        return (ushort)((links ? 0x2001 : 0xA001)
            | (distance >> 11 & 1) << 12 | (distance >> 4 & 1) << 11 | (distance >> 8 & 3) << 9 | (distance >> 10 & 1) << 8
            | (distance >> 6 & 1) << 7 | (distance >> 7 & 1) << 6 | (distance >> 1 & 7) << 3 | (distance >> 5 & 1) << 2);
    }

    /// <summary>C.BEQZ, or C.BNEZ when <paramref name="notZero"/>, for a register from s0 to a5.</summary>
    public static ushort CompressedBranch(bool notZero, int register, long offset) => (ushort)((notZero ? 0xE001 : 0xC001)
        | (register - 8) << 7 | (int)(offset >> 8 & 1) << 12 | (int)(offset >> 3 & 3) << 10 | (int)(offset >> 6 & 3) << 5
        | (int)(offset >> 1 & 3) << 3 | (int)(offset >> 5 & 1) << 2);

    /// <summary>Whether a register is one of the eight (s0 to a5) that most 16-bit instructions can name.</summary>
    public static bool IsCompressible(int register) => 8 <= register && 15 >= register;

    private static readonly Dictionary<uint, ushort> ShortForms = BuildShortForms();

    /// <summary>The 16-bit instructions by the 32-bit instruction each stands for, without the hints (which GNU as never
    /// writes), the branches, and the jumps to a label.</summary>
    private static Dictionary<uint, ushort> BuildShortForms()
    {
        var forms = new Dictionary<uint, ushort>();
        for (int parcel = 0; 0x10000 > parcel; ++parcel)
        {
            if (3 == (parcel & 3))
            {
                continue;
            }
            ref readonly var instruction = ref RiscVCompressed.Decode((ushort)parcel);
            if (null == instruction.Mnemonic || RiscVExtensions.None != instruction.Requires || 0 == instruction.Expanded)
            {
                continue;
            }
            uint word = instruction.Expanded;
            bool hasDestination = instruction.Mnemonic is not ("c.nop" or "c.sw" or "c.swsp" or "c.jr" or "c.jalr" or "c.ebreak");
            bool hint = hasDestination && 0 == (word >> 7 & 31)
                || instruction.Mnemonic is "c.nop" or "c.addi" or "c.slli" or "c.srli" or "c.srai" && 0 == (parcel & 0x107C) && 1 != parcel
                || "c.nop" == instruction.Mnemonic && 1 != parcel;
            if (hint || instruction.Mnemonic is "c.beqz" or "c.bnez" or "c.j" or "c.jal")
            {
                continue;
            }
            forms.TryAdd(word, (ushort)parcel); // C.ADDI comes before C.ADDI16SP
        }
        return forms;
    }

    /// <summary>The 16-bit instruction GNU as writes for <paramref name="word"/>, or null if there is none.</summary>
    public static ushort? Compress(uint word)
    {
        int destination = (int)(word >> 7 & 31), first = (int)(word >> 15 & 31), second = (int)(word >> 20 & 31);
        // MV is ADDI with 0, and C.MV stands for ADD.
        if (OpImmediate == (word & 0xFFF0_707F) && 0 != destination && 0 != first)
        {
            word = Register(Op, destination, 0, first);
        }
        else if (Op == (word & 0xFE00_007F) && 0xD1 >> (int)(word >> 12 & 7) is var commutes && 1 == (commutes & 1) && destination == second && 0 != first)
        {
            word = Register(word & 0xFE00_707F, destination, second, first); // ADD, XOR, OR, and AND
        }
        return ShortForms.TryGetValue(word, out ushort parcel) ? parcel : null;
    }
}
