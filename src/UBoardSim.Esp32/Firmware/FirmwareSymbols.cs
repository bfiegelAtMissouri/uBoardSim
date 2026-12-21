// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;

namespace UBoardSim.Esp32.Firmware;

/// <summary>
/// The addresses of a program's functions, from the symbol table a build leaves beside its image: FluidNC's
/// <c>firmware.addrinfo</c> (JSON: [address, name, file, line, size] for each function) or an ELF file. Where a name
/// appears more than once (static functions in different files), the first is kept.
/// </summary>
public sealed class FirmwareSymbols
{
    private readonly Dictionary<string, uint> addresses = [];
    private readonly List<(uint Address, uint Size)> sized = [];

    public int Count => addresses.Count;

    /// <summary>Functions whose sizes the table gives, as (address, size).</summary>
    public IReadOnlyList<(uint Address, uint Size)> Sized => sized;

    public bool TryGet(string name, out uint address) => addresses.TryGetValue(name, out address);

    /// <summary>Reads <paramref name="path"/>: an .addrinfo file or an ELF file.</summary>
    /// <exception cref="InvalidDataException">The file is neither.</exception>
    public static FirmwareSymbols FromFile(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (4 <= bytes.Length && 0x7F == bytes[0] && 'E' == bytes[1] && 'L' == bytes[2] && 'F' == bytes[3])
        {
            var symbols = new FirmwareSymbols();
            var elf = ElfImage.Parse(bytes);
            foreach (var (name, address) in elf.Symbols) symbols.addresses.TryAdd(name, address);
            symbols.sized.AddRange(elf.Functions);
            return symbols;
        }
        return FromAddrInfo(bytes);
    }

    /// <summary>Reads FluidNC's .addrinfo JSON.</summary>
    public static FirmwareSymbols FromAddrInfo(byte[] json)
    {
        var symbols = new FirmwareSymbols();
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var entry in document.RootElement.GetProperty("symbols").EnumerateArray())
            {
                if (2 > entry.GetArrayLength()) continue;
                uint address = entry[0].GetUInt32();
                string? name = entry[1].GetString();
                if (!string.IsNullOrEmpty(name)) symbols.addresses.TryAdd(name, address);
                if (5 <= entry.GetArrayLength() && JsonValueKind.Number == entry[4].ValueKind)
                    symbols.sized.Add((address, entry[4].GetUInt32()));
            }
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException)
        {
            throw new InvalidDataException("The file is not a symbol table (an .addrinfo or ELF file).", exception);
        }
        return symbols;
    }

    /// <summary>The symbols of <see cref="FirmwareStore.CircuitPythonFeatherS3Tft"/>, which the release does not
    /// publish: taken from a build of the same source and checked, function by function, against the release's
    /// image.</summary>
    public static FirmwareSymbols CircuitPythonFeatherS3Tft() => Kept("CircuitPython-10.3.2-feather_esp32s3_tft.addrinfo");

    /// <summary>The symbols of <see cref="FirmwareStore.CircuitPythonFeatherS3ReverseTft"/>: the Feather ESP32-S3 TFT's,
    /// each function found byte for byte in the Reverse TFT's image (tools/match_circuitpython_symbols.py).</summary>
    public static FirmwareSymbols CircuitPythonFeatherS3ReverseTft() =>
        Kept("CircuitPython-10.3.2-feather_esp32s3_reverse_tft.addrinfo");

    private static FirmwareSymbols Kept(string resource)
    {
        using var stream = typeof(FirmwareSymbols).Assembly.GetManifestResourceStream(resource)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return FromAddrInfo(memory.ToArray());
    }

    /// <summary>The symbol table beside a program file: firmware.addrinfo, or an ELF file with the program's name.
    /// Null if there is none or it cannot be read.</summary>
    public static FirmwareSymbols? Beside(string programPath)
    {
        if (PathBeside(programPath) is not { } path) return null;
        try
        {
            return FromFile(path);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The path of the symbol table beside a program file (firmware.addrinfo for firmware.bin, sketch.ino.elf
    /// for sketch.ino.bin or sketch.ino.merged.bin, and for ESP-IDF's flasher_args.json, the .elf of the application
    /// it names), or null if there is none.</summary>
    public static string? PathBeside(string programPath)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(programPath)) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(programPath);
        if (string.Equals("flasher_args.json", Path.GetFileName(programPath), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var arguments = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(programPath));
                string? application = arguments.RootElement.GetProperty("app").GetProperty("file").GetString();
                if (null == application) return null;
                stem = Path.GetFileNameWithoutExtension(application);
                folder = Path.GetDirectoryName(Path.Combine(folder, application)) ?? folder;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return null;
            }
        }
        if (stem.EndsWith(".merged", StringComparison.OrdinalIgnoreCase)) stem = stem[..^".merged".Length];
        foreach (string candidate in new[] { Path.Combine(folder, stem + ".addrinfo"), Path.Combine(folder, stem + ".elf") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }
}
