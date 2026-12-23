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
using UBoardSim.Esp32.Network;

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
        Assert.NotNull(session.Radio.Wifi);
        session.Radio.AccessPoint!.Names["classroom-server"] = IPAddress.Loopback;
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

    [Fact(DisplayName = "Two Feather ESP32-S3s on one breadboard: on the design's Wi-Fi network by its name and password, they reach each other; another name is not found")]
    public void TwoBoards()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        string? sketch = Environment.GetEnvironmentVariable("UBOARDSIM_WIFI_BOARDS_SKETCH");
        Assert.SkipUnless(null != sketch && File.Exists(sketch), "UBOARDSIM_WIFI_BOARDS_SKETCH does not name a built sketch.");
        var project = new Project { Wifi = new WifiSettings { Name = "Lab", Password = "secret123" } };
        foreach (string id in new[] { "one", "two" })
        {
            project.Parts.Add(new PartInstance { Id = id, Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = sketch });
        }
        project = Project.FromJson(project.ToJson());
        byte[] romImage = File.ReadAllBytes(rom!);
        var simulation = new CircuitSimulation(project, Library, espFirmware: _ => romImage);
        Assert.Empty(simulation.Warnings);
        var printed = new Dictionary<string, StringBuilder>();
        var told = new StringBuilder();
        foreach (var (id, session) in simulation.Feathers)
        {
            var text = printed[id] = new StringBuilder();
            session.SerialReceived += received => text.Append(received);
            session.Radio.Wifi!.Log += sentence => told.AppendLine($"{id}: {sentence}");
        }
        void Do(string id, string command, string answer, double seconds)
        {
            printed[id].Clear();
            simulation.Feathers[id].Type(command + "\n");
            for (double t = 0; seconds > t && !printed[id].ToString().Contains(answer); t += 0.02)
            {
                simulation.RunMilliseconds(20);
            }
            Assert.Contains(answer, printed[id].ToString());
        }
        simulation.PowerOn();
        simulation.RunMilliseconds(1000);
        Do("one", "join Labb secret123", "sta disconnected reason=201", 4);
        Do("one", "leave", "sta disconnected reason=36", 1);
        Do("one", "join Lab secret123", "sta ip 192.168.50.2", 3);
        Do("two", "join Lab secret123", "sta ip 192.168.50.3", 3);
        Do("one", "tcp 192.168.50.3 hello", "tcp HELLO", 3);
        Do("two", "tcp 192.168.50.2 hello", "tcp HELLO", 3);
        // Port 7 of each board on this computer, and on its network's address for other devices when they may connect.
        using var here = new PortForwarder(simulation.Feathers["one"].Radio.ConnectToBoard, [7], false);
        using var everywhere = new PortForwarder(simulation.Feathers["two"].Radio.ConnectToBoard, [7], true);
        Assert.NotEqual(here.LocalPorts[7], everywhere.LocalPorts[7]);
        string Ask(IPAddress address, int port)
        {
            using var client = new TcpClient();
            client.Connect(address, port);
            client.GetStream().Write("hello\n"u8);
            client.ReceiveTimeout = 60_000;
            var answer = Task.Factory.StartNew(() =>
            {
                using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
                return reader.ReadLine();
            }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            for (int step = 0; 250 > step && !answer.IsCompleted; ++step)
            {
                simulation.RunMilliseconds(20);
            }
            Assert.True(answer.IsCompleted, "No answer.");
            return answer.Result ?? "";
        }
        Assert.Equal("HELLO", Ask(IPAddress.Loopback, here.LocalPorts[7]));
        if (PortForwarder.ComputerAddress() is { } computer)
        {
            Assert.Equal("HELLO", Ask(computer, everywhere.LocalPorts[7]));
            Assert.Throws<SocketException>(() => Ask(computer, here.LocalPorts[7]));
        }
        Assert.Contains("one: The board's address on the network is 192.168.50.2", told.ToString());
        Assert.Contains("two: The board's address on the network is 192.168.50.3", told.ToString());
        Assert.DoesNotContain("two: The board's address on the network is 192.168.50.2", told.ToString());
    }
}
