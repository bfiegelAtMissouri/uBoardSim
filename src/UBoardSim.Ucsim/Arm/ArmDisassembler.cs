// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv6-M Architecture Reference Manual (DDI 0419), chapters A5 and A6 (the encodings).

namespace UBoardSim.Ucsim.Processors;

/// <summary>Names the Cortex-M0+'s instructions, as GNU objdump writes them.</summary>
public static class ArmDisassembler
{
    private static readonly string[] Conditions = ["eq", "ne", "cs", "cc", "mi", "pl", "vs", "vc", "hi", "ls", "ge", "lt", "gt", "le"];
    private static readonly string[] TwoRegisters =
        ["ands", "eors", "lsls", "lsrs", "asrs", "adcs", "sbcs", "rors", "tst", "negs", "cmp", "cmn", "orrs", "muls", "bics", "mvns"];
    private static readonly string[] WithRegisterOffset = ["str", "strh", "strb", "ldrsb", "ldr", "ldrh", "ldrb", "ldrsh"];
    private static readonly string[] Extensions = ["sxth", "sxtb", "uxth", "uxtb"];
    private static readonly string?[] Reversals = ["rev", "rev16", null, "revsh"];

    /// <summary>A register's name: r0 to r9, sl, fp, ip, sp, lr, and pc.</summary>
    public static string RegisterName(int number) => number switch { 10 => "sl", 11 => "fp", 12 => "ip", 13 => "sp", 14 => "lr", 15 => "pc", _ => $"r{number}" };

    /// <summary>Whether an instruction with this first halfword has a second one.</summary>
    public static bool IsWide(ushort first) => 0xF000 == (first & 0xF800);

    /// <summary>The instruction at <paramref name="address"/>, whose second halfword counts only for a 32-bit one; null for one that
    /// the Cortex-M0+ does not have.</summary>
    public static string? Disassemble(ushort first, ushort second, uint address)
    {
        if (IsWide(first)) return Wide(first, second, address);
        int low = first & 7, next = first >> 3 & 7, third = first >> 6 & 7, middle = first >> 8 & 7, five = first >> 6 & 31, eight = first & 0xFF;
        return (first >> 11) switch
        {
            0 => 0 == five ? $"movs r{low}, r{next}" : $"lsls r{low}, r{next}, #{five}",
            1 => $"lsrs r{low}, r{next}, #{(0 == five ? 32 : five)}",
            2 => $"asrs r{low}, r{next}, #{(0 == five ? 32 : five)}",
            3 => $"{(0 == (first & 0x200) ? "adds" : "subs")} r{low}, r{next}, {(0 == (first & 0x400) ? "r" : "#")}{third}",
            4 => $"movs r{middle}, #{eight}",
            5 => $"cmp r{middle}, #{eight}",
            6 => $"adds r{middle}, #{eight}",
            7 => $"subs r{middle}, #{eight}",
            8 when 0 == (first & 0x400) => $"{TwoRegisters[first >> 6 & 15]} r{low}, r{next}",
            8 => HighRegisters(first),
            9 => $"ldr r{middle}, [pc, #{4 * eight}]",
            10 or 11 => $"{WithRegisterOffset[first >> 9 & 7]} r{low}, [r{next}, r{third}]",
            12 => $"str r{low}, [r{next}, #{4 * five}]",
            13 => $"ldr r{low}, [r{next}, #{4 * five}]",
            14 => $"strb r{low}, [r{next}, #{five}]",
            15 => $"ldrb r{low}, [r{next}, #{five}]",
            16 => $"strh r{low}, [r{next}, #{2 * five}]",
            17 => $"ldrh r{low}, [r{next}, #{2 * five}]",
            18 => $"str r{middle}, [sp, #{4 * eight}]",
            19 => $"ldr r{middle}, [sp, #{4 * eight}]",
            20 => $"add r{middle}, pc, #{4 * eight}",
            21 => $"add r{middle}, sp, #{4 * eight}",
            22 or 23 => Miscellaneous(first),
            24 when 0 != eight => $"stmia r{middle}!, {List(eight)}",
            25 when 0 != eight => $"ldmia r{middle}{(0 == (eight >> middle & 1) ? "!" : "")}, {List(eight)}",
            26 or 27 => (first >> 8 & 15) switch
            {
                14 => $"udf #{eight}",
                15 => $"svc {eight}",
                var condition => $"b{Conditions[condition]}.n {address + 4 + (uint)((sbyte)eight * 2):x}",
            },
            28 => $"b.n {address + 4 + (uint)(((first & 0x7FF ^ 0x400) - 0x400) * 2):x}",
            _ => null,
        };
    }

