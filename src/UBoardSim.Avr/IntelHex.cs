// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel

using System.Globalization;

namespace UBoardSim.Avr;

/// <summary>An error in an Intel HEX file, with the 1-based line number where it was found.</summary>
public sealed class IntelHexException(int lineNumber, string message)
    : Exception(0 < lineNumber ? $"Line {lineNumber}: {message}" : message)
{
    /// <summary>The 1-based line number, or 0 for an error about the whole file.</summary>
    public int LineNumber { get; } = lineNumber;
}

/// <summary>A run of data bytes from an Intel HEX file and the byte address where they go.</summary>
public sealed record IntelHexBlock(int Address, byte[] Bytes);

/// <summary>
/// Reads Intel HEX files, the format avr-objcopy, the Arduino IDE, and Microchip Studio write for flash images.
/// Each record is <c>:LLAAAATT[DD...]CC</c>: byte count, 16-bit address, record type, data, and a checksum that
/// makes the sum of all the record's bytes 0 modulo 256.
/// </summary>
public static class IntelHex
{
    private const int DataRecord = 0x00;
    private const int EndOfFileRecord = 0x01;
    private const int ExtendedSegmentAddressRecord = 0x02;
    private const int StartSegmentAddressRecord = 0x03;
    private const int ExtendedLinearAddressRecord = 0x04;
    private const int StartLinearAddressRecord = 0x05;

    /// <summary>
    /// Parses <paramref name="text"/> and returns its data records in file order, with full byte addresses (the
    /// extended segment and extended linear address records applied). Start address records (types 03 and 05) are
    /// accepted: an AVR always starts at the reset vector. Lines after the end-of-file record are ignored.
    /// </summary>
    /// <exception cref="IntelHexException">A record is malformed, its checksum is wrong, its type is unknown, or the
    /// file has no end-of-file record.</exception>
    public static IReadOnlyList<IntelHexBlock> Parse(string text) => Parse(text, out _);

