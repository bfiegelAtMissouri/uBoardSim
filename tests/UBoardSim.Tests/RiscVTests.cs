// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;
using UBoardSim.RiscV;

namespace UBoardSim.Tests;

/// <summary>
/// The memory for the RISC-V tests: 64 KB of RAM at 0x80000000 and 4 KB of ROM at 0x20000000, which refuses writes.
/// Every other address refuses access. With <see cref="MapCode"/> set, the core fetches from the RAM directly.
/// </summary>
internal sealed class RiscVTestBus : IRiscVBus
{
    public const uint RamStart = 0x8000_0000;
    public const uint RomStart = 0x2000_0000;
    public readonly byte[] Ram = new byte[64 << 10];
    public readonly byte[] Rom = new byte[4 << 10];

    /// <summary>True to let the core fetch from the RAM directly.</summary>
    public bool MapCode { get; init; }

    /// <summary>The number of data reads and writes.</summary>
    public int Accesses { get; private set; }

    (byte[] Memory, int Offset) Locate(uint address, int size, bool write)
    {
        if ((uint)Ram.Length - size >= address - RamStart) return (Ram, (int)(address - RamStart));
        if (!write && (uint)Rom.Length - size >= address - RomStart) return (Rom, (int)(address - RomStart));
        throw new RiscVBusException(address, write);
    }

    public byte Read8(uint address)
    {
        ++Accesses;
        var (memory, offset) = Locate(address, 1, false);
        return memory[offset];
    }

    public ushort Read16(uint address)
    {
        ++Accesses;
        var (memory, offset) = Locate(address, 2, false);
        return BitConverter.ToUInt16(memory, offset);
    }

    public uint Read32(uint address)
    {
        ++Accesses;
        var (memory, offset) = Locate(address, 4, false);
        return BitConverter.ToUInt32(memory, offset);
    }

    public void Write8(uint address, byte value)
    {
        ++Accesses;
        var (memory, offset) = Locate(address, 1, true);
        memory[offset] = value;
    }

    public void Write16(uint address, ushort value)
    {
        ++Accesses;
        var (memory, offset) = Locate(address, 2, true);
        BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
    }

    public void Write32(uint address, uint value)
    {
        ++Accesses;
        var (memory, offset) = Locate(address, 4, true);
        BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
    }

    public ushort Fetch16(uint address)
    {
        var (memory, offset) = Locate(address, 2, false);
        return BitConverter.ToUInt16(memory, offset);
    }

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        memory = Ram;
        offset = 0;
        start = RamStart;
        end = RamStart + (uint)Ram.Length;
        return MapCode && address - RamStart < (uint)Ram.Length;
    }

    /// <summary>Writes 32-bit instructions or data words from <paramref name="address"/>.</summary>
    public void Load(uint address, params uint[] words)
    {
        for (int i = 0; words.Length > i; ++i)
            BitConverter.TryWriteBytes(Ram.AsSpan((int)(address - RamStart) + 4 * i), words[i]);
    }

    /// <summary>Writes 16-bit parcels from <paramref name="address"/>.</summary>
    public void Load16(uint address, params ushort[] parcels)
    {
        for (int i = 0; parcels.Length > i; ++i)
            BitConverter.TryWriteBytes(Ram.AsSpan((int)(address - RamStart) + 2 * i), parcels[i]);
    }

    public uint Word(uint address) => BitConverter.ToUInt32(Ram, (int)(address - RamStart));
}

/// <summary>Encodes the RV32 instructions the tests run.</summary>
internal static class RiscVEncoder
{
    public const uint Ecall = 0x0000_0073, Ebreak = 0x0010_0073, Mret = 0x3020_0073, Wfi = 0x1050_0073,
        Nop = 0x0000_0013, FenceI = 0x0000_100F;

    public static uint R(int funct7, int rs2, int rs1, int funct3, int rd, int opcode = 0x33) =>
        ((uint)funct7 << 25) | ((uint)rs2 << 20) | ((uint)rs1 << 15) | ((uint)funct3 << 12) | ((uint)rd << 7) |
        (uint)opcode;

    public static uint I(int immediate, int rs1, int funct3, int rd, int opcode = 0x13) =>
        ((uint)(immediate & 0xFFF) << 20) | ((uint)rs1 << 15) | ((uint)funct3 << 12) | ((uint)rd << 7) | (uint)opcode;

    public static uint S(int immediate, int rs2, int rs1, int funct3) =>
        ((uint)((immediate >> 5) & 0x7F) << 25) | ((uint)rs2 << 20) | ((uint)rs1 << 15) | ((uint)funct3 << 12) |
        ((uint)(immediate & 0x1F) << 7) | 0x23;

    public static uint B(int offset, int rs2, int rs1, int funct3) =>
        ((uint)((offset >> 12) & 1) << 31) | ((uint)((offset >> 5) & 0x3F) << 25) | ((uint)rs2 << 20) |
        ((uint)rs1 << 15) | ((uint)funct3 << 12) | ((uint)((offset >> 1) & 0xF) << 8) |
        ((uint)((offset >> 11) & 1) << 7) | 0x63;

    public static uint J(int offset, int rd) =>
        ((uint)((offset >> 20) & 1) << 31) | ((uint)((offset >> 1) & 0x3FF) << 21) |
        ((uint)((offset >> 11) & 1) << 20) | ((uint)((offset >> 12) & 0xFF) << 12) | ((uint)rd << 7) | 0x6F;

    public static uint Lui(int rd, uint upper) => (upper & 0xFFFF_F000) | ((uint)rd << 7) | 0x37;

    public static uint Auipc(int rd, uint upper) => (upper & 0xFFFF_F000) | ((uint)rd << 7) | 0x17;

    public static uint Jalr(int rd, int rs1, int offset) => I(offset, rs1, 0, rd, 0x67);

    public static uint Addi(int rd, int rs1, int immediate) => I(immediate, rs1, 0, rd);

    /// <summary>CSRRW (1), CSRRS (2), CSRRC (3), or their immediate forms (5, 6, 7), with rs1 the register or the
    /// immediate.</summary>
    public static uint Csr(int funct3, int rd, int csr, int rs1) => I(csr, rs1, funct3, rd, 0x73);

    public static uint Amo(int funct5, int rd, int rs1, int rs2, int ordering = 0) =>
        ((uint)funct5 << 27) | ((uint)ordering << 25) | ((uint)rs2 << 20) | ((uint)rs1 << 15) | (2u << 12) |
        ((uint)rd << 7) | 0x2F;

    static readonly Dictionary<string, (int Funct7, int Funct3)> RegisterRegister = new()
    {
        ["add"] = (0, 0), ["sub"] = (0x20, 0), ["sll"] = (0, 1), ["slt"] = (0, 2), ["sltu"] = (0, 3), ["xor"] = (0, 4),
        ["srl"] = (0, 5), ["sra"] = (0x20, 5), ["or"] = (0, 6), ["and"] = (0, 7),
        ["mul"] = (1, 0), ["mulh"] = (1, 1), ["mulhsu"] = (1, 2), ["mulhu"] = (1, 3), ["div"] = (1, 4),
        ["divu"] = (1, 5), ["rem"] = (1, 6), ["remu"] = (1, 7),
        ["sh1add"] = (0x10, 2), ["sh2add"] = (0x10, 4), ["sh3add"] = (0x10, 6),
        ["andn"] = (0x20, 7), ["orn"] = (0x20, 6), ["xnor"] = (0x20, 4), ["min"] = (5, 4), ["minu"] = (5, 5),
        ["max"] = (5, 6), ["maxu"] = (5, 7), ["rol"] = (0x30, 1), ["ror"] = (0x30, 5),
        ["bclr"] = (0x24, 1), ["bext"] = (0x24, 5), ["binv"] = (0x34, 1), ["bset"] = (0x14, 1),
        ["pack"] = (4, 4), ["packh"] = (4, 7),
    };

    // The funct3 and, for the shift forms, the top 7 bits of the immediate.
    static readonly Dictionary<string, (int Funct3, int Top)> Immediate = new()
    {
        ["addi"] = (0, -1), ["slti"] = (2, -1), ["sltiu"] = (3, -1), ["xori"] = (4, -1), ["ori"] = (6, -1),
        ["andi"] = (7, -1),
        ["slli"] = (1, 0), ["srli"] = (5, 0), ["srai"] = (5, 0x20), ["rori"] = (5, 0x30), ["bclri"] = (1, 0x24),
        ["bexti"] = (5, 0x24), ["binvi"] = (1, 0x34), ["bseti"] = (1, 0x14),
    };

    // The 12-bit immediate and funct3 of the one-source instructions.
    static readonly Dictionary<string, (int Immediate, int Funct3)> Unary = new()
    {
        ["clz"] = (0x600, 1), ["ctz"] = (0x601, 1), ["cpop"] = (0x602, 1), ["sext.b"] = (0x604, 1),
        ["sext.h"] = (0x605, 1), ["orc.b"] = (0x287, 5), ["rev8"] = (0x698, 5), ["brev8"] = (0x687, 5),
        ["zip"] = (0x08F, 1), ["unzip"] = (0x08F, 5),
    };