    private static string? HighRegisters(ushort first)
    {
        int destination = first & 7 | first >> 4 & 8;
        string source = RegisterName(first >> 3 & 15);
        return (first >> 8 & 3) switch
        {
            0 => $"add {RegisterName(destination)}, {source}",
            1 => $"cmp {RegisterName(destination)}, {source}",
            2 => 0x46C0 == first ? "nop" : $"mov {RegisterName(destination)}, {source}",
            _ => 0 != (first & 7) ? null : $"{(0 == (first & 0x80) ? "bx" : "blx")} {source}",
        };
    }

    private static string? Miscellaneous(ushort first)
    {
        int registers = first & 0xFF | (0 == (first & 0x100) ? 0 : 0 == (first & 0x800) ? 1 << 14 : 1 << 15);
        return (first >> 8) switch
        {
            0xB0 => $"{(0 == (first & 0x80) ? "add" : "sub")} sp, #{4 * (first & 0x7F)}",
            0xB2 => $"{Extensions[first >> 6 & 3]} r{first & 7}, r{first >> 3 & 7}",
            0xB4 or 0xB5 when 0 != registers => $"push {List(registers)}",
            0xBC or 0xBD when 0 != registers => $"pop {List(registers)}",
            0xBA when Reversals[first >> 6 & 3] is { } name => $"{name} r{first & 7}, r{first >> 3 & 7}",
            0xBE => $"bkpt 0x{first & 0xFF:x4}",
            _ => first switch { 0xB662 => "cpsie i", 0xB672 => "cpsid i", 0xBF00 => "nop", 0xBF10 => "yield", 0xBF20 => "wfe", 0xBF30 => "wfi", 0xBF40 => "sev", _ => null },
        };
    }

    private static string List(int registers) => $"{{{string.Join(", ", Enumerable.Range(0, 16).Where(n => 0 != (registers >> n & 1)).Select(RegisterName))}}}";

    private static string? Wide(ushort first, ushort second, uint address)
    {
        if (0xD000 == (second & 0xD000))
        {
            uint sign = (uint)(first >> 10 & 1), high = ~((uint)(second >> 13 & 1) ^ sign) & 1, next = ~((uint)(second >> 11 & 1) ^ sign) & 1;
            uint distance = (0 == sign ? 0 : 0xFF00_0000) | high << 23 | next << 22 | (uint)(first & 0x3FF) << 12 | (uint)(second & 0x7FF) << 1;
            return $"bl {address + 4 + distance:x}";
        }
        string? special = ArmAssembler.SpecialRegisters.FirstOrDefault(register => (second & 0xFF) == register.Value).Key?.ToUpperInvariant();
        return (first, second) switch
        {
            (0xF3BF, >= 0x8F40 and <= 0x8F6F) => $"{((second >> 4 & 0xF) switch { 4 => "dsb", 5 => "dmb", _ => "isb" })} {ArmAssembler.Barriers[second & 0xF]}",
            (0xF3EF, _) when 0x8000 == (second & 0xF000) && null != special => $"mrs {RegisterName(second >> 8 & 15)}, {special}",
            _ when 0xF380 == (first & 0xFFF0) && 0x8800 == (second & 0xFF00) && null != special => $"msr {special}, {RegisterName(first & 15)}",
            _ => null,
        };
    }
}
