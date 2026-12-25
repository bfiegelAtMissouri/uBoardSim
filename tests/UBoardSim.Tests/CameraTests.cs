// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;
using UBoardSim.Components.Camera;
using static UBoardSim.Tests.SoundTests;

namespace UBoardSim.Tests;

/// <summary>The OV5640 camera: its registers and frames, and its breakout on a Feather's pins.</summary>
public class CameraTests
{
    /// <summary>A picture whose left half is red and whose right half is blue, darker toward the bottom.</summary>
    private static CameraPicture RedAndBlue()
    {
        const int width = 64, height = 48;
        byte[] rgb = new byte[3 * width * height];
        for (int y = 0; height > y; ++y)
            for (int x = 0; width > x; ++x) rgb[3 * (y * width + x) + (width / 2 > x ? 0 : 2)] = (byte)(240 - 4 * y);
        return new CameraPicture(width, height, rgb);
    }

    private static void Write(II2cDevice chip, int register, params byte[] values)
    {
        Assert.True(chip.Connect(false));
        foreach (byte value in (byte[])[(byte)(register >> 8), (byte)register, .. values]) Assert.True(chip.Write(value));
        chip.Stop();
    }

    /// <summary>The settings of Espressif's driver for a frame of 160 by 120 pixels.</summary>
    private static Ov5640 Set(byte format, byte mux, byte more = 0)
    {
        var chip = new Ov5640 { ClockHertz = () => 20_000_000 };
        Write(chip, 0x3017, 0xFF, 0xFF);
        Write(chip, 0x4740, 0x21);
        Write(chip, 0x3103, 0x13);
        Write(chip, 0x3034, 0x1A, 0x11, 20, 0x01);
        Write(chip, 0x3108, 0x16);
        Write(chip, 0x3824, 8);
        Write(chip, 0x460C, 0x22);
        Write(chip, 0x3800, 0, 0, 0, 0, 2623 >> 8, 2623 & 0xFF, 1951 >> 8, 1951 & 0xFF, 0, 160, 0, 120, 2060 >> 8, 2060 & 0xFF, 984 >> 8, 984 & 0xFF, 0, 16, 0, 8, 0x31, 0x31);
        Write(chip, 0x5001, 0xA3);
        Write(chip, 0x4300, format);
        Write(chip, 0x501F, mux);
        Write(chip, 0x3821, (byte)(0x07 | more)); // mirrored back
        return chip;
    }

    [Fact(DisplayName = "OV5640: it answers only with a clock, gives its ID, forgets its settings at a reset, and derives its clocks from the PLL")]
    public void Registers()
    {
        var chip = Set(0x61, 1);
        Assert.Equal((0x56, 0x40), (chip[0x300A], chip[0x300B]));
        Write(chip, 0x300A, 0);
        Assert.Equal(0x56, chip[0x300A]);
        // 20 MHz times 20 by 2.5 is 160 MHz: a quarter for the sensor, and a sixteenth for PCLK.
        Assert.Equal(2060 / 40e6, chip.Timing.Line, 1e-12);
        Assert.Equal((984, 10e6), (chip.Timing.Lines, chip.Timing.PixelClockHertz));
        Assert.True(chip.Streaming);
        Write(chip, 0x3008, 0x42);
        Assert.False(chip.Streaming);
        Write(chip, 0x3008, 0x82);
        Assert.Equal((0x0A, 0x20, 0x02), (chip[0x3808], chip[0x3809], chip[0x3008]));
        chip.ClockHertz = () => 0;
        Assert.False(chip.Connect(false));
        Assert.False(chip.Streaming);
    }

    [Fact(DisplayName = "OV5640: RGB565, YUV422, and grayscale frames of what it sees, mirrored without the mirror bits, and the color bars")]
    public void Formats()
    {
        var chip = Set(0x61, 1);
        var frame = chip.Capture(RedAndBlue());
        Assert.Equal((120, 320), (frame.Rows.Length, frame.Rows[0].Length));
        int Pixel(int x, int y) => frame.Rows[y][2 * x] << 8 | frame.Rows[y][2 * x + 1];
        Assert.InRange(Pixel(20, 2) >> 11, 28, 30);
        Assert.Equal(0, Pixel(20, 2) & 0x1F);
        Assert.InRange(Pixel(140, 2) & 0x1F, 28, 30);
        Assert.InRange(Pixel(20, 110) >> 11, 6, 9);

        Write(chip, 0x3821, 0x01);
        frame = chip.Capture(RedAndBlue());
        Assert.Equal(0, Pixel(20, 2) >> 11);

        Write(chip, 0x503D, 0x80);
        frame = chip.Capture(RedAndBlue());
        Assert.Equal([0xFFFF, 0xFFE0, 0x07FF, 0x07E0, 0xF81F, 0xF800, 0x001F, 0x0000], Enumerable.Range(0, 8).Select(bar => Pixel(20 * bar + 10, 60)));

        chip = Set(0x30, 0);
        frame = chip.Capture(RedAndBlue());
        Assert.Equal(320, frame.Rows[0].Length);
        // Red of 238: Y 71, U 88, V 247.
        Assert.InRange(frame.Rows[2][40], 65, 72);
        Assert.InRange(frame.Rows[2][41], 86, 92);
        Assert.InRange(frame.Rows[2][43], 235, 250);

        chip = Set(0x10, 0);
        frame = chip.Capture(RedAndBlue());
        Assert.Equal(160, frame.Rows[0].Length);
        Assert.InRange(frame.Rows[2][20], 65, 72);
    }