    static readonly Dictionary<string, int> Branches = new()
    {
        ["beq"] = 0, ["bne"] = 1, ["blt"] = 4, ["bge"] = 5, ["bltu"] = 6, ["bgeu"] = 7,
    };

    static readonly Dictionary<string, int> Loads = new()
    {
        ["lb"] = 0, ["lh"] = 1, ["lw"] = 2, ["lbu"] = 4, ["lhu"] = 5,
    };

    static readonly Dictionary<string, int> Stores = new() { ["sb"] = 0, ["sh"] = 1, ["sw"] = 2 };

    public static uint Op(string mnemonic, int rd, int rs1, int rs2)
    {
        var (funct7, funct3) = RegisterRegister[mnemonic];
        return R(funct7, rs2, rs1, funct3, rd);
    }

    public static uint OpImm(string mnemonic, int rd, int rs1, int immediate)
    {
        var (funct3, top) = Immediate[mnemonic];
        return 0 > top ? I(immediate, rs1, funct3, rd) : I((top << 5) | (immediate & 31), rs1, funct3, rd);
    }

    public static uint OneSource(string mnemonic, int rd, int rs1) =>
        "zext.h" == mnemonic ? R(4, 0, rs1, 4, rd) : I(Unary[mnemonic].Immediate, rs1, Unary[mnemonic].Funct3, rd);

    public static uint Branch(string mnemonic, int rs1, int rs2, int offset) => B(offset, rs2, rs1, Branches[mnemonic]);

    public static uint Load(string mnemonic, int rd, int rs1, int offset) => I(offset, rs1, Loads[mnemonic], rd, 0x03);

    public static uint Store(string mnemonic, int rs2, int rs1, int offset) => S(offset, rs2, rs1, Stores[mnemonic]);
}

/// <summary>
/// The RV32 core (src/UBoardSim.RiscV): the riscv-tests cases of RV32I, M, Zba, Zbb, Zbs, and Zbkb
/// (<see cref="RiscVTestVectors"/>, from tools/gen_riscv_test_vectors.py); the disassembler against llvm-objdump
/// (tests/RiscVGolden, from tools/gen_riscv_golden.py); agreement between the core and the disassembler on which
/// encodings each chip's extensions allow; and checks of the compressed instructions, atomics, Zcmp, CSR access rules,
/// traps, interrupts, timing, and the debugger's support.
/// </summary>
public class RiscVTests
{
    const uint Start = RiscVTestBus.RamStart;
    const uint Handler = RiscVTestBus.RamStart + 0x800;
    const uint DataAddress = RiscVTestBus.RamStart + 0x1000;

    /// <summary>A core with <paramref name="configuration"/> (by default every extension), starting at 0x80000000 with
    /// mtvec at 0x80000800, running <paramref name="program"/>.</summary>
    static (RiscVCpu Cpu, RiscVTestBus Bus) Core(RiscVCoreConfiguration? configuration, params uint[] program)
    {
        var bus = new RiscVTestBus();
        var settings = (configuration ?? new RiscVCoreConfiguration()) with
        {
            ResetVector = Start,
            ResetTrapVector = Handler | ((configuration?.VectoredTrapsOnly ?? false) ? 1u : 0),
        };
        bus.Load(Start, program);
        return (new RiscVCpu(bus, settings), bus);
    }

    static (RiscVCpu Cpu, RiscVTestBus Bus) Core(params uint[] program) => Core(null, program);

    static uint Csr(RiscVCpu cpu, int number)
    {
        Assert.True(cpu.TryReadCsr(number, out uint value), $"CSR 0x{number:X3} exists");
        return value;
    }

