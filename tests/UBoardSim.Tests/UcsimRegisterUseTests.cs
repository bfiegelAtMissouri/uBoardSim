// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;
using UBoardSim.RiscV;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>
/// uCSim's tables of what each instruction does with the registers, against the cores that run the instructions. A register whose change
/// changes nothing else is not used; one whose change does must be in the table, or a program could use it without a value unseen.
/// </summary>
public class UcsimRegisterUseTests
{
    /// <summary>What an instruction left: each register's and flag's value by its bit in the masks, and everything else.</summary>
    private readonly record struct After(ulong[] Values, ulong Others);

    private static ulong Mixed(ulong hash, ulong value) => (hash ^ value) * 0x9E37_79B9_7F4A_7C15 ^ (hash >> 29);

    /// <summary>
    /// Runs an instruction with many values and changes one register or flag at a time. <paramref name="run"/> gives null when the
    /// instruction ended in an exception. Adds to <paramref name="unlisted"/> what the table leaves out, and to <paramref name="unneeded"/>
    /// what it lists without a reason.
    /// </summary>
    /// <returns>Whether the instruction exists: whether it ever ran without an exception.</returns>
    private static bool Compare(string name, RegisterUse use, ulong tracked, ulong excused, Func<int, ulong> value, Func<ulong[], After?> run, Random random,
        List<string> unlisted, List<string> unneeded)
    {
        ulong needs = use.Uses | use.Copied | use.Moved, seen = 0;
        bool ran = false;
        // More tries where a value matters only now and then, as the carry in a comparison does.
        for (int trial = 0; 48 > trial || (ran && 2000 > trial && 0 != (use.Uses & tracked & ~seen)); ++trial)
        {
            var before = new ulong[64];
            for (int bit = 0; 64 > bit; ++bit) before[bit] = 0 == (tracked >> bit & 1) ? 0 : value(bit);
            if (run(before) is not { } first) continue;
            ran = true;
            for (int bit = 0; 64 > bit; ++bit)
            {
                if (0 == (tracked >> bit & 1) || (0 != trial % 8 && 0 == (needs >> bit & 1))) continue;
                var changed = (ulong[])before.Clone();
                changed[bit] = value(bit);
                if (changed[bit] == before[bit] || run(changed) is not { } second) continue;
                bool same = first.Others == second.Others;
                for (int k = 0; 64 > k; ++k)
                {
                    if (k != bit) same &= first.Values[k] == second.Values[k];
                    else if (0 != (use.Sets >> k & 1)) same &= first.Values[k] == second.Values[k];
                    else if (0 == (needs >> k & 1) && (first.Values[k] != before[k] || second.Values[k] != changed[k])) unlisted.Add($"{name} sets {bit}");
                }
                if (!same && 0 == ((needs | excused) >> bit & 1)) unlisted.Add($"{name} uses {bit}");
                if (!same) seen |= 1UL << bit;
            }
        }
        ulong idle = use.Uses & ~seen & tracked;
        if (ran && 0 != idle) unneeded.Add($"{name} does not use {idle:X}");
        return ran;
    }

    private static uint Pooled(Random random) => random.Next(4) switch
    {
        0 => (uint)random.Next(4),
        1 => uint.MaxValue - (uint)random.Next(3),
        _ => (uint)random.NextInt64(1L << 32),
    };

