// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.RiscV;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// Assembles RISC-V assembly for the ESP32-C3's RV32IMC core in GNU as syntax, the syntax of riscv32-esp-elf-gcc and
/// ESP-IDF, in one source file. The bytes are those riscv32-esp-elf-as and ld give with -mno-relax: 16-bit instructions
/// wherever one fits, a jump around a branch whose target is out of its reach, and AUIPC with a second instruction for
/// an address (LA, CALL, and a load or store of a label).
/// </summary>
public sealed partial class RiscVAssembler : GnuAssembler
{
    /// <summary>What the preprocessor and the assembler take: ESP-IDF's headers, GCC's macros for the core, and # comments.
    /// </summary>
    internal static readonly GnuLanguage Language = new(Esp32C3Names.Headers, "ESP-IDF's",
        [("__ASSEMBLER__", "1"), ("__riscv", "1"), ("__riscv_compressed", "1"), ("__riscv_mul", "1"), ("__riscv_div", "1"), ("__riscv_xlen", "32")],
        '#', ["main", "app_main"]);

    /// <summary>The length each jump and branch to a label had in the pass before.</summary>
    private readonly Dictionary<int, int> jumpLength = [];

    /// <summary>The label each %pcrel_hi stands at, with the address it is for.</summary>
    private Dictionary<long, long> upperParts = [];
    private Dictionary<long, long> upperPartsNow = [];

    private bool compresses = true;
    private readonly Stack<bool> savedOptions = new();

    private RiscVAssembler(GnuMemoryLayout layout, Func<string, byte[]?>? readFile) : base(layout, Language, readFile)
    {
    }

    public static GnuAssemblyResult Assemble(string source, GnuMemoryLayout layout, Func<string, byte[]?>? readFile = null) =>
        new RiscVAssembler(layout, readFile).Run(source);

    protected override void BeginPass()
    {
        compresses = true;
        savedOptions.Clear();
        upperParts = upperPartsNow;
        upperPartsNow = [];
    }

    protected override bool IsRegisterName(string name) => null != RegisterNumber(name);

    protected override bool ProcessorDirective(string directive, List<string> args, string operands)
    {
        if (directive is ".uleb128" or ".sleb128" && 1 != args.Count)
        {
            throw new AssemblerException($"{directive} takes one value on this processor");
        }
        if (".insn" == directive)
        {
            Insn(operands);
            return true;
        }
        if (".option" != directive)
        {
            return ".attribute" == directive;
        }
        Option(operands);
        return true;
    }

    protected override void FillCode(long count)
    {
        if (0 != (count & 2))
        {
            Emit(0x0001, 2);
        }
        for (long left = count >> 2; 0 < left; --left)
        {
            Emit(0x0000_0013, 4);
        }
    }


    private void Option(string option)
    {
        if (AssemblyText.SplitOperands(option) is ["arch", .. var extensions])
        {
            foreach (string extension in extensions) Architecture(extension.ToLowerInvariant());
            return;
        }
        switch (option.Trim().ToLowerInvariant())
        {
            case "rvc":
                compresses = true;
                break;
            case "norvc":
                compresses = false;
                break;
            case "push":
                savedOptions.Push(compresses);
                break;
            case "pop":
                if (0 == savedOptions.Count)
                {
                    throw new AssemblerException(".option pop with no .option push");
                }
                compresses = savedOptions.Pop();
                break;
            case "relax":
            case "norelax":
            case "nopic":
                break;
            default:
                throw new AssemblerException($".option {option} is not supported: use rvc, norvc, push, or pop");
        }
    }

    /// <summary>.option arch: turns the 16-bit instructions on or off. What else the core has stays.</summary>
    private void Architecture(string extension)
    {
        bool isWhole = extension.StartsWith("rv32i", StringComparison.Ordinal);
        string[] names = isWhole ? extension[5..].Split('_') : [extension.TrimStart('+', '-')];
        string letters = isWhole ? names[0] : "";
        if (!isWhole && !extension.StartsWith('+') && !extension.StartsWith('-'))
        {
            throw new AssemblerException($".option arch takes extensions with + or -, such as .option arch, -c, and not {extension}");
        }
        if (!extension.StartsWith('-') && (letters.Any(letter => letter is not ('m' or 'c')) || names.Skip(isWhole ? 1 : 0).Any(name => name is not ("m" or "c" or "zca" or "zmmul" or "zicsr" or "zifencei"))))
        {
            throw new AssemblerException($"the ESP32-C3's core (RV32IMC) does not have all of {extension.TrimStart('+')}");
        }
        if (isWhole) compresses = letters.Contains('c') || names.Contains("zca");
        else if (names[0] is "c" or "zca") compresses = extension.StartsWith('+');
    }

