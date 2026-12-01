// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UBoardSim.Esp32.Firmware;

/// <summary>Bytes to write into flash at an offset, the file they came from, and whether they are a file system image
/// (which a flashing tool writes separately, as PlatformIO's uploadfs and FluidNC's install-fs do).</summary>
public sealed record FlashPart(uint Offset, byte[] Data, string Source, bool FileSystem = false);

/// <summary>What to write into a board's flash to run a program, and a sentence that says what it is.</summary>
public sealed record FlashPlan(IReadOnlyList<FlashPart> Parts, string Description);

/// <summary>
/// Works out what to write into flash from the files a build makes, as a flashing tool would:
/// <list type="bullet">
/// <item>a whole flash image (Arduino's <c>.merged.bin</c>, or a <c>.bin</c> from a firmware download such as
/// CircuitPython's) with the bootloader at the chip's bootloader offset, written at 0;</item>
/// <item>an application image (Arduino's <c>sketch.ino.bin</c>, PlatformIO's <c>firmware.bin</c>, ESP-IDF's
/// <c>build/project.bin</c>), written into the partition table's first application partition with the bootloader
/// and partition table found beside it;</item>
/// <item>a linked ELF file (<c>sketch.ino.elf</c>, <c>firmware.elf</c>), made into an application image as esptool
/// does and placed the same way;</item>
/// <item>ESP-IDF's <c>flasher_args.json</c>, whose files are written at the offsets it lists.</item>
/// </list>
/// The files beside one are named as Arduino (<c>sketch.ino.bootloader.bin</c>, <c>sketch.ino.partitions.bin</c>),
/// PlatformIO (<c>bootloader.bin</c>, <c>partitions.bin</c>), and ESP-IDF (<c>bootloader/bootloader.bin</c>,
/// <c>partition_table/partition-table.bin</c>, or <c>flasher_args.json</c>) put them. A file system image beside an
/// application (PlatformIO's <c>littlefs.bin</c> or <c>spiffs.bin</c>, as FluidNC's releases ship one) is written
/// into the partition table's partition of that kind.
/// </summary>
public static class FlashLoader
{
    public const uint PartitionTableOffset = 0x8000;

    /// <summary>File system images PlatformIO builds, and the data partition subtype each goes into.</summary>
    static readonly (string File, byte Subtype)[] FileSystems = [("littlefs.bin", 0x82), ("littlefs.bin", 0x83), ("spiffs.bin", 0x82)];
    const int PartitionTableSize = 0xC00;

    /// <summary>A partition table entry.</summary>
    public sealed record Partition(string Label, byte Type, byte Subtype, uint Offset, uint Size);

