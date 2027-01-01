// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv6-M Architecture Reference Manual (DDI 0419), chapters A5 and A6 (the encodings).

using System.Globalization;
using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// Assembles Thumb assembly for the RP2040's Cortex-M0+ in GNU as's unified syntax, the syntax of the pico-sdk's assembly files,
/// in one source file. The bytes are those arm-none-eabi-as and ld give with -mcpu=cortex-m0plus: LDR with "=value" loads the
/// value from a literal pool, which .ltorg or the end of the program places, and a function's address in data has bit 0 set.
/// </summary>
public sealed class ArmAssembler : GnuAssembler
{
    internal static readonly GnuLanguage Language = new(Rp2040Names.Headers, "the pico-sdk's",
        [("__ASSEMBLER__", "1"), ("__arm__", "1"), ("__thumb__", "1"), ("__ARM_ARCH", "6"), ("__ARM_ARCH_6M__", "1"), ("PICO_RP2040", "1")], '@', ["main"]);

    private const int Sp = 13, Lr = 14, Pc = 15;

    /// <summary>The values that the next literal pool holds: the label, or the instruction's own text while the label is not known,
    /// with the value, and the line that first asks for it.</summary>
    private readonly List<(string? Label, long Value, string Expression, int Line)> pool = [];

    /// <summary>For each instruction (by its statement) that waits for the next pool, the index in it.</summary>
    private readonly List<(int Statement, int Index)> loads = [];

    /// <summary>Where each instruction's value is, from the last pool that was placed for it.</summary>
    private readonly Dictionary<int, long> literalOf = [];

    /// <summary>The labels that are Thumb functions, whose addresses in data have bit 0 set.</summary>
    private readonly HashSet<string> functions = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> registerAliases = new(StringComparer.OrdinalIgnoreCase);
    private bool functionFollows, unified;

    private ArmAssembler(GnuMemoryLayout layout, Func<string, byte[]?>? readFile) : base(layout, Language, readFile)
    {
    }

    public static GnuAssemblyResult Assemble(string source, GnuMemoryLayout layout, Func<string, byte[]?>? readFile = null) =>
        new ArmAssembler(layout, readFile).Run(source);

    /// <summary>The names of the exceptions' and interrupts' routines, as the pico-sdk has them, by their places in the vector
    /// table.</summary>
    internal static IReadOnlyDictionary<int, string> HandlerNames { get; } = new Dictionary<int, string>
    {
        [2] = "isr_nmi", [3] = "isr_hardfault", [11] = "isr_svcall", [14] = "isr_pendsv", [15] = "isr_systick",
    }.Concat(Enumerable.Range(0, 32).Select(n => KeyValuePair.Create(16 + n, $"isr_irq{n}"))).ToDictionary();

    // ------------------------------------------------------------------ what GnuAssembler asks

    protected override void BeginPass()
    {
        pool.Clear();
        loads.Clear();
        registerAliases.Clear();
        functionFollows = unified = false;
    }

    protected override void EndPass() => InSection(GnuSection.Text, PlacePool);

    protected override bool IsRegisterName(string name) => null != RegisterNumber(name);

    protected override void LabelDefined(string name)
    {
        if (functionFollows)
        {
            functions.Add(name);
            functionFollows = false;
        }
    }

    protected override long Marked(string label, long address) => functions.Contains(label) ? address | 1 : address;

    protected override string DefaultAlignment => "2";

    protected override void FillCode(long count)
    {
        for (; 0 < count; count -= 2)
        {
            Emit(0x46C0, 2);
        }
    }

    protected override IEnumerable<AssemblerMessage> Warnings()
    {
        foreach (string name in HandlerNames.Values.Append("main"))
        {
            if (LineOfLabel(name) is not int line || !IsCodeLabel(name)) continue;
            if (!functions.Contains(name))
            {
                yield return new AssemblerMessage(line, true, $"put .thumb_func before {name}: without it, its address in the chip's {("main" == name ? "start-up code" : "vector table")} is not a Thumb function's, and the chip faults there");
            }
            else if ("main" != name && !IsGlobal(name))
            {
                yield return new AssemblerMessage(line, true, $"{name} is not .global, so the pico-sdk's vector table does not get it: add .global {name}");
            }
        }
    }

    protected override bool IsOfAnotherProcessor(string directive) => directive is ".dword" or ".half" or ".attribute";