    [Fact(DisplayName = "uCSim: the table of what each AVR instruction does with the registers is what the core does")]
    public void Avr()
    {
        var random = new Random(1);
        List<string> unlisted = [], unneeded = [];
        const int At = 0x1000, Slots = 0x900;
        var program = new ushort[0x4000];
        for (int k = 0; program.Length > k; ++k) program[k] = (ushort)random.Next(0x10000);
        program[At + 1] = 0x0200; // the address of LDS and STS
        var memory = new byte[Slots];
        random.NextBytes(memory);
        var space = new AvrDataSpace(0x800);
        var cpu = new AvrCpu(program, space);
        for (int opcode = 0; 0x10000 > opcode; opcode += 1 + random.Next(30))
        {
            // The ATmega328P has no ELPM, XCH, LAS, LAC, or LAT, and bit 3 of BLD, BST, SBRC, and SBRS is 0.
            if (0x9006 == (opcode & 0xFE0E) || 0x95D8 == opcode || 0x9204 == (opcode & 0xFE0C) || 0xF808 == (opcode & 0xF808)
                || (0x9409 == (opcode & 0xFE0F) && opcode is not (0x9409 or 0x9509))) continue;
            // Loads and stores of a pointer's own register that also change the pointer: their result is undefined.
            if (0x9000 == (opcode & 0xFC00) && (opcode & 15) is 1 or 2 or 9 or 10 or 13 or 14 && (opcode >> 5 & 15) == ((opcode & 15) switch { < 3 => 15, < 11 => 14, _ => 13 })) continue;
            // OUT to RAMPZ and EIND, which it lacks too, and a branch to the next instruction.
            if (0xB800 == (opcode & 0xF800) && (opcode & 0x60F) is 0x60B or 0x60C) continue;
            if (0xF000 == (opcode & 0xF800) && 0 == (opcode & 0x3F8)) continue;
            // SPM, SLEEP, and BREAK, and IN from the stack pointer and SREG, are not about registers' values.
            if (opcode is 0x9588 or 0x9598 or 0x95E8 or 0x95F8 || (0xB000 == (opcode & 0xF800) && 0x060D <= (opcode & 0x060F))) continue;
            program[At] = (ushort)opcode;
            ulong Value(int bit) => 32 <= bit ? (ulong)random.Next(2) : (opcode >> 12 is 8 or 9 or 10) && bit is 27 or 29 or 31 ? (ulong)random.Next(1, 8) : (byte)Pooled(random);
            After? Run(ulong[] values)
            {
                for (int k = 0x20; Slots > k; ++k) space.Poke(k, memory[k]);
                for (int k = 0; 32 > k; ++k) cpu.GeneralRegisters[k] = (byte)values[k];
                int status = 0;
                for (int k = 0; 7 > k; ++k) status |= (int)values[32 + k] << k;
                cpu.Poke(0x5F, status);
                cpu.SP = 0x880;
                cpu.PC = At;
                AvrInstruction.Execute(cpu);
                var after = new ulong[64];
                for (int k = 0; 32 > k; ++k) after[k] = cpu.GeneralRegisters[k];
                for (int k = 0; 7 > k; ++k) after[32 + k] = (ulong)(cpu.Peek(0x5F) >> k & 1);
                ulong others = Mixed((ulong)cpu.PC, (ulong)cpu.SP);
                for (int k = 0x20; Slots > k; ++k) others = k is >= 0x5D and <= 0x5F ? others : memory[k] == space.Peek(k) ? others : Mixed(others, (ulong)(k << 8 | space.Peek(k)));
                return new After(after, others);
            }
            // Z after CPC, SBC, and SBCI is also the Z before: the lower bytes' subtraction gives it a value.
            ulong excused = 0x0400 == (opcode & 0xFC00) || 0x0800 == (opcode & 0xFC00) || 0x4000 == (opcode & 0xF000) ? 1UL << 33 : 0;
            // CP, CPC, and CPSE of a register with itself.
            bool constant = (opcode >> 10) is 1 or 4 or 5 && (opcode >> 4 & 31) == ((opcode & 15) | (opcode >> 5 & 16));
            Compare($"{opcode:X4}", AvrRegisterUse.Of((ushort)opcode), AvrRegisterUse.Registers | AvrRegisterUse.Flags, excused, Value, Run, random, unlisted, constant ? [] : unneeded);
        }
        Report(unlisted, unneeded);
    }

    /// <summary>Memory whose bytes come from their addresses, with a record of what an instruction did to it.</summary>
    private sealed class PatternBus(uint code) : IRiscVBus, IArmBus
    {
        public uint Instruction;
        public ulong Record;

        private static byte At(uint address) => (byte)(address * 0x9E37_79B1 >> 13);

        private byte Get(uint address) => 4 > address - code ? (byte)(Instruction >> (int)(8 * (address - code))) : At(address);

        public byte Read8(uint address) => Get(address);

        public ushort Read16(uint address) => (ushort)(Get(address) | Get(address + 1) << 8);

        public uint Read32(uint address) => Read16(address) | (uint)Read16(address + 2) << 16;

        public void Write8(uint address, byte value) => Record = Mixed(Mixed(Record, address), value);

        public void Write16(uint address, ushort value) => Record = Mixed(Mixed(Record, address), value + 0x1_0000UL);

        public void Write32(uint address, uint value) => Record = Mixed(Mixed(Record, address), value + 0x1_0000_0000UL);
    }

