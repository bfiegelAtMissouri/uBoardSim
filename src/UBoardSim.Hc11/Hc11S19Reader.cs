// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Hc11;

/// <summary>What is wrong with an S-record file, with the line it is on.</summary>
public sealed class S19Exception(int lineNumber, string message) : Exception(0 < lineNumber ? $"Line {lineNumber}: {message}" : message);

/// <summary>An S-record file's bytes in runs, in the file's order.</summary>
/// <param name="Runs">Each run's address and bytes; a record that goes on where the one before ended is in the same run.</param>
/// <param name="StartAddress">The address in the last record, or null when it is 0, as many assemblers write it.</param>
public sealed record S19File(IReadOnlyList<(int Address, byte[] Bytes)> Runs, int? StartAddress);

/// <summary>
/// Reads Motorola S-records. Each is the letter S, a digit for the type, two digits for the number of bytes that follow, the address,
/// the data, and the ones' complement of the sum of all of them from the count on.
/// </summary>
public static class Hc11S19Reader
{
    /// <exception cref="S19Exception">A record is malformed, its sum is wrong, or the file has no end record.</exception>
    public static S19File Read(string text)
    {
        var runs = new List<(int Address, List<byte> Bytes)>();
        int number = 0;
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()))
        {
            ++number;
            if (0 == line.Length) continue;
            if ('S' != char.ToUpperInvariant(line[0])) throw new S19Exception(number, "a record must start with S");
            byte[] record = Bytes(line, number);
            int type = line[1] - '0', addressLength = type switch { 0 or 1 or 5 or 9 => 2, 2 or 6 or 8 => 3, 3 or 7 => 4, _ => throw new S19Exception(number, $"S{line[1]} is not a type of record") };
            if (addressLength + 2 > record.Length) throw new S19Exception(number, "the record is too short");
            long address = record.Skip(1).Take(addressLength).Aggregate(0L, (value, part) => value << 8 | part);
            byte[] data = record[(1 + addressLength)..^1];
            if (type is 7 or 8 or 9) return new S19File(runs.Select(run => (run.Address, run.Bytes.ToArray())).ToList(), 0 < address && 0xFFFF >= address ? (int)address : null);
            if (type is 0 or 5 or 6 || 0 == data.Length) continue;
            if (0x10000 < address + data.Length) throw new S19Exception(number, $"the 68HC11 has no address ${address + data.Length - 1:X}");
            if (0 < runs.Count && runs[^1].Address + runs[^1].Bytes.Count == address) runs[^1].Bytes.AddRange(data);
            else runs.Add(((int)address, [.. data]));
        }
        throw new S19Exception(0, "The file has no end record (S9); it may be cut off.");
    }

    /// <summary>A record's bytes from the count to the sum, which must be right.</summary>
    private static byte[] Bytes(string line, int number)
    {
        if (4 > line.Length || 0 != line.Length % 2) throw new S19Exception(number, "the record is cut off");
        var bytes = new byte[line.Length / 2 - 1];
        for (int k = 0; bytes.Length > k; ++k)
        {
            string digits = line.Substring(2 + 2 * k, 2);
            if (!byte.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[k]))
                throw new S19Exception(number, $"\"{digits}\" is not a hexadecimal byte");
        }
        if (bytes.Length != bytes[0] + 1) throw new S19Exception(number, $"the record says {bytes[0]} bytes, but has {bytes.Length - 1}");
        int expected = ~bytes[..^1].Sum(value => value) & 0xFF;
        return expected == bytes[^1] ? bytes : throw new S19Exception(number, $"the record's sum is {bytes[^1]:X2}, but its bytes give {expected:X2}");
    }
}