    /// <summary>Asserts that the last step took exception <paramref name="cause"/> at <paramref name="pc"/> with
    /// mtval <paramref name="value"/>.</summary>
    static void AssertException(RiscVCpu cpu, int cause, uint pc, uint value)
    {
        Assert.Equal((uint)cause, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(pc, Csr(cpu, RiscVCpu.Mepc));
        Assert.Equal(value, Csr(cpu, RiscVCpu.Mtval));
        Assert.Equal(Handler, cpu.Pc);
    }

    // ------------------------------------------------------------------------------------------------ riscv-tests

    public static TheoryData<string> VectorInstructions => new(RiscVTestVectors.Cases.Keys.Order());

    [Theory(DisplayName = "RISC-V: the riscv-tests cases of an instruction give its results")]
    [MemberData(nameof(VectorInstructions))]
    public void RiscvTestsCases(string mnemonic)
    {
        foreach (var testCase in RiscVTestVectors.Cases[mnemonic]) RunVector(mnemonic, testCase);
    }

    static void RunVector(string mnemonic, RiscVTestVectors.Case testCase)
    {
        var (cpu, bus) = Core();
        string description = $"{mnemonic} {testCase}";
        switch (testCase.Kind)
        {
            case "RR":
            case "IMM":
            case "R":
            {
                int rd = 14, rs1 = 11, rs2 = 12;
                switch (testCase.Form)
                {
                    case "rd=rs1": rd = rs1; break;
                    case "rd=rs2": rd = rs2; break;
                    case "rd=rs1=rs2": rd = rs2 = rs1; break;
                    case "rs1=x0": rs1 = 0; break;
                    case "rs2=x0": rs2 = 0; break;
                    case "rs1=rs2=x0": rs1 = rs2 = 0; break;
                    case "rd=x0": rd = 0; break;
                }
                cpu.SetX(rs1, (uint)testCase.A);
                if ("RR" == testCase.Kind && rs2 != rs1) cpu.SetX(rs2, (uint)testCase.B);
                uint word = testCase.Kind switch
                {
                    "RR" => RiscVEncoder.Op(mnemonic, rd, rs1, rs2),
                    "IMM" => RiscVEncoder.OpImm(mnemonic, rd, rs1, (int)testCase.B),
                    _ => RiscVEncoder.OneSource(mnemonic, rd, rs1),
                };
                bus.Load(Start, word);
                cpu.Step();
                Assert.True(Start + 4 == cpu.Pc, description);
                Assert.True(testCase.Result == cpu.GetX(rd), $"{description}: got 0x{cpu.GetX(rd):X8}");
                break;
            }
            case "BR":
                cpu.SetX(11, (uint)testCase.A);
                cpu.SetX(12, (uint)testCase.B);
                bus.Load(Start, RiscVEncoder.Branch(mnemonic, 11, 12, 8));
                cpu.Step();
                Assert.True((0 != testCase.Result ? Start + 8 : Start + 4) == cpu.Pc, description);
                break;
            case "LD":
                RiscVTestVectors.Data[mnemonic].CopyTo(bus.Ram, (int)(DataAddress - Start));
                cpu.SetX(2, DataAddress + (uint)testCase.B);
                bus.Load(Start, RiscVEncoder.Load(mnemonic, 14, 2, (int)testCase.A));
                cpu.Step();
                Assert.True(testCase.Result == cpu.GetX(14), $"{description}: got 0x{cpu.GetX(14):X8}");
                break;
            default:
                RiscVTestVectors.Data[mnemonic].CopyTo(bus.Ram, (int)(DataAddress - Start));
                cpu.SetX(2, DataAddress + (uint)testCase.B);
                cpu.SetX(13, testCase.Result);
                bus.Load(Start, RiscVEncoder.Store(mnemonic, 13, 2, (int)testCase.A),
                    RiscVEncoder.Load(testCase.Form, 14, 2, (int)testCase.A));
                cpu.Step();
                cpu.Step();
                Assert.True(testCase.Result == cpu.GetX(14), $"{description}: got 0x{cpu.GetX(14):X8}");
                break;
        }
    }

    // ------------------------------------------------------------------------------------------------ Decoding

    [Fact(DisplayName = "RISC-V: the disassembler gives the text llvm-objdump gives")]
    public void DisassemblerMatchesObjdump()
    {
        var mismatches = new List<string>();
        int lines = 0;
        string path = Path.Combine(AppContext.BaseDirectory, "RiscVGolden", "disassembly.txt");
        foreach (string line in File.ReadLines(path))
        {
            string[] fields = line.Split(' ', 3);
            uint address = Convert.ToUInt32(fields[0], 16);
            uint word = Convert.ToUInt32(fields[1], 16);
            // llvm-objdump does not know Hazard3's own instructions, in the custom-0 opcode.
            if (0x0B == (word & 0x7F)) continue;
            bool refused = fields[2] is "<unknown>" or "c.unimp" || ReservedButDecodedByLlvm(word);
            string? expected = refused ? null : fields[2];
            string? actual = RiscVDisassembler.Disassemble(word, address);
            if (expected != actual) mismatches.Add($"{fields[1]}: expected '{expected}', got '{actual}'");
            ++lines;
        }
        Assert.True(6000 < lines);
        Assert.True(0 == mismatches.Count, string.Join("\n", mismatches.Take(30)));
    }

    /// <summary>
    /// Encodings that the RISC-V specification reserves on RV32 but llvm-objdump 18 decodes: the 32-bit shift and
    /// single-bit immediate instructions with bit 5 of the shift amount set, C.SLLI, C.SRLI, and C.SRAI with bit 5 of
    /// the shift amount set, C.LUI with an immediate of 0, and CM.MVSA01 naming the same register twice.
    /// </summary>
    static bool ReservedButDecodedByLlvm(uint word)
    {
        if (3 == (word & 3))
            return 0x13 == (word & 0x7F) && 1 == ((word >> 12) & 3) && 0 != (word & (1u << 25));
        bool shiftAmountHigh = 0 != (word & 0x1000);
        if (0x0002 == (word & 0xE003) || (0x8001 == (word & 0xE003) && 0 == (word & 0x0800))) return shiftAmountHigh;
        if (0xAC22 == (word & 0xFC63)) return ((word >> 7) & 7) == ((word >> 2) & 7);
        return 0x6001 == (word & 0xE003) && 0x0100 != (word & 0x0F80) && !shiftAmountHigh && 0 == (word & 0x007C);
    }

    public static TheoryData<string> Presets => new("ESP32-C3", "ESP32-C6", "Hazard3", "RV32I");

    static RiscVCoreConfiguration Preset(string name) => name switch
    {
        "ESP32-C3" => RiscVCoreConfiguration.Esp32C3,
        "ESP32-C6" => RiscVCoreConfiguration.Esp32C6,
        "Hazard3" => RiscVCoreConfiguration.Hazard3,
        _ => new RiscVCoreConfiguration { Extensions = RiscVExtensions.CsrInstructions },
    };

    [Theory(DisplayName = "RISC-V: a chip's core raises the illegal instruction exception exactly for the encodings the disassembler refuses for its extensions")]
    [MemberData(nameof(Presets))]
    public void IllegalInstructionsFollowExtensions(string preset)
    {
        var configuration = Preset(preset);
        var (cpu, bus) = Core(configuration);
        var extensions = configuration.Extensions;
        var mismatches = new List<string>();
        var random = new Random(7);

        void Check(uint word, bool compressed)
        {
            // FENCE's and FENCE.I's reserved fields are ignored by the core but refused by the disassembler, and the
            // SYSTEM instructions' acceptance depends on the CSRs present; both are checked elsewhere.
            if (!compressed && (0x73 == (word & 0x7F) || 0x0F == (word & 0x7F))) return;
            cpu.Pc = Start;
            if (compressed) bus.Load16(Start, (ushort)word, 0x0001);
            else bus.Load(Start, word);
            cpu.SetX(2, DataAddress);
            cpu.TryWriteCsr(RiscVCpu.Mcause, 0xFF);
            cpu.Step();
            bool illegal = RiscVCpu.IllegalInstruction == Csr(cpu, RiscVCpu.Mcause);
            bool refused = null == RiscVDisassembler.Disassemble(word, Start, extensions);
            if (illegal != refused) mismatches.Add($"{word:X8}: core {(illegal ? "refused" : "ran")} it");
        }

        if (0 != (extensions & RiscVExtensions.Compressed))
        {
            for (uint parcel = 0; 0x10000 > parcel; ++parcel)
            {
                if (3 != (parcel & 3)) Check(parcel, true);
            }
        }
        for (int i = 0; 100_000 > i; ++i) Check((uint)random.NextInt64() | 3, false);
        for (int funct7 = 0; 128 > funct7; ++funct7)
        {
            for (int funct3 = 0; 8 > funct3; ++funct3)
            {
                for (int rs2 = 0; 32 > rs2; rs2 += 3)
                {
                    Check(RiscVEncoder.R(funct7, rs2, 5, funct3, 6, 0x33), false);
                    Check(RiscVEncoder.R(funct7, rs2, 5, funct3, 6, 0x13), false);
                    Check(RiscVEncoder.R(funct7, rs2, 5, funct3, 6, 0x2F), false);
                }
            }
        }
        Assert.True(0 == mismatches.Count, string.Join("\n", mismatches.Take(30)));
    }

    [Fact(DisplayName = "RISC-V: an instruction of a missing extension raises the illegal instruction exception with its bits in mtval")]
    public void MissingExtensionIsIllegal()
    {
        var cases = new (uint Word, RiscVExtensions Extension)[]
        {
            (RiscVEncoder.Op("mul", 5, 6, 7), RiscVExtensions.Multiply),
            (RiscVEncoder.Amo(0x00, 5, 6, 7), RiscVExtensions.Atomic),
            (RiscVEncoder.Csr(2, 5, RiscVCpu.Mstatus, 0), RiscVExtensions.CsrInstructions),
            (RiscVEncoder.FenceI, RiscVExtensions.InstructionFence),
            (RiscVEncoder.Op("sh1add", 5, 6, 7), RiscVExtensions.AddressGeneration),
            (RiscVEncoder.OneSource("clz", 5, 6), RiscVExtensions.BasicBitManipulation),
            (RiscVEncoder.Op("bset", 5, 6, 7), RiscVExtensions.SingleBitManipulation),
            (RiscVEncoder.OneSource("zip", 5, 6), RiscVExtensions.CryptographyBitManipulation),
            (0x4501, RiscVExtensions.Compressed), // c.li a0, 0
            (0x816C, RiscVExtensions.CompressedBasic), // c.lbu a1, 3(a0)
            (0xB876, RiscVExtensions.CompressedPushPop), // cm.push {ra, s0-s2}, -32
        };
        foreach (var (word, extension) in cases)
        {
            // The CSR instructions stay, except when they are the extension removed.
            var remaining = (RiscVExtensions.All & ~extension) |
                (RiscVExtensions.CsrInstructions == extension ? RiscVExtensions.None : RiscVExtensions.CsrInstructions);
            var configuration = new RiscVCoreConfiguration { Extensions = remaining };
            var (cpu, bus) = Core(configuration, word);
            if (RiscVExtensions.Compressed == extension) bus.Load(Start, word | 0x0013_0000);
            cpu.SetX(2, DataAddress);
            cpu.SetX(6, DataAddress);
            cpu.SetX(10, DataAddress);
            cpu.Step();
            uint expectedBits = RiscVExtensions.Compressed == extension ? word | 0x0013_0000 : word;
            AssertException(cpu, RiscVCpu.IllegalInstruction, Start, expectedBits);
            // With the extension, the same encoding runs.
            var (full, fullBus) = Core(null, word);
            fullBus.Load(Start + 4, RiscVEncoder.Nop);
            full.SetX(2, DataAddress);
            full.SetX(6, DataAddress);
            full.SetX(10, DataAddress);
            full.Step();
            Assert.NotEqual(Handler, full.Pc);
        }
    }

    // ------------------------------------------------------------------------------------------------ Compressed

    [Fact(DisplayName = "RISC-V: the C extension's instructions compute as the instructions they expand to")]
    public void CompressedInstructions()
    {
        var (cpu, bus) = Core();
        cpu.SetX(2, DataAddress + 0x100);
        bus.Load(DataAddress + 0x114, 0xDEAD_BEEF);
        bus.Load16(Start,
            0x0808, // c.addi4spn a0, sp, 16
            0x414C, // c.lw a1, 4(a0)
            0xC50C, // c.sw a1, 8(a0)
            0x15F5, // c.addi a1, -3
            0x5665, // c.li a2, -7
            0x76FD, // c.lui a3, 0xfffff
            0x7139, // c.addi16sp sp, -64
            0x4732, // c.lwsp a4, 12(sp)
            0xC83A, // c.swsp a4, 16(sp)
            0x873E, // c.mv a4, a5
            0x973E); // c.add a4, a5
        cpu.SetX(15, 5);
        cpu.Run(6);
        Assert.Equal(DataAddress + 0x110, cpu.GetX(10));
        Assert.Equal(0xDEAD_BEEFu - 3, cpu.GetX(11));
        Assert.Equal(0xDEAD_BEEFu, bus.Word(DataAddress + 0x118));
        Assert.Equal(unchecked((uint)-7), cpu.GetX(12));
        Assert.Equal(0xFFFF_F000u, cpu.GetX(13));
        cpu.Step();
        Assert.Equal(DataAddress + 0xC0, cpu.GetX(2));
        bus.Load(DataAddress + 0xCC, 0x1234_5678);
        cpu.Run(2);
        Assert.Equal(0x1234_5678u, cpu.GetX(14));
        Assert.Equal(0x1234_5678u, bus.Word(DataAddress + 0xD0));
        cpu.Run(2);
        Assert.Equal(10u, cpu.GetX(14));
        Assert.Equal(Start + 22, cpu.Pc);

        cpu.SetX(11, 0xF000_0000);
        cpu.SetX(12, 0x0FF0_0FF0);
        bus.Load16(Start + 22,
            0x8191, // c.srli a1, 4
            0x8591, // c.srai a1, 4
            0x89B1, // c.andi a1, 12
            0x058E, // c.slli a1, 3
            0x8DB1, // c.xor a1, a2
            0x8DD1, // c.or a1, a2
            0x8DF1, // c.and a1, a2
            0x8D91); // c.sub a1, a2
        cpu.Step();
        Assert.Equal(0x0F00_0000u, cpu.GetX(11));
        cpu.SetX(11, 0xF000_0000);
        cpu.Step();
        Assert.Equal(0xFF00_0000u, cpu.GetX(11));
        cpu.SetX(11, 0xFF);
        cpu.Step();
        Assert.Equal(12u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(96u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0x0FF0_0FF0u ^ 96, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0x0FF0_0FF0u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0x0FF0_0FF0u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0u, cpu.GetX(11));
    }

    [Fact(DisplayName = "RISC-V: compressed jumps and branches link to the next 2-byte address and reach their targets")]
    public void CompressedJumps()
    {
        var (cpu, bus) = Core();
        bus.Load16(Start, 0x2029); // c.jal +10
        cpu.Step();
        Assert.Equal(Start + 10, cpu.Pc);
        Assert.Equal(Start + 2, cpu.GetX(1));
        bus.Load16(Start + 10, 0xBFED); // c.j -6
        cpu.Step();
        Assert.Equal(Start + 4, cpu.Pc);
        bus.Load16(Start + 4, 0xC581, 0xFDE5); // c.beqz a1, +8; c.bnez a1, -8
        cpu.SetX(11, 0);
        cpu.Step();
        Assert.Equal(Start + 12, cpu.Pc);
        cpu.Pc = Start + 6;
        cpu.SetX(11, 1);
        cpu.Step();
        Assert.Equal(Start - 2, cpu.Pc);
        cpu.Pc = Start + 4;
        cpu.Step();
        Assert.Equal(Start + 6, cpu.Pc);
        cpu.SetX(15, Start + 0x41);
        bus.Load16(Start + 6, 0x9782); // c.jalr a5
        cpu.Step();
        Assert.Equal(Start + 0x40, cpu.Pc);
        Assert.Equal(Start + 8, cpu.GetX(1));
        bus.Load16(Start + 0x40, 0x8782); // c.jr a5
        cpu.Step();
        Assert.Equal(Start + 0x40, cpu.Pc);
        bus.Load16(Start + 0x40, 0x9002); // c.ebreak
        cpu.Step();
        AssertException(cpu, RiscVCpu.Breakpoint, Start + 0x40, Start + 0x40);
    }

    [Fact(DisplayName = "RISC-V: a 32-bit instruction at a 2-byte aligned address runs, and the reserved 16-bit encodings are illegal")]
    public void CompressedAlignmentAndReservedEncodings()
    {
        var (cpu, bus) = Core();
        bus.Load16(Start, 0x0001, 0x0513, 0x0050); // c.nop; addi a0, zero, 5
        cpu.Run(2);
        Assert.Equal(5u, cpu.GetX(10));
        Assert.Equal(Start + 6, cpu.Pc);
        ushort[] reservedEncodings = [0x0000, 0x6101, 0x6001, 0x4002, 0x8002, 0x1002, 0x2002, 0x6002, 0xE002];
        foreach (ushort reserved in reservedEncodings)
        {
            cpu.Pc = Start;
            bus.Load16(Start, reserved);
            cpu.Step();
            AssertException(cpu, RiscVCpu.IllegalInstruction, Start, reserved);
        }
    }

    [Fact(DisplayName = "RISC-V: Zcb's loads, stores, extensions, NOT, and MUL")]
    public void CompressedBasicInstructions()
    {
        var (cpu, bus) = Core();
        cpu.SetX(10, DataAddress);
        bus.Load(DataAddress, 0x8081_82F3);
        bus.Load16(Start,
            0x816C, // c.lbu a1, 3(a0)
            0x852C, // c.lhu a1, 2(a0)
            0x856C, // c.lh a1, 2(a0)
            0x894C, // c.sb a1, 1(a0)
            0x8D2C, // c.sh a1, 2(a0)
            0x9DE1, // c.zext.b a1
            0x9DE5, // c.sext.b a1
            0x9DE9, // c.zext.h a1
            0x9DED, // c.sext.h a1
            0x9DF5, // c.not a1
            0x9DD1); // c.mul a1, a2
        cpu.Step();
        Assert.Equal(0x80u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0x8081u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0xFFFF_8081u, cpu.GetX(11));
        cpu.SetX(11, 0x1234_5687);
        cpu.Run(2);
        Assert.Equal(0x5687_87F3u, bus.Word(DataAddress));
        cpu.Step();
        Assert.Equal(0x87u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0xFFFF_FF87u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0xFF87u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0xFFFF_FF87u, cpu.GetX(11));
        cpu.Step();
        Assert.Equal(0x78u, cpu.GetX(11));
        cpu.SetX(12, 3);
        cpu.Step();
        Assert.Equal(0x168u, cpu.GetX(11));
    }

    // ------------------------------------------------------------------------------------------------ Zcmp

    [Fact(DisplayName = "RISC-V: CM.PUSH stores ra and the saved registers below sp and moves sp down; CM.POP restores them")]
    public void PushAndPop()
    {
        var (cpu, bus) = Core();
        uint sp = DataAddress + 0x100;
        cpu.SetX(2, sp);
        cpu.SetX(1, 0x1111);
        cpu.SetX(8, 0x8888);
        cpu.SetX(9, 0x9999);
        cpu.SetX(18, 0x1818);
        bus.Load16(Start, 0xB876, 0xBA76); // cm.push {ra, s0-s2}, -32; cm.pop {ra, s0-s2}, 32
        cpu.Step();
        Assert.Equal(sp - 32, cpu.GetX(2));
        Assert.Equal(0x1818u, bus.Word(sp - 4));
        Assert.Equal(0x9999u, bus.Word(sp - 8));
        Assert.Equal(0x8888u, bus.Word(sp - 12));
        Assert.Equal(0x1111u, bus.Word(sp - 16));
        foreach (int register in new[] { 1, 8, 9, 18 }) cpu.SetX(register, 0);
        cpu.Step();
        Assert.Equal(sp, cpu.GetX(2));
        Assert.Equal(0x1111u, cpu.GetX(1));
        Assert.Equal(0x8888u, cpu.GetX(8));
        Assert.Equal(0x9999u, cpu.GetX(9));
        Assert.Equal(0x1818u, cpu.GetX(18));
        Assert.Equal(Start + 4, cpu.Pc);

        // The longest list, {ra, s0-s11}, takes 112 bytes with spimm 3.
        cpu.SetX(27, 0x2727);
        bus.Load16(Start + 4, 0xB8FE); // cm.push {ra, s0-s11}, -112
        cpu.Step();
        Assert.Equal(sp - 112, cpu.GetX(2));
        Assert.Equal(0x2727u, bus.Word(sp - 4));
        Assert.Equal(0x1111u, bus.Word(sp - 52));
    }

    [Fact(DisplayName = "RISC-V: CM.POPRET and CM.POPRETZ return through the restored ra, and CM.POPRETZ clears a0")]
    public void PopReturn()
    {
        var (cpu, bus) = Core();
        uint sp = DataAddress + 0x100;
        cpu.SetX(2, sp);
        bus.Load(sp + 8, Start + 0x40, 0x8888);
        bus.Load16(Start, 0xBE52); // cm.popret {ra, s0}, 16
        cpu.Step();
        Assert.Equal(Start + 0x40, cpu.Pc);
        Assert.Equal(0x8888u, cpu.GetX(8));
        Assert.Equal(sp + 16, cpu.GetX(2));
        bus.Load(sp + 16 + 12, Start + 0x80);
        cpu.SetX(10, 99);
        bus.Load16(Start + 0x40, 0xBC42); // cm.popretz {ra}, 16
        cpu.Step();
        Assert.Equal(Start + 0x80, cpu.Pc);
        Assert.Equal(0u, cpu.GetX(10));
        Assert.Equal(sp + 32, cpu.GetX(2));
    }

    [Fact(DisplayName = "RISC-V: CM.MVSA01 and CM.MVA01S move between a0, a1 and two saved registers")]
    public void DoubleMoves()
    {
        var (cpu, bus) = Core();
        cpu.SetX(10, 10);
        cpu.SetX(11, 11);
        bus.Load16(Start, 0xACAA, 0xACEA); // cm.mvsa01 s1, s2; cm.mva01s s1, s2
        cpu.Step();
        Assert.Equal(10u, cpu.GetX(9));
        Assert.Equal(11u, cpu.GetX(18));
        cpu.SetX(9, 90);
        cpu.SetX(18, 180);
        cpu.Step();
        Assert.Equal(90u, cpu.GetX(10));
        Assert.Equal(180u, cpu.GetX(11));
    }

    [Fact(DisplayName = "RISC-V: a CM.POP whose read is refused takes the load access fault and leaves sp and the registers")]
    public void PopFaultLeavesState()
    {
        var (cpu, bus) = Core();
        cpu.SetX(2, 0x4000_0000);
        cpu.SetX(8, 0x8888);
        bus.Load16(Start, 0xBA76); // cm.pop {ra, s0-s2}, 32
        cpu.Step();
        Assert.Equal(0x4000_0000u, cpu.GetX(2));
        Assert.Equal(0x8888u, cpu.GetX(8));
        Assert.Equal((uint)RiscVCpu.LoadAccessFault, Csr(cpu, RiscVCpu.Mcause));
    }

    // ------------------------------------------------------------------------------------------------ Atomics

    [Fact(DisplayName = "RISC-V: SC.W succeeds after LR.W of the same address and fails otherwise, and a trap clears the reservation")]
    public void LoadReservedStoreConditional()
    {
        var (cpu, bus) = Core(
            RiscVEncoder.Amo(0x02, 5, 10, 0), // lr.w t0, (a0)
            RiscVEncoder.Amo(0x03, 6, 10, 11), // sc.w t1, a1, (a0)
            RiscVEncoder.Amo(0x03, 6, 10, 11), // sc.w t1, a1, (a0)
            RiscVEncoder.Amo(0x02, 5, 10, 0), // lr.w t0, (a0)
            RiscVEncoder.Ecall,
            RiscVEncoder.Amo(0x03, 6, 10, 11)); // sc.w t1, a1, (a0)
        cpu.SetX(10, DataAddress);
        cpu.SetX(11, 0x55);
        bus.Load(DataAddress, 0x44);
        cpu.Run(2);
        Assert.Equal(0x44u, cpu.GetX(5));
        Assert.Equal(0u, cpu.GetX(6));
        Assert.Equal(0x55u, bus.Word(DataAddress));
        cpu.SetX(11, 0x66);
        cpu.Step();
        Assert.Equal(1u, cpu.GetX(6));
        Assert.Equal(0x55u, bus.Word(DataAddress));
        cpu.Run(2);
        cpu.Pc = Start + 20;
        cpu.Step();
        Assert.Equal(1u, cpu.GetX(6));
        Assert.Equal(0x55u, bus.Word(DataAddress));
    }

    [Theory(DisplayName = "RISC-V: an AMO writes the operation's result and returns the old value")]
    [InlineData(0x01, 0xFFFF_FFF0u, 0x0000_0005u, 0x0000_0005u)]
    [InlineData(0x00, 0xFFFF_FFF0u, 0x0000_0005u, 0xFFFF_FFF5u)]
    [InlineData(0x04, 0xFFFF_FFF0u, 0x0000_0005u, 0xFFFF_FFF5u)]
    [InlineData(0x0C, 0xFFFF_FFF0u, 0x0000_0015u, 0x0000_0010u)]
    [InlineData(0x08, 0xFFFF_FFF0u, 0x0000_0005u, 0xFFFF_FFF5u)]
    [InlineData(0x10, 0xFFFF_FFF0u, 0x0000_0005u, 0xFFFF_FFF0u)]
    [InlineData(0x14, 0xFFFF_FFF0u, 0x0000_0005u, 0x0000_0005u)]
    [InlineData(0x18, 0xFFFF_FFF0u, 0x0000_0005u, 0x0000_0005u)]
    [InlineData(0x1C, 0xFFFF_FFF0u, 0x0000_0005u, 0xFFFF_FFF0u)]
    public void AtomicMemoryOperation(int funct5, uint memory, uint operand, uint result)
    {
        var (cpu, bus) = Core(RiscVEncoder.Amo(funct5, 5, 10, 11, 3));
        cpu.SetX(10, DataAddress);
        cpu.SetX(11, operand);
        bus.Load(DataAddress, memory);
        cpu.Step();
        Assert.Equal(memory, cpu.GetX(5));
        Assert.Equal(result, bus.Word(DataAddress));
    }

    [Fact(DisplayName = "RISC-V: misaligned LR.W and AMOs raise address misaligned exceptions, and a refused AMO read is a store/AMO access fault")]
    public void AtomicFaults()
    {
        var (cpu, bus) = Core(RiscVEncoder.Amo(0x02, 5, 10, 0), RiscVEncoder.Amo(0x00, 5, 10, 11));
        cpu.SetX(10, DataAddress + 2);
        cpu.Step();
        AssertException(cpu, RiscVCpu.LoadAddressMisaligned, Start, DataAddress + 2);
        cpu.Pc = Start + 4;
        cpu.Step();
        AssertException(cpu, RiscVCpu.StoreAddressMisaligned, Start + 4, DataAddress + 2);
        cpu.Pc = Start + 4;
        cpu.SetX(10, RiscVTestBus.RomStart);
        cpu.Step();
        AssertException(cpu, RiscVCpu.StoreAccessFault, Start + 4, RiscVTestBus.RomStart);
        cpu.Pc = Start + 4;
        cpu.SetX(10, 0x4000_0000);
        cpu.Step();
        AssertException(cpu, RiscVCpu.StoreAccessFault, Start + 4, 0x4000_0000);
    }

    // ------------------------------------------------------------------------------------------------ Traps

    [Fact(DisplayName = "RISC-V: ECALL, EBREAK, and an illegal instruction set mcause, mepc, mtval, and mstatus, and MRET returns")]
    public void ExceptionsAndReturn()
    {
        var (cpu, bus) = Core(RiscVEncoder.Ecall, RiscVEncoder.Ebreak, 0xFFFF_FFFF);
        bus.Load(Handler, RiscVEncoder.Csr(2, 5, RiscVCpu.Mepc, 0), RiscVEncoder.Addi(5, 5, 4),
            RiscVEncoder.Csr(1, 0, RiscVCpu.Mepc, 5), RiscVEncoder.Mret);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x8); // MIE
        cpu.Step();
        AssertException(cpu, RiscVCpu.MachineEnvironmentCall, Start, 0);
        // MPIE holds MIE, MIE is clear, and MPP is machine mode.
        Assert.Equal(0x1880u, Csr(cpu, RiscVCpu.Mstatus));
        cpu.Run(4);
        Assert.Equal(Start + 4, cpu.Pc);
        // MIE is back, MPIE is set, and MPP is the least privileged mode, user mode.
        Assert.Equal(0x88u, Csr(cpu, RiscVCpu.Mstatus));
        cpu.Step();
        AssertException(cpu, RiscVCpu.Breakpoint, Start + 4, Start + 4);
        cpu.Run(4);
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 8, 0xFFFF_FFFF);
    }