    // ------------------------------------------------------------------ operands

    private static readonly Dictionary<string, int> RegisterNumbers = Enumerable.Range(0, 32)
        .SelectMany(n => new[] { (Name: RiscVDisassembler.RegisterName(n), Number: n), (Name: $"x{n}", Number: n) }).Append((Name: "fp", Number: 8))
        .ToDictionary(register => register.Name, register => register.Number, StringComparer.Ordinal);

    private static readonly Dictionary<string, int> CsrNumbers = Enumerable.Range(0, 0x1000)
        .Select(n => (Name: RiscVDisassembler.CsrName(n), Number: n)).Where(csr => !csr.Name.StartsWith("0x", StringComparison.Ordinal))
        .ToDictionary(csr => csr.Name, csr => csr.Number, StringComparer.Ordinal);

    /// <summary>The number of a register by its name (a0, or x10), or null.</summary>
    internal static int? RegisterNumber(string name) => RegisterNumbers.TryGetValue(name, out int number) ? number : null;

    /// <summary>The number of a CSR by its name (mstatus), or null.</summary>
    internal static int? CsrNumber(string name) => CsrNumbers.TryGetValue(name, out int number) ? number : null;

    private static int Register(string operand)
    {
        if (RegisterNumber(operand) is int number)
        {
            return number;
        }
        if (RegisterNumber(operand.ToLowerInvariant()) is not null)
        {
            throw new AssemblerException($"\"{operand}\" is not a register: the registers' names are in lower case, {operand.ToLowerInvariant()}");
        }
        if (0 < operand.Length && (char.IsAsciiDigit(operand[0]) || '-' == operand[0]))
        {
            throw new AssemblerException($"\"{operand}\" is a number, where a register goes: li puts a number in a register");
        }
        throw new AssemblerException(0 == operand.Length ? "a register is missing"
            : $"\"{operand}\" is not a register: the registers are zero, ra, sp, gp, tp, t0 to t6, s0 to s11, and a0 to a7 (x0 to x31)");
    }

    private int Csr(string operand)
    {
        if (CsrNumbers.TryGetValue(operand, out int number))
        {
            return number;
        }
        if (0 < operand.Length && ExpressionEvaluator.IsSymbolStart(operand[0]) && !Symbols.ContainsKey(operand))
        {
            throw new AssemblerException($"\"{operand}\" is not a control and status register (such as mstatus or mcause)");
        }
        long value = Constant(operand);
        if (0 > value || 0xFFF < value)
        {
            throw new AssemblerException($"the control and status registers are 0 to 0xFFF, not {value}");
        }
        return (int)value;
    }

    /// <summary>%name(expression), or null if the operand is not written so.</summary>
    private static (string Function, string Expression)? Relocation(string operand)
    {
        if (!operand.StartsWith('%'))
        {
            return null;
        }
        int open = operand.IndexOf('(');
        if (0 > open || !operand.EndsWith(')'))
        {
            throw new AssemblerException($"\"{operand}\" is not complete: write it as %lo(name)");
        }
        return (operand[1..open].Trim(), operand[(open + 1)..^1]);
    }

    /// <summary>The upper 20 bits that, with <see cref="Lower"/> added, make <paramref name="value"/>.</summary>
    private static long Upper(long value) => value + 0x800 >> 12 & 0xFFFFF;

    /// <summary>The lower 12 bits as an immediate has them, -2048 to 2047.</summary>
    private static long Lower(long value) => (int)((uint)value << 20) >> 20;

    /// <summary>A 12-bit immediate: a constant, or %lo or %pcrel_lo of a label. Whether a 16-bit instruction can hold it is
    /// as GNU as decides: not when it stands for a relocation, or is written as a large unsigned number.</summary>
    private (long Value, bool Compressible) Immediate(string operand, string mnemonic)
    {
        if (Relocation(operand) is var (function, expression))
        {
            switch (function)
            {
                case "lo" or "pcrel_lo" when !Last:
                    return (0, false); // the label can be further down, where only the last pass surely knows it
                case "lo":
                    return (Lower(Value(expression)), false);
                case "pcrel_lo":
                {
                    long at = Value(expression);
                    if (!upperParts.TryGetValue(at, out long target) && !upperPartsNow.TryGetValue(at, out target))
                    {
                        throw new AssemblerException($"%pcrel_lo takes the label of an auipc with %pcrel_hi, which \"{expression}\" is not");
                    }
                    return (Lower(target - at), false);
                }
                default:
                    throw new AssemblerException($"%{function} does not go here: use %lo or %pcrel_lo");
            }
        }
        long value = Constant(operand, ": use la for an address, or %lo(name)");
        bool compressible = -2048 <= value && 2047 >= value;
        // 0xFFFFF800 to 0xFFFFFFFF are the 32-bit forms of -2048 to -1.
        if (0xFFFF_F800 <= value && 0xFFFF_FFFF >= value)
        {
            value -= 0x1_0000_0000;
        }
        if (-2048 > value || 2047 < value)
        {
            throw new AssemblerException($"{mnemonic}'s immediate {value} is out of range (-2048 to 2047): put it in a register with li");
        }
        return (value, compressible);
    }

