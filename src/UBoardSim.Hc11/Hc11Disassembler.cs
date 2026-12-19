// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>One disassembled 68HC11 instruction.</summary>
/// <param name="Address">The address of its first byte.</param>
/// <param name="Bytes">Its bytes, prebyte included.</param>
/// <param name="Mnemonic">The Motorola mnemonic in upper case, or FCB for a byte that is not an opcode.</param>
/// <param name="Operands">The operands as <see cref="Hc11Assembler"/> reads them, or empty.</param>
/// <param name="TargetAddress">The address a branch goes to, or null.</param>
public sealed record Hc11DisassembledInstruction(
    int Address,
    IReadOnlyList<byte> Bytes,
    string Mnemonic,
    string Operands,
    int? TargetAddress)
{
    /// <summary>The mnemonic and operands, as one line of source.</summary>
    public string Text => Operands.Length == 0 ? Mnemonic : $"{Mnemonic} {Operands}";
}

/// <summary>
/// Disassembles 68HC11 machine code into the Motorola syntax that <see cref="Hc11Assembler"/> reads, so that the text
/// assembles back to the same bytes. Where opcodes share a value (ASL and LSL, BCC and BHS, BCS and BLO), the name is
/// the first in <see cref="Hc11OpcodeTable"/> (ASL, BCC, BCS). An extended address below $0100 is written with ">", so
/// that it does not assemble as direct.
/// </summary>
public static class Hc11Disassembler
{
    /// <summary>
    /// Disassembles the instruction at the start of <paramref name="bytes"/>, which is at <paramref name="address"/>.
    /// A byte that starts no instruction, or an instruction cut short by the end of <paramref name="bytes"/>, gives FCB
    /// with that one byte.
    /// </summary>
    public static Hc11DisassembledInstruction Disassemble(ReadOnlySpan<byte> bytes, int address)
    {
        byte first = bytes[0];
        byte prebyte = 0, opcode = first;
        if (Hc11OpcodeTable.IsPrebyte(first) && 1 < bytes.Length)
        {
            prebyte = first;
            opcode = bytes[1];
        }
        var info = Hc11OpcodeTable.Decode(prebyte, opcode);
        if (null == info || info.Bytes > bytes.Length)
        {
            return new Hc11DisassembledInstruction(address, [first], "FCB", Hex8(first), null);
        }
        var operand = bytes.Slice(info.Bytes - info.OperandBytes, info.OperandBytes);
        int next = address + info.Bytes;
        int? target = null;
        string text;
        if (Hc11BitOperand.None != info.Bit)
        {
            // BSET and BCLR: address and mask; BRSET and BRCLR: address, mask, and branch target.
            string location = Hc11AddressingMode.Direct == info.Mode ? Hex8(operand[0]) : Indexed(operand[0], info.Mode);
            text = $"{location} {Hex8(operand[1])}";
            if (Hc11BitOperand.BitBranch == info.Bit)
            {
                target = (ushort)(next + (sbyte)operand[2]);
                text += " " + Hex16(target.Value);
            }
        }
        else
        {
            switch (info.Mode)
            {
                case Hc11AddressingMode.Inherent:
                    text = "";
                    break;
                case Hc11AddressingMode.Immediate:
                    text = "#" + (info.Immediate16 ? Hex16(Word(operand)) : Hex8(operand[0]));
                    break;
                case Hc11AddressingMode.Direct:
                    text = Hex8(operand[0]);
                    break;
                case Hc11AddressingMode.Extended:
                {
                    int value = Word(operand);
                    text = 0x100 > value ? ">" + Hex16(value) : Hex16(value);
                    break;
                }
                case Hc11AddressingMode.Relative:
                    target = (ushort)(next + (sbyte)operand[0]);
                    text = Hex16(target.Value);
                    break;
                default:
                    text = Indexed(operand[0], info.Mode);
                    break;
            }
        }
        return new Hc11DisassembledInstruction(address, bytes[..info.Bytes].ToArray(), info.Mnemonic, text, target);
    }

    private static int Word(ReadOnlySpan<byte> operand) => (operand[0] << 8) | operand[1];

    private static string Indexed(byte offset, Hc11AddressingMode mode) =>
        $"{Hex8(offset)},{(Hc11AddressingMode.IndexedY == mode ? 'Y' : 'X')}";

    private static string Hex8(int value) => $"${value:X2}";

    private static string Hex16(int value) => $"${value:X4}";
}
