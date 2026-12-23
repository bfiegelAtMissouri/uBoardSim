// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// SPI and the RMT on the header pins of a Feather ESP32-S3 TFT and a XIAO ESP32C3 on the breadboard, with
/// tests/Sketches/SpiAndPulses. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32C3_ROM_ELF name the mask ROMs and
/// UBOARDSIM_FEATHER_SPI_SKETCH and UBOARDSIM_XIAO_SPI_SKETCH the sketch's .ino.merged.bin for each board.
/// </summary>
public class EspSpiAndPulsesTests
{
    public sealed record Board(string Type, string Rom, string Sketch, string Clock, string Mosi, string Miso, string Select, string Pixel,
        string Supply, string Volts5)
    {
        public override string ToString() => Type;
    }

    public static readonly TheoryData<Board> Boards =
    [
        new Board(EspParts.FeatherS3Tft, "UBOARDSIM_ESP32S3_ROM_ELF", "UBOARDSIM_FEATHER_SPI_SKETCH", "SCK", "MOSI", "MISO", "D5", "D6", "3V", "USB"),
        new Board(EspParts.XiaoEsp32C3, "UBOARDSIM_ESP32C3_ROM_ELF", "UBOARDSIM_XIAO_SPI_SKETCH", "D8", "D10", "D9", "D2", "D3", "3V3", "5V"),
    ];