    /// <summary>offset(register), (register), or null for another operand.</summary>
    private static (string Offset, int Register)? Indirect(string operand)
    {
        if (!operand.EndsWith(')'))
        {
            return null;
        }
        int depth = 0, open = operand.Length - 1;
        for (; 0 <= open; --open)
        {
            depth += ')' == operand[open] ? 1 : '(' == operand[open] ? -1 : 0;
            if (0 == depth)
            {
                break;
            }
        }
        string inside = 0 <= open ? operand[(open + 1)..^1].Trim() : "";
        if (RegisterNumber(inside) is not int register)
        {
            if (RegisterNumber(inside.ToLowerInvariant()) is not null)
            {
                Register(inside);
            }
            return null;
        }
        string offset = operand[..open].Trim();
        return (0 == offset.Length ? "0" : offset, register);
    }

    // ------------------------------------------------------------------ instructions

    private void Word(uint word, bool compressible = true)
    {
        if (compressible && compresses && RiscVEncoder.Compress(word) is ushort parcel)
        {
            Emit(parcel, 2);
            return;
        }
        Emit(word, 4);
    }

    private static uint BitsOf(string mnemonic) => RiscVEncoder.Instructions[mnemonic].Bits;

    private static void Require(List<string> operands, string mnemonic, int count, string usage)
    {
        if (count != operands.Count)
        {
            throw new AssemblerException($"{mnemonic} takes {(0 == count ? "no operands" : 1 == count ? "one operand" : $"{count} operands")}, not {operands.Count}: {usage}");
        }
    }

    /// <summary>The instructions that have a second form with a constant, which GNU as takes under the same name.</summary>
    private static readonly Dictionary<string, string> WithImmediate = new()
    {
        ["add"] = "addi", ["and"] = "andi", ["or"] = "ori", ["xor"] = "xori", ["slt"] = "slti", ["sltu"] = "sltiu",
        ["sll"] = "slli", ["srl"] = "srli", ["sra"] = "srai",
    };

    /// <summary>The branches written with their operands the other way around.</summary>
    private static readonly Dictionary<string, string> Swapped = new() { ["bgt"] = "blt", ["ble"] = "bge", ["bgtu"] = "bltu", ["bleu"] = "bgeu" };

    /// <summary>The branches that compare a register with zero: the instruction, and whether zero comes first.</summary>
    private static readonly Dictionary<string, (string Instruction, bool ZeroFirst)> WithZero = new()
    {
        ["beqz"] = ("beq", false), ["bnez"] = ("bne", false), ["blez"] = ("bge", true), ["bgez"] = ("bge", false),
        ["bltz"] = ("blt", false), ["bgtz"] = ("blt", true),
    };

    /// <summary>The instructions of the chip's core that another RISC-V core has and this one does not.</summary>
    private static bool IsOfAnotherCore(string mnemonic) =>
        mnemonic is "sret" or "uret" or "sfence.vma" or "ld" or "sd" or "lwu" or "addiw" or "addw" or "subw" or "mulw" or "pause"
        || mnemonic.StartsWith("amo", StringComparison.Ordinal) || mnemonic.StartsWith("lr.", StringComparison.Ordinal)
        || mnemonic.StartsWith("sc.", StringComparison.Ordinal) || (mnemonic.StartsWith('f') && !mnemonic.StartsWith("fence", StringComparison.Ordinal));

    /// <summary>The counters that have an instruction's name of their own.</summary>
    private static readonly Dictionary<string, string> Counters = new[] { "cycle", "time", "instret", "cycleh", "timeh", "instreth" }.ToDictionary(name => "rd" + name);

    private void RequireCode()
    {
        if (!Current.IsCode())
        {
            throw new AssemblerException("an instruction belongs in .text: put .text before the program's code");
        }
        if (0 != (Location & 1))
        {
            throw new AssemblerException($"instruction at odd address 0x{Location:X}: put .balign 2 before it");
        }
    }

