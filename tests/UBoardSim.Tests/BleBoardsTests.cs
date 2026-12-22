// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Bluetooth;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// Feather ESP32-S3 TFTs on one <see cref="BleAir"/>, each running tests/Sketches/BleBoards. Skipped without the ESP32-S3 mask
/// ROM or the sketch's .ino.merged.bin with its .elf beside it (UBOARDSIM_BLE_BOARDS_SKETCH).
/// </summary>
public class BleBoardsTests
{
    private sealed class Room
    {
        private readonly List<(string Name, FirmwareFeather Board, StringBuilder Printed)> boards = [];

        public Room(params string[] names)
        {
            string? rom = CircuitPythonFirmware.RomPath;
            Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
            string? sketch = Environment.GetEnvironmentVariable("UBOARDSIM_BLE_BOARDS_SKETCH");
            Assert.SkipUnless(null != sketch && File.Exists(sketch), "UBOARDSIM_BLE_BOARDS_SKETCH does not name a built sketch.");
            var symbols = FirmwareSymbols.Beside(sketch);
            Assert.SkipUnless(null != symbols, "The sketch's .elf file is not beside it.");
            var air = new BleAir();
            byte[] romImage = File.ReadAllBytes(rom!);
            var plan = FlashLoader.FromFile(sketch!, EspChip.Esp32S3, FeatherEsp32S3Tft.FlashSize);
            foreach (string name in names)
            {
                var board = new FirmwareFeather(romImage, plan, mac: [0x7C, 0xDF, 0xA1, 0, 1, (byte)(16 * boards.Count)]);
                Assert.Empty(board.EnableBluetooth(symbols!, air));
                var printed = new StringBuilder();
                board.SerialReceived += text => printed.Append(text);
                board.UartReceived += text => printed.Append(text);
                if ("1" == Environment.GetEnvironmentVariable("UBOARDSIM_BLE_TRACE"))
                    board.Bluetooth!.Passed += (toHost, packet) => TestContext.Current.TestOutputHelper?.WriteLine(
                        $"{board.Seconds:0.000} {name} {(toHost ? "<" : ">")} {Convert.ToHexStringLower(packet)}");
                boards.Add((name, board, printed));
            }
            Run(1);
        }

        private void Run(double seconds)
        {
            for (double t = 0; seconds > t; t += 0.001)
                foreach (var (_, board, _) in boards) board.Run(0.001);
        }

        /// <summary>Types a command to a board, runs every board, and returns what each printed.</summary>
        public Dictionary<string, string> Do(string name, double seconds, string command)
        {
            foreach (var (_, _, printed) in boards) printed.Clear();
            boards.Single(board => name == board.Name).Board.Type(command + "\n");
            Run(seconds);
            var all = boards.ToDictionary(board => board.Name, board => board.Printed.ToString().Replace("\r", ""));
            foreach (var (who, text) in all)
                foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    TestContext.Current.TestOutputHelper?.WriteLine($"{who}: {line}");
            return all;
        }
    }

