// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Net;
using System.Net.Sockets;
using System.Text;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// The Feather ESP32-S3 boards on the breadboard with Wi-Fi and a circuit: a pushbutton from D6 to GND and 100 kΩ from
/// D5 to GND, and a server on this computer that is told the button's level and answers what D5 is to be. Skipped without
/// the ESP32-S3 mask ROM, CircuitPython for the board, or tests/Sketches/FeatherWifi's .ino.merged.bin with its .elf
/// beside it (UBOARDSIM_FEATHER_WIFI_SKETCH).
/// </summary>
public class FeatherWifiCircuitTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private const string Program = """
        import board
        import digitalio
        import socketpool
        import supervisor
        import time
        import wifi

        led = digitalio.DigitalInOut(board.D5)
        led.switch_to_output(False)
        button = digitalio.DigitalInOut(board.D6)
        button.switch_to_input(pull=digitalio.Pull.UP)
        while not wifi.radio.connected:
            time.sleep(0.05)
        pool = socketpool.SocketPool(wifi.radio)
        told = 0
        while True:
            if not supervisor.runtime.serial_bytes_available:
                if 0.5 <= time.monotonic() - told:  # again until the serial port is open
                    print("address", wifi.radio.ipv4_address)
                    told = time.monotonic()
                time.sleep(0.01)
                continue
            host, port = input().split()
            s = pool.socket(pool.AF_INET, pool.SOCK_STREAM)
            s.settimeout(10)
            s.connect((host, int(port)))
            s.send(b"button=%d\n" % button.value)
            answer = bytearray(16)
            count = s.recv_into(answer)
            s.close()
            text = str(answer[:count], "ascii").strip()
            led.value = "on" == text
            print("answer", text)
        """;

    private static void Check(string type, string program, Func<FirmwareFile, byte[]?> firmware)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "feather", Type = type, X = 0, Y = 0, Program = program });
        project.Parts.Add(new PartInstance { Id = "btn", Type = "pushbutton", X = 100, Y = 0 });
        project.Parts.Add(new PartInstance
        {
            Id = "load", Type = "resistor", X = 120, Y = 0,
            Params = new() { ["ohms"] = Project.Value(100_000.0) },
        });
        foreach (var (from, to) in new[]
                 {
                     ("feather.D6", "btn.1"), ("btn.3", "feather.GND"), ("feather.D5", "load.1"), ("load.2", "feather.GND"),
                 })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library, espFirmware: firmware);
        Assert.Empty(simulation.Warnings);
        var session = simulation.Feathers["feather"];
        Assert.NotNull(session.Wifi);
        session.AccessPoint!.Names["classroom-server"] = IPAddress.Loopback;
        var printed = new StringBuilder();
        session.SerialReceived += text => printed.Append(text);
        void RunUntil(string text, double seconds)
        {
            for (double t = 0; seconds > t && !printed.ToString().Contains(text); t += 0.02)
            {
                simulation.RunMilliseconds(20);
            }
            Assert.Contains(text, printed.ToString());
        }

        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        simulation.PowerOn();
        RunUntil("address 192.168.50.2", 30);
        simulation.RunMilliseconds(100);

        // Pressed, the server turns D5 on; released, off.
        foreach (bool pressed in new[] { true, false })
        {
            var button = simulation.Part<UBoardSim.Circuit.Simulation.PushbuttonState>("btn");
            if (pressed) button.Press(); else button.Release();
            simulation.RunMilliseconds(20);
            string? received = null;
            var served = Task.Run(() =>
            {
                using var client = server.AcceptTcpClient();
                using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
                received = reader.ReadLine();
                client.GetStream().Write(Encoding.ASCII.GetBytes("button=0" == received ? "on\n" : "off\n"));
            }, TestContext.Current.CancellationToken);
            printed.Clear();
            simulation.Terminal!.Send($"classroom-server {port}\r\n");
            RunUntil(pressed ? "answer on" : "answer off", 20);
            Assert.True(served.Wait(5000, TestContext.Current.CancellationToken));
            Assert.Equal(pressed ? "button=0" : "button=1", received);
            simulation.RunMilliseconds(20);
            double volts = simulation.Volts(PinRef.Parse("feather.D5"));
            Assert.InRange(volts, pressed ? 3.2 : 0, pressed ? 3.3 : 0.05);
        }
    }

    [Theory(DisplayName = "Feather ESP32-S3 on the breadboard: CircuitPython joins Wi-Fi from settings.toml, tells a server on this computer a pushbutton's level, and drives a pin as it answers")]
    [InlineData(EspParts.FeatherS3Tft)]
    [InlineData(EspParts.FeatherS3ReverseTft)]
    public void CircuitPython(string type)
    {
        string? rom = CircuitPythonFirmware.RomPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        string? image = EspParts.FeatherS3ReverseTft == type
            ? Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_REVERSE_CIRCUITPYTHON")
                ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.CircuitPythonFeatherS3ReverseTft.Name)
            : CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-feather-wifi").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "code.py"), Program);
            File.WriteAllText(Path.Combine(folder, "settings.toml"),
                "CIRCUITPY_WIFI_SSID = \"ClassroomNet\"\nCIRCUITPY_WIFI_PASSWORD = \"secret123\"\n");
            Check(type, Path.Combine(folder, "code.py"),
                file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT on the breadboard: an Arduino sketch joins Wi-Fi by its .elf file's symbols and does the same")]
    public void Arduino()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        string? sketch = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_WIFI_SKETCH");
        Assert.SkipUnless(null != sketch && File.Exists(sketch), "UBOARDSIM_FEATHER_WIFI_SKETCH does not name a built sketch.");
        Check(EspParts.FeatherS3Tft, sketch, _ => File.ReadAllBytes(rom!));
    }
}