    protected override void Instruction(string mnemonic, string operandText)
    {
        RequireCode();
        var operands = AssemblyText.SplitOperands(operandText);
        if (mnemonic.StartsWith("c.", StringComparison.Ordinal))
        {
            Compressed(mnemonic, operands);
            return;
        }
        if (WithImmediate.TryGetValue(mnemonic, out string? immediate) && 3 == operands.Count && null == RegisterNumber(operands[2])
            && null == RegisterNumber(operands[2].ToLowerInvariant()))
        {
            // ADD of 0 to a register itself stays C.ADDI in GNU as, which writes C.MV for that ADDI.
            if ("add" == mnemonic && operands[0] == operands[1] && compresses && 0 < Register(operands[0]) && 0 == Constant(operands[2]))
            {
                Emit(1 | Register(operands[0]) << 7, 2);
                return;
            }
            mnemonic = immediate;
        }
        if (mnemonic is "csrrw" or "csrrs" or "csrrc" && 3 == operands.Count && 0 < operands[2].Length && char.IsAsciiDigit(operands[2][0]))
        {
            mnemonic += "i";
        }
        if (RiscVEncoder.Instructions.TryGetValue(mnemonic, out var definition))
        {
            Encoded(mnemonic, definition, operands);
            return;
        }
        if (Swapped.TryGetValue(mnemonic, out string? branch))
        {
            Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, label");
            Branch(branch, Register(operands[1]), Register(operands[0]), operands[2]);
            return;
        }
        if (WithZero.TryGetValue(mnemonic, out var comparison))
        {
            Require(operands, mnemonic, 2, $"{mnemonic} a0, label");
            int register = Register(operands[0]);
            Branch(comparison.Instruction, comparison.ZeroFirst ? 0 : register, comparison.ZeroFirst ? register : 0, operands[1]);
            return;
        }
        Pseudo(mnemonic, operands);
    }

    private void Encoded(string mnemonic, RiscVEncoder.Definition definition, List<string> operands)
    {
        uint bits = definition.Bits;
        switch (definition.Form)
        {
            case RiscVEncoder.Form.None:
                Require(operands, mnemonic, 0, mnemonic);
                Word(bits);
                break;
            case RiscVEncoder.Form.Register:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, a2");
                Word(RiscVEncoder.Register(bits, Register(operands[0]), Register(operands[1]), Register(operands[2])));
                break;
            case RiscVEncoder.Form.Immediate:
            {
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, 5");
                int destination = Register(operands[0]), first = Register(operands[1]);
                var (value, compressible) = Immediate(operands[2], mnemonic);
                Word(RiscVEncoder.Immediate(bits, destination, first, value), compressible);
                break;
            }
            case RiscVEncoder.Form.Shift:
            {
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, 5");
                int destination = Register(operands[0]), first = Register(operands[1]);
                long amount = Constant(operands[2]);
                if (0 > amount || 31 < amount)
                {
                    throw new AssemblerException($"{mnemonic} shifts by 0 to 31 bits, not {amount}");
                }
                Word(RiscVEncoder.Immediate(bits, destination, first, amount));
                break;
            }
            case RiscVEncoder.Form.Load:
                Load(mnemonic, bits, operands);
                break;
            case RiscVEncoder.Form.Store:
                Store(mnemonic, bits, operands);
                break;
            case RiscVEncoder.Form.Branch:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, label");
                Branch(mnemonic, Register(operands[0]), Register(operands[1]), operands[2]);
                break;
            case RiscVEncoder.Form.Upper:
                Upper(mnemonic, bits, operands);
                break;
            case RiscVEncoder.Form.Csr:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, mstatus, a1");
                Word(RiscVEncoder.Immediate(bits, Register(operands[0]), Register(operands[2]), Csr(operands[1])));
                break;
            case RiscVEncoder.Form.CsrImmediate:
                Require(operands, mnemonic, 3, $"{mnemonic} a0, mstatus, 8");
                Word(RiscVEncoder.Immediate(bits, Register(operands[0]), CsrConstant(operands[2]), Csr(operands[1])));
                break;
        }
    }

    private int CsrConstant(string operand)
    {
        long value = Constant(operand);
        if (0 > value || 31 < value)
        {
            throw new AssemblerException($"the constant is 0 to 31, not {value}: put it in a register, and use the instruction without the i");
        }
        return (int)value;
    }