    [Fact(DisplayName = "Bluetooth between boards: one finds another by its service, connects by its name, reads, writes, is notified, reads what needs encryption, leaves, and comes back")]
    public void Boards()
    {
        var room = new Room("a", "b");
        Assert.Contains("serving", room.Do("a", 1, "serve uB one")["a"]);
        Assert.Contains("found uB one 7c:df:a1:00:01:02 rssi=-50", room.Do("b", 4, "find 3")["b"]);
        var said = room.Do("b", 4, "connect uB one");
        Assert.Contains("client connected", said["b"]);
        Assert.Contains("server connected", said["a"]);
        Assert.Contains("service 5b1d0001-7a3e-4c55-9e0b-1f2a3b4c5d6e", said["b"]);
        Assert.Matches(@"read \d+ length=", room.Do("b", 1, "read counter")["b"]);
        Assert.Contains(" length=300 ", room.Do("b", 1, "read long")["b"]);
        Assert.Contains("notify on", room.Do("b", 1, "notify on")["b"]);
        said = room.Do("b", 1, "write hello");
        Assert.Contains("server got hello", said["a"]);
        Assert.Contains("echo HELLO", said["b"]);
        Assert.InRange(Regex.Matches(said["b"], @"counter \d+").Count, 3, 6);
        room.Do("b", 1, "notify off");
        room.Do("b", 4, "blast 200");
        Assert.Contains("blasted 200", room.Do("a", 0.5, "blasted")["a"]);
        Assert.Contains("read hidden", room.Do("b", 4, "read secret")["b"] + room.Do("b", 2, "read secret")["b"]);
        said = room.Do("b", 1, "leave");
        Assert.Contains("client disconnected", said["b"]);
        Assert.Contains("server disconnected", said["a"]);
        said = room.Do("b", 4, "connect uB one");
        Assert.Contains("client connected", said["b"]);
        Assert.Contains("read hidden", room.Do("b", 1, "read secret")["b"]);
    }

    // CircuitPython's own Bluetooth module, _bleio, which adafruit_ble is built on, looks for the sketch's service and connects.
    private const string PythonClient = """
        import time, _bleio
        adapter = _bleio.adapter
        service = bytes(_bleio.UUID("5b1d0001-7a3e-4c55-9e0b-1f2a3b4c5d6e").uuid128)
        time.sleep(2)
        connection = None
        while not connection:
            for entry in adapter.start_scan(prefixes=b"\x11\x07" + service, timeout=1, interval=0.1, window=0.1):
                adapter.stop_scan()
                print("found", entry.address, entry.rssi)
                connection = adapter.connect(entry.address, timeout=5)
                print("connected")
                break
        while True:
            time.sleep(1)
        """;

    [Fact(DisplayName = "Bluetooth in a design: CircuitPython on a Reverse TFT finds an Arduino sketch on a Feather TFT by its service and connects to it")]
    public void PythonAndArduinoInADesign()
    {
        string? rom = CircuitPythonFirmware.RomPath, sketch = Environment.GetEnvironmentVariable("UBOARDSIM_BLE_BOARDS_SKETCH");
        string? image = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_REVERSE_CIRCUITPYTHON");
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != sketch && File.Exists(sketch), "UBOARDSIM_BLE_BOARDS_SKETCH does not name a built sketch.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the Reverse TFT is not available.");
        string code = Path.Combine(Directory.CreateTempSubdirectory("uboardsim-ble").FullName, "code.py");
        try
        {
            File.WriteAllText(code, PythonClient);
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "python", Type = EspParts.FeatherS3ReverseTft, X = 0, Y = 0, Program = code });
            project.Parts.Add(new PartInstance { Id = "sketch", Type = EspParts.FeatherS3Tft, X = 0, Y = 60, Program = sketch });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!));
            Assert.Empty(simulation.Warnings);
            StringBuilder fromPython = new(), fromSketch = new();
            simulation.Feathers["python"].SerialReceived += text => fromPython.Append(text);
            simulation.Feathers["sketch"].SerialReceived += text => fromSketch.Append(text);
            string Python() => fromPython.ToString().Replace("\r", "").Replace("\n", "");
            simulation.PowerOn();
            simulation.RunMilliseconds(1500);
            simulation.Feathers["sketch"].Type("serve uB one\n");
            for (int t = 0; 100 > t && !(Python().Contains("connected") && fromSketch.ToString().Contains("server connected")); ++t)
            {
                simulation.RunMilliseconds(100);
            }
            TestContext.Current.TestOutputHelper?.WriteLine(fromPython + "\n" + fromSketch);
            Assert.Contains("server connected", fromSketch.ToString());
            Assert.Contains("found <Address 7c:df:a1:00:00:13> -50connected", Python());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(code)!, true);
        }
    }
}
