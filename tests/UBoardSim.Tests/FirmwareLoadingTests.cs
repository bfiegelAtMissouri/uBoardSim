// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>Builds the files a test needs: ELF files, program images, and partition tables.</summary>
static class FirmwareFiles
{
    public const string HelloVariable = "UBOARDSIM_ESP32S3_HELLO";

    /// <summary>A 32-bit little-endian Xtensa ELF file with one allocated program-data section per segment.</summary>
    public static byte[] Elf(uint entry, IReadOnlyList<(uint Address, byte[] Data)> sections)
    {
        var names = new MemoryStream();
        names.WriteByte(0);
        int NameAt(string name)
        {
            int at = (int)names.Position;
            names.Write(Encoding.ASCII.GetBytes(name + "\0"));
            return at;
        }
        var data = new MemoryStream();
        data.Write(new byte[52]);
        var headers = new List<byte[]> { new byte[40] };
        foreach (var (address, bytes) in sections)
        {
            var header = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)NameAt($".s{address:x}"));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 1);          // PROGBITS
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 2 | 4);      // ALLOC, EXECINSTR
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), address);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)data.Position);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)bytes.Length);
            data.Write(bytes);
            headers.Add(header);
        }
        int shstrtabName = NameAt(".shstrtab");
        var table = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(table, (uint)shstrtabName);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(4), 3);               // STRTAB
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(16), (uint)data.Position);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(20), (uint)names.Length);
        data.Write(names.ToArray());
        headers.Add(table);
        uint sectionHeaders = (uint)data.Position;
        foreach (var header in headers) data.Write(header);
        var file = data.ToArray();
        file[0] = 0x7F;
        file[1] = (byte)'E';
        file[2] = (byte)'L';
        file[3] = (byte)'F';
        file[4] = 1;                                                                // 32-bit
        file[5] = 1;                                                                // little-endian
        file[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 2);               // executable
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), 94);              // Xtensa
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), entry);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32), sectionHeaders);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(40), 52);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(46), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(48), (ushort)headers.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(50), (ushort)(headers.Count - 1));
        return file;
    }

    /// <summary>The ELF file a program image was made from, as far as the image holds it: its segments as sections.
    /// </summary>
    public static byte[] ElfOf(byte[] image) => Elf(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(4)),
        AppImage.Segments(image).Where(s => 0 != s.Address).Select(s => (s.Address, s.Data)).ToList());

    /// <summary>A small application image for <paramref name="chipId"/>: an application description and one segment
    /// in IRAM.</summary>
    public static byte[] App(ushort chipId = 9)
    {
        var description = new byte[256];
        BinaryPrimitives.WriteUInt32LittleEndian(description, AppImage.AppDescriptionMagic);
        var elf = ElfImage.Parse(Elf(0x4037_5000, [(0x3C00_0020, description), (0x4037_5000, new byte[64])]));
        var image = AppImage.FromElf(elf, EspChip.Esp32S3);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(12), chipId);
        return image;
    }

    /// <summary>A bootloader image for <paramref name="chipId"/>: one segment in IRAM, no application description.
    /// </summary>
    public static byte[] Bootloader(ushort chipId = 9)
    {
        var image = AppImage.FromElf(ElfImage.Parse(Elf(0x403C_8000, [(0x403C_8000, new byte[128])])), EspChip.Esp32S3);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(12), chipId);
        return image;
    }

    /// <summary>A partition table of (label, type, subtype, offset, size) entries.</summary>
    public static byte[] Table(params (string Label, byte Type, byte Subtype, uint Offset, uint Size)[] entries)
    {
        var table = new byte[0xC00];
        Array.Fill(table, (byte)0xFF);
        for (int i = 0; entries.Length > i; ++i)
        {
            var entry = table.AsSpan(i * 32, 32);
            entry.Clear();
            entry[0] = 0xAA;
            entry[1] = 0x50;
            entry[2] = entries[i].Type;
            entry[3] = entries[i].Subtype;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], entries[i].Offset);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], entries[i].Size);
            Encoding.ASCII.GetBytes(entries[i].Label).CopyTo(entry[12..]);
        }
        return table;
    }

    public static readonly byte[] ArduinoTable = Table(("nvs", 1, 2, 0x9000, 0x5000), ("otadata", 1, 0, 0xE000, 0x2000),
        ("app0", 0, 0x10, 0x10000, 0x140000), ("app1", 0, 0x11, 0x150000, 0x140000), ("spiffs", 1, 0x82, 0x290000, 0x160000));

    /// <summary>A whole flash image from parts at their offsets.</summary>
    public static byte[] Merged(params (uint Offset, byte[] Data)[] parts)
    {
        int length = parts.Max(p => (int)p.Offset + p.Data.Length);
        var image = new byte[length];
        Array.Fill(image, (byte)0xFF);
        foreach (var (offset, data) in parts) data.CopyTo(image, (int)offset);
        return image;
    }

    /// <summary>A file lookup over a dictionary of relative paths.</summary>
    public static Func<string, byte[]?> Folder(Dictionary<string, byte[]> files) =>
        path => files.TryGetValue(path, out var bytes) ? bytes : null;

    public static string? HelloFolder =>
        Environment.GetEnvironmentVariable(HelloVariable) is string folder && File.Exists(Path.Combine(folder, "hello_world.bin"))
            ? folder
            : null;
}