    [Fact(DisplayName = "RISC-V: misaligned loads and stores raise exceptions on Hazard3 and complete on the ESP32-C3")]
    public void MisalignedAccesses()
    {
        uint[] program =
        [
            RiscVEncoder.Load("lw", 5, 10, 1),
            RiscVEncoder.Store("sh", 11, 10, 3),
            RiscVEncoder.Load("lhu", 6, 10, 3),
        ];
        var (hazard3, _) = Core(RiscVCoreConfiguration.Hazard3, program);
        hazard3.SetX(10, DataAddress);
        hazard3.Step();
        Assert.Equal((uint)RiscVCpu.LoadAddressMisaligned, Csr(hazard3, RiscVCpu.Mcause));
        Assert.Equal(Start, Csr(hazard3, RiscVCpu.Mepc));
        // Hazard3's mtval reads 0.
        Assert.Equal(0u, Csr(hazard3, RiscVCpu.Mtval));
        hazard3.Pc = Start + 4;
        hazard3.Step();
        Assert.Equal((uint)RiscVCpu.StoreAddressMisaligned, Csr(hazard3, RiscVCpu.Mcause));

        var (c3, bus) = Core(RiscVCoreConfiguration.Esp32C3, program);
        c3.SetX(10, DataAddress);
        c3.SetX(11, 0xBEEF);
        bus.Load(DataAddress, 0x4433_2211, 0x8877_6655);
        c3.Run(3);
        Assert.Equal(0x5544_3322u, c3.GetX(5));
        Assert.Equal(0xBEEFu, c3.GetX(6));
        Assert.Equal(0xEF33_2211u, bus.Word(DataAddress));
        Assert.Equal(Start + 12, c3.Pc);
    }