    private void Upper(string mnemonic, uint bits, List<string> operands)
    {
        Require(operands, mnemonic, 2, $"{mnemonic} a0, 0x12345");
        int destination = Register(operands[0]);
        if (Relocation(operands[1]) is var (function, expression))
        {
            long target = 0;
            try
            {
                target = Value(expression);
            }
            catch (AssemblerException) when (!Last)
            {
            }
            if (("lui" == mnemonic ? "hi" : "pcrel_hi") != function)
            {
                throw new AssemblerException($"{mnemonic} takes %{("lui" == mnemonic ? "hi" : "pcrel_hi")}, not %{function}");
            }
            if ("pcrel_hi" == function)
            {
                upperPartsNow[Location] = target;
                target -= Location;
            }
            Word(bits | (uint)destination << 7 | (uint)Upper(target) << 12, false);
            return;
        }
        long value = Constant(operands[1], ": use la, or %hi(name)");
        if (0 > value || 0xFFFFF < value)
        {
            throw new AssemblerException($"{mnemonic}'s constant {value} is out of range (0 to 0xFFFFF: the upper 20 bits); li loads any constant");
        }
        Word(bits | (uint)destination << 7 | (uint)value << 12);
    }

    private void Load(string mnemonic, uint bits, List<string> operands)
    {
        Require(operands, mnemonic, 2, $"{mnemonic} a0, 4(a1), or {mnemonic} a0, name");
        int destination = Register(operands[0]);
        if (Indirect(operands[1]) is var (offset, address))
        {
            var (value, compressible) = Immediate(offset, mnemonic);
            Word(RiscVEncoder.Immediate(bits, destination, address, value), compressible);
            return;
        }
        if (0 == destination)
        {
            throw new AssemblerException($"{mnemonic} cannot load a label's value into zero");
        }
        Address(destination, operands[1], low => RiscVEncoder.Immediate(bits, destination, destination, low));
    }

    private void Store(string mnemonic, uint bits, List<string> operands)
    {
        if (2 == operands.Count && Indirect(operands[1]) is var (offset, address))
        {
            int source = Register(operands[0]);
            var (value, compressible) = Immediate(offset, mnemonic);
            Word(RiscVEncoder.Store(bits, source, address, value), compressible);
            return;
        }
        if (2 == operands.Count)
        {
            throw new AssemblerException($"{mnemonic} to a label needs a register for the address: {mnemonic} {operands[0]}, {operands[1]}, t0");
        }
        Require(operands, mnemonic, 3, $"{mnemonic} a0, 4(a1), or {mnemonic} a0, name, t0");
        int stored = Register(operands[0]), scratch = Register(operands[2]);
        Address(scratch, operands[1], low => RiscVEncoder.Store(bits, stored, scratch, low));
    }

    /// <summary>AUIPC with the upper part of a label's distance, and the instruction that adds the lower part.</summary>
    private void Address(int register, string expression, Func<long, uint> second)
    {
        long target;
        try
        {
            (target, bool isAddress, _, _) = Evaluate(expression);
            if (!isAddress)
            {
                throw new AssemblerException($"\"{expression}\" is a number, where a label goes: put an address in a register with li, and use 0(a1)");
            }
        }
        catch (AssemblerException) when (!Last)
        {
            target = Location;
        }
        long distance = target - Location;
        Word(0x17 | (uint)register << 7 | (uint)Upper(distance) << 12, false);
        Word(second(Lower(distance)), false);
    }

    /// <summary>The distance to a jump's or a branch's target, and the length the instruction needs for it.</summary>
    private (long Distance, int Length) Reach(string target, Func<long, int> lengthFor)
    {
        if (null != RegisterNumber(target))
        {
            throw new AssemblerException($"\"{target}\" is a register, where a label goes");
        }
        // GNU as begins with every label further down at the start of the section, and works from there.
        long distance = Here.Start - Location;
        try
        {
            distance = Value(target) - Location;
            if (0 != (distance & 1))
            {
                throw new AssemblerException($"the target {target} is at an odd address");
            }
        }
        catch (AssemblerException) when (!Last)
        {
        }
        int length = lengthFor(distance);
        if (OnlyGrows)
        {
            length = Math.Max(length, jumpLength.GetValueOrDefault(StatementIndex));
        }
        jumpLength[StatementIndex] = length;
        return (distance, length);
    }

    private static bool Fits(long distance, int bits) => -(1L << (bits - 1)) <= distance && 1L << (bits - 1) > distance;