    [Fact(DisplayName = "OV5640: a JPEG frame comes in whole rows, and a higher quantization scale makes it smaller")]
    public void Jpeg()
    {
        int Length(byte scale)
        {
            var chip = Set(0x30, 0, 0x20);
            Write(chip, 0x4602, 0, 64);
            Write(chip, 0x4407, scale);
            var frame = chip.Capture(DrawnScene.At(0));
            Assert.All(frame.Rows, row => Assert.Equal(64, row.Length));
            byte[] file = frame.Rows.SelectMany(row => row).ToArray();
            Assert.Equal([0xFF, 0xD8, 0xFF, 0xE0], file[..4]);
            int end = file.AsSpan().LastIndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]);
            Assert.InRange(end, file.Length - 65, file.Length - 2);
            return end;
        }
        Assert.InRange(Length(40), 1000, Length(8) * 2 / 3);
    }

    private static readonly string[] DataPins = ["D5", "D6", "D9", "D10", "D11", "D12", "D13", "A0"];

    private const string Open = """
        import board, espcamera, time
        cam = espcamera.Camera(
            data_pins=[board.D5, board.D6, board.D9, board.D10, board.D11, board.D12, board.D13, board.A0],
            external_clock_pin=board.A4, pixel_clock_pin=board.A1, vsync_pin=board.A2, href_pin=board.A3,
            reset_pin=board.A5, i2c=board.I2C(), external_clock_frequency=20_000_000,
        """;

    private static Project Design(bool swapped = false)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance
        {
            Id = "cam", Type = "ov5640", Params = new() { [CameraModule.SourceParam] = Project.Value("file") },
        });
        (string, string)[] wires =
        [
            ("3V", "3V"), ("GND", "GND"), ("SCL", "SCL"), ("SDA", "SDA"), ("A1", "PC"), ("A2", "VS"), ("A3", "HS"), ("A4", "XC"), ("A5", "RT"),
            .. DataPins.Select((pin, line) => (pin, $"D{(swapped && (line is 4 or 7) ? 11 - line : line) + 2}")),
        ];
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = $"feather.{from}", To = $"cam.{to}" });
        return project;
    }

    [Theory(DisplayName = "OV5640: CircuitPython's espcamera takes pictures on a Feather, wrong ones with two data wires exchanged, and a frame every second one of the camera's")]
    [InlineData(false)]
    [InlineData(true)]
    public void OnFeather(bool swapped)
    {
        string printed = Run(Design(swapped), Open + """
                pixel_format=espcamera.PixelFormat.RGB565, frame_size=espcamera.FrameSize.QQVGA)
            print("sensor", cam.sensor_name, hex(cam.address))
            cam.hmirror = True
            f = cam.take(1); f = cam.take(1); f = cam.take(1)
            print("pixels", hex(f[20, 2]), hex(f[140, 2]), "end")
            t = time.monotonic(); n = 0
            while time.monotonic() - t < 1:
                if cam.take(1): n += 1
            print("frames", n, "done")
            time.sleep(100)
            """, "done", out var simulation);
        CameraModule camera = simulation.Cameras[0];
        Assert.Contains("sensor OV5640 0x3c", printed);
        string[] words = printed[printed.IndexOf("pixels", StringComparison.Ordinal)..].Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        // The bytes as they come from the camera, the first one in the low half.
        int left = Convert.ToInt32(words[1], 16), right = Convert.ToInt32(words[2], 16);
        // Red of 29 makes the first byte 0xE8, and blue of 29 the second 0x1D; with bits 4 and 7 exchanged 0x78 and 0x8D.
        Assert.Equal(swapped ? 0x78 : 0xE8, left & 0xFF);
        Assert.Equal(swapped ? 0x8D : 0x1D, right >> 8);
        // 50.7 ms a frame.
        Assert.InRange(int.Parse(words[5]), 9, 10);
        Assert.True(camera.Streaming);
    }

    [Fact(DisplayName = "OV5640: with a recorder on PCLK the frame goes through the circuit edge by edge, and is the same")]
    public void EdgeByEdge()
    {
        Run(Design(), Open + """
                pixel_format=espcamera.PixelFormat.GRAYSCALE, frame_size=espcamera.FrameSize.QQVGA)
            f = cam.take(1); f = cam.take(1); f = cam.take(1)
            want = bytes(f)
            print("ready")
            for i in range(2):
                f = cam.take(2)
            got = bytes(f)
            print("same", got == want, len(got), sum(got) // len(got), "done")
            time.sleep(100)
            """, "ready", out var simulation);
        var probe = simulation.CreateLogicProbe();
        int channel = probe.ChannelNames.Index().First(name => "cam.PC" == name.Item).Index;
        var recording = probe.Start([channel]);
        string printed = Until(simulation, "done");
        probe.Stop();
        Assert.Contains("same True 19200", printed);
        // Two frames or more, each with a clock for each pixel.
        Assert.InRange(recording.EdgeCount, 4 * 19200, 12 * 19200);
    }

    private static string Run(Project project, string code, string until, out CircuitSimulation simulation)
    {
        simulation = SoundTests.OnFeather(project, code);
        foreach (var camera in simulation.Cameras) camera.File = RedAndBlue();
        simulation.PowerOn();
        return Until(simulation, until);
    }

    /// <summary>Runs a design until its Feather prints a text, and gives what it printed.</summary>
    private static string Until(CircuitSimulation simulation, string until)
    {
        var said = new System.Text.StringBuilder();
        void Hear(string text) => said.Append(text);
        simulation.Feathers["feather"].SerialReceived += Hear;
        for (int i = 0; 300 > i && !said.ToString().Contains(until) && !said.ToString().Contains("Error"); ++i) simulation.RunMilliseconds(50);
        simulation.Feathers["feather"].SerialReceived -= Hear;
        Assert.True(said.ToString().Contains(until), said.ToString());
        return said.ToString();
    }
}