    private static CircuitSimulation Bench(Board board, Action<Project> addParts, params (string From, string To)[] wires)
    {
        string? rom = Environment.GetEnvironmentVariable(board.Rom), program = Environment.GetEnvironmentVariable(board.Sketch);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{board.Rom} does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), $"{board.Sketch} does not name a built sketch.");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = board.Type, X = 0, Y = 0, Program = program });
        addParts(project);
        foreach (var (from, to) in wires)
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        Assert.Empty(simulation.Warnings);
        simulation.PowerOn();
        simulation.RunMilliseconds(1000);
        return simulation;
    }

    private static List<string> Ask(CircuitSimulation simulation, string command, int lines, double milliseconds)
    {
        var said = new List<string>();
        void Heard(string line) => said.Add(line.Trim());
        simulation.Terminal!.LineReceived += Heard;
        simulation.Terminal.Send(command);
        for (double t = 0; milliseconds > t && lines > said.Count; t += 5)
        {
            simulation.RunMilliseconds(5);
        }
        simulation.Terminal.LineReceived -= Heard;
        foreach (string line in said)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }
        return said;
    }

    [Theory(DisplayName = "ESP32 boards on the breadboard: SPI reads an MFRC522's version over its wires, and its own bytes back in every mode and bit order with MOSI wired to MISO")]
    [MemberData(nameof(Boards))]
    public void Spi(Board board)
    {
        var reader = Bench(board, project => project.Parts.Add(new PartInstance { Id = "reader", Type = "rfid-rc522", X = 100, Y = 0 }),
            ($"board.{board.Clock}", "reader.SCK"), ($"board.{board.Mosi}", "reader.MOSI"), ($"board.{board.Miso}", "reader.MISO"),
            ($"board.{board.Select}", "reader.SDA"), ($"board.{board.Supply}", "reader.3.3V"), ($"board.{board.Supply}", "reader.RST"), ("board.GND", "reader.GND"));
        Assert.Equal("version 92", Assert.Single(Ask(reader, "v", 1, 100)));
        var loop = Bench(board, _ => { }, ($"board.{board.Mosi}", $"board.{board.Miso}"));
        var lines = Ask(loop, "l", 8, 200);
        Assert.Equal(8, lines.Count);
        Assert.All(lines, line => Assert.EndsWith(": loop", line));
    }

    [Theory(DisplayName = "ESP32 boards: SPI transfers take the time a Feather ESP32-S3's took, wired or not")]
    [MemberData(nameof(Boards))]
    public void SpiTimes(Board board)
    {
        foreach (bool wired in new[] { false, true })
        {
            var lines = Ask(Bench(board, _ => { }, wired ? [($"board.{board.Mosi}", $"board.{board.Miso}")] : []), "t", 5, 400);
            Assert.Equal(5, lines.Count);
            // tools/measurements/spi_and_pulses: 256 bytes at each clock.
            foreach (var (line, measured) in lines.Zip([20529, 2062, 266, 113, 60]))
            {
                int microseconds = int.Parse(Regex.Match(line, @"256 in (\d+) us").Groups[1].Value);
                Assert.InRange(microseconds, measured * 0.93 - 5, measured * 1.07 + 5);
            }
        }
    }

    [Theory(DisplayName = "ESP32 boards on the breadboard: the RMT colors a NeoPixel ring, and sends an infrared code with its carrier")]
    [MemberData(nameof(Boards))]
    public void Pulses(Board board)
    {
        var simulation = Bench(board, project => project.Parts.Add(new PartInstance { Id = "ring", Type = "led-ring", X = 100, Y = 0 }),
            ($"board.{board.Pixel}", "ring.DIN"), ($"board.{board.Volts5}", "ring.VCC"), ("board.GND", "ring.GND"));
        Assert.Contains("pixels sent", Assert.Single(Ask(simulation, "n", 1, 100)));
        simulation.RunMilliseconds(1);
        var ring = simulation.Part<NeoPixelChain>("ring");
        Assert.Equal([0x201030, 0x020103, 0x00FF80, 0], Enumerable.Range(0, 4).Select(ring.Color));

        // The marks are bursts at 38 kHz, a third of the time high; the first lasts 9 ms.
        var edges = new List<(double Time, bool High)>();
        var signal = new LogicFamily("test", 1.0, 2.3).Input(simulation.NodeOf(PinRef.Parse($"board.{board.Pixel}")));
        signal.Changed += changed => edges.Add((simulation.Time, changed.Level));
        Assert.Contains("infrared sent", Assert.Single(Ask(simulation, "i", 1, 100)));
        var rises = edges.Where(edge => edge.High).Select(edge => edge.Time).ToList();
        int first = rises.FindIndex(time => 0.001 > rises.Find(next => time < next) - time);
        double start = rises[first];
        var mark = rises.Where(time => start <= time && start + 0.0092 > time).ToList();
        Assert.InRange(mark.Count, 338, 346);
        Assert.InRange((mark[^1] - mark[0]) / (mark.Count - 1), 1 / 38200.0, 1 / 37800.0);
        double width = edges.First(edge => !edge.High && start < edge.Time).Time - start;
        Assert.InRange(width * 38000, 0.31, 0.35);
        Assert.InRange(rises.First(time => mark[^1] < time) - start, 0.0134, 0.0136); // 9 ms and the space of 4.5 ms
    }

    private const string Python = """
        import board, digitalio, neopixel_write, time
        select = digitalio.DigitalInOut(board.D5)
        select.switch_to_output(True)
        pixels = digitalio.DigitalInOut(board.D6)
        pixels.switch_to_output(False)
        neopixel_write.neopixel_write(pixels, bytes((0x10, 0x20, 0x30, 0x01, 0x02, 0x03, 0xFF, 0x00, 0x80)))
        spi = board.SPI()
        answer = bytearray(2)
        while True:
            while not spi.try_lock():
                pass
            spi.configure(baudrate=4000000)
            select.value = False
            spi.write_readinto(bytes((0x80 | 0x37 << 1, 0)), answer)
            select.value = True
            spi.unlock()
            print("version %02x" % answer[1])
            time.sleep(0.5)
        """;

    [Fact(DisplayName = "Feather ESP32-S3 TFT on the breadboard: CircuitPython reads an MFRC522 over SPI beside the board's own display, and colors a NeoPixel ring")]
    public void CircuitPython()
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        string code = Path.Combine(Directory.CreateTempSubdirectory("uboardsim-spi").FullName, "code.py");
        try
        {
            File.WriteAllText(code, Python);
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = code });
            project.Parts.Add(new PartInstance { Id = "reader", Type = "rfid-rc522", X = 100, Y = 0 });
            project.Parts.Add(new PartInstance { Id = "ring", Type = "led-ring", X = 100, Y = 40 });
            foreach (var (from, to) in new[]
                     {
                         ("board.SCK", "reader.SCK"), ("board.MOSI", "reader.MOSI"), ("board.MISO", "reader.MISO"), ("board.D5", "reader.SDA"),
                         ("board.3V", "reader.3.3V"), ("board.3V", "reader.RST"), ("board.GND", "reader.GND"),
                         ("board.D6", "ring.DIN"), ("board.USB", "ring.VCC"), ("board.GND", "ring.GND"),
                     })
            {
                project.Wires.Add(new Wire { From = from, To = to });
            }
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => File.ReadAllBytes(UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom == file ? rom! : image!));
            var said = new System.Text.StringBuilder();
            simulation.Feathers["board"].SerialReceived += text => said.Append(text);
            simulation.PowerOn();
            for (int t = 0; 120 > t && !said.ToString().Contains("version"); ++t)
            {
                simulation.RunMilliseconds(100);
            }
            Assert.Contains("version 92", said.ToString());
            var ring = simulation.Part<NeoPixelChain>("ring");
            Assert.Equal([0x201030, 0x020103, 0x00FF80, 0], Enumerable.Range(0, 4).Select(ring.Color));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(code)!, true);
        }
    }
}
