// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The sections.</summary>
public abstract partial class GnuAssembler
{
    private readonly SectionHistory<GnuSection> history = new(GnuSection.Text);

    protected GnuSection Current
    {
        get => history.Current;
        private set => history.Current = value;
    }

    /// <summary>The part of memory for a section by its name, or, for a name of the program's own, by its flags: "ax" code, "aw"
    /// variables, and "a" constants.</summary>
    private GnuSection NamedSection(List<string> args)
    {
        AssemblyData.CheckSection(args);
        string name = 0 < args.Count ? args[0].Trim('"') : "";
        if (0 == name.Length)
        {
            throw new AssemblerException(".section needs a name: .text, .rodata, .data, .bss, or one of your own with flags, such as .section .tables, \"a\"");
        }
        if (SectionNamed(name) is { } known) return known;
        bool isRtc = name.StartsWith(".rtc", StringComparison.Ordinal);
        bool isRamCode = name.StartsWith(".iram", StringComparison.Ordinal);
        if ((isRamCode && 0 == layout.RamTextStart) || (isRtc && 0 == layout.RtcStart))
        {
            throw new AssemblerException($"section {name} is not supported: uCSim puts code in flash (.text) and variables in SRAM (.data and .bss)");
        }
        if (name.StartsWith(".dram", StringComparison.Ordinal)) return GnuSection.Data;
        if (name.StartsWith(".noinit", StringComparison.Ordinal)) return GnuSection.Bss;
        string flags = 1 < args.Count ? args[1].Trim('"') : "";
        if (isRamCode)
        {
            return flags.Contains('a') ? GnuSection.RamText
                : throw new AssemblerException($"section {name} needs flags, or the chip does not get it: .section {name}, \"ax\"");
        }
        if (isRtc) return RtcSection(name, flags);
        if (!flags.Contains('a'))
        {
            throw new AssemblerException($"section {name} needs flags, or the chip does not get it: .section {name}, \"a\" for constants, \"aw\" for variables, or \"ax\" for code");
        }
        return flags.Contains('x') ? GnuSection.Text : !flags.Contains('w') ? GnuSection.ReadOnly
            : args.Skip(2).Any(arg => arg.EndsWith("nobits", StringComparison.Ordinal)) ? GnuSection.Bss : GnuSection.Data;
    }

    /// <summary>The part of RTC memory for a section by its name.</summary>
    private static GnuSection RtcSection(string name, string flags)
    {
        bool Is(string known) => known == name || name.StartsWith(known + ".", StringComparison.Ordinal);
        var (section, needed) = Is(".rtc.text") ? (GnuSection.RtcText, "ax") : Is(".rtc.data") ? (GnuSection.RtcData, "aw")
            : Is(".rtc.rodata") ? (GnuSection.RtcData, "a") : Is(".rtc.bss") ? (GnuSection.RtcBss, "aw")
            : Is(".rtc_noinit") ? (GnuSection.RtcNoInit, "aw")
            : throw new AssemblerException($"section {name} is not supported: RTC memory's are .rtc.text for code, .rtc.data and .rtc.rodata for values, .rtc.bss for variables that start at 0, and .rtc_noinit for variables that keep their values in a reset");
        return flags.Contains('a') ? section
            : throw new AssemblerException($"section {name} needs flags, or the chip does not get it: .section {name}, \"{needed}\"");
    }
}
