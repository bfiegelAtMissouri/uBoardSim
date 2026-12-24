// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

namespace UBoardSim.Esp32.Firmware;

/// <summary>
/// A file the emulator needs that cannot ship with it: where it is published, the member to take when it comes in a
/// .tar.gz archive, and the SHA-256 digest of the file itself, which is checked before the file is used or kept.
/// </summary>
public sealed record FirmwareFile(string Name, string Description, Uri Source, string? ArchiveMember, string Sha256);

/// <summary>
/// The firmware files: those shipped with the app (a firmware folder next to it; the app ships the CircuitPython
/// image), and the others downloaded on first use into a cache folder, so that later runs work offline (the ESP32,
/// ESP32-S3, ESP32-C3, and ESP32-C6 mask ROMs, whose license does not say they may be redistributed).
/// </summary>
public sealed class FirmwareStore
{
    /// <summary>The ESP32-S3's mask ROM as an ELF file, from Espressif's esp-rom-elfs release 20241011.</summary>
    public static readonly FirmwareFile Esp32S3Rom = new(
        "esp32s3_rev0_rom.elf",
        "the ESP32-S3 mask ROM (Espressif esp-rom-elfs 20241011)",
        new Uri("https://github.com/espressif/esp-rom-elfs/releases/download/20241011/esp-rom-elfs-20241011.tar.gz"),
        "esp32s3_rev0_rom.elf",
        "c0ce0f338d1de1bdc6efbef1591779a2a42c1ab7d759d3c6ae8ae63a7dd34cfd");

    /// <summary>The ESP32's mask ROM (chip revision 3) as an ELF file, from Espressif's esp-rom-elfs release 20241011.
    /// </summary>
    public static readonly FirmwareFile Esp32Rom = new(
        "esp32_rev300_rom.elf",
        "the ESP32 mask ROM (Espressif esp-rom-elfs 20241011)",
        new Uri("https://github.com/espressif/esp-rom-elfs/releases/download/20241011/esp-rom-elfs-20241011.tar.gz"),
        "esp32_rev300_rom.elf",
        "920b70635440517866aab2230964a570d2cf2b676658d93c52fbac108c1cca31");

    /// <summary>The ESP32-C3's mask ROM for chip revisions v0.3 and later as an ELF file, from Espressif's esp-rom-elfs
    /// release 20241011.</summary>
    public static readonly FirmwareFile Esp32C3Rom = new(
        "esp32c3_rev3_rom.elf",
        "the ESP32-C3 mask ROM (Espressif esp-rom-elfs 20241011)",
        new Uri("https://github.com/espressif/esp-rom-elfs/releases/download/20241011/esp-rom-elfs-20241011.tar.gz"),
        "esp32c3_rev3_rom.elf",
        "19ac22e08707df926fb0cf4c54795d4067b983fae8635f396ded173a6d78fc3c");

    /// <summary>The ESP32-C6's mask ROM as an ELF file, from Espressif's esp-rom-elfs release 20241011.</summary>
    public static readonly FirmwareFile Esp32C6Rom = new(
        "esp32c6_rev0_rom.elf",
        "the ESP32-C6 mask ROM (Espressif esp-rom-elfs 20241011)",
        new Uri("https://github.com/espressif/esp-rom-elfs/releases/download/20241011/esp-rom-elfs-20241011.tar.gz"),
        "esp32c6_rev0_rom.elf",
        "788e1d38724aeb8fd974fa10c4a7b089c02627d35342ce84b9e0b12b239f3551");

    /// <summary>CircuitPython 10.3.2 for the Adafruit Feather ESP32-S3 TFT, the full flash image (US English).</summary>
    public static readonly FirmwareFile CircuitPythonFeatherS3Tft = new(
        "adafruit-circuitpython-adafruit_feather_esp32s3_tft-en_US-10.3.2.bin",
        "CircuitPython 10.3.2 for the Feather ESP32-S3 TFT",
        new Uri("https://downloads.circuitpython.org/bin/adafruit_feather_esp32s3_tft/en_US/"
            + "adafruit-circuitpython-adafruit_feather_esp32s3_tft-en_US-10.3.2.bin"),
        null,
        "9edaf5a59343d6f5539e54c7d45d6066a3a5f640c7401dc6f7c1c17c509d0357");