    protected override bool ProcessorDirective(string directive, List<string> args, string operands)
    {
        switch (directive)
        {
            case ".syntax":
                if ("unified" != operands.Trim())
                {
                    throw new AssemblerException("only .syntax unified is supported");
                }
                unified = true;
                break;
            case ".thumb_func":
                functionFollows = true;
                break;
            case ".type":
                if (2 != args.Count || 0 == args[1].Length)
                {
                    throw new AssemblerException($".type needs a type, after % because @ starts a comment: .type {args.FirstOrDefault("main")}, %function");
                }
                if (args[1].TrimStart('%', '#', '@') is "function" or "STT_FUNC")
                {
                    functions.Add(args[0]);
                }
                break;
            case ".thumb_set":
                if (2 != args.Count)
                {
                    throw new AssemblerException(".thumb_set takes a name and a function: .thumb_set name, function");
                }
                DefineSymbol(args[0], args[1], redefine: true);
                break;
            case ".unreq":
                if (!registerAliases.Remove(operands.Trim()))
                {
                    throw new AssemblerException($"\"{operands}\" is not a name from .req");
                }
                break;
            case ".ltorg":
            case ".pool":
                PlacePool();
                break;
            case ".inst":
            case ".inst.n":
            case ".inst.w":
                foreach (string arg in args)
                {
                    long value = Constant(arg);
                    bool wide = ".inst.w" == directive || (".inst" == directive && 0xE800 <= value);
                    if (wide)
                    {
                        Wide((uint)value);
                    }
                    else
                    {
                        Emit(value, 2);
                    }
                }
                break;
            case ".even":
                Fill(Location & 1, 0, directive);
                break;
            case ".code":
            case ".arm":
                if ("16" != operands.Trim())
                {
                    throw new AssemblerException("the Cortex-M0+ has only Thumb instructions, not 32-bit Arm ones");
                }
                break;
            case ".thumb":
            case ".cpu":
            case ".arch":
            case ".fpu":
            case ".eabi_attribute":
            case ".fnstart":
            case ".fnend":
            case ".cantunwind":
            case ".save":
            case ".pad":
            case ".setfp":
            case ".handlerdata":
            case ".personality":
            case ".force_thumb":
                break;
            default:
                return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ the literal pool

    private void PlacePool()
    {
        if (0 == pool.Count)
        {
            return;
        }
        Here.Alignment = Math.Max(Here.Alignment, 4);
        if (0 != (Location & 3))
        {
            Fill(Aligned(Location, 4) - Location, 0, ".ltorg");
        }
        long start = Location;
        foreach (var (statement, index) in loads)
        {
            literalOf[statement] = start + 4 * index;
        }
        foreach (var (_, value, expression, _) in pool)
        {
            EmitLiteral(value, 4, expression);
        }
        pool.Clear();
        loads.Clear();
    }

    private void LoadLiteral(int destination, string expression)
    {
        string? label;
        long value;
        try
        {
            (value, _, _, label) = Evaluate(expression);
        }
        catch (AssemblerException) when (!Last)
        {
            (value, label) = (0, expression); // a label further down, which the next pass knows
        }
        if (int.MinValue > value || uint.MaxValue < value)
        {
            throw new AssemblerException($"{value} does not fit in a 32-bit register");
        }
        value = MarkedValue(label, value);
        int index = pool.FindIndex(entry => entry.Value == value && entry.Label == label);
        if (0 > index)
        {
            index = pool.Count;
            pool.Add((label, value, expression, Line));
        }
        loads.Add((StatementIndex, index));
        long distance = literalOf.GetValueOrDefault(StatementIndex, Location + 4) - Aligned(Location + 1, 4);
        if (Last && 1020 < distance)
        {
            throw new AssemblerException($"the literal pool with {expression} is {distance} bytes away, beyond the 1020 that LDR reaches: put .ltorg nearer, where the program does not run into it (after b or bx lr)");
        }
        Emit(0x4800 | destination << 8 | (int)(distance >> 2 & 0xFF), 2);
    }

    // ------------------------------------------------------------------ operands

    private static readonly Dictionary<string, int> RegisterNumbers = Enumerable.Range(0, 13).Select(n => (Name: $"r{n}", Number: n))
        .Concat(Enumerable.Range(1, 4).Select(n => (Name: $"a{n}", Number: n - 1))).Concat(Enumerable.Range(1, 8).Select(n => (Name: $"v{n}", Number: n + 3)))
        .Concat([("r13", Sp), ("r14", Lr), ("r15", Pc), ("sb", 9), ("sl", 10), ("fp", 11), ("ip", 12), ("sp", Sp), ("lr", Lr), ("pc", Pc)])
        .ToDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>The special registers of MRS and MSR.</summary>
    internal static readonly IReadOnlyDictionary<string, int> SpecialRegisters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["apsr"] = 0, ["apsr_nzcvq"] = 0, ["iapsr"] = 1, ["eapsr"] = 2, ["xpsr"] = 3, ["ipsr"] = 5, ["epsr"] = 6, ["iepsr"] = 7,
        ["msp"] = 8, ["psp"] = 9, ["primask"] = 16, ["control"] = 20,
    };

    /// <summary>Whether a word names a register, or one of the special registers.</summary>
    internal static bool IsRegisterOrSpecial(string name) => RegisterNumbers.ContainsKey(name) || SpecialRegisters.ContainsKey(name);

    private int? RegisterNumber(string name) => RegisterNumbers.TryGetValue(name, out int number) || registerAliases.TryGetValue(name, out number) ? number : null;

    private int Register(string operand)
    {
        if (RegisterNumber(operand) is int number)
        {
            return number;
        }
        if (operand.StartsWith('#') || (0 < operand.Length && char.IsAsciiDigit(operand[0])))
        {
            throw new AssemblerException($"\"{operand}\" is a number, where a register goes: movs or ldr with = puts a number in a register");
        }
        throw new AssemblerException(0 == operand.Length ? "a register is missing" : $"\"{operand}\" is not a register: the registers are r0 to r12, sp, lr, and pc");
    }

    /// <summary>One of r0 to r7, the registers that most instructions take.</summary>
    private int Low(string operand, string mnemonic)
    {
        int number = Register(operand);
        return 8 > number ? number : throw new AssemblerException($"{mnemonic} takes only r0 to r7 here, not {operand}: move it with mov first");
    }

    private bool IsRegister(string operand) => null != RegisterNumber(operand);

    /// <summary>A constant after '#', which can be left out before a number.</summary>
    private long Immediate(string operand)
    {
        bool marked = operand.StartsWith('#');
        string expression = marked ? operand[1..].Trim() : operand;
        if (!marked && 0 < expression.Length && ExpressionEvaluator.IsSymbolStart(expression[0]))
        {
            throw new AssemblerException($"put # before the constant: #{expression}");
        }
        return Constant(expression, ": use ldr with =, such as ldr r0, =name");
    }

    private static int InRange(string mnemonic, long value, long least, long most, long unit = 1, string hint = "")
    {
        if (least > value || most < value)
        {
            throw new AssemblerException($"{mnemonic}'s constant {value} is out of range ({least} to {most}){hint}");
        }
        return 0 == value % unit ? (int)value : throw new AssemblerException($"{mnemonic}'s constant {value} is not a multiple of {unit}");
    }

    private static void Require(List<string> operands, string mnemonic, int count, string usage)
    {
        if (count != operands.Count)
        {
            throw new AssemblerException($"{mnemonic} takes {(0 == count ? "no operands" : 1 == count ? "one operand" : $"{count} operands")}, not {operands.Count}: {usage}");
        }
    }

    /// <summary>The registers in {r0, r2-r4, lr}, a bit each.</summary>
    private int RegisterList(string operand, string mnemonic)
    {
        if (2 > operand.Length || '{' != operand[0] || '}' != operand[^1])
        {
            throw new AssemblerException($"{mnemonic} takes a list of registers in braces: {{r0, r1}}, or {{r0-r3}}");
        }
        int list = 0;
        foreach (string item in operand[1..^1].Split(',', StringSplitOptions.TrimEntries))
        {
            string[] ends = item.Split('-', StringSplitOptions.TrimEntries);
            int first = Register(ends[0]), last = 2 == ends.Length ? Register(ends[1]) : first;
            if (2 < ends.Length || first > last)
            {
                throw new AssemblerException($"\"{item}\" is not a range of registers, such as r4-r7");
            }
            for (int register = first; last >= register; ++register)
            {
                list |= 1 << register;
            }
        }
        return list;
    }

    // ------------------------------------------------------------------ instructions

    /// <summary>The conditions of a branch, by their numbers.</summary>
    private static readonly Dictionary<string, int> Conditions = new()
    {
        ["eq"] = 0, ["ne"] = 1, ["cs"] = 2, ["hs"] = 2, ["cc"] = 3, ["lo"] = 3, ["mi"] = 4, ["pl"] = 5, ["vs"] = 6, ["vc"] = 7,
        ["hi"] = 8, ["ls"] = 9, ["ge"] = 10, ["lt"] = 11, ["gt"] = 12, ["le"] = 13,
    };

    /// <summary>The instructions of two low registers, the first of which is also a source; for those that give the same with their
    /// sources exchanged, the first can be written as the third operand.</summary>
    private static readonly Dictionary<string, (int Bits, bool Commutes)> TwoRegisters = new()
    {
        ["ands"] = (0x4000, true), ["eors"] = (0x4040, true), ["adcs"] = (0x4140, true), ["sbcs"] = (0x4180, false), ["orrs"] = (0x4300, true),
        ["muls"] = (0x4340, true), ["bics"] = (0x4380, false), ["rors"] = (0x41C0, false),
    };

    /// <summary>The instructions of a low destination and a low source.</summary>
    private static readonly Dictionary<string, int> DestinationAndSource = new()
    {
        ["tst"] = 0x4200, ["cmn"] = 0x42C0, ["mvns"] = 0x43C0, ["negs"] = 0x4240, ["sxth"] = 0xB200, ["sxtb"] = 0xB240, ["uxth"] = 0xB280, ["uxtb"] = 0xB2C0,
        ["rev"] = 0xBA00, ["rev16"] = 0xBA40, ["revsh"] = 0xBAC0,
    };

    /// <summary>The shifts: by a constant, by a register, and the most the constant can be.</summary>
    private static readonly Dictionary<string, (int Constant, int Register, int Most)> Shifts = new()
    {
        ["lsls"] = (0x0000, 0x4080, 31), ["lsrs"] = (0x0800, 0x40C0, 32), ["asrs"] = (0x1000, 0x4100, 32),
    };

    /// <summary>The loads and stores: with a constant offset (0 for those that have none), with a register, and the size.</summary>
    private static readonly Dictionary<string, (int Constant, int Register, int Size)> Memory = new()
    {
        ["str"] = (0x6000, 0x5000, 4), ["ldr"] = (0x6800, 0x5800, 4), ["strb"] = (0x7000, 0x5400, 1), ["ldrb"] = (0x7800, 0x5C00, 1),
        ["strh"] = (0x8000, 0x5200, 2), ["ldrh"] = (0x8800, 0x5A00, 2), ["ldrsb"] = (0, 0x5600, 1), ["ldrsh"] = (0, 0x5E00, 2),
    };

    /// <summary>The instructions without operands.</summary>
    private static readonly Dictionary<string, int> WithoutOperands = new()
    {
        ["nop"] = 0x46C0, ["yield"] = 0xBF10, ["wfe"] = 0xBF20, ["wfi"] = 0xBF30, ["sev"] = 0xBF40,
    };

    /// <summary>What another Cortex-M has and this one does not.</summary>
    private static readonly HashSet<string> OfAnotherCore =
        ["udiv", "sdiv", "cbz", "cbnz", "movw", "movt", "ldrd", "strd", "ldrex", "strex", "clrex", "ubfx", "sbfx", "bfi", "bfc", "clz", "rbit", "mla", "mls", "smull",
        "umull", "umlal", "smlal", "teq", "orn", "orns", "tbb", "tbh", "rrx", "ssat", "usat", "stmdb", "stmfd", "ldmdb", "ldmea", "pld"];

    protected override void Instruction(string mnemonic, string operandText)
    {
        if (operandText.StartsWith(".req", StringComparison.OrdinalIgnoreCase))
        {
            registerAliases[mnemonic] = Register(operandText[4..].Trim());
            return;
        }
        if (GnuSection.Text != Current)
        {
            throw new AssemblerException("an instruction belongs in .text: put .text before the program's code");
        }
        if (0 != (Location & 1))
        {
            throw new AssemblerException($"instruction at odd address 0x{Location:X}: put .balign 2 before it");
        }
        if (!unified)
        {
            Warn("put .syntax unified before the first instruction: without it, the GNU assembler reads an older syntax, in which adds is not an instruction");
            unified = true;
        }
        string name = mnemonic.EndsWith(".n", StringComparison.Ordinal) ? mnemonic[..^2] : mnemonic;
        if (name is "cmps" or "cmns" or "tsts")
        {
            Warn($"{name[..^1]} always sets the flags, and is written without the s");
            name = name[..^1];
        }
        Encode(name switch { "ldsb" => "ldrsb", "ldsh" => "ldrsh", _ => name }, AssemblyText.SplitOperands(operandText));
    }

    private void Encode(string name, List<string> operands)
    {
        if (WithoutOperands.TryGetValue(name, out int fixedBits))
        {
            Require(operands, name, 0, name);
            Emit(fixedBits, 2);
        }
        else if (TwoRegisters.TryGetValue(name, out var two))
        {
            EncodeTwoRegisters(name, two.Bits, two.Commutes, operands);
        }
        else if (DestinationAndSource.TryGetValue(name, out int bits))
        {
            Require(operands, name, 2, $"{name} r0, r1");
            Emit(bits | Low(operands[1], name) << 3 | Low(operands[0], name), 2);
        }
        else if (Shifts.TryGetValue(name, out var shift))
        {
            Shift(name, shift, operands);
        }
        else if (Memory.TryGetValue(name, out var memory))
        {
            LoadOrStore(name, memory, operands);
        }
        else if (name.StartsWith('b') && 3 == name.Length && Conditions.TryGetValue(name[1..], out int condition))
        {
            Require(operands, name, 1, $"{name} label");
            Emit(0xD000 | condition << 8 | (Distance(name, operands[0], 8, "branch the opposite way around a b") >> 1 & 0xFF), 2);
        }
        else
        {
            EncodeOther(name, operands);
        }
    }

    private void EncodeOther(string name, List<string> operands)
    {
        switch (name)
        {
            case "movs" when 3 == operands.Count && AssemblyText.SplitWord(operands[2]) is var (shift, amount) && shift is "lsl" or "lsr" or "asr" or "ror":
                Encode(shift + "s", [operands[0], operands[1], amount]);
                break;
            case "movs":
                Require(operands, name, 2, "movs r0, #5");
                if (IsRegister(operands[1]))
                {
                    Emit(Low(operands[1], name) << 3 | Low(operands[0], name), 2);
                }
                else
                {
                    Emit(0x2000 | Low(operands[0], name) << 8 | InRange(name, Immediate(operands[1]), 0, 255, hint: ": use ldr with =, such as ldr r0, =1000"), 2);
                }
                break;
            case "mov":
            case "cpy":
                Require(operands, name, 2, "mov r0, r8");
                if (!IsRegister(operands[1]))
                {
                    throw new AssemblerException("the Cortex-M0+ loads a constant only with movs, which changes the flags N and Z: movs r0, #5");
                }
                HighRegisters(0x4600, operands[0], operands[1]);
                break;
            case "adds":
            case "subs":
                AddOrSubtract(name, "subs" == name, operands);
                break;
            case "add":
                Add(operands);
                break;
            case "sub":
                if (operands.Count is < 2 or > 3 || Sp != Register(operands[0]) || (3 == operands.Count && Sp != Register(operands[1])))
                {
                    throw new AssemblerException("sub is only for sp (sub sp, #8): write subs, which changes the flags");
                }
                AdjustStack(name, subtracts: true, Immediate(operands[^1]));
                break;
            case "cmp":
                Require(operands, name, 2, "cmp r0, #5, or cmp r0, r1");
                if (!IsRegister(operands[1]))
                {
                    Emit(0x2800 | Low(operands[0], name) << 8 | InRange(name, Immediate(operands[1]), 0, 255, hint: ": put it in a register with ldr r1, =1000"), 2);
                }
                else if (8 > Register(operands[0]) && 8 > Register(operands[1]))
                {
                    Emit(0x4280 | Register(operands[1]) << 3 | Register(operands[0]), 2);
                }
                else
                {
                    HighRegisters(0x4500, operands[0], operands[1]);
                }
                break;
            case "rsbs":
                if (operands.Count is < 2 or > 3 || 0 != Immediate(operands[^1]))
                {
                    throw new AssemblerException("rsbs subtracts only from 0: rsbs r0, r1, #0");
                }
                Emit(0x4240 | Low(operands[^2], name) << 3 | Low(operands[0], name), 2);
                break;
            case "adr":
            {
                Require(operands, name, 2, "adr r0, label");
                int destination = Low(operands[0], name);
                Emit(0xA000 | destination << 8 | PcOffset(name, operands[1]) >> 2, 2);
                break;
            }
            case "push":
            case "pop":
            {
                Require(operands, name, 1, $"{name} {{r4, {("push" == name ? "lr" : "pc")}}}");
                int list = RegisterList(operands[0], name), extra = 1 << ("push" == name ? Lr : Pc);
                if (0 != (list & ~(0xFF | extra)))
                {
                    throw new AssemblerException($"{name} takes r0 to r7 and {("push" == name ? "lr" : "pc")}; move another register to one of them with mov");
                }
                Emit(("push" == name ? 0xB400 : 0xBC00) | (0 != (list & extra) ? 0x100 : 0) | (list & 0xFF), 2);
                break;
            }
            case "ldm":
            case "ldmia":
            case "ldmfd":
            case "stm":
            case "stmia":
            case "stmea":
                LoadOrStoreSeveral(name, operands);
                break;
            case "b":
            case "bal":
                Require(operands, name, 1, "b label");
                Emit(0xE000 | (Distance(name, operands[0], 11, "use bl, or bx with the address in a register") >> 1 & 0x7FF), 2);
                break;
            case "bl":
            {
                Require(operands, name, 1, "bl label");
                int distance = Distance(name, operands[0], 24, "put the address in a register, and use blx");
                uint sign = (uint)(distance >> 24 & 1), upper = (uint)(distance >> 12 & 0x3FF), lower = (uint)(distance >> 1 & 0x7FF);
                uint first = ~((uint)(distance >> 23 & 1) ^ sign) & 1, second = ~((uint)(distance >> 22 & 1) ^ sign) & 1;
                Wide(0xF000_D000 | sign << 26 | upper << 16 | first << 13 | second << 11 | lower);
                break;
            }
            case "bx":
            case "blx":
            {
                Require(operands, name, 1, "bx" == name ? "bx lr" : "blx r3");
                if (!IsRegister(operands[0]))
                {
                    throw new AssemblerException($"{name} takes a register with the address: bl calls a label");
                }
                int target = Register(operands[0]);
                if ("blx" == name && Pc == target)
                {
                    throw new AssemblerException("blx does not take pc");
                }
                Emit(("bx" == name ? 0x4700 : 0x4780) | target << 3, 2);
                break;
            }
            case "svc":
            case "swi":
            case "bkpt":
            case "udf":
            {
                if (name is "svc" or "swi" || 0 < operands.Count)
                {
                    Require(operands, name, 1, $"{name} #0");
                }
                int number = 0 == operands.Count ? 0 : InRange(name, Immediate(operands[0]), 0, 255);
                Emit((name switch { "bkpt" => 0xBE00, "udf" => 0xDE00, _ => 0xDF00 }) | number, 2);
                break;
            }
            case "cpsid":
            case "cpsie":
                if (1 != operands.Count || "i" != operands[0].ToLowerInvariant())
                {
                    throw new AssemblerException($"{name} takes i, for PRIMASK: {name} i");
                }
                Emit("cpsid" == name ? 0xB672 : 0xB662, 2);
                break;
            case "dmb":
            case "dsb":
            case "isb":
            {
                string option = 0 < operands.Count ? operands[0].ToLowerInvariant() : "sy";
                int accesses = option.StartsWith('#') ? InRange(name, Immediate(option), 0, 15) : Array.IndexOf(Barriers, option);
                if (1 < operands.Count || 0 > accesses || ("isb" == name && option is not "sy" && !option.StartsWith('#')))
                {
                    throw new AssemblerException($"{name} takes nothing, or sy");
                }
                Wide(name switch { "dsb" => 0xF3BF_8F40u, "dmb" => 0xF3BF_8F50, _ => 0xF3BF_8F60 } | (uint)accesses);
                break;
            }
            case "mrs":
                Require(operands, name, 2, "mrs r0, primask");
                Wide(0xF3EF_8000 | (uint)General(operands[0], name) << 8 | (uint)Special(operands[1]));
                break;
            case "msr":
                Require(operands, name, 2, "msr primask, r0");
                Wide(0xF380_8800 | (uint)General(operands[1], name) << 16 | (uint)Special(operands[0]));
                break;
            default:
                throw new AssemblerException(Unknown(name));
        }
    }

    /// <summary>The accesses that DMB and DSB can be limited to, by their numbers. The Cortex-M0+ orders all of them in any case.</summary>
    internal static readonly string[] Barriers = ["#0", "#1", "oshst", "osh", "#4", "#5", "nshst", "nsh", "#8", "#9", "ishst", "ish", "#12", "#13", "st", "sy"];

    private static string Unknown(string name)
    {
        if (TwoRegisters.ContainsKey(name + "s") || Shifts.ContainsKey(name + "s") || name is "mvn" or "neg" or "rsb")
        {
            return $"the Cortex-M0+ has {name} only in the form that changes the flags: write {name}s";
        }
        if (name.EndsWith(".w", StringComparison.Ordinal))
        {
            return $"the Cortex-M0+ does not have the 32-bit form {name}";
        }
        bool conditional = 3 < name.Length && Conditions.ContainsKey(name[^2..]) && ArmInstructionHelp.KeyOf(name[..^2]) is not null;
        return conditional ? $"on the Cortex-M0+ only a branch can have a condition: {name[..^2]} cannot be {name}"
            : OfAnotherCore.Contains(name) || IsConditionBlock(name) ? $"the RP2040's Cortex-M0+ does not have the instruction {name}" : $"unknown instruction \"{name}\"";
    }

    private static bool IsConditionBlock(string name) => name.StartsWith("it", StringComparison.Ordinal) && 5 >= name.Length && name[2..].All(c => c is 't' or 'e');

    /// <summary>A 32-bit instruction, its first halfword in the upper half.</summary>
    private void Wide(uint instruction)
    {
        Emit(instruction >> 16, 2);
        Emit(instruction & 0xFFFF, 2);
    }

    private void EncodeTwoRegisters(string name, int bits, bool commutes, List<string> operands)
    {
        if (operands.Count is < 2 or > 3)
        {
            Require(operands, name, 2, $"{name} r0, r1");
        }
        if (!IsRegister(operands[^1]))
        {
            Immediate(operands[^1]);
            throw new AssemblerException($"{name} takes no constant: put it in a register first, with movs or ldr with =");
        }
        int destination = Low(operands[0], name), source = Low(operands[^1], name);
        if (3 == operands.Count && destination != Low(operands[1], name))
        {
            if (!commutes || destination != source)
            {
                throw new AssemblerException($"{name}'s destination is also its first source: {name} {operands[0]}, {operands[^1]}");
            }
            source = Low(operands[1], name);
        }
        Emit(bits | source << 3 | destination, 2);
    }

    private void Shift(string name, (int Constant, int Register, int Most) shift, List<string> operands)
    {
        if (operands.Count is < 2 or > 3)
        {
            Require(operands, name, 3, $"{name} r0, r1, #2");
        }
        int destination = Low(operands[0], name);
        if (IsRegister(operands[^1]))
        {
            if (3 == operands.Count && destination != Low(operands[1], name))
            {
                throw new AssemblerException($"{name} by a register shifts its destination: {name} {operands[0]}, {operands[2]}");
            }
            Emit(shift.Register | Low(operands[^1], name) << 3 | destination, 2);
            return;
        }
        int source = 3 == operands.Count ? Low(operands[1], name) : destination;
        int amount = InRange(name, Immediate(operands[^1]), 0, shift.Most);
        // A shift by 0 is LSLS by 0, whichever it is written as, and the other two hold 32 as 0.
        Emit((0 == amount ? 0 : shift.Constant) | (amount & 31) << 6 | source << 3 | destination, 2);
    }

    /// <summary>ADD, CMP, and MOV of any two registers.</summary>
    private void HighRegisters(int bits, string destination, string source)
    {
        int first = Register(destination);
        Emit(bits | (first & 8) << 4 | Register(source) << 3 | (first & 7), 2);
    }

    private void AddOrSubtract(string name, bool subtracts, List<string> operands)
    {
        if (operands.Count is < 2 or > 3)
        {
            Require(operands, name, 3, $"{name} r0, r1, r2, or {name} r0, #5");
        }
        if (Sp == RegisterNumber(operands[0]))
        {
            throw new AssemblerException($"{name[..^1]} without s is the one for sp: {name[..^1]} sp, #8");
        }
        int destination = Low(operands[0], name), first = 3 == operands.Count ? Low(operands[1], name) : destination;
        if (IsRegister(operands[^1]))
        {
            Emit((subtracts ? 0x1A00 : 0x1800) | Low(operands[^1], name) << 6 | first << 3 | destination, 2);
            return;
        }
        long value = Immediate(operands[^1]);
        // A negative constant makes it the other instruction.
        if (0 > value)
        {
            (subtracts, value) = (!subtracts, -value);
        }
        if (destination == first)
        {
            Emit((subtracts ? 0x3800 : 0x3000) | destination << 8 | InRange(name, value, 0, 255, hint: ": put it in a register with ldr r1, =1000"), 2);
            return;
        }
        Emit((subtracts ? 0x1E00 : 0x1C00) | InRange(name, value, 0, 7, hint: " with two registers: put it in a register first") << 6 | first << 3 | destination, 2);
    }

    private void Add(List<string> operands)
    {
        const string Name = "add";
        if (operands.Count is < 2 or > 3)
        {
            Require(operands, Name, 2, "add r0, r8, or add sp, #8");
        }
        int destination = Register(operands[0]);
        if (IsRegister(operands[^1]))
        {
            string source = operands[^1];
            if (3 == operands.Count && destination != Register(operands[1]))
            {
                if (destination != Register(source))
                {
                    throw new AssemblerException($"add's destination is also a source; adds r0, r1, r2 takes three of r0 to r7");
                }
                source = operands[1];
            }
            HighRegisters(0x4400, operands[0], source);
            return;
        }
        int first = 3 == operands.Count ? Register(operands[1]) : destination;
        if (first is not (Sp or Pc) || (Sp == destination && Sp != first))
        {
            throw new AssemblerException("the Cortex-M0+ adds a constant without changing the flags only to sp and pc: write adds");
        }
        long value = Immediate(operands[^1]);
        if (Sp == destination)
        {
            AdjustStack(Name, subtracts: false, value);
            return;
        }
        Emit((Sp == first ? 0xA800 : 0xA000) | Low(operands[0], Name) << 8 | InRange(Name, value, 0, 1020, 4) >> 2, 2);
    }

    private void AdjustStack(string name, bool subtracts, long amount)
    {
        Emit((subtracts != 0 > amount ? 0xB080 : 0xB000) | InRange(name, Math.Abs(amount), 0, 508, 4) >> 2, 2);
    }

    private void LoadOrStore(string name, (int Constant, int Register, int Size) form, List<string> operands)
    {
        Require(operands, name, 2, $"{name} r0, [r1, {(0 == form.Constant ? "r2" : "#4")}]");
        int register = Low(operands[0], name);
        string place = operands[1];
        if (place.StartsWith('='))
        {
            if ("ldr" != name)
            {
                throw new AssemblerException($"only ldr takes =: {name} reads memory at an address in a register");
            }
            LoadLiteral(register, place[1..].Trim());
            return;
        }
        if (!place.StartsWith('['))
        {
            if ("ldr" != name)
            {
                throw new AssemblerException($"{name} takes an address in a register: ldr r1, ={place}, and then {name} {operands[0]}, [r1]");
            }
            Emit(0x4800 | register << 8 | PcOffset(name, place) >> 2, 2);
            return;
        }
        if (!place.EndsWith(']'))
        {
            throw new AssemblerException(place.EndsWith('!') ? "the Cortex-M0+ does not change the address register in a load or store: add to it with adds" : $"\"{place}\" is not complete: write it as [r1, #4]");
        }
        var parts = AssemblyText.SplitOperands(place[1..^1]);
        if (parts.Count is < 1 or > 2)
        {
            throw new AssemblerException(3 == parts.Count ? "the Cortex-M0+ does not shift an offset: shift it first with lsls" : $"\"{place}\" is not an address: write it as [r1, #4]");
        }
        int address = Register(parts[0]);
        if (2 == parts.Count && IsRegister(parts[1]))
        {
            Emit(form.Register | Low(parts[1], name) << 6 | Low(parts[0], name) << 3 | register, 2);
            return;
        }
        if (0 == form.Constant)
        {
            throw new AssemblerException($"{name} takes its offset only in a register: {name} {operands[0]}, [{parts[0]}, r2]");
        }
        long offset = 2 == parts.Count ? Immediate(parts[1]) : 0;
        if (address is Sp or Pc)
        {
            if (4 != form.Size || (Pc == address && "ldr" != name))
            {
                throw new AssemblerException($"{name} does not take {parts[0]} as its address: only ldr{(Sp == address ? " and str do" : " does")}");
            }
            Emit((Pc == address ? 0x4800 : "ldr" == name ? 0x9800 : 0x9000) | register << 8 | InRange(name, offset, 0, 1020, 4) >> 2, 2);
            return;
        }
        int scaled = InRange(name, offset, 0, 31 * form.Size, form.Size, ": put the offset in a register, as in [r1, r2]") / form.Size;
        Emit(form.Constant | scaled << 6 | Low(parts[0], name) << 3 | register, 2);
    }

    private void LoadOrStoreSeveral(string name, List<string> operands)
    {
        bool loads = name.StartsWith("ldm", StringComparison.Ordinal);
        Require(operands, name, 2, $"{name} r0!, {{r1, r2}}");
        bool writesBack = operands[0].EndsWith('!');
        int address = Low(operands[0].TrimEnd('!').Trim(), name), list = RegisterList(operands[1], name);
        if (0xFF < list)
        {
            throw new AssemblerException($"{name} takes only r0 to r7{(Sp == address ? "" : ": use push and pop for the stack")}");
        }
        bool inList = 0 != (list & 1 << address);
        if (loads && writesBack && inList)
        {
            throw new AssemblerException($"{name} cannot load the address register and change it too: leave out the !");
        }
        if (!writesBack && 0 == (list & list - 1) && !(loads && inList))
        {
            // One register is a plain load or store, which leaves the address register alone.
            Emit((loads ? 0x6800 : 0x6000) | address << 3 | System.Numerics.BitOperations.TrailingZeroCount(list), 2);
            return;
        }
        if (!writesBack && !(loads && inList))
        {
            throw new AssemblerException($"{name} changes the address register: write {operands[0]}!");
        }
        if (!loads && inList && 0 != (list & (1 << address) - 1))
        {
            Warn($"the value that {name} stores for {operands[0].TrimEnd('!')} is not known: it is not the first register of the list");
        }
        Emit((loads ? 0xC800 : 0xC000) | address << 8 | list, 2);
    }

    private int General(string operand, string mnemonic) =>
        Register(operand) is var number && 13 > number || Lr == number ? number : throw new AssemblerException($"{mnemonic} does not take {operand}");

    private static int Special(string operand) => SpecialRegisters.TryGetValue(operand, out int number) ? number
        : throw new AssemblerException($"\"{operand}\" is not a special register of the Cortex-M0+: apsr, ipsr, epsr, xpsr, msp, psp, primask, or control");

    /// <summary>The distance from an instruction's PC (4 bytes after it, on a multiple of 4) to a label.</summary>
    private int PcOffset(string name, string target)
    {
        long distance = 0;
        try
        {
            distance = Value(target) - Aligned(Location + 1, 4);
        }
        catch (AssemblerException) when (!Last)
        {
        }
        if (Last && (0 > distance || 1020 < distance || 0 != (distance & 3)))
        {
            throw new AssemblerException(0 != (distance & 3) ? $"{name} reaches only an address that is a multiple of 4: put .balign 4 before {target}"
                : $"{name} reaches only what is up to 1020 bytes after it, and {target} is {distance} bytes away: use ldr with ={target}");
        }
        return (int)(distance & 0x3FC);
    }

    /// <summary>The distance to a branch's target from its PC, which must fit in <paramref name="bits"/> bits after the
    /// sign, counted in halfwords.</summary>
    private int Distance(string name, string target, int bits, string otherwise)
    {
        if (IsRegister(target))
        {
            throw new AssemblerException($"\"{target}\" is a register, where a label goes: bx and blx take a register");
        }
        long distance = 0;
        try
        {
            distance = Value(target) - (Location + 4);
        }
        catch (AssemblerException) when (!Last)
        {
        }
        if (!Last)
        {
            return 0;
        }
        if (0 != (distance & 1))
        {
            throw new AssemblerException($"the target {target} is at an odd address");
        }
        long reach = 1L << bits;
        return -reach <= distance && reach > distance ? (int)distance
            : throw new AssemblerException(string.Create(CultureInfo.InvariantCulture, $"{target} is {distance + 4} bytes away, beyond {name}'s reach of {(reach < 1024 ? $"{reach} bytes" : $"{reach >> 10} KB")}: {otherwise}"));
    }
}
