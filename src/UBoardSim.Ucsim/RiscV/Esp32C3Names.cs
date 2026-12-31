// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The names ESP-IDF's headers give an assembly program for the ESP32-C3's registers and their fields, as preprocessor
/// macros in the headers' own form (tools/gen_esp32c3_register_names.py), so that a program reads the same here and in
/// ESP-IDF.
/// </summary>
internal static class Esp32C3Names
{
    public static readonly ChipHeaders Headers = new("UBoardSim.Ucsim.esp32c3.names", "soc/");

    private static List<long?> Values(string file, IEnumerable<string> expressions) => ChipHeaders.Values(RiscVAssembler.Language, file, expressions);

    private static readonly Regex RegisterMacro = new(@"^(\w+)_REG(\(i\))? ", RegexOptions.CultureInvariant);

    /// <summary>The registers a header names, by address, each with its fields; <paramref name="instance"/> chooses among
    /// peripherals of a kind (UART0 and UART1).</summary>
    public static List<ChipRegister> Registers(string file, int instance = 0)
    {
        var found = new List<(string Name, string Expression, List<string> Fields)>();
        foreach (string definition in Headers.OwnDefinitions(file))
        {
            if (RegisterMacro.Match(definition) is { Success: true } match)
            {
                // SPI's base is a C conditional, which the assembler does not take: the chip has one such peripheral, SPI2.
                found.Add((match.Groups[1].Value, definition.Contains("REG_SPI_BASE(i)", StringComparison.Ordinal)
                    ? definition[match.Length..].Replace("REG_SPI_BASE(i)", "DR_REG_SPI2_BASE", StringComparison.Ordinal) : $"{match.Groups[1].Value}_REG{(match.Groups[2].Success ? $"({instance})" : "")}", []));
            }
            else if (0 < found.Count && definition.Split(' ')[0] is { } name && name.EndsWith("_S", StringComparison.Ordinal))
            {
                found[^1].Fields.Add(name[..^2]);
            }
        }
        var addresses = Values(file, found.Select(register => register.Expression));
        var fields = found.SelectMany(register => register.Fields).ToList();
        var bits = Values(file, fields.SelectMany(name => new[] { name + "_S", name + "_V" }));
        var registers = new List<ChipRegister>();
        int next = 0;
        for (int i = 0; found.Count > i; ++i)
        {
            var list = new List<ChipField>();
            foreach (string name in found[i].Fields)
            {
                if (bits[2 * next] is long bit && bits[2 * next + 1] is long values)
                {
                    list.Add(new ChipField(name, (int)bit, System.Numerics.BitOperations.PopCount((uint)values)));
                }
                ++next;
            }
            if (addresses[i] is long address)
            {
                registers.Add(new ChipRegister(found[i].Name, (uint)address, list.OrderBy(field => field.Bit).ToList()));
            }
        }
        return registers.OrderBy(register => register.Address).DistinctBy(register => register.Address).ToList();
    }

    /// <summary>An address as the guide and the messages write it.</summary>
    public static string Hex(long address) => "0x" + address.ToString("X8", CultureInfo.InvariantCulture);
}