public class FirmwareLoadingTests
{
    const int FlashSize = FeatherEsp32S3Tft.FlashSize;

    [Fact(DisplayName = "Firmware: an ELF file becomes an application image whose flash segments line up with their addresses, with its checksum and SHA-256 digest")]
    public void ElfToImage()
    {
        var description = new byte[256];
        BinaryPrimitives.WriteUInt32LittleEndian(description, AppImage.AppDescriptionMagic);
        var code = new byte[3000];
        new Random(1).NextBytes(code);
        var elf = ElfImage.Parse(FirmwareFiles.Elf(0x4037_5678, [
            (0x3C02_0020, description), (0x3C02_0120, new byte[] { 1, 2, 3 }), (0x3FC9_0000, new byte[200]),
            (0x4037_5000, new byte[0x9000]), (0x4200_0020, code)]));
        var image = AppImage.FromElf(elf, EspChip.Esp32S3);
        Assert.True(AppImage.IsApplication(image));
        Assert.Equal(9, AppImage.ChipId(image));
        Assert.Equal(0x4037_5678u, BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(4)));
        // Each flash segment's data is at the offset its address has within 64 KB.
        int at = AppImage.HeaderSize;
        byte checksum = 0xEF;
        foreach (var segment in AppImage.Segments(image))
        {
            at += 8;
            if (EspChip.Esp32S3.IsFlashAddress(segment.Address)) Assert.Equal(segment.Address % 0x10000, (uint)at % 0x10000);
            foreach (byte b in segment.Data) checksum ^= b;
            at += segment.Data.Length;
        }
        // The adjacent data segments were merged; the gap before the code was filled with RAM data.
        Assert.Equal(0x3C02_0020u, AppImage.Segments(image)[0].Address);
        Assert.Equal(260, AppImage.Segments(image)[0].Data.Length);
        Assert.Contains(AppImage.Segments(image), s => 0x4200_0020 == s.Address && code.SequenceEqual(s.Data[..code.Length]));
        int end = image.Length - 32;
        Assert.Equal(0, end % 16);
        Assert.Equal(checksum, image[end - 1]);
        Assert.Equal(SHA256.HashData(image.AsSpan(0, end)), image[end..]);
    }

    [Fact(DisplayName = "Firmware: Arduino's merged image is written whole, and its sketch.ino.bin goes in app0 with the bootloader and partitions beside it")]
    public void ArduinoFiles()
    {
        byte[] app = FirmwareFiles.App(), bootloader = FirmwareFiles.Bootloader(), table = FirmwareFiles.ArduinoTable;
        var merged = FirmwareFiles.Merged((0, bootloader), (0x8000, table), (0x10000, app));
        var whole = FlashLoader.Plan("Blink.ino.merged.bin", merged, _ => null, EspChip.Esp32S3, FlashSize);
        var only = Assert.Single(whole.Parts);
        Assert.Equal(0u, only.Offset);
        Assert.Same(merged, only.Data);

        var files = new Dictionary<string, byte[]> { ["Blink.ino.bootloader.bin"] = bootloader, ["Blink.ino.partitions.bin"] = table };
        var plan = FlashLoader.Plan("Blink.ino.bin", app, FirmwareFiles.Folder(files), EspChip.Esp32S3, FlashSize);
        Assert.Equal([(0u, "Blink.ino.bootloader.bin"), (0x8000u, "Blink.ino.partitions.bin"), (0x10000u, "Blink.ino.bin")],
            plan.Parts.Select(p => (p.Offset, p.Source)));
        Assert.Contains("app0", plan.Description);

        // The ELF file is made into the same application and placed the same way.
        var elf = FirmwareFiles.ElfOf(app);
        var fromElf = FlashLoader.Plan("Blink.ino.elf", elf, FirmwareFiles.Folder(files), EspChip.Esp32S3, FlashSize);
        Assert.Equal(app, fromElf.Parts[2].Data);
    }

    [Fact(DisplayName = "Firmware: PlatformIO's firmware.bin and ESP-IDF's build folder find their bootloader and partition table, and flasher_args.json is followed")]
    public void PlatformIoAndIdfFiles()
    {
        byte[] app = FirmwareFiles.App(), bootloader = FirmwareFiles.Bootloader();
        var factory = FirmwareFiles.Table(("nvs", 1, 2, 0x9000, 0x6000), ("phy_init", 1, 1, 0xF000, 0x1000), ("factory", 0, 0, 0x10000, 0x100000));
        var pio = FlashLoader.Plan("firmware.bin", app,
            FirmwareFiles.Folder(new() { ["bootloader.bin"] = bootloader, ["partitions.bin"] = factory }), EspChip.Esp32S3, FlashSize);
        Assert.Equal(0x10000u, pio.Parts[2].Offset);
        Assert.Contains("factory", pio.Description);

        var idfFiles = new Dictionary<string, byte[]>
        {
            ["bootloader/bootloader.bin"] = bootloader, ["partition_table/partition-table.bin"] = factory, ["hello.bin"] = app,
        };
        var idf = FlashLoader.Plan("hello.bin", app, FirmwareFiles.Folder(idfFiles), EspChip.Esp32S3, FlashSize);
        Assert.Equal([0u, 0x8000u, 0x10000u], idf.Parts.Select(p => p.Offset));

        idfFiles["flasher_args.json"] = Encoding.UTF8.GetBytes("""
            { "flash_files": { "0x0": "bootloader/bootloader.bin", "0x8000": "partition_table/partition-table.bin",
              "0x20000": "hello.bin" }, "extra_esptool_args": { "chip": "esp32s3" } }
            """);
        var listed = FlashLoader.Plan("flasher_args.json", idfFiles["flasher_args.json"], FirmwareFiles.Folder(idfFiles), EspChip.Esp32S3, FlashSize);
        Assert.Equal([0u, 0x8000u, 0x20000u], listed.Parts.Select(p => p.Offset));
        // The application chosen from the folder goes where flasher_args.json puts it.
        var chosen = FlashLoader.Plan("hello.bin", app, FirmwareFiles.Folder(idfFiles), EspChip.Esp32S3, FlashSize);
        Assert.Equal(0x20000u, chosen.Parts.Single(p => "hello.bin" == p.Source).Offset);
    }

    [Fact(DisplayName = "Firmware: an application alone uses the board's bootloader and partition table, and files that cannot run say why")]
    public void FallbackAndErrors()
    {
        byte[] app = FirmwareFiles.App(), bootloader = FirmwareFiles.Bootloader();
        var board = FirmwareFiles.Merged((0, bootloader), (0x8000, FirmwareFiles.ArduinoTable), (0x10000, app));
        var plan = FlashLoader.Plan("sketch.ino.bin", app, _ => null, EspChip.Esp32S3, FlashSize, board);
        Assert.Equal([0u, 0x8000u, 0x10000u], plan.Parts.Select(p => p.Offset));
        Assert.Contains("CircuitPython", plan.Description);

        string Error(string name, byte[] bytes, Func<string, byte[]?>? beside = null) => Assert.Throws<InvalidDataException>(
            () => FlashLoader.Plan(name, bytes, beside ?? (_ => null), EspChip.Esp32S3, FlashSize)).Message;
        Assert.Contains("needs the bootloader and partition table", Error("sketch.ino.bin", app));
        Assert.Contains("built for the ESP32-C3", Error("sketch.ino.bin", FirmwareFiles.App(chipId: 5)));
        Assert.Contains("is a bootloader", Error("sketch.ino.bootloader.bin", bootloader));
        Assert.Contains("not an ESP32 program", Error("notes.txt", Encoding.ASCII.GetBytes("hello")));
        var big = FirmwareFiles.Table(("factory", 0, 0, 0x10000, 0x7F0000));
        Assert.Contains("past the board's 4 MB", Error("big.bin", FirmwareFiles.Merged((0, bootloader), (0x8000, big))));
        var small = FirmwareFiles.Table(("factory", 0, 0, 0x10000, 0x100));
        Assert.Contains("more than its factory partition", Error("sketch.ino.bin", app,
            FirmwareFiles.Folder(new() { ["sketch.ino.bootloader.bin"] = bootloader, ["sketch.ino.partitions.bin"] = small })));
    }

    [Fact(DisplayName = "Firmware: elf2image turns the ELF of ESP-IDF's hello_world back into the same image esptool made")]
    public void ElfMatchesEsptool()
    {
        string? folder = FirmwareFiles.HelloFolder;
        Assert.SkipUnless(null != folder, $"{FirmwareFiles.HelloVariable} does not name the folder with hello_world.bin.");
        var original = File.ReadAllBytes(Path.Combine(folder, "hello_world.bin"));
        var image = AppImage.FromElf(ElfImage.Parse(FirmwareFiles.ElfOf(original)), EspChip.Esp32S3, original[2], original[3]);
        Assert.Equal(original, image);
    }

    static string Boot(FlashPlan plan, string expected)
    {
        string? rom = CircuitPythonFirmware.RomPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file.");
        var feather = new FirmwareFeather(File.ReadAllBytes(rom), plan);
        var uart = new StringBuilder();
        feather.UartReceived += text => uart.Append(text);
        for (double t = 0; 5 > t && !uart.ToString().Contains(expected); t += 0.1) feather.Run(0.1);
        return uart.ToString();
    }

    [Fact(DisplayName = "Firmware: ESP-IDF's hello_world boots on the Feather from its separate files, as a merged image, and from its ELF file")]
    public void HelloWorldBootsEachWay()
    {
        string? folder = FirmwareFiles.HelloFolder;
        Assert.SkipUnless(null != folder, $"{FirmwareFiles.HelloVariable} does not name the folder with hello_world.bin.");
        byte[] app = File.ReadAllBytes(Path.Combine(folder, "hello_world.bin"));
        byte[] bootloader = File.ReadAllBytes(Path.Combine(folder, "hello-bootloader.bin"));
        byte[] table = File.ReadAllBytes(Path.Combine(folder, "hello-ptable.bin"));
        var files = FirmwareFiles.Folder(new() { ["hello.ino.bootloader.bin"] = bootloader, ["hello.ino.partitions.bin"] = table });

        var separate = FlashLoader.Plan("hello.ino.bin", app, files, EspChip.Esp32S3, FlashSize);
        Assert.Contains("Hello world!", Boot(separate, "Hello world!"));

        var merged = FirmwareFiles.Merged((0, bootloader), (0x8000, table), (0x10000, app));
        Assert.Contains("Hello world!", Boot(FlashLoader.Plan("hello.ino.merged.bin", merged, _ => null, EspChip.Esp32S3, FlashSize), "Hello world!"));

        var elf = FlashLoader.Plan("hello.ino.elf", FirmwareFiles.ElfOf(app), files, EspChip.Esp32S3, FlashSize);
        Assert.Contains("Hello world!", Boot(elf, "Hello world!"));
    }
}