    private void Branch(string mnemonic, int first, int second, string target)
    {
        uint bits = BitsOf(mnemonic);
        bool isShort = compresses && mnemonic is "beq" or "bne" && 0 == second && RiscVEncoder.IsCompressible(first) && compresses;
        bool notZero = "bne" == mnemonic;
        var (distance, length) = Reach(target,
            distance => isShort && Fits(distance, 9) ? 2 : Fits(distance, 13) ? 4 : isShort ? 6 : 8);
        switch (length)
        {
            case 2:
                Emit(RiscVEncoder.CompressedBranch(notZero, first, distance), 2);
                break;
            case 4:
                Emit(RiscVEncoder.Branch(bits, first, second, distance), 4);
                break;
            default:
                // The opposite branch goes around a jump, which reaches 1 MB.
                if (6 == length)
                {
                    Emit(RiscVEncoder.CompressedBranch(!notZero, first, 6), 2);
                }
                else
                {
                    Emit(RiscVEncoder.Branch(bits ^ 1 << 12, first, second, 8), 4);
                }
                FarJump(0, distance - (length - 4), target);
                break;
        }
    }

    private void FarJump(int link, long distance, string target)
    {
        if (!Fits(distance, 21))
        {
            throw new AssemblerException($"{target} is {distance} bytes away, beyond a jump's reach of 1 MB: use {(0 == link ? "tail" : "call")}");
        }
        Emit(RiscVEncoder.Jump(link, distance), 4);
    }

    /// <summary>J, and JAL with only a label, which GNU as writes in 16 bits when the target is near enough.</summary>
    private void Jump(bool links, string target)
    {
        var (distance, length) = Reach(target, distance => compresses && Fits(distance, 12) ? 2 : 4);
        if (2 == length)
        {
            Emit(RiscVEncoder.CompressedJump(links, distance), 2);
            return;
        }
        FarJump(links ? 1 : 0, distance, target);
    }

    /// <summary>JALR and JR: the register, or offset(register).</summary>
    private void JumpToRegister(int link, string operand, string? offset, string mnemonic)
    {
        int register;
        if (null == offset && Indirect(operand) is var (written, address))
        {
            offset = written;
            register = address;
        }
        else
        {
            register = Register(operand);
        }
        // As GNU as does, 16 bits only for jr and jalr with nothing but the register.
        long value = null == offset ? 0 : Immediate(offset, mnemonic).Value;
        Word(RiscVEncoder.Immediate(0x67, link, register, value), null == offset);
    }

