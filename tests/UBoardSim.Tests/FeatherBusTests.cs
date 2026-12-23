// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// The Feather ESP32-S3 boards' UARTs and I2C on the breadboard, with tests/Sketches/FeatherBus. Skipped unless
/// UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and UBOARDSIM_FEATHER_BUS_SKETCH (built for the TFT) or
/// UBOARDSIM_FEATHER_REVERSE_BUS_SKETCH (for the Reverse TFT) the sketch's .ino.merged.bin.
/// </summary>
public class FeatherBusTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static readonly Regex Times = new(@"in (\d+) us");

    private static IEnumerable<int> Microseconds(string line) => Times.Matches(line).Select(match => int.Parse(match.Groups[1].Value));

    private static CircuitSimulation Bench(string type, bool wired)
    {
        string? rom = CircuitPythonFirmware.RomPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        string variable = EspParts.FeatherS3Tft == type ? "UBOARDSIM_FEATHER_BUS_SKETCH" : "UBOARDSIM_FEATHER_REVERSE_BUS_SKETCH";
        string? program = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != program && File.Exists(program), $"{variable} does not name a built sketch.");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "feather", Type = type, X = 0, Y = 0, Program = program });
        if (wired)
        {
            project.Parts.Add(new PartInstance { Id = "bme", Type = "bme280", X = 100, Y = 0 });
            foreach (var (from, to) in new[]
                     {
                         ("feather.TX", "feather.RX"), ("feather.D6", "feather.D5"), ("feather.SDA", "bme.SDA"),
                         ("feather.SCL", "bme.SCL"), ("feather.3V", "bme.VIN"), ("feather.GND", "bme.GND"),
                     })
            {
                project.Wires.Add(new Wire { From = from, To = to });
            }
        }
        byte[] romImage = File.ReadAllBytes(rom!);
        return new CircuitSimulation(project, Library, espFirmware: _ => romImage);
    }

    /// <summary>Starts the sketch, sends it <paramref name="command"/>, and returns what it prints until
    /// <paramref name="done"/>.</summary>
    private static List<string> Report(CircuitSimulation simulation, string command, Func<List<string>, bool> done)
    {
        Assert.Empty(simulation.Warnings);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += line => lines.Add(line.Trim());
        simulation.PowerOn();
        simulation.RunMilliseconds(1000);
        lines.Clear(); // the boot messages
        simulation.Terminal.Send(command);
        for (int step = 0; 100 > step && !done(lines); ++step)
        {
            simulation.RunMilliseconds(10);
        }
        return lines;
    }

    [Theory(DisplayName = "Feather ESP32-S3 sketch: Serial1 on TX and RX and Serial2 on D6 and D5 loop back over wires, and Wire reads a BME280 module on SCL and SDA")]
    [InlineData(EspParts.FeatherS3Tft)]
    [InlineData(EspParts.FeatherS3ReverseTft)]
    public void Wired(string type)
    {
        Assert.Equal("u1=uart1,u2=uart2,id=60,write=0,none=2",
            Assert.Single(Report(Bench(type, true), "b", lines => 0 < lines.Count)));
    }

    [Fact(DisplayName = "Feather ESP32-S3 sketch: with nothing wired, the UART and I2C registers, data, and times are a Feather ESP32-S3 TFT's")]
    public void Unwired()
    {
        var lines = Report(Bench(EspParts.FeatherS3Tft, false), "m", lines => lines.Contains("== end"));
        Assert.Contains("== end", lines);
        // tools/measurements/feather_bus: the lines a Feather ESP32-S3 TFT printed. The simulator's times are
        // within 25 us of its: which code the flash cache already holds differs.
        string[] board =
        [
            "== feather_bus",
            "uart 9600: rx IO_MUX=0x0B00 level=1 bytes=0, tx IO_MUX=0x1800 OUT_SEL=0x00F, IN_SEL=0x85",
            "uart 9600: ten bytes sent in 10457 us, back=0123456789",
            "uart 115200: rx IO_MUX=0x1B00 level=1 bytes=0, tx IO_MUX=0x1A00 OUT_SEL=0x00F, IN_SEL=0x85",
            "uart 115200: ten bytes sent in 903 us, back=0123456789",
            "i2c 100000: write=0 in 254 us, read=2 (00 12) in 348 us, none=2 in 147 us",
            "i2c 100000: SDA IO_MUX=0x1B00 PIN=0x4, LOW=199 HIGH=0xC466 HOLD=49 SAMPLE=99 START=199,199 STOP=199,199 CLK=0x200000",
            "i2c 400000: write=0 in 105 us, read=2 (00 12) in 132 us, none=2 in 146 us",
            "i2c 400000: SDA IO_MUX=0x1B00 PIN=0x4, LOW=199 HIGH=0xC466 HOLD=49 SAMPLE=99 START=199,199 STOP=199,199 CLK=0x200000",
            "== end",
        ];
        Assert.Equal(board.Select(line => Times.Replace(line, "in _ us")), lines.Select(line => Times.Replace(line, "in _ us")));
        foreach (var (measured, simulated) in board.SelectMany(Microseconds).Zip(lines.SelectMany(Microseconds)))
        {
            Assert.InRange(simulated, measured - 25, measured + 25);
        }
    }

    [Fact(DisplayName = "Two Feathers on one I2C bus: one's Arduino Wire program is the other's slave at 100 and 400 kHz")]
    public void WireSlave()
    {
        string? rom = CircuitPythonFirmware.RomPath, program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_WIRE_SLAVE_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_WIRE_SLAVE_SKETCH does not name tests/Sketches/WireSlave.");
        var project = new Project();
        foreach (string id in new[] { "master", "slave" })
        {
            project.Parts.Add(new PartInstance { Id = id, Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        }
        foreach (var (from, to) in new[] { ("master.SDA", "slave.SDA"), ("master.SCL", "slave.SCL"), ("master.GND", "slave.GND"), ("slave.D5", "slave.GND") })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, Library, espFirmware: _ => romImage);
        var lines = new List<string>();
        simulation.Terminal!.LineReceived += line => lines.Add(line.Trim());
        simulation.PowerOn();
        for (int step = 0; 60 > step && !lines.Contains("end"); ++step)
        {
            simulation.RunMilliseconds(50);
        }
        Assert.Equal(
            ["100000 Hz: write 0, read 4: 21 03 5a c3", "100000 Hz: write 0, read 4: 3f 03 5a c3", "400000 Hz: write 0, read 4: 21 03 5a c3", "400000 Hz: write 0, read 4: 3f 03 5a c3", "another address: 2", "end"],
            lines.SkipWhile(line => !line.StartsWith("100000", StringComparison.Ordinal)));
    }
}
