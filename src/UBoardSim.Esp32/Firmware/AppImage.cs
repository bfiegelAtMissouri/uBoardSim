// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace UBoardSim.Esp32.Firmware;

/// <summary>What a chip's program images need: its chip ID, the address ranges the cache maps from flash, and where
/// its ROM looks for the bootloader.</summary>
/// <param name="Name">The chip's name, for messages.</param>
/// <param name="ChipId">The image header's chip ID (esptool's IMAGE_CHIP_ID).</param>
/// <param name="FlashRanges">The address ranges mapped from flash (instruction and data), as [start, end).</param>
/// <param name="BootloaderOffset">The flash offset of the second-stage bootloader.</param>
/// <param name="MaxRevision">The highest chip revision (major * 100 + minor) that ESP-IDF builds for the chip accept
/// by default, which an image made from an ELF file declares.</param>
public sealed record EspChip(string Name, ushort ChipId, IReadOnlyList<(uint Start, uint End)> FlashRanges,
    uint BootloaderOffset, ushort MaxRevision)
{
    /// <summary>The ESP32-S3: its data and instruction buses map flash at 0x3C000000 and 0x42000000.</summary>
    public static readonly EspChip Esp32S3 = new("ESP32-S3", 9, [(0x3C00_0000, 0x3E00_0000), (0x4200_0000, 0x4400_0000)],
        0, 99);

    /// <summary>The ESP32: its data and instruction buses map flash at 0x3F400000 and 0x400D0000; the bootloader is at
    /// 0x1000.</summary>
    public static readonly EspChip Esp32 = new("ESP32", 0, [(0x3F40_0000, 0x3F80_0000), (0x400D_0000, 0x4040_0000)],
        0x1000, 399);

    /// <summary>The ESP32-S2: its data and instruction buses map flash at 0x3F000000 and 0x40080000; the bootloader is
    /// at 0x1000. The highest revision, v1.99, is what an ESP-IDF 6.0 build for the chip writes.</summary>
    public static readonly EspChip Esp32S2 = new("ESP32-S2", 2, [(0x3F00_0000, 0x3FF8_0000), (0x4008_0000, 0x4080_0000)],
        0x1000, 199);

    /// <summary>The ESP32-C3: its data and instruction buses map flash at 0x3C000000 and 0x42000000 (8 MB each); the
    /// bootloader is at 0. The highest revision, v1.99, is ESP-IDF's default for the chip as remembered, not checked
    /// against an ESP-IDF build here.</summary>
    public static readonly EspChip Esp32C3 = new("ESP32-C3", 5, [(0x3C00_0000, 0x3C80_0000), (0x4200_0000, 0x4280_0000)],
        0, 199);

    /// <summary>The ESP32-C6: one bus maps 16 MB of flash at 0x42000000; the bootloader is at 0. The highest revision, v0.99, is the
    /// one esptool gives a chip of major revision 0, as Arduino's builds for it do.</summary>
    public static readonly EspChip Esp32C6 = new("ESP32-C6", 13, [(0x4200_0000, 0x4300_0000)], 0, 99);

    public bool IsFlashAddress(uint address) => FlashRanges.Any(r => r.Start <= address && r.End > address);
}

/// <summary>
/// An ESP-IDF program image: the format of a bootloader or an application in flash, as Espressif's esptool writes it
/// (a header with its extended part, segments of load address and data, a checksum byte, and a SHA-256 digest).
/// <see cref="FromElf"/> makes an application image from a linked ELF file as esptool's elf2image does.
/// </summary>
public static class AppImage
{
    public const byte Magic = 0xE9;
    public const int HeaderSize = 24;

    /// <summary>The magic word of the application description, which ESP-IDF puts first in an application's first
    /// segment (esp_app_desc_t), so an application image has it at offset 0x20 and a bootloader does not.</summary>
    public const uint AppDescriptionMagic = 0xABCD5432;

    const int SegmentHeaderSize = 8;
    const int FlashAlign = 0x10000;

    public sealed record Segment(uint Address, byte[] Data);

    /// <summary>Whether <paramref name="image"/> starts with an image header.</summary>
    public static bool IsImage(ReadOnlySpan<byte> image) => HeaderSize <= image.Length && Magic == image[0];

    /// <summary>Whether <paramref name="image"/> is an application image (it holds an application description).</summary>
    public static bool IsApplication(ReadOnlySpan<byte> image) =>
        IsImage(image) && 0x24 <= image.Length && AppDescriptionMagic == BinaryPrimitives.ReadUInt32LittleEndian(image[0x20..]);

    /// <summary>The chip ID in an image's extended header.</summary>
    public static ushort ChipId(ReadOnlySpan<byte> image) => BinaryPrimitives.ReadUInt16LittleEndian(image[12..]);