    /// <summary>Parses <paramref name="text"/> as <see cref="Parse(string)"/> does, and gives the program's start address from a
    /// record of type 03 or 05; null when the file has none.</summary>
    /// <exception cref="IntelHexException">As for <see cref="Parse(string)"/>.</exception>
    public static IReadOnlyList<IntelHexBlock> Parse(string text, out int? startAddress)
    {
        startAddress = null;
        var blocks = new List<IntelHexBlock>();
        int addressOffset = 0;
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; ++index)
        {
            int lineNumber = index + 1;
            string line = lines[index].Trim();
            if (0 == line.Length)
            {
                continue;
            }
            byte[] record = DecodeRecord(line, lineNumber);
            int count = record[0];
            int address = (record[1] << 8) | record[2];
            int type = record[3];
            var data = record.AsSpan(4, count);

            switch (type)
            {
                case DataRecord:
                    blocks.Add(new IntelHexBlock(addressOffset + address, data.ToArray()));
                    break;
                case EndOfFileRecord:
                    return blocks;
                case ExtendedSegmentAddressRecord:
                    RequireLength(type, count, 2, lineNumber);
                    addressOffset = ((data[0] << 8) | data[1]) << 4;
                    break;
                case ExtendedLinearAddressRecord:
                    RequireLength(type, count, 2, lineNumber);
                    addressOffset = ((data[0] << 8) | data[1]) << 16;
                    break;
                case StartSegmentAddressRecord:
                case StartLinearAddressRecord:
                    RequireLength(type, count, 4, lineNumber);
                    int upper = (data[0] << 8) | data[1], lower = (data[2] << 8) | data[3];
                    startAddress = StartSegmentAddressRecord == type ? (upper << 4) + lower : (upper << 16) | lower;
                    break;
                default:
                    throw new IntelHexException(lineNumber, $"Unknown record type {type:X2}.");
            }
        }
        throw new IntelHexException(0, "The file has no end-of-file record (:00000001FF); it may be cut off.");
    }

    /// <summary>
    /// Parses <paramref name="text"/> and writes its data into the CPU's program memory. Flash that the file does
    /// not cover keeps its current contents. Returns the number of bytes written.
    /// </summary>
    /// <exception cref="IntelHexException">The file is not valid Intel HEX, or its data does not fit in flash.</exception>
    public static int Load(string text, AvrCpu cpu)
    {
        var blocks = Parse(text);
        foreach (var block in blocks)
        {
            if (block.Address + block.Bytes.Length > cpu.ProgramBytesLength)
            {
                throw new IntelHexException(0,
                    $"Data at 0x{block.Address:X4}-0x{block.Address + block.Bytes.Length - 1:X4} does not fit in "
                    + $"{cpu.ProgramBytesLength} bytes of flash.");
            }
        }
        int written = 0;
        foreach (var block in blocks)
        {
            cpu.LoadProgramBytes(block.Bytes, block.Address);
            written += block.Bytes.Length;
        }
        return written;
    }

    /// <summary>
    /// The flash's programmed contents as Intel HEX (<see cref="Write"/>): each 16-byte line that holds anything but
    /// erased bytes (0xFF), with runs of such lines joined into blocks. An erased flash gives only the end-of-file
    /// record.
    /// </summary>
    public static string WriteFlash(ushort[] programMemory)
    {
        var blocks = new List<IntelHexBlock>();
        var current = new List<byte>();
        int currentStart = 0;
        for (int line = 0; 2 * programMemory.Length > line; line += 16)
        {
            var bytes = new byte[Math.Min(16, 2 * programMemory.Length - line)];
            for (int index = 0; bytes.Length > index; ++index)
            {
                int address = line + index;
                bytes[index] = (byte)(programMemory[address >> 1] >> (8 * (address & 1)));
            }
            if (bytes.All(value => 0xFF == value))
            {
                if (0 < current.Count)
                {
                    blocks.Add(new IntelHexBlock(currentStart, current.ToArray()));
                    current.Clear();
                }
                continue;
            }
            if (0 == current.Count)
            {
                currentStart = line;
            }
            current.AddRange(bytes);
        }
        if (0 < current.Count)
        {
            blocks.Add(new IntelHexBlock(currentStart, current.ToArray()));
        }
        return Write(blocks);
    }

    /// <summary>
    /// Writes <paramref name="blocks"/> as Intel HEX in the layout avr-objcopy uses: data records of up to 16 bytes,
    /// uppercase digits, a record break at each 64 KB boundary with an extended segment address record (type 02) for
    /// data above 64 KB, and the end-of-file record. Lines end with "\n".
    /// </summary>
    public static string Write(IEnumerable<IntelHexBlock> blocks)
    {
        var text = new System.Text.StringBuilder();
        int currentSegmentBase = 0;
        foreach (var block in blocks)
        {
            int offset = 0;
            while (offset < block.Bytes.Length)
            {
                int address = block.Address + offset;
                int segmentBase = address & ~0xFFFF;
                if (segmentBase != currentSegmentBase)
                {
                    int segment = segmentBase >> 4;
                    AppendRecord(text, 0, ExtendedSegmentAddressRecord, [(byte)(segment >> 8), (byte)segment]);
                    currentSegmentBase = segmentBase;
                }
                int count = Math.Min(16, Math.Min(block.Bytes.Length - offset, segmentBase + 0x10000 - address));
                AppendRecord(text, address & 0xFFFF, DataRecord, block.Bytes.AsSpan(offset, count));
                offset += count;
            }
        }
        AppendRecord(text, 0, EndOfFileRecord, []);
        return text.ToString();
    }

    private static void AppendRecord(System.Text.StringBuilder text, int address, int type, ReadOnlySpan<byte> data)
    {
        int sum = data.Length + (address >> 8) + (address & 0xFF) + type;
        text.Append(':').Append(data.Length.ToString("X2", CultureInfo.InvariantCulture))
            .Append(address.ToString("X4", CultureInfo.InvariantCulture))
            .Append(type.ToString("X2", CultureInfo.InvariantCulture));
        foreach (byte b in data)
        {
            text.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            sum += b;
        }
        text.Append(((0x100 - (sum & 0xFF)) & 0xFF).ToString("X2", CultureInfo.InvariantCulture)).Append('\n');
    }

    /// <summary>Decodes one record line into its bytes (count, address, type, data, checksum) and checks it.</summary>
    private static byte[] DecodeRecord(string line, int lineNumber)
    {
        if (':' != line[0])
        {
            throw new IntelHexException(lineNumber, "A record must start with ':'.");
        }
        string hex = line[1..];
        if (0 != hex.Length % 2)
        {
            throw new IntelHexException(lineNumber, "The record has an odd number of hexadecimal digits.");
        }
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; ++i)
        {
            if (!byte.TryParse(hex.AsSpan(2 * i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture,
                    out bytes[i]))
            {
                throw new IntelHexException(lineNumber, $"\"{hex.Substring(2 * i, 2)}\" is not a hexadecimal byte.");
            }
        }
        if (bytes.Length < 5)
        {
            throw new IntelHexException(lineNumber, "The record is too short.");
        }
        int count = bytes[0];
        if (bytes.Length != count + 5)
        {
            throw new IntelHexException(lineNumber,
                $"The byte count says {count} data bytes, but the record has {bytes.Length - 5}.");
        }
        int sum = 0;
        foreach (byte b in bytes)
        {
            sum += b;
        }
        if (0 != (sum & 0xFF))
        {
            int expected = (0x100 - ((sum - bytes[^1]) & 0xFF)) & 0xFF;
            throw new IntelHexException(lineNumber,
                $"Checksum error: the record has {bytes[^1]:X2}, but its bytes give {expected:X2}.");
        }
        return bytes;
    }

    private static void RequireLength(int type, int count, int required, int lineNumber)
    {
        if (required != count)
        {
            throw new IntelHexException(lineNumber,
                $"A type {type:X2} record has {required} data bytes, not {count}.");
        }
    }
}
