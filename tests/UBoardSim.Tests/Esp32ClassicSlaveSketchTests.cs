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
    static readonly (int, int)[] Wires = [(14, 18), (12, 19), (13, 23), (15, 5), (26, 32), (25, 33), (27, 35), (4, 34)];

    // The codes the DACs got from I2S0: which DAC, the code, and when.
    static readonly List<(int Dac, byte Code, double At)> Streamed = [];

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
        chip.SetVoltage(36, 0.8);
        chip.SetVoltage(39, 2.1);
        chip.Bus.Peripherals.I2s0.DacChanged = (dac, code, age) => Streamed.Add((dac, code, chip.Bus.Peripherals.Elapsed / 240e6 - age));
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

    [Fact(DisplayName = "ESP32: ESP-IDF's i2s_std driver sends and receives on I2S0 as the master and on I2S1 as its slave at once, in Philips, MSB, and PCM format, and with the audio PLL")]
    public void I2s()
    {
        foreach (string format in new[] { "Philips 16-bit stereo", "MSB 32-bit stereo", "PCM 16-bit stereo", "APLL 16-bit stereo" })
        {
            var lines = Lines($"I2S {format}, at");
            Assert.Equal(4, lines.Length);
            Assert.All(lines, line => Assert.EndsWith(", 0 breaks", line));
        }
        // Two samples of one channel change places as they are sent, and again as they are received; the first word received holds one.
        Assert.Contains("I2S Philips 16-bit mono, at the slave, buffer 23: 41 42 43 44 45 46 47 48, 0 breaks", Lines("I2S Philips 16-bit mono"));
    }

    [Fact(DisplayName = "ESP32: Arduino's analogContinuous reads two pins' voltages by I2S0's DMA, and ESP-IDF's dac_continuous sends a ramp to the DACs in turn")]
    public void Converters()
    {
        var results = Lines("ADC");
        Assert.Equal(3, results.Length);
        Assert.All(results, line => Assert.Matches("^ADC: GPIO36 (799|800|801) mV, GPIO39 (2099|2100|2101) mV$", line));
        Assert.Equal(["DAC: ESP_OK, 1024 bytes"], Lines("DAC"));
        int start = Streamed.FindIndex(sent => 1 == sent.Code);
        var ramp = Streamed.Skip(start).Take(1000).ToArray();
        Assert.Equal(Enumerable.Range(4, 1000).Select(n => (n % 2, (byte)(n / 4))), ramp.Select(sent => (sent.Dac, sent.Code)));
        Assert.Equal(1 / 40e3, (ramp[^1].At - ramp[0].At) / 999, 1e-8);
    }

    [Fact(DisplayName = "ESP32: Arduino's RMT driver receives an infrared remote's frame that another channel sends, and a carrier's pulses")]
    public void Rmt()
    {
        string[] lines = Lines("RMT");
        Assert.Equal(2, lines.Length);
        // The frame's pulses last 67.98 ms.
        Assert.Matches("^RMT: 34 symbols, 0 wrong, code 20DF10EF, sent in 68[0-9]{3} us$", lines[0]);
        // 560 us of a carrier of 38 kHz, 8 or 9 us high of 26.
        Assert.Equal("RMT carrier: 22 pulses, the second 9 us high and 18 us low", lines[1]);
    }

    [Fact(DisplayName = "ESP32: Arduino's Wire as a slave takes what Wire1 writes and sends what waits in its buffer, in more bytes than the FIFO holds")]
    public void I2c() => Assert.Equal(
        [
            "I2C: slave 1, master 1", "I2C address 41: 2", "I2C address 42: 0", "I2C address 43: 2",
            "I2C write: 0, 6 bytes, \"Hello.\"",
            "I2C write: 0, 67 bytes, \"This sentence is longer than the I2C controller's FIFO of 32 bytes.\"",
            "I2C read: 3 bytes, \"Hi.\", requests 1",
            "I2C read: 56 bytes, \"An answer that is longer than the FIFO of 32 bytes, too.\", requests 2",
        ], Lines("I2C"));
}