    /// <summary>Reads the file at <paramref name="path"/> and the files beside it.</summary>
    /// <param name="fallback">A whole flash image whose bootloader and partition table an application image uses when
    /// none is beside it; null for none.</param>
    public static FlashPlan FromFile(string path, EspChip chip, int flashSize, byte[]? fallback = null)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        byte[]? Beside(string relative)
        {
            string file = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) ? File.ReadAllBytes(file) : null;
        }
        return Plan(Path.GetFileName(path), File.ReadAllBytes(path), Beside, chip, flashSize, fallback);
    }

    /// <summary>The plan for a file named <paramref name="name"/> holding <paramref name="bytes"/>.</summary>
    /// <param name="beside">Reads a file by its path relative to the folder the file is in; null if it is missing.
    /// </param>
    /// <param name="fallback">See <see cref="FromFile"/>.</param>
    /// <exception cref="InvalidDataException">The file cannot be run, with a sentence that says why.</exception>
    public static FlashPlan Plan(string name, byte[] bytes, Func<string, byte[]?> beside, EspChip chip, int flashSize,
        byte[]? fallback = null)
    {
        if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return FromFlasherArgs(name, bytes, beside, chip, flashSize);
        if (4 <= bytes.Length && 0x7F == bytes[0] && 'E' == bytes[1] && 'L' == bytes[2] && 'F' == bytes[3])
        {
            var elf = ElfImage.Parse(bytes);
            byte[] app = AppImage.FromElf(elf, chip);
            return PlaceApplication(name, app, Stem(name, ".elf"), beside, chip, flashSize, fallback,
                $"{name}, made into an application image");
        }
        if (IsWholeFlash(bytes, chip))
        {
            CheckChip(name, bytes.AsSpan((int)chip.BootloaderOffset), chip);
            if (flashSize < bytes.Length) throw new InvalidDataException($"{name} is {Size(bytes.Length)}, more than the board's {Size(flashSize)} of flash.");
            CheckTable(name, bytes.AsSpan((int)PartitionTableOffset), flashSize);
            return new FlashPlan([new FlashPart(0, bytes, name)], $"{name}, a whole flash image");
        }
        if (!AppImage.IsImage(bytes))
            throw new InvalidDataException($"{name} is not an ESP32 program: choose the .bin, .merged.bin, or .elf file the build made.");
        CheckChip(name, bytes, chip);
        if (!AppImage.IsApplication(bytes))
            throw new InvalidDataException($"{name} is a bootloader. Choose the application (.bin), the merged image (.merged.bin), or the .elf file.");
        return PlaceApplication(name, bytes, Stem(name, ".bin"), beside, chip, flashSize, fallback, name);
    }

    /// <summary>Whether an image holds a bootloader at the chip's bootloader offset and a partition table at 0x8000.
    /// </summary>
    public static bool IsWholeFlash(ReadOnlySpan<byte> image, EspChip chip)
    {
        if (PartitionTableOffset + 2 >= image.Length) return false;
        var bootloader = image[(int)chip.BootloaderOffset..];
        return AppImage.IsImage(bootloader) && !AppImage.IsApplication(bootloader)
            && 0xAA == image[(int)PartitionTableOffset] && 0x50 == image[(int)PartitionTableOffset + 1];
    }

    /// <summary>The entries of a partition table.</summary>
    public static IReadOnlyList<Partition> ReadTable(ReadOnlySpan<byte> table)
    {
        var entries = new List<Partition>();
        for (int at = 0; PartitionTableSize > at && table.Length >= at + 32; at += 32)
        {
            var entry = table.Slice(at, 32);
            if (0xAA != entry[0] || 0x50 != entry[1]) break;
            string label = Encoding.ASCII.GetString(entry.Slice(12, 16)).TrimEnd('\0');
            entries.Add(new Partition(label, entry[2], entry[3], BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]),
                BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])));
        }
        return entries;
    }

    static string Stem(string name, string extension) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : name;

    static string Size(long bytes) => 0 == bytes % (1 << 20) ? $"{bytes >> 20} MB" : $"{(bytes + 1023) / 1024} KB";

    static string ChipName(ushort id) => id switch
    {
        0 => "ESP32", 2 => "ESP32-S2", 5 => "ESP32-C3", 9 => "ESP32-S3", 12 => "ESP32-C2", 13 => "ESP32-C6",
        16 => "ESP32-H2", 18 => "ESP32-P4", _ => $"chip ID {id}",
    };

    static void CheckChip(string name, ReadOnlySpan<byte> image, EspChip chip)
    {
        ushort id = AppImage.ChipId(image);
        if (chip.ChipId != id)
            throw new InvalidDataException($"{name} was built for the {ChipName(id)}, but this board has the {chip.Name}. Choose the {chip.Name} board when compiling.");
    }

    static IReadOnlyList<Partition> CheckTable(string name, ReadOnlySpan<byte> table, int flashSize)
    {
        var entries = ReadTable(table);
        if (0 == entries.Count) throw new InvalidDataException($"{name} has no partition table.");
        foreach (var entry in entries)
            if (flashSize < (long)entry.Offset + entry.Size)
                throw new InvalidDataException($"The partition table's {entry.Label} partition ends at {Size((long)entry.Offset + entry.Size)}, past the board's {Size(flashSize)} of flash. Choose the board's flash size and partition scheme when compiling.");
        return entries;
    }

    static FlashPlan PlaceApplication(string name, byte[] app, string stem, Func<string, byte[]?> beside, EspChip chip,
        int flashSize, byte[]? fallback, string what)
    {
        CheckChip(name, app, chip);
        // An ESP-IDF build folder says where everything goes.
        if (beside("flasher_args.json") is { } arguments)
        {
            var listed = FromFlasherArgs("flasher_args.json", arguments, beside, chip, flashSize);
            var listedApp = listed.Parts.FirstOrDefault(p => AppImage.IsApplication(p.Data));
            if (null != listedApp)
                return new FlashPlan(
                    listed.Parts.Select(p => ReferenceEquals(p, listedApp) ? p with { Data = app, Source = name } : p).ToList(),
                    $"{what} at 0x{listedApp.Offset:X}, with the other files flasher_args.json lists");
        }
        string[] bootloaders = [stem + ".bootloader.bin", "bootloader.bin", "bootloader/bootloader.bin"];
        string[] tables = [stem + ".partitions.bin", "partitions.bin", "partition_table/partition-table.bin"];
        var bootloader = bootloaders.Select(f => (File: f, Bytes: beside(f))).FirstOrDefault(f => null != f.Bytes);
        var table = tables.Select(f => (File: f, Bytes: beside(f))).FirstOrDefault(f => null != f.Bytes);
        string from;
        if (null != bootloader.Bytes && null != table.Bytes)
        {
            CheckChip(bootloader.File, bootloader.Bytes, chip);
            from = $"with {bootloader.File} and {table.File}";
        }
        else if (null != fallback && IsWholeFlash(fallback, chip))
        {
            bootloader = ("the board's bootloader", fallback[(int)chip.BootloaderOffset..(int)PartitionTableOffset]);
            table = ("the board's partition table", fallback[(int)PartitionTableOffset..((int)PartitionTableOffset + PartitionTableSize)]);
            from = "with the bootloader and partition table of the board's CircuitPython image, because the build's were not beside it";
        }
        else
        {
            throw new InvalidDataException($"{name} needs the bootloader and partition table the build made beside it ({bootloaders[0]} and {tables[0]}), or use the .merged.bin file.");
        }
        var entries = CheckTable(table.File, table.Bytes, flashSize);
        // The bootloader runs the factory application, else the first OTA one when the OTA data is empty.
        var target = entries.FirstOrDefault(e => 0 == e.Type && 0 == e.Subtype)
            ?? entries.FirstOrDefault(e => 0 == e.Type && 0x10 == e.Subtype)
            ?? entries.FirstOrDefault(e => 0 == e.Type)
            ?? throw new InvalidDataException($"{table.File} has no application partition.");
        if (target.Size < app.Length)
            throw new InvalidDataException($"{name} is {Size(app.Length)}, more than its {target.Label} partition's {Size(target.Size)}.");
        var parts = new List<FlashPart>
        {
            new(chip.BootloaderOffset, bootloader.Bytes, bootloader.File),
            new(PartitionTableOffset, table.Bytes, table.File),
            new(target.Offset, app, name),
        };
        string description = $"{what} in the {target.Label} partition at 0x{target.Offset:X}, {from}";
        foreach (var (file, subtype) in FileSystems)
        {
            if (beside(file) is not { } image) continue;
            var partition = entries.FirstOrDefault(e => 1 == e.Type && subtype == e.Subtype);
            if (null == partition || partition.Size < image.Length) continue;
            parts.Add(new FlashPart(partition.Offset, image, file, true));
            description += $", and {file} in the {partition.Label} partition";
            break;
        }
        return new FlashPlan(parts, description);
    }

    /// <summary>ESP-IDF's flasher_args.json: its "flash_files" object maps offsets to files relative to it.</summary>
    static FlashPlan FromFlasherArgs(string name, byte[] json, Func<string, byte[]?> beside, EspChip chip, int flashSize)
    {
        var parts = new List<FlashPart>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("flash_files", out var files) || JsonValueKind.Object != files.ValueKind)
                throw new InvalidDataException($"{name} has no flash_files.");
            foreach (var file in files.EnumerateObject())
            {
                string text = file.Name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? file.Name[2..] : file.Name;
                if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint offset))
                    throw new InvalidDataException($"{name} lists the offset {file.Name}, which is not a hexadecimal number.");
                string path = file.Value.GetString() ?? "";
                var data = beside(path) ?? throw new InvalidDataException($"{name} lists {path}, which is missing.");
                if (flashSize < (long)offset + data.Length) throw new InvalidDataException($"{path} does not fit in the board's {Size(flashSize)} of flash.");
                if (AppImage.IsImage(data)) CheckChip(path, data, chip);
                parts.Add(new FlashPart(offset, data, path));
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{name} is not valid JSON: {exception.Message}");
        }
        if (0 == parts.Count) throw new InvalidDataException($"{name} lists no files.");
        return new FlashPlan(parts, $"the {parts.Count} files {name} lists");
    }
}
