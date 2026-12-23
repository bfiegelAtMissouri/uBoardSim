// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The names the pico-sdk's headers give an assembly program for the RP2040's registers and their fields, as preprocessor macros
/// in the headers' own form (tools/gen_rp2040_register_names.py), so that a program reads the same here and with the pico-sdk.
/// </summary>
internal static class Rp2040Names
{
    public static readonly ChipHeaders Headers = new("UBoardSim.Ucsim.rp2040.names", "hardware/");

    /// <summary>The registers a header names, by address, each with its fields, for the peripheral at
    /// <paramref name="address"/>. A field's name is without the register's.</summary>
    public static List<ChipRegister> Registers(string file, uint address)
    {
        const string Offset = "_OFFSET", Low = "_LSB", High = "_MSB";
        var values = new Dictionary<string, uint>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (string definition in Headers.OwnDefinitions(file))
        {
            string[] parts = definition.Split(' ');
            if (2 != parts.Length || !(parts[0].EndsWith(Offset, StringComparison.Ordinal) || parts[0].EndsWith(Low, StringComparison.Ordinal) || parts[0].EndsWith(High, StringComparison.Ordinal))) continue;
            string number = parts[1].Replace("_u(", "").TrimEnd(')');
            values[parts[0]] = number.StartsWith("0x", StringComparison.Ordinal) ? Convert.ToUInt32(number, 16) : uint.Parse(number, System.Globalization.CultureInfo.InvariantCulture);
            names.Add(parts[0]);
        }
        var registers = new List<ChipRegister>();
        for (int i = 0; names.Count > i; ++i)
        {
            if (!names[i].EndsWith(Offset, StringComparison.Ordinal)) continue;
            string register = names[i][..^Offset.Length];
            var fields = new List<ChipField>();
            for (int k = i + 1; names.Count > k && !names[k].EndsWith(Offset, StringComparison.Ordinal); ++k)
            {
                string field = names[k][..^4];
                if (!names[k].EndsWith(Low, StringComparison.Ordinal) || !field.StartsWith(register + "_", StringComparison.Ordinal)) continue;
                int low = (int)values[names[k]];
                fields.Add(new ChipField(field[(register.Length + 1)..], low, (int)values.GetValueOrDefault(field + High) + 1 - low));
            }
            registers.Add(new ChipRegister(register, address + values[names[i]], fields.OrderBy(field => field.Bit).ToList()));
        }
        return registers.OrderBy(register => register.Address).ToList();
    }
}
