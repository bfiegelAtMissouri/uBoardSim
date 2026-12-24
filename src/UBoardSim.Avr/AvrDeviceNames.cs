// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Avr;

/// <summary>One named bit of an I/O register, such as PORTB5 at bit 5.</summary>
public sealed record AvrRegisterBitName(string Name, int Bit);

/// <summary>An I/O register's name, its data-space address, its size in bytes, and its named bits.</summary>
public sealed record AvrRegisterName(string Name, int Address, int Size, IReadOnlyList<AvrRegisterBitName> Bits);

/// <summary>
/// The names avr-libc's &lt;avr/io.h&gt; gives an assembly program for one chip: its registers, their bits, its
/// interrupt vectors, and its memory sizes, as preprocessor macros in the header's own form, so that a program reads
/// the same here and in the AVR toolchain. The text is a line "NAME body" for each macro, in the header's order, in
/// which a register's bits follow it (tools/gen_avr_device_names.py).
/// </summary>
public sealed class AvrDeviceNames
{
    private static readonly Regex Register = new(@"^_SFR_(IO|MEM)(8|16)\s*\(\s*(0[xX][0-9A-Fa-f]+|\d+)\s*\)$", RegexOptions.CultureInvariant);

    private readonly List<AvrRegisterName> registers = [];

    /// <summary>The macros' bodies by name.</summary>
    public IReadOnlyDictionary<string, string> Macros { get; }

    /// <summary>The I/O registers, in the header's order.</summary>
    public IReadOnlyList<AvrRegisterName> Registers => registers;

    /// <summary>The data-space address of I/O register 0, avr-libc's __SFR_OFFSET: 0x20, or 0 on a chip with the AVRxt core.</summary>
    public int IoOffset => registers.Find(register => "SREG" == register.Name) is { } status ? status.Address - 0x3F : 0x20;

    public AvrDeviceNames(string text)
    {
        var macros = new Dictionary<string, string>(StringComparer.Ordinal);
        List<AvrRegisterBitName>? bits = null;
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.TrimEnd('\r');
            int space = trimmed.IndexOf(' ');
            string name = 0 > space ? trimmed : trimmed[..space], body = 0 > space ? "" : trimmed[(space + 1)..].Trim();
            macros[name] = body;
            if (Register.Match(body) is { Success: true } match)
            {
                string number = match.Groups[3].Value;
                int address = number.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? int.Parse(number[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                    : int.Parse(number, CultureInfo.InvariantCulture);
                bits = [];
                registers.Add(new AvrRegisterName(name, "IO" == match.Groups[1].Value ? address + 0x20 : address,
                    "16" == match.Groups[2].Value ? 2 : 1, bits));
            }
            else if (null != bits && int.TryParse(body.Trim('(', ')'), NumberStyles.None, CultureInfo.InvariantCulture, out int bit) && 8 > bit)
            {
                bits.Add(new AvrRegisterBitName(name, bit));
            }
            else
            {
                bits = null;
            }
        }
        Macros = macros;
    }
}
