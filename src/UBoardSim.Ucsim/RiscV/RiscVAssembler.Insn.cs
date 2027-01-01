// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Using as (the GNU assembler's manual), section "RISC-V Instruction Formats".

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>.insn: an instruction by its format, its codes, and its operands, or by its number.</summary>
public sealed partial class RiscVAssembler
{
    private static readonly Dictionary<string, uint> Opcodes = new()
    {
        ["LOAD"] = 0x03, ["LOAD_FP"] = 0x07, ["CUSTOM_0"] = 0x0B, ["MISC_MEM"] = 0x0F, ["OP_IMM"] = 0x13, ["AUIPC"] = 0x17, ["OP_IMM_32"] = 0x1B,
        ["STORE"] = 0x23, ["STORE_FP"] = 0x27, ["CUSTOM_1"] = 0x2B, ["AMO"] = 0x2F, ["OP"] = 0x33, ["LUI"] = 0x37, ["OP_32"] = 0x3B,
        ["MADD"] = 0x43, ["MSUB"] = 0x47, ["NMSUB"] = 0x4B, ["NMADD"] = 0x4F, ["OP_FP"] = 0x53, ["OP_V"] = 0x57, ["CUSTOM_2"] = 0x5B,
        ["BRANCH"] = 0x63, ["JALR"] = 0x67, ["JAL"] = 0x6F, ["SYSTEM"] = 0x73, ["CUSTOM_3"] = 0x7B,
    };

    private void Insn(string operands)
    {
        RequireCode();
        var (format, rest) = AssemblyText.SplitWord(operands);
        var parts = AssemblyText.SplitOperands(rest);
        switch (format)
        {
            case "r" or "r4" when 7 == parts.Count:
                Emit(RiscVEncoder.Register(Codes(parts) | Code(parts[2], 3, "funct2") << 25 | (uint)Register(parts[6]) << 27, Register(parts[3]), Register(parts[4]), Register(parts[5])), 4);
                break;
            case "r":
                RequireParts(parts, 6, ".insn r 0x33, 0, 0, a0, a1, a2");
                Emit(RiscVEncoder.Register(Codes(parts) | Code(parts[2], 0x7F, "funct7") << 25, Register(parts[3]), Register(parts[4]), Register(parts[5])), 4);
                break;
            case "i":
            {
                bool isAddress = 4 == parts.Count;
                RequireParts(parts, isAddress ? 4 : 5, ".insn i 0x13, 0, a0, a1, 5, or .insn i 0x03, 2, a0, 4(a1)");
                var (offset, source) = isAddress ? Place(parts[3]) : (parts[4], Register(parts[3]));
                Emit(RiscVEncoder.Immediate(Codes(parts), Register(parts[2]), source, Immediate(offset, ".insn").Value), 4);
                break;
            }
            case "s":
            {
                RequireParts(parts, 4, ".insn s 0x23, 2, a0, 4(a1)");
                var (offset, address) = Place(parts[3]);
                Emit(RiscVEncoder.Store(Codes(parts), Register(parts[2]), address, Immediate(offset, ".insn").Value), 4);
                break;
            }
            case "b" or "sb":
                RequireParts(parts, 5, ".insn b 0x63, 0, a0, a1, label");
                Emit(RiscVEncoder.Branch(Codes(parts), Register(parts[2]), Register(parts[3]), DistanceWithin(parts[4], 13)), 4);
                break;
            case "u":
                RequireParts(parts, 3, ".insn u 0x37, a0, 0x12345");
                Emit(Opcode(parts[0]) | (uint)Register(parts[1]) << 7 | Code(parts[2], 0xFFFFF, "the constant") << 12, 4);
                break;
            case "j" or "uj":
                RequireParts(parts, 3, ".insn j 0x6F, ra, label");
                Emit((RiscVEncoder.Jump(Register(parts[1]), DistanceWithin(parts[2], 21)) & ~0x7Fu) | Opcode(parts[0]), 4);
                break;
            case "cr" or "ci" or "ciw" or "css" or "cl" or "cs" or "ca" or "cb" or "cj":
                throw new AssemblerException($".insn {format} is not supported: give a 16-bit instruction by its number, such as .insn 2, 0x952E");
            default:
                ByNumber(AssemblyText.SplitOperands(operands));
                break;
        }
    }

    /// <summary>An instruction's number, whose lowest two bits are 11 when it has 32 bits, after its length in bytes or alone.</summary>
    private void ByNumber(List<string> parts)
    {
        if (parts.Count is < 1 or > 2)
        {
            throw new AssemblerException(".insn takes a format (r, i, s, b, u, or j) with its parts, or an instruction's number");
        }
        long value = Constant(parts[^1]);
        int length = 3 == (value & 3) ? 4 : 2;
        if (0 > value || 1L << (8 * length) <= value || (2 == parts.Count && length != Constant(parts[0])))
        {
            throw new AssemblerException($"{parts[^1]} is not an instruction of {(2 == parts.Count ? parts[0] : $"{length}")} bytes: the lowest two bits are 11 in one of 4 bytes, and only there");
        }
        Emit(value, length);
    }

    private static void RequireParts(List<string> parts, int count, string usage)
    {
        if (count != parts.Count)
        {
            throw new AssemblerException($".insn does not have the parts of its format: {usage}");
        }
    }

    private uint Code(string part, long most, string name)
    {
        long value = Constant(part);
        return 0 <= value && most >= value ? (uint)value : throw new AssemblerException($".insn: {name} is 0 to {most}, not {value}");
    }

    private uint Opcode(string part)
    {
        uint opcode = Opcodes.TryGetValue(part.ToUpperInvariant(), out uint named) ? named : Code(part, 0x7F, "the opcode");
        return 3 == (opcode & 3) ? opcode : throw new AssemblerException($".insn: the lowest two bits of an opcode are 11, which {part}'s are not");
    }

    /// <summary>The opcode and funct3, which most formats begin with.</summary>
    private uint Codes(List<string> parts) => Opcode(parts[0]) | Code(parts[1], 7, "funct3") << 12;

    private static (string Offset, int Register) Place(string part) =>
        Indirect(part) ?? throw new AssemblerException($".insn: \"{part}\" is not an address, such as 4(a1)");

    private long DistanceWithin(string target, int bits)
    {
        long distance = Reach(target, _ => 4).Distance;
        return !Last || Fits(distance, bits) ? distance : throw new AssemblerException($"{target} is {distance} bytes away, too far for this format");
    }
}