    /// <summary>The segments of an image.</summary>
    public static IReadOnlyList<Segment> Segments(ReadOnlySpan<byte> image)
    {
        if (!IsImage(image)) throw new InvalidDataException("Not an ESP program image.");
        var segments = new List<Segment>();
        int at = HeaderSize;
        for (int n = 0; image[1] > n; ++n)
        {
            if (image.Length < at + SegmentHeaderSize) throw new InvalidDataException("The image ends inside a segment.");
            uint address = BinaryPrimitives.ReadUInt32LittleEndian(image[at..]);
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(image[(at + 4)..]);
            at += SegmentHeaderSize;
            if (0 > length || image.Length < at + length) throw new InvalidDataException("The image ends inside a segment.");
            segments.Add(new Segment(address, image.Slice(at, length).ToArray()));
            at += length;
        }
        return segments;
    }

    /// <summary>
    /// Makes an application image from a linked ELF file, as esptool's elf2image does by default: the allocated
    /// sections with contents, sorted by address and adjacent ones merged; each segment that the cache maps from flash
    /// placed so that its data's offset in the image and its address agree modulo 64 KB (with RAM segments, or zeros,
    /// as padding before it); a checksum; and a SHA-256 digest.
    /// </summary>
    /// <param name="flashMode">The header's SPI mode: 0 QIO, 1 QOUT, 2 DIO, 3 DOUT.</param>
    /// <param name="flashSizeAndFrequency">The header's byte of flash size (high nibble) and frequency (low nibble).
    /// </param>
    public static byte[] FromElf(ElfImage elf, EspChip chip, byte flashMode = 2, byte flashSizeAndFrequency = 0x2F)
    {
        var sorted = elf.ProgramSections.OrderBy(s => s.Address).Select(s => new Segment(s.Address, s.Data)).ToList();
        if (0 == sorted.Count) throw new InvalidDataException("The ELF file has no program sections.");
        var merged = new List<Segment> { sorted[0] };
        foreach (var segment in sorted.Skip(1))
        {
            var last = merged[^1];
            if (last.Address + last.Data.Length == segment.Address
                && chip.IsFlashAddress(last.Address) == chip.IsFlashAddress(segment.Address))
                merged[^1] = new Segment(last.Address, [.. last.Data, .. segment.Data]);
            else
                merged.Add(segment);
        }
        var flash = new Queue<Segment>(merged.Where(s => chip.IsFlashAddress(s.Address)));
        var ram = new List<Segment>(merged.Where(s => !chip.IsFlashAddress(s.Address)));

        using var output = new MemoryStream();
        output.Write(new byte[HeaderSize]);
        byte checksum = 0xEF;
        int count = 0;
        void Write(uint address, byte[] data)
        {
            int padded = (data.Length + 3) & ~3;
            Span<byte> header = stackalloc byte[SegmentHeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(header, address);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)padded);
            output.Write(header);
            output.Write(data);
            output.Write(new byte[padded - data.Length]);
            foreach (byte b in data) checksum ^= b;
            ++count;
        }
        while (0 < flash.Count)
        {
            var segment = flash.Peek();
            int pad = PaddingBefore(segment.Address, (int)output.Position);
            if (0 < pad)
            {
                // Fill the gap with the start of the first RAM segment if there is one, else with zeros.
                if (0 < ram.Count && SegmentHeaderSize < pad)
                {
                    var first = ram[0];
                    int take = Math.Min(pad, first.Data.Length);
                    Write(first.Address, first.Data[..take]);
                    if (first.Data.Length == take) ram.RemoveAt(0);
                    else ram[0] = new Segment(first.Address + (uint)take, first.Data[take..]);
                }
                else
                {
                    Write(0, new byte[pad]);
                }
                continue;
            }
            Write(segment.Address, segment.Data);
            flash.Dequeue();
        }
        foreach (var segment in ram) Write(segment.Address, segment.Data);

        // The checksum is the last byte of a 16-byte block.
        int position = (int)output.Position;
        output.Write(new byte[15 - position % 16]);
        output.WriteByte(checksum);
        var image = output.ToArray();
        image[0] = Magic;
        image[1] = (byte)count;
        image[2] = flashMode;
        image[3] = flashSizeAndFrequency;
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(4), elf.Entry);
        image[8] = 0xEE;                                                // no write-protect pin
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(12), chip.ChipId);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(17), chip.MaxRevision);
        image[23] = 1;                                                  // a SHA-256 digest follows
        return [.. image, .. SHA256.HashData(image)];
    }

    /// <summary>The padding to write at <paramref name="position"/> so that a flash segment for
    /// <paramref name="address"/> written next has its data at the same offset modulo 64 KB as its address (esptool's
    /// get_alignment_data_needed).</summary>
    static int PaddingBefore(uint address, int position)
    {
        int alignPast = (int)(address % FlashAlign) - SegmentHeaderSize;
        int pad = FlashAlign - position % FlashAlign + alignPast;
        if (0 == pad || FlashAlign == pad) return 0;
        pad -= SegmentHeaderSize;
        if (0 > pad) pad += FlashAlign;
        return pad;
    }
}