    [Fact(DisplayName = "RISC-V: refused fetches, loads, and stores raise access faults with the address in mtval")]
    public void AccessFaults()
    {
        var (cpu, bus) = Core(RiscVEncoder.Load("lw", 5, 10, 0), RiscVEncoder.Store("sw", 5, 11, 0));
        cpu.SetX(10, 0x4000_0000);
        cpu.SetX(11, RiscVTestBus.RomStart);
        cpu.Step();
        AssertException(cpu, RiscVCpu.LoadAccessFault, Start, 0x4000_0000);
        cpu.Pc = Start + 4;
        cpu.Step();
        AssertException(cpu, RiscVCpu.StoreAccessFault, Start + 4, RiscVTestBus.RomStart);
        cpu.Pc = 0x4000_0000;
        cpu.Step();
        AssertException(cpu, RiscVCpu.InstructionAccessFault, 0x4000_0000, 0x4000_0000);
        // A 32-bit instruction whose second half is not there reports the address of that half.
        uint last = Start + (uint)bus.Ram.Length - 2;
        bus.Load16(last, 0x0513);
        cpu.Pc = last;
        cpu.Step();
        AssertException(cpu, RiscVCpu.InstructionAccessFault, last, last + 2);
    }

    [Fact(DisplayName = "RISC-V: without the C extension, a jump or taken branch to an address that is not 4-byte aligned raises the instruction address misaligned exception")]
    public void MisalignedJumpWithoutCompressed()
    {
        var configuration = new RiscVCoreConfiguration { Extensions = RiscVExtensions.CsrInstructions };
        var (cpu, _) = Core(configuration,
            RiscVEncoder.J(6, 1), // jal ra, +6
            RiscVEncoder.Jalr(1, 10, 2), // jalr ra, 2(a0)
            RiscVEncoder.B(10, 0, 0, 0)); // beq zero, zero, +10
        cpu.Step();
        AssertException(cpu, RiscVCpu.InstructionAddressMisaligned, Start, Start + 6);
        Assert.Equal(0u, cpu.GetX(1));
        cpu.Pc = Start + 4;
        cpu.SetX(10, Start);
        cpu.Step();
        AssertException(cpu, RiscVCpu.InstructionAddressMisaligned, Start + 4, Start + 2);
        cpu.Pc = Start + 8;
        cpu.Step();
        AssertException(cpu, RiscVCpu.InstructionAddressMisaligned, Start + 8, Start + 18);
        // mepc's bit 1 reads 0 without the C extension.
        cpu.TryWriteCsr(RiscVCpu.Mepc, 0x8000_0006);
        Assert.Equal(0x8000_0004u, Csr(cpu, RiscVCpu.Mepc));
    }