    private void Pseudo(string mnemonic, List<string> operands)
    {
        void TwoRegisters() => Require(operands, mnemonic, 2, $"{mnemonic} a0, a1");
        uint RegisterForm(string instruction, int destination, int first, int second) => RiscVEncoder.Register(BitsOf(instruction), destination, first, second);
        uint ImmediateForm(string instruction, int destination, int first, long value) => RiscVEncoder.Immediate(BitsOf(instruction), destination, first, value);
        switch (mnemonic)
        {
            case "nop":
                Require(operands, mnemonic, 0, mnemonic);
                Word(0x13);
                break;
            case "li":
                Require(operands, mnemonic, 2, "li a0, 1000");
                LoadConstant(Register(operands[0]), Constant(operands[1], ": use la for a label's address"));
                break;
            case "la":
            case "lla":
            {
                Require(operands, mnemonic, 2, "la a0, name");
                int destination = Register(operands[0]);
                Address(destination, operands[1], low => ImmediateForm("addi", destination, destination, low));
                break;
            }
            case "mv":
            case "move":
            {
                TwoRegisters();
                int source = Register(operands[1]);
                Word(ImmediateForm("addi", Register(operands[0]), source, 0), 0 != source);
                break;
            }
            case "not":
                TwoRegisters();
                Word(ImmediateForm("xori", Register(operands[0]), Register(operands[1]), -1));
                break;
            case "neg":
                TwoRegisters();
                Word(RegisterForm("sub", Register(operands[0]), 0, Register(operands[1])));
                break;
            case "seqz":
                TwoRegisters();
                Word(ImmediateForm("sltiu", Register(operands[0]), Register(operands[1]), 1));
                break;
            case "snez":
                TwoRegisters();
                Word(RegisterForm("sltu", Register(operands[0]), 0, Register(operands[1])));
                break;
            case "sltz":
                TwoRegisters();
                Word(RegisterForm("slt", Register(operands[0]), Register(operands[1]), 0));
                break;
            case "sgtz":
                TwoRegisters();
                Word(RegisterForm("slt", Register(operands[0]), 0, Register(operands[1])));
                break;
            case "sgt":
            case "sgtu":
                Require(operands, mnemonic, 3, $"{mnemonic} a0, a1, a2");
                Word(RegisterForm("sgt" == mnemonic ? "slt" : "sltu", Register(operands[0]), Register(operands[2]), Register(operands[1])));
                break;
            case "zext.b":
                TwoRegisters();
                Word(ImmediateForm("andi", Register(operands[0]), Register(operands[1]), 0xFF));
                break;
            case "zext.h":
            case "sext.b":
            case "sext.h":
            {
                TwoRegisters();
                int destination = Register(operands[0]), amount = mnemonic.EndsWith('b') ? 24 : 16;
                Word(ImmediateForm("slli", destination, Register(operands[1]), amount));
                Word(ImmediateForm("zext.h" == mnemonic ? "srli" : "srai", destination, destination, amount));
                break;
            }
            case "j":
                Require(operands, mnemonic, 1, "j label");
                Jump(links: false, operands[0]);
                break;
            case "jal":
                if (1 == operands.Count)
                {
                    Jump(links: true, operands[0]);
                    break;
                }
                Require(operands, mnemonic, 2, "jal label, or jal ra, label");
                {
                    int link = Register(operands[0]);
                    FarJump(link, Reach(operands[1], _ => 4).Distance, operands[1]);
                }
                break;
            case "jr":
                Require(operands, mnemonic, 2 == operands.Count ? 2 : 1, "jr a0");
                JumpToRegister(0, operands[0], operands.ElementAtOrDefault(1), mnemonic);
                break;
            case "jalr":
                switch (operands.Count)
                {
                    case 1:
                        JumpToRegister(1, operands[0], null, mnemonic);
                        break;
                    case 2 when null == RegisterNumber(operands[1]) && null == Indirect(operands[1]):
                        JumpToRegister(1, operands[0], operands[1], mnemonic);
                        break;
                    case 2:
                        JumpToRegister(Register(operands[0]), operands[1], null == Indirect(operands[1]) ? "0" : null, mnemonic);
                        break;
                    default:
                        Require(operands, mnemonic, 3, "jalr a0, or jalr ra, 0(a0)");
                        JumpToRegister(Register(operands[0]), operands[1], operands[2], mnemonic);
                        break;
                }
                break;
            case "ret":
                Require(operands, mnemonic, 0, mnemonic);
                Word(0x0000_8067);
                break;
            case "call":
            case "tail":
            {
                bool hasLink = "call" == mnemonic && 2 == operands.Count;
                Require(operands, mnemonic, hasLink ? 2 : 1, $"{mnemonic} label");
                int scratch = "tail" == mnemonic || hasLink ? 6 : 1, link = "tail" == mnemonic ? 0 : hasLink ? Register(operands[0]) : 1;
                Address(scratch, operands[^1], low => RiscVEncoder.Immediate(0x67, link, scratch, low));
                break;
            }
            case "jump":
            {
                Require(operands, mnemonic, 2, "jump label, t0");
                int scratch = Register(operands[1]);
                Address(scratch, operands[0], low => RiscVEncoder.Immediate(0x67, 0, scratch, low));
                break;
            }
            case "scall":
            case "sbreak":
                Instruction("e" + mnemonic[1..], string.Join(",", operands));
                break;
            case "fence.tso":
                Require(operands, mnemonic, 0, mnemonic);
                Word(0x8330_000F);
                break;
            case "fence":
                Require(operands, mnemonic, 0 == operands.Count ? 0 : 2, "fence, or fence rw, rw");
                Word(0x0F | (uint)(0 == operands.Count ? 0xFF : FenceSet(operands[0]) << 4 | FenceSet(operands[1])) << 20);
                break;
            case "csrr":
                Require(operands, mnemonic, 2, "csrr a0, mcause");
                Word(ImmediateForm("csrrs", Register(operands[0]), 0, Csr(operands[1])));
                break;
            case "csrw":
            case "csrs":
            case "csrc":
                Require(operands, mnemonic, 2, $"{mnemonic} mstatus, a0");
                {
                    bool constant = null == RegisterNumber(operands[1]);
                    Word(ImmediateForm("csrr" + mnemonic[3] + (constant ? "i" : ""), 0,
                        constant ? CsrConstant(operands[1]) : Register(operands[1]), Csr(operands[0])));
                }
                break;
            case "csrwi":
            case "csrsi":
            case "csrci":
                Require(operands, mnemonic, 2, $"{mnemonic} mstatus, 8");
                Word(ImmediateForm("csrr" + mnemonic[3] + "i", 0, CsrConstant(operands[1]), Csr(operands[0])));
                break;
            case "unimp":
                Require(operands, mnemonic, 0, mnemonic);
                Emit(compresses ? 0 : 0xC000_1073, compresses ? 2 : 4);
                break;
            case var _ when Counters.TryGetValue(mnemonic, out string? counter):
                Require(operands, mnemonic, 1, $"{mnemonic} a0");
                Word(ImmediateForm("csrrs", Register(operands[0]), 0, Csr(counter)));
                break;
            default:
                throw new AssemblerException(IsOfAnotherCore(mnemonic)
                    ? $"the ESP32-C3's core (RV32IMC) does not have the instruction {mnemonic}" : $"unknown instruction \"{mnemonic}\"");
        }
    }

