// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using ClassicEsp32 = UBoardSim.Esp32.Classic.Esp32;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's slaves and receivers under ESP-IDF's own drivers: tests/Sketches/ClassicSlaves on the chip, with the wires its
/// header names. Skipped unless UBOARDSIM_ESP32_ROM_ELF names the mask ROM's ELF file and UBOARDSIM_ESP32_SLAVES_SKETCH the sketch's
/// ClassicSlaves.ino.merged.bin.
/// </summary>
public class Esp32ClassicSlaveSketchTests
{
    static readonly (int, int)[] Wires = [(14, 18), (12, 19), (13, 23), (15, 5)];

    static readonly Lazy<string?> Printout = new(Run);

    static string? Run()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32_ROM_ELF"), sketch = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32_SLAVES_SKETCH");
        if (null == rom || !File.Exists(rom) || null == sketch || !File.Exists(sketch)) return null;
        var chip = new ClassicEsp32();
        chip.LoadRom(File.ReadAllBytes(rom));
        chip.LoadFlash(0, File.ReadAllBytes(sketch));
        // A wire gives each of its ends what the other drives.
        void Wire(int from, bool? level)
        {
            var gpio = chip.Bus.Peripherals.Gpio;
            foreach (var (a, b) in Wires)
            {
                if (from != a && from != b) continue;
                int to = from == a ? b : a;
                if (level is bool driven) gpio.SetInput(to, driven);
                else gpio.ReleaseInput(to);
            }
        }
        chip.Bus.Peripherals.Gpio.PadChanged = Wire;
        chip.Bus.Peripherals.Gpio.FollowedPins = Wires.Aggregate(0ul, (pins, wire) => pins | 1ul << wire.Item1 | 1ul << wire.Item2);
        for (int tenths = 0; 100 > tenths && !chip.Console.ToString().Contains("Done."); ++tenths) chip.RunSeconds(0.1);
        return chip.Console.ToString();
    }

    static string[] Lines(string start)
    {
        Assert.SkipUnless(null != Printout.Value, "UBOARDSIM_ESP32_ROM_ELF and UBOARDSIM_ESP32_SLAVES_SKETCH do not name the ROM and the sketch.");
        Assert.Contains("Done.", Printout.Value);
        return [.. Printout.Value.Split('\n').Select(line => line.TrimEnd()).Where(line => line.StartsWith(start))];
    }

    [Fact(DisplayName = "ESP32: ESP-IDF's spi_slave driver on SPI3 and its master on SPI2 exchange data in all four modes, by the buffer and by DMA")]
    public void Spi()
    {
        string[] lines = Lines("SPI");
        Assert.Equal(16, lines.Length);
        Assert.All(lines, line => Assert.EndsWith("slave right, master right", line));
        Assert.Contains("SPI mode 1 DMA, 200 bytes: ESP_OK, 1600 bits, slave right, master right", lines);
    }
}
