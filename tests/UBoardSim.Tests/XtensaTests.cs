// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Compression;
using System.Text;
using UBoardSim.Xtensa;

namespace UBoardSim.Tests;

/// <summary>A flat RAM for the Xtensa tests: 4 MB at 0x40000000, and an output port at 0x60000000.</summary>
internal sealed class XtensaTestBus : IXtensaBus
{
    public const uint RamStart = 0x4000_0000;
    public const uint OutputPort = 0x6000_0000;
    public readonly byte[] Ram = new byte[4 << 20];
    public readonly StringBuilder Output = new();

    /// <summary>The core reaches the RAM directly, as it does a chip's.</summary>
    public bool Mapped { get; init; }

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        (memory, offset, start, end) = (Ram, 0, RamStart, RamStart + (uint)Ram.Length);
        return Mapped && address - start < Ram.Length;
    }

    public bool TryMapData(uint address, out byte[] memory, out int offset, out uint start, out uint end, out bool writable)
    {
        writable = true;
        return TryMapCode(address, out memory, out offset, out start, out end);
    }

    int Offset(uint address, int size)
    {
        uint offset = address - RamStart;
        if ((uint)Ram.Length - size < offset) throw new XtensaBusException(address);
        return (int)offset;
    }

    public byte Read8(uint address) => Ram[Offset(address, 1)];
    public ushort Read16(uint address) => BitConverter.ToUInt16(Ram, Offset(address, 2));
    public uint Read32(uint address) => BitConverter.ToUInt32(Ram, Offset(address, 4));
    public uint Fetch(uint address) => BitConverter.ToUInt32(Ram, Offset(address, 4));

    public void Write8(uint address, byte value)
    {
        if (OutputPort == address)
        {
            Output.Append((char)value);
            return;
        }
        Ram[Offset(address, 1)] = value;
    }

    public void Write16(uint address, ushort value) => BitConverter.TryWriteBytes(Ram.AsSpan(Offset(address, 2)), value);
    public void Write32(uint address, uint value) => BitConverter.TryWriteBytes(Ram.AsSpan(Offset(address, 4)), value);
}

/// <summary>
/// The Xtensa core: the decoder against xtensa-esp32s3-elf-objdump (tests/XtensaGolden, written by
/// tools/gen_xtensa_golden.py); a C program compiled for the core and for the build computer, whose outputs must
/// match; and an assembly program of checks of exceptions, interrupts, windows, loops, S32C1I, MAC16, and rounding
/// modes (tests/XtensaPrograms, built by tools/build_xtensa_programs.sh).
/// </summary>
public class XtensaTests
{
    private static string TestPath(string folder, string name) => Path.Combine(AppContext.BaseDirectory, folder, name);