    [Fact(DisplayName = "uCSim: the table of what each RV32IM instruction does with the registers is what the core does")]
    public void RiscV()
    {
        var random = new Random(2);
        List<string> unlisted = [], unneeded = [];
        const uint At = 0x2000_0000, Traps = 0x3000_0000;
        var bus = new PatternBus(At);
        uint[] kinds = [0x37, 0x17, 0x6F, 0x67, 0x63, 0x03, 0x23, 0x13, 0x33, 0x33, 0x33];
        int instructions = 0;
        for (int n = 0; 3000 > n; ++n)
        {
            uint word = ((uint)random.NextInt64(1L << 32) & ~0x7Fu) | kinds[random.Next(kinds.Length)];
            if (0x33 == (word & 0x7F)) word = (word & 0x01FF_FFFF) | random.Next(3) switch { 0 => 0u, 1 => 0x0200_0000, _ => 0x4000_0000 };
            if (0 == random.Next(4)) word &= 0x000F_FFFF;                                             // an immediate of 0, or x0
            if (0 == random.Next(4)) word = (word & ~(31u << 20)) | (word >> 15 & 31) << 20;          // a register with itself
            if (0x63 == (word & 0x7F) && 0 == (word & 0xFE00_0F80)) continue;                          // a branch to the next instruction, or itself
            if (0x03 == (word & 0x7F)) word &= ~(3u << 20); // offsets that are multiples of 4
            if (0x23 == (word & 0x7F)) word &= ~(3u << 7);
            bus.Instruction = word;
            uint a = word >> 15 & 31, b = word >> 20 & 31, shared = Pooled(random) & ~3u;
            // A result that goes to x0, or is the same for every value, such as a comparison with itself.
            bool constant = (word % 128 is 0x33 or 0x63 && (0 == a || 0 == b || a == b)) || (word % 128 is 0x03 or 0x13 or 0x33 && 0 == (word >> 7 & 31))
                || 0x3013 == (word & 0xFFF0_707F);
            ulong Value(int bit) => 0 == random.Next(3) ? shared : 0 == random.Next(2) ? Pooled(random) & ~3u : Pooled(random);
            After? Run(ulong[] values)
            {
                var core = new RiscVCpu(bus) { Pc = At };
                core.TryWriteCsr(RiscVCpu.Mtvec, Traps);
                for (int k = 1; 32 > k; ++k) core.SetX(k, (uint)values[k]);
                bus.Record = 0;
                core.Step();
                if (Traps == (core.Pc & ~0xFFu)) return null;
                var after = new ulong[64];
                for (int k = 1; 32 > k; ++k) after[k] = core.GetX(k);
                return new After(after, Mixed(bus.Record, core.Pc));
            }
            if (Compare($"{word:X8}", RiscVRegisterUse.Of(word), 0xFFFF_FFFE, 0, Value, Run, random, unlisted, constant ? [] : unneeded)) ++instructions;
        }
        Assert.True(1000 < instructions, $"{instructions} instructions ran");
        Report(unlisted, unneeded);
    }

    [Fact(DisplayName = "uCSim: the table of what each Cortex-M0+ instruction does with the registers is what the core does")]
    public void Arm()
    {
        var random = new Random(3);
        List<string> unlisted = [], unneeded = [];
        const uint At = 0x2000_0000;
        var bus = new PatternBus(At);
        int instructions = 0;
        for (int opcode = 0; 0xE800 > opcode; opcode += 1 + random.Next(20))
        {
            if (0xBE00 == (opcode & 0xFF00) || 0xBF00 == (opcode & 0xFF00) || 0xB660 == (opcode & 0xFFE0) || 0xDE00 == (opcode & 0xFE00)) continue; // BKPT, hints, CPS, UDF, and SVC
            if (0xC000 == (opcode & 0xF0FF)) continue; // LDM and STM of no register are not defined
            if (0xD000 == (opcode & 0xF000) && 0xFF == (opcode & 0xFF)) continue; // a branch to the next instruction
            bus.Instruction = (uint)opcode | 0xBF00_0000;
            uint shared = Pooled(random) & ~3u;
            ulong Value(int bit) => 16 <= bit ? (ulong)random.Next(2) : 0 == random.Next(3) ? shared : 0 == random.Next(2) ? Pooled(random) & ~3u : Pooled(random);
            After? Run(ulong[] values)
            {
                var core = new CortexM0Plus(bus) { Pc = At, Sp = 0x2001_0000 };
                for (int k = 0; 15 > k; ++k) if (13 != k) core.SetRegister(k, (uint)values[k]);
                core.SetXpsrFlags((uint)(values[16] << 31 | values[17] << 30 | values[18] << 29 | values[19] << 28));
                bus.Record = 0;
                core.Step();
                if (0 != core.Ipsr || core.LockedUp) return null;
                var after = new ulong[64];
                for (int k = 0; 15 > k; ++k) if (13 != k) after[k] = core.GetRegister(k);
                for (int k = 0; 4 > k; ++k) after[16 + k] = core.Xpsr >> (31 - k) & 1;
                return new After(after, Mixed(Mixed(bus.Record, core.Pc), core.Sp));
            }
            // A shift by a register leaves C alone when the register holds 0.
            ulong excused = opcode >> 6 is 0x102 or 0x103 or 0x104 or 0x107 ? 1UL << 18 : 0;
            if (Compare($"{opcode:X4}", ArmRegisterUse.Of((ushort)opcode, 0xBF00), 0x5FFF | ArmRegisterUse.Flags, excused, Value, Run, random, unlisted, unneeded)) ++instructions;
        }
        Assert.True(4000 < instructions, $"{instructions} instructions ran");
        Report(unlisted, unneeded);
    }

    private static void Report(List<string> unlisted, List<string> unneeded)
    {
        Assert.True(0 == unlisted.Count, $"{unlisted.Distinct().Count()} not in the table: {string.Join("; ", unlisted.Distinct().Take(20))}");
        Assert.True(0 == unneeded.Count, $"{unneeded.Count} listed without a reason: {string.Join("; ", unneeded.Take(40))}");
    }
}