    private static int FenceSet(string operand)
    {
        int set = 0;
        foreach (char c in operand)
        {
            int bit = "wroi".IndexOf(c);
            set |= 0 <= bit ? 1 << bit : throw new AssemblerException($"fence takes sets of the letters i, o, r, and w, not \"{operand}\"");
        }
        return set;
    }

    /// <summary>LI: ADDI from zero, or LUI and, if the lower bits need it, ADDI.</summary>
    private void LoadConstant(int destination, long value)
    {
        if (int.MinValue > value || uint.MaxValue < value)
        {
            throw new AssemblerException($"{value} does not fit in a 32-bit register");
        }
        bool small = -2048 <= value && 2047 >= value;
        int number = (int)(uint)value;
        if (-2048 <= number && 2047 >= number)
        {
            Word(RiscVEncoder.Immediate(0x13, destination, 0, number), small);
            return;
        }
        Word(0x37 | (uint)destination << 7 | (uint)Upper(number) << 12);
        if (0 != Lower(number))
        {
            Word(RiscVEncoder.Immediate(0x13, destination, destination, Lower(number)));
        }
    }

    /// <summary>An instruction written by its 16-bit name: the 32-bit instruction it stands for, which must have the
    /// 16-bit form.</summary>
    private void Compressed(string mnemonic, List<string> operands)
    {
        if (!compresses)
        {
            throw new AssemblerException($"{mnemonic} is a 16-bit instruction, and .option norvc turned those off");
        }
        long before = Location;
        string first = 0 < operands.Count ? operands[0] : "";
        string name = mnemonic[2..];
        bool isOnStack = name is "lwsp" or "swsp";
        if ((isOnStack || name is "lw" or "sw") && 2 == operands.Count && Indirect(operands[1]) is var (_, address) && isOnStack != (StackPointer == address))
        {
            throw new AssemblerException($"{mnemonic} takes an address {(isOnStack ? "only" : "that is not")} from sp: write {name[..2]} without c.");
        }
        switch (name)
        {
            case "lwsp" or "swsp":
                Instruction(name[..2], string.Join(",", operands));
                break;
            case "addi" or "slli" or "srli" or "srai" or "andi" or "add" or "sub" or "and" or "or" or "xor":
                Require(operands, mnemonic, 2, $"{mnemonic} a0, {(name.EndsWith('i') ? "5" : "a1")}");
                if (!name.EndsWith('i')) Register(operands[1]);
                Instruction(name, $"{first},{first},{operands[1]}");
                break;
            case "addi16sp":
                Require(operands, mnemonic, 2, "c.addi16sp sp, -32");
                RequireStackPointer(mnemonic, operands[0]);
                Instruction("addi", $"sp,sp,{operands[1]}");
                break;
            case "addi4spn":
                Require(operands, mnemonic, 3, "c.addi4spn a0, sp, 8");
                RequireStackPointer(mnemonic, operands[1]);
                if (StackPointer == Register(operands[0]))
                {
                    throw new AssemblerException("c.addi4spn does not change sp: write addi without c.");
                }
                Instruction("addi", string.Join(",", operands));
                break;
            case "nop" or "li" or "lui" or "mv" or "lw" or "sw" or "beqz" or "bnez" or "j" or "jal" or "jr" or "jalr" or "ebreak" or "unimp":
                Instruction(name, string.Join(",", operands));
                break;
            default:
                throw new AssemblerException($"the ESP32-C3's core does not have the 16-bit instruction {mnemonic}");
        }
        if (2 != Location - before)
        {
            throw new AssemblerException($"{mnemonic} cannot have these operands in 16 bits: write {name} without c.");
        }
    }

    private const int StackPointer = 2;

    private static void RequireStackPointer(string mnemonic, string operand)
    {
        if (StackPointer != Register(operand))
        {
            throw new AssemblerException($"{mnemonic} adds to sp, not to {operand}: write addi without c.");
        }
    }
}