    [Fact(DisplayName = "Xtensa: the decoder gives the text xtensa-esp32s3-elf-objdump gives")]
    public void DecoderMatchesObjdump()
    {
        using var file = File.OpenRead(TestPath("XtensaGolden", "instructions.txt.gz"));
        using var reader = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
        var mismatches = new List<string>();
        uint address = 0;
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            string[] fields = line.Split('\t', 2);
            uint word = Convert.ToUInt32(fields[0], 16);
            var instruction = XtensaDecoder.Decode(word);
            string ours = instruction.Op switch
            {
                XtensaOp.Illegal => "illegal",
                XtensaOp.Vector => "vector",
                _ => XtensaDisassembler.Disassemble(instruction, address)!,
            };
            bool matches = fields[1] == ours || ("vector" == fields[1] && "illegal" == ours);
            if (!matches || XtensaDecoder.LengthOf((byte)word) != instruction.Length)
                mismatches.Add($"{fields[0]}: objdump \"{fields[1]}\", uBoardSim \"{ours}\" ({instruction.Length} bytes)");
            address += 4;
            ++count;
        }
        Assert.Equal(6 * 4096 + 8 * 4096 * 4, count);
        Assert.Empty(mismatches.Take(20));
    }

    /// <summary>Runs a test program until it ends with BREAK 1, 15 (or fails with BREAK 1, 1) and returns its
    /// output.</summary>
    internal static (string Output, XtensaCpu Cpu) RunProgram(string name, long limit = 500_000_000, bool pie = false)
    {
        var bus = new XtensaTestBus();
        byte[] image = File.ReadAllBytes(TestPath("XtensaPrograms", name + ".bin"));
        image.CopyTo(bus.Ram, 0);
        var cpu = new XtensaCpu(bus) { HasPie = pie };
        bool done = false;
        string? failure = null;
        cpu.Break = (core, first, second) =>
        {
            if (1 == first && 15 == second) done = true;
            else failure = $"BREAK {first}, {second}: EXCCAUSE {core.GetA(2)}, EPC1 0x{core.GetA(3):X8}";
            return true;
        };
        for (long i = 0; limit > i && !done && null == failure; ++i) cpu.Step();
        Assert.Null(failure);
        Assert.True(done, $"The program did not finish in {limit} steps (PC 0x{cpu.Pc:X8})");
        return (bus.Output.ToString(), cpu);
    }

    [Theory(DisplayName = "Xtensa: a program in directly mapped memory runs as it does step by step, in as many cycles")]
    [InlineData("core_test")]
    [InlineData("system_test")]
    public void LongRunsMatchSteps(string name)
    {
        (string Output, long Cycles) Finish(bool mapped, int count)
        {
            var bus = new XtensaTestBus { Mapped = mapped };
            File.ReadAllBytes(TestPath("XtensaPrograms", name + ".bin")).CopyTo(bus.Ram, 0);
            var cpu = new XtensaCpu(bus);
            long cycles = 0;
            string output = "";
            cpu.Break = (core, _, _) =>
            {
                if (0 == cycles) (cycles, output) = (core.Cycles, bus.Output.ToString());
                return true;
            };
            for (long i = 0; 500_000_000 > i && 0 == cycles; i += count) cpu.Run(count, null);
            return (output, cycles);
        }

        var stepped = Finish(false, 1);
        Assert.Equal(File.ReadAllText(TestPath("XtensaPrograms", name + ".expected")), stepped.Output);
        Assert.Equal(stepped, Finish(true, 1000));
    }

    [Theory(DisplayName = "Xtensa: a program that rewrites the code it runs through executes the new instruction after ISYNC")]
    [InlineData(false)]
    [InlineData(true)]
    public void RewrittenCode(bool mapped)
    {
        var bus = new XtensaTestBus { Mapped = mapped };
        const uint start = XtensaCpu.ResetVector;
        byte[] code =
        [
            0x0C, 0x14, 0x0C, 0x05, // movi.n a4, 1; movi.n a5, 0
            0x39, 0x02,             // s32i.n a3, a2, 0
            0x00, 0x20, 0x00,       // isync
            0xC6, 0xFC, 0xFF,       // j start
        ];
        code.CopyTo(bus.Ram, (int)(start - XtensaTestBus.RamStart));
        var cpu = new XtensaCpu(bus);
        cpu.SetA(2, start);
        cpu.SetA(3, 0x050C_240C); // movi.n a4, 2; movi.n a5, 0
        cpu.Run(1, null);
        Assert.Equal(1u, cpu.GetA(4));
        cpu.Run(5, null);
        Assert.Equal(start + 2, cpu.Pc);
        Assert.Equal(2u, cpu.GetA(4));
    }

    [Fact(DisplayName = "Xtensa: a host hook runs before the instruction at its address, also in code the core already ran")]
    public void HookInDecodedCode()
    {
        var bus = new XtensaTestBus { Mapped = true };
        const uint start = XtensaCpu.ResetVector;
        byte[] code = [0x0C, 0x14, 0x0C, 0x25, 0x06, 0xFE, 0xFF]; // movi.n a4, 1; movi.n a5, 2; j start
        code.CopyTo(bus.Ram, (int)(start - XtensaTestBus.RamStart));
        var cpu = new XtensaCpu(bus);
        cpu.Run(6, null);
        int calls = 0;
        cpu.SetHook(start + 2, core =>
        {
            ++calls;
            core.SetA(5, 7);
            core.Pc += 2;
            return true;
        });
        cpu.Run(6, null);
        Assert.Equal(2, calls);
        Assert.Equal(7u, cpu.GetA(5));
        cpu.SetHook(start + 2, null);
        cpu.Run(3, null);
        Assert.Equal(2, calls);
        Assert.Equal(2u, cpu.GetA(5));
    }

    [Theory(DisplayName = "Xtensa: a test program prints its expected output")]
    [InlineData("core_test")]
    [InlineData("system_test")]
    public void TestProgram(string name)
    {
        var (output, _) = RunProgram(name);
        string expected = File.ReadAllText(TestPath("XtensaPrograms", name + ".expected"));
        Assert.Equal(expected, output);
    }
}