    [Fact(DisplayName = "RISC-V: user mode: ECALL from user mode, MRET to user mode, interrupts enabled whatever MIE holds, and WFI with TW")]
    public void UserMode()
    {
        var (cpu, bus) = Core(RiscVEncoder.Mret);
        bus.Load(Start + 0x100, RiscVEncoder.Ecall, RiscVEncoder.Csr(2, 5, RiscVCpu.Mstatus, 0), RiscVEncoder.Mret,
            RiscVEncoder.Wfi, RiscVEncoder.Nop);
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 0x100);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0); // MPP = user mode
        cpu.Step();
        Assert.Equal(RiscVPrivilege.User, cpu.Privilege);
        Assert.Equal(Start + 0x100, cpu.Pc);
        cpu.Step();
        AssertException(cpu, RiscVCpu.UserEnvironmentCall, Start + 0x100, 0);
        Assert.Equal(RiscVPrivilege.Machine, cpu.Privilege);
        Assert.Equal(0u, Csr(cpu, RiscVCpu.Mstatus) & 0x1800);

        // A machine-mode CSR and MRET are illegal in user mode.
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0);
        bus.Load(Handler, RiscVEncoder.Mret);
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 0x104);
        cpu.Step();
        Assert.Equal(RiscVPrivilege.User, cpu.Privilege);
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 0x104, RiscVEncoder.Csr(2, 5, RiscVCpu.Mstatus, 0));
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 0x108);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0);
        cpu.Step();
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 0x108, RiscVEncoder.Mret);

        // WFI in user mode is illegal with TW set and waits without it.
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 0x10C);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, MstatusTimeoutWait);
        cpu.Step();
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 0x10C, RiscVEncoder.Wfi);
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 0x10C);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0);
        cpu.Step();
        cpu.Step();
        Assert.True(cpu.Waiting);

        // In user mode an enabled interrupt is taken although MIE is clear.
        cpu.TryWriteCsr(RiscVCpu.Mie, 1u << RiscVCpu.MachineTimerInterrupt);
        cpu.SetInterruptLine(RiscVCpu.MachineTimerInterrupt, true);
        cpu.Step();
        Assert.Equal(RiscVCpu.InterruptCauseFlag | RiscVCpu.MachineTimerInterrupt, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(Start + 0x110, Csr(cpu, RiscVCpu.Mepc));
        Assert.Equal(RiscVPrivilege.Machine, cpu.Privilege);
    }

    const uint MstatusTimeoutWait = 1u << 21;

    // ------------------------------------------------------------------------------------------------ Interrupts

    [Fact(DisplayName = "RISC-V: interrupts are taken in the standard order when MIE and mie allow, to mtvec in direct mode and mtvec + 4 x cause in vectored mode")]
    public void Interrupts()
    {
        var (cpu, bus) = Core(RiscVEncoder.Nop, RiscVEncoder.Nop, RiscVEncoder.Nop);
        cpu.SetInterruptLines((1u << 3) | (1u << 7) | (1u << 11) | (1u << 20));
        cpu.Step();
        Assert.Equal(Start + 4, cpu.Pc);
        cpu.TryWriteCsr(RiscVCpu.Mie, 0xFFFF_FFFF);
        Assert.Equal(0xFFFF_0888u, Csr(cpu, RiscVCpu.Mie));
        Assert.Equal((1u << 3) | (1u << 7) | (1u << 11) | (1u << 20), Csr(cpu, RiscVCpu.Mip));
        cpu.Step();
        Assert.Equal(Start + 8, cpu.Pc);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x8);
        Assert.True(cpu.InterruptPending);
        cpu.Step();
        Assert.Equal(RiscVCpu.InterruptCauseFlag | RiscVCpu.MachineExternalInterrupt, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(Start + 8, Csr(cpu, RiscVCpu.Mepc));
        Assert.Equal(Handler, cpu.Pc);

        var order = new List<uint>();
        foreach (int line in new[] { 11, 3, 7, 20 })
        {
            cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x8);
            cpu.Pc = Start;
            cpu.Step();
            order.Add(Csr(cpu, RiscVCpu.Mcause) & 0xFF);
            cpu.SetInterruptLine((int)(Csr(cpu, RiscVCpu.Mcause) & 0xFF), false);
        }
        Assert.Equal([11u, 3u, 7u, 20u], order);

        cpu.TryWriteCsr(RiscVCpu.Mtvec, Handler | 1);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x8);
        cpu.SetInterruptLine(MachineTimer, true);
        cpu.Step();
        Assert.Equal(Handler + 4 * 7, cpu.Pc);
        // Exceptions still go to the base in vectored mode.
        cpu.Pc = Start;
        bus.Load(Start, RiscVEncoder.Ecall);
        cpu.Step();
        Assert.Equal(Handler, cpu.Pc);
    }

    const int MachineTimer = RiscVCpu.MachineTimerInterrupt;

    [Fact(DisplayName = "RISC-V: a chip's interrupt selection chooses the cause, and the ESP32-C3's core takes interrupt IDs 1 to 31 without mie")]
    public void ChipInterruptSelection()
    {
        var (cpu, _) = Core(RiscVCoreConfiguration.Esp32C3, RiscVEncoder.Nop);
        Assert.False(cpu.TryReadCsr(RiscVCpu.Mie, out _));
        Assert.False(cpu.TryReadCsr(RiscVCpu.Mip, out _));
        cpu.SelectInterrupt = pending => 31 - System.Numerics.BitOperations.LeadingZeroCount(pending);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x8);
        cpu.SetInterruptLines((1u << 5) | (1u << 9));
        cpu.Step();
        Assert.Equal(RiscVCpu.InterruptCauseFlag | 9, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(Handler + 4 * 9, cpu.Pc);
    }

    [Fact(DisplayName = "RISC-V: WFI waits until an enabled interrupt is pending, even with MIE clear, and SkipWait counts the waiting cycles")]
    public void WaitForInterrupt()
    {
        var (cpu, _) = Core(RiscVEncoder.Wfi, RiscVEncoder.Addi(5, 0, 1));
        cpu.TryWriteCsr(RiscVCpu.Mie, 1u << MachineTimer);
        cpu.Step();
        Assert.True(cpu.Waiting);
        ulong cycles = cpu.Cycles;
        cpu.Step();
        Assert.Equal(cycles + 1, cpu.Cycles);
        Assert.Equal(1000, cpu.SkipWait(1000));
        Assert.Equal(cycles + 1001, cpu.Cycles);
        Assert.Equal(Start + 4, cpu.Pc);
        cpu.SetInterruptLine(MachineTimer, true);
        Assert.Equal(0, cpu.SkipWait(1000));
        cpu.Step();
        Assert.False(cpu.Waiting);
        Assert.Equal(1u, cpu.GetX(5));
        Assert.Equal(Start + 8, cpu.Pc);
    }

    // ------------------------------------------------------------------------------------------------ CSRs

    [Fact(DisplayName = "RISC-V: CSR access rules: missing and read-only CSRs, set and clear with x0, and the read-only identity CSRs")]
    public void CsrAccessRules()
    {
        var (cpu, bus) = Core(RiscVCoreConfiguration.Esp32C3,
            RiscVEncoder.Csr(2, 5, RiscVCpu.Mvendorid, 0), // csrrs t0, mvendorid, zero
            RiscVEncoder.Csr(1, 0, RiscVCpu.Mvendorid, 5), // csrrw zero, mvendorid, t0
            RiscVEncoder.Csr(6, 0, RiscVCpu.Mvendorid, 0), // csrrsi zero, mvendorid, 0
            RiscVEncoder.Csr(2, 5, RiscVCpu.Mcycle, 0), // csrrs t0, mcycle, zero
            RiscVEncoder.Csr(1, 6, RiscVCpu.Mscratch, 7), // csrrw t1, mscratch, t2
            RiscVEncoder.Csr(2, 6, RiscVCpu.Mscratch, 8), // csrrs t1, mscratch, s0
            RiscVEncoder.Csr(7, 6, RiscVCpu.Mscratch, 3)); // csrrci t1, mscratch, 3
        cpu.Step();
        Assert.Equal(0x612u, cpu.GetX(5));
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 4, RiscVEncoder.Csr(1, 0, RiscVCpu.Mvendorid, 5));
        cpu.Pc = Start + 8;
        cpu.Step();
        Assert.Equal(Start + 12, cpu.Pc);
        // The ESP32-C3 has no mcycle.
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 12, RiscVEncoder.Csr(2, 5, RiscVCpu.Mcycle, 0));
        cpu.Pc = Start + 16;
        cpu.SetX(7, 0xF0);
        cpu.SetX(8, 0x0F);
        cpu.Run(3);
        Assert.Equal(0xFFu, cpu.GetX(6));
        Assert.Equal(0xFCu, Csr(cpu, RiscVCpu.Mscratch));
        Assert.Equal(0x4010_1104u, Csr(cpu, RiscVCpu.Misa));
        Assert.Equal(0x8000_0001u, Csr(cpu, RiscVCpu.Marchid));
    }

    [Fact(DisplayName = "RISC-V: misa by extension set, mstatus's writable fields, mtvec's modes and alignment, and mepc's alignment")]
    public void MachineCsrFields()
    {
        var (cpu, _) = Core(new RiscVCoreConfiguration { Extensions = RiscVExtensions.Esp32C6 });
        Assert.Equal(0x4010_1105u, Csr(cpu, RiscVCpu.Misa));
        Assert.True(cpu.TryWriteCsr(RiscVCpu.Misa, 0));
        Assert.Equal(0x4010_1105u, Csr(cpu, RiscVCpu.Misa));
        Assert.Equal(0x4090_1105u, Csr(Core(RiscVCoreConfiguration.Hazard3).Cpu, RiscVCpu.Misa));

        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0xFFFF_FFFF);
        Assert.Equal(0x0022_1888u, Csr(cpu, RiscVCpu.Mstatus));
        // MPP keeps only user and machine mode: a write of 2 (hypervisor) reads as user mode, 1 as machine mode.
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x1000);
        Assert.Equal(0u, Csr(cpu, RiscVCpu.Mstatus));
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0x0800);
        Assert.Equal(0x1800u, Csr(cpu, RiscVCpu.Mstatus));

        cpu.TryWriteCsr(RiscVCpu.Mtvec, 0x8000_1235);
        Assert.Equal(0x8000_1235u, Csr(cpu, RiscVCpu.Mtvec));
        cpu.TryWriteCsr(RiscVCpu.Mtvec, 0x8000_1236);
        Assert.Equal(0x8000_1235u, Csr(cpu, RiscVCpu.Mtvec));
        cpu.TryWriteCsr(RiscVCpu.Mepc, 0x8000_0003);
        Assert.Equal(0x8000_0002u, Csr(cpu, RiscVCpu.Mepc));

        var (c3, _) = Core(RiscVCoreConfiguration.Esp32C3);
        c3.TryWriteCsr(RiscVCpu.Mtvec, 0x4038_0123);
        Assert.Equal(0x4038_0101u, Csr(c3, RiscVCpu.Mtvec));
        Assert.True(c3.TryWriteCsr(RiscVCpu.Pmpaddr0 + 15, 0x1234));
        Assert.Equal(0x1234u, Csr(c3, RiscVCpu.Pmpaddr0 + 15));
        Assert.False(c3.TryReadCsr(RiscVCpu.Pmpaddr0 + 16, out _));
        Assert.True(c3.TryReadCsr(RiscVCpu.Pmpcfg0 + 3, out _));
        Assert.False(cpu.TryReadCsr(RiscVCpu.Pmpcfg0, out _));
    }

    [Fact(DisplayName = "RISC-V: mcycle and minstret count, mcountinhibit stops them, a write takes the place of the instruction's count, and mcounteren gates user mode")]
    public void Counters()
    {
        var (cpu, bus) = Core(RiscVConfigurationForCounters,
            RiscVEncoder.Nop,
            RiscVEncoder.Load("lw", 5, 10, 0),
            RiscVEncoder.Csr(2, 6, RiscVCpu.Mcycle, 0),
            RiscVEncoder.Csr(2, 7, RiscVCpu.Instret, 0),
            RiscVEncoder.Csr(1, 0, RiscVCpu.Mcycle, 0),
            RiscVEncoder.Csr(1, 0, RiscVCpu.Minstret, 0),
            RiscVEncoder.Csr(5, 0, RiscVCpu.Mcountinhibit, 5),
            RiscVEncoder.Nop,
            RiscVEncoder.Mret);
        cpu.SetX(10, DataAddress);
        cpu.Run(4);
        Assert.Equal(3u, cpu.GetX(6)); // nop 1 + lw 2
        Assert.Equal(3u, cpu.GetX(7));
        // Writing mcycle to 0, then minstret to 0 in the next instruction, which mcycle counts.
        cpu.Run(2);
        Assert.Equal(1u, Csr(cpu, RiscVCpu.Mcycle));
        Assert.Equal(0u, Csr(cpu, RiscVCpu.Minstret));
        // mcountinhibit stops both from the instruction that sets it.
        cpu.Run(2);
        Assert.Equal(1u, Csr(cpu, RiscVCpu.Mcycle));
        Assert.Equal(0u, Csr(cpu, RiscVCpu.Minstret));
        ulong cycles = cpu.Cycles;
        Assert.Equal(1ul + 2 + 1 + 1 + 1 + 1 + 1 + 1, cycles);

        cpu.TryWriteCsr(RiscVCpu.Mcycleh, 7);
        Assert.Equal(7u, Csr(cpu, RiscVCpu.Cycleh));

        // In user mode, cycle is readable only with mcounteren.CY.
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 0x40);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0);
        bus.Load(Start + 0x40, RiscVEncoder.Csr(2, 5, RiscVCpu.Cycle, 0));
        cpu.Step();
        Assert.Equal(RiscVPrivilege.User, cpu.Privilege);
        cpu.Step();
        AssertException(cpu, RiscVCpu.IllegalInstruction, Start + 0x40, RiscVEncoder.Csr(2, 5, RiscVCpu.Cycle, 0));
        cpu.TryWriteCsr(RiscVCpu.Mcounteren, 1);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0);
        cpu.Pc = Start + 32;
        cpu.Step();
        cpu.Step();
        Assert.Equal(Start + 0x44, cpu.Pc);
        // time does not exist; the hardware performance counters read 0.
        Assert.False(cpu.TryReadCsr(0xC01, out _));
        Assert.Equal(0u, Csr(cpu, 0xB03));
        Assert.Equal(0u, Csr(cpu, 0x323));
    }

    static readonly RiscVCoreConfiguration RiscVConfigurationForCounters = new() { Timing = RiscVTiming.Estimated };

    sealed class ChipCsrs : IRiscVCustomCsrs
    {
        public uint Stored;
        public uint LastOperand;
        public bool Implements(int number) => 0x7E0 == number || 0xFC0 == number;

        public uint Read(int number, uint operand)
        {
            LastOperand = operand;
            return 0xFC0 == number ? 0xABCD : Stored;
        }

        public void Write(int number, uint value) => Stored = value;
    }

    [Fact(DisplayName = "RISC-V: a chip's CSRs are read with the instruction's operand and written, under the core's access rules")]
    public void ChipCsrsAccess()
    {
        var csrs = new ChipCsrs();
        var (cpu, _) = Core(
            RiscVEncoder.Csr(1, 5, 0x7E0, 10), // csrrw t0, 0x7e0, a0
            RiscVEncoder.Csr(2, 6, 0x7E0, 0), // csrrs t1, 0x7e0, zero
            RiscVEncoder.Csr(2, 7, 0xFC0, 0), // csrrs t2, 0xfc0, zero
            RiscVEncoder.Csr(1, 0, 0xFC0, 10)); // csrrw zero, 0xfc0, a0
        cpu.CustomCsrs = csrs;
        cpu.SetX(10, 0x55);
        cpu.Run(3);
        Assert.Equal(0x55u, csrs.Stored);
        Assert.Equal(0x55u, cpu.GetX(6));
        Assert.Equal(0u, csrs.LastOperand);
        Assert.Equal(0xABCDu, cpu.GetX(7));
        cpu.Step();
        Assert.Equal((uint)RiscVCpu.IllegalInstruction, Csr(cpu, RiscVCpu.Mcause));
    }

    // ------------------------------------------------------------------------------------------------ Timing

    [Fact(DisplayName = "RISC-V: Hazard3's cycles: load-use stall, branch prediction, jumps, division, AMOs, and traps")]
    public void Hazard3Timing()
    {
        var (cpu, bus) = Core(RiscVCoreConfiguration.Hazard3,
            RiscVEncoder.Load("lw", 5, 10, 0), // 1
            RiscVEncoder.Addi(6, 5, 1), // 1 + 1 stall
            RiscVEncoder.Load("lw", 5, 10, 0), // 1
            RiscVEncoder.Store("sw", 5, 10, 4), // 1: store data needs no stall
            RiscVEncoder.Addi(7, 0, 3), // 1
            RiscVEncoder.Addi(7, 7, -1), // 1
            RiscVEncoder.B(-4, 0, 7, 1), // bne t2, zero, -4: 2 taken unpredicted, 1 predicted, 2 mispredicted
            RiscVEncoder.Op("div", 8, 11, 12),
            RiscVEncoder.Op("divu", 8, 11, 12),
            RiscVEncoder.Amo(0x00, 9, 10, 0),
            RiscVEncoder.J(8, 0),
            RiscVEncoder.Nop,
            RiscVEncoder.Ecall);
        cpu.SetX(10, DataAddress);
        cpu.SetX(11, unchecked((uint)-100));
        cpu.SetX(12, 7);
        int[] expected = [1, 2, 1, 1, 1, 1, 2, 1, 1, 1, 2, 19, 18, 4, 2, 3];
        var actual = new List<int>();
        for (int i = 0; expected.Length > i; ++i) actual.Add(cpu.Step());
        Assert.Equal(expected, actual);
        Assert.Equal(Handler, cpu.Pc);
    }

    [Fact(DisplayName = "RISC-V: Hazard3 adds a cycle when a jump reaches a 32-bit instruction that is not 4-byte aligned")]
    public void MisalignedTargetPenalty()
    {
        var (cpu, bus) = Core(RiscVCoreConfiguration.Hazard3, RiscVEncoder.J(6, 0));
        bus.Load16(Start + 6, 0x0513, 0x0050); // addi a0, zero, 5
        Assert.Equal(2, cpu.Step());
        Assert.Equal(2, cpu.Step());
        Assert.Equal(5u, cpu.GetX(10));
    }

    // ------------------------------------------------------------------------------------------------ Debugging

    [Fact(DisplayName = "RISC-V: EBREAK and C.EBREAK are break instructions to the debugger, and the Break hook can take them")]
    public void BreakInstructions()
    {
        var (cpu, bus) = Core(RiscVEncoder.Ebreak);
        bus.Load16(Start + 4, 0x9002, 0x0001);
        byte? Read(uint address) => address - Start < (uint)bus.Ram.Length ? bus.Ram[address - Start] : null;
        Assert.True(RiscVDebugSupport.IsBreakInstruction(Start, Read));
        Assert.True(RiscVDebugSupport.IsBreakInstruction(Start + 4, Read));
        Assert.False(RiscVDebugSupport.IsBreakInstruction(Start + 6, Read));
        Assert.False(RiscVDebugSupport.IsBreakInstruction(0x1000, Read));

        int breaks = 0;
        cpu.Break = _ =>
        {
            ++breaks;
            return true;
        };
        cpu.Run(2);
        Assert.Equal(2, breaks);
        Assert.Equal(Start + 6, cpu.Pc);

        var execution = new CoreExecutionControl(1, address => RiscVDebugSupport.IsBreakInstruction(address, Read))
        {
            Attached = true,
        };
        Assert.True(execution.HaltBefore(0, Start + 4));
        Assert.Equal(HaltReason.BreakInstruction, execution.Reason);
    }

    [Fact(DisplayName = "RISC-V: the watching bus reports a core's data accesses to the debugger's watchpoints")]
    public void Watchpoints()
    {
        var (cpu, bus) = Core(RiscVEncoder.Load("lw", 5, 10, 0), RiscVEncoder.Store("sw", 5, 10, 8));
        cpu.SetX(10, DataAddress);
        var execution = new CoreExecutionControl(1, _ => false) { Attached = true };
        execution.AddWatch(DataAddress + 8, 4, true);
        RiscVDebugSupport.UpdateWatching([cpu], execution);
        Assert.IsType<RiscVWatchingBus>(cpu.Bus);
        cpu.Step();
        execution.AfterStep(0);
        Assert.False(execution.Halted);
        cpu.Step();
        execution.AfterStep(0);
        Assert.True(execution.Halted);
        Assert.Equal(HaltReason.Watchpoint, execution.Reason);
        Assert.Equal((DataAddress + 8, true), execution.WatchHit);
        execution.RemoveWatch(DataAddress + 8, 4, true);
        RiscVDebugSupport.UpdateWatching([cpu], execution);
        Assert.Same(bus, cpu.Bus);
    }

    [Fact(DisplayName = "RISC-V: GDB's register numbers reach x0 to x31, the PC, and the CSRs")]
    public void GdbRegisters()
    {
        var (cpu, _) = Core();
        Assert.True(cpu.WriteGdbRegister(5, 0x55));
        Assert.True(cpu.WriteGdbRegister(0, 0x55));
        Assert.Equal(0x55u, cpu.ReadGdbRegister(5));
        Assert.Equal(0u, cpu.ReadGdbRegister(0));
        Assert.True(cpu.WriteGdbRegister(RiscVCpu.GdbPcRegister, Start + 0x10));
        Assert.Equal(Start + 0x10, cpu.Pc);
        Assert.True(cpu.WriteGdbRegister(RiscVCpu.GdbCsrBase + RiscVCpu.Mscratch, 0x1234));
        Assert.Equal(0x1234u, cpu.ReadGdbRegister(RiscVCpu.GdbCsrBase + RiscVCpu.Mscratch));
        Assert.False(cpu.WriteGdbRegister(RiscVCpu.GdbCsrBase + RiscVCpu.Mhartid, 1));
        Assert.Null(cpu.ReadGdbRegister(33));
        Assert.Null(cpu.ReadGdbRegister(RiscVCpu.GdbCsrBase + 0x7C0));
    }

    [Fact(DisplayName = "RISC-V: a host hook runs in place of the instruction at its address, and the core fetches from mapped code")]
    public void HooksAndMappedCode()
    {
        var bus = new RiscVTestBus { MapCode = true };
        bus.Load(Start, RiscVEncoder.Addi(5, 0, 1), RiscVEncoder.Addi(6, 0, 2), RiscVEncoder.Addi(7, 0, 3));
        var cpu = new RiscVCpu(bus, new RiscVCoreConfiguration { ResetVector = Start });
        cpu.SetHook(Start + 4, core =>
        {
            core.SetX(6, 20);
            core.Pc += 4;
            return true;
        });
        cpu.Run(3);
        Assert.Equal(1u, cpu.GetX(5));
        Assert.Equal(20u, cpu.GetX(6));
        Assert.Equal(3u, cpu.GetX(7));
        // Mapped code sees a store to the instructions at once.
        bus.Load(Start + 12, RiscVEncoder.Store("sw", 0, 10, 4), RiscVEncoder.Addi(8, 0, 4));
        cpu.SetX(10, Start + 12);
        cpu.Step();
        cpu.Step();
        Assert.Equal(0u, cpu.GetX(8));
        Assert.Equal(1, bus.Accesses);
        Assert.Equal((uint)RiscVCpu.IllegalInstruction, Csr(cpu, RiscVCpu.Mcause));
    }

    [Fact(DisplayName = "RISC-V: FENCE, FENCE.I, and the ECALL hook complete without traps")]
    public void FencesAndEnvironmentCallHook()
    {
        var (cpu, _) = Core(0x0FF0_000F, RiscVEncoder.FenceI, 0x8330_000F, RiscVEncoder.Ecall);
        int calls = 0;
        cpu.EnvironmentCall = _ =>
        {
            ++calls;
            return true;
        };
        cpu.Run(4);
        Assert.Equal(Start + 16, cpu.Pc);
        Assert.Equal(1, calls);
        Assert.Equal(4u, Csr(cpu, RiscVCpu.Minstret));
    }
}
