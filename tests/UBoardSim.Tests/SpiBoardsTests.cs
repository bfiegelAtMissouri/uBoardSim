// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// Two ESP32 boards on one SPI bus in a design with tests/Sketches/SpiBoards, one of them as a device by ESP-IDF's spi_slave driver: 32
/// transactions of 1 to 200 bytes in the four modes, without DMA and with it, at 1 to 20 MHz. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF,
/// UBOARDSIM_ESP32C3_ROM_ELF, and UBOARDSIM_ESP32C6_ROM_ELF name the mask ROMs and UBOARDSIM_SPI_BOARDS_SKETCHES a folder with the
/// sketch's .ino.merged.bin for each chip as c3.bin, c6.bin, and s3.bin.
/// </summary>
public class SpiBoardsTests
{
    private static readonly string[] FeatherPins = ["D12", "D11", "D13", "D10", "D9"], XiaoPins = ["D4", "D5", "D0", "D10", "D1"];

    private static string Existing(string? path, string what)
    {
        Assert.SkipUnless(null != path && File.Exists(path), $"{what} does not name a file.");
        return path!;
    }

    private static byte[] Rom(string chip)
    {
        string variable = $"UBOARDSIM_ESP32{chip.ToUpperInvariant()}_ROM_ELF";
        return File.ReadAllBytes(Existing(Environment.GetEnvironmentVariable(variable), variable));
    }

    [Theory(DisplayName = "SPI bus: two ESP32 boards exchange every transaction, one of them as a device with ESP-IDF's driver")]
    [InlineData("s3", "c3")]
    [InlineData("c3", "s3")]
    [InlineData("s3", "c6")]
    public void TwoBoards(string controller, string device)
    {
        string folder = Environment.GetEnvironmentVariable("UBOARDSIM_SPI_BOARDS_SKETCHES") ?? "";
        var project = new Project();
        foreach (var (id, chip) in new[] { ("controller", controller), ("device", device) })
        {
            project.Parts.Add(new PartInstance
            {
                Id = id, X = 100 * project.Parts.Count, Y = 0, Program = Existing(Path.Combine(folder, $"{chip}.bin"), "UBOARDSIM_SPI_BOARDS_SKETCHES"),
                Type = chip switch { "s3" => EspParts.FeatherS3Tft, "c3" => EspParts.XiaoEsp32C3, _ => EspParts.XiaoEsp32C6 },
            });
        }
        string[] from = "s3" == controller ? FeatherPins : XiaoPins, to = "s3" == device ? FeatherPins : XiaoPins;
        foreach (var (one, other) in from.Zip(to)) project.Wires.Add(new Wire { From = $"controller.{one}", To = $"device.{other}" });
        project.Wires.Add(new Wire { From = "controller.GND", To = "device.GND" });
        project.Wires.Add(new Wire { From = "device.GND", To = "s3" == device ? "device.D6" : "device.D2" });
        byte[] s3 = Rom("s3"), c3 = Rom("c3"), c6 = Rom("c6");
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
            espFirmware: file => FirmwareStore.Esp32C3Rom == file ? c3 : FirmwareStore.Esp32C6Rom == file ? c6 : s3);
        Assert.True(0 == simulation.Warnings.Count, string.Join("\n", simulation.Warnings));
        var lines = new List<string>();
        foreach (string id in new[] { "controller", "device" }) simulation.Terminals[id].LineReceived += line => lines.Add($"{id}: {line.Trim()}");
        simulation.PowerOn();
        for (int n = 0; 40 > n && 2 > lines.Count(line => line.Contains("transactions right", StringComparison.Ordinal)); ++n) simulation.RunMilliseconds(100);
        string printed = string.Join("\n", lines);
        Assert.True(lines.Contains("controller: controller: 32 of 32 transactions right"), printed);
        Assert.True(lines.Contains("device: device: 32 of 32 transactions right"), printed);
    }
}