    /// <summary>CircuitPython 10.3.2 for the Adafruit Feather ESP32-S3 Reverse TFT, the full flash image (US English).
    /// </summary>
    public static readonly FirmwareFile CircuitPythonFeatherS3ReverseTft = new(
        "adafruit-circuitpython-adafruit_feather_esp32s3_reverse_tft-en_US-10.3.2.bin",
        "CircuitPython 10.3.2 for the Feather ESP32-S3 Reverse TFT",
        new Uri("https://downloads.circuitpython.org/bin/adafruit_feather_esp32s3_reverse_tft/en_US/"
            + "adafruit-circuitpython-adafruit_feather_esp32s3_reverse_tft-en_US-10.3.2.bin"),
        null,
        "61fcde1314e4f54be5dd3a4dd467d93a39dcee3c1a2c32241b64849ed69623a2");

    /// <summary>The cache folder: a uBoardSim/firmware folder in the user's local application data.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "firmware");

    /// <summary>
    /// The firmware folder next to the app, or in a macOS app bundle, Contents/Resources/firmware (the release keeps
    /// only signed programs and libraries in Contents/MacOS, where the app is).
    /// </summary>
    public static string BundledFolder
    {
        get
        {
            string beside = Path.Combine(AppContext.BaseDirectory, "firmware");
            string resources = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "firmware"));
            return !Directory.Exists(beside) && Directory.Exists(resources) ? resources : beside;
        }
    }

    public string Folder { get; }

    readonly string? bundled;

    /// <param name="folder">The cache folder; null for <see cref="DefaultFolder"/>.</param>
    /// <param name="bundled">The folder of shipped files; null for <see cref="BundledFolder"/>, "" for none.</param>
    public FirmwareStore(string? folder = null, string? bundled = null)
    {
        Folder = folder ?? DefaultFolder;
        this.bundled = "" == bundled ? null : bundled ?? BundledFolder;
    }

    string PathOf(FirmwareFile file) => Path.Combine(Folder, file.Name);

    /// <summary>The file as shipped or from the cache, or null if it is in neither or its digest does not match.
    /// </summary>
    public byte[]? TryLoad(FirmwareFile file)
    {
        if (null != bundled && File.Exists(Path.Combine(bundled, file.Name)))
        {
            byte[] shipped = File.ReadAllBytes(Path.Combine(bundled, file.Name));
            if (Matches(file, shipped)) return shipped;
        }
        string path = PathOf(file);
        if (!File.Exists(path)) return null;
        byte[] bytes = File.ReadAllBytes(path);
        return Matches(file, bytes) ? bytes : null;
    }

    static bool Matches(FirmwareFile file, byte[] bytes) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), file.Sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The file as shipped, from the cache, or downloaded into the cache. Throws <see cref="InvalidDataException"/> if the download does
    /// not hold the expected file, and <see cref="HttpRequestException"/> if it fails.
    /// </summary>
    public async Task<byte[]> GetAsync(FirmwareFile file, HttpClient client, CancellationToken cancel = default)
    {
        if (TryLoad(file) is { } cached) return cached;
        byte[] download = await client.GetByteArrayAsync(file.Source, cancel);
        byte[] bytes = null == file.ArchiveMember ? download : Extract(download, file.ArchiveMember);
        if (!Matches(file, bytes)) throw new InvalidDataException($"The download of {file.Description} does not match its SHA-256 digest.");
        Directory.CreateDirectory(Folder);
        string temporary = PathOf(file) + ".part";
        await File.WriteAllBytesAsync(temporary, bytes, cancel);
        File.Move(temporary, PathOf(file), true);
        return bytes;
    }

    /// <summary>A member of a .tar.gz archive, found by its file name in any folder.</summary>
    static byte[] Extract(byte[] archive, string member)
    {
        using var gzip = new GZipStream(new MemoryStream(archive), CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (member != Path.GetFileName(entry.Name) || null == entry.DataStream) continue;
            using var data = new MemoryStream();
            entry.DataStream.CopyTo(data);
            return data.ToArray();
        }
        throw new InvalidDataException($"The archive has no {member}.");
    }
}
