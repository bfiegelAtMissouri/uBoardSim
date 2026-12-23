// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Tests;

/// <summary>
/// Three Feather ESP32-S3 TFTs on one <see cref="WirelessNetwork"/>, each running tests/Sketches/WifiBoards, given the
/// commands three ESP32 boards were given (tools/measurements/wifi_boards). Skipped without the ESP32-S3 mask ROM or the
/// sketch's .ino.merged.bin with its .elf beside it (UBOARDSIM_WIFI_BOARDS_SKETCH).
/// </summary>
public class WifiBoardsTests
{
    private sealed class Room
    {
        private readonly List<(string Name, FirmwareFeather Board, StringBuilder Printed)> boards = [];

        public WirelessNetwork Network { get; }

        public Room(VirtualAccessPoint router, params string[] names)
        {
            string? rom = CircuitPythonFirmware.RomPath;
            Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
            string? sketch = Environment.GetEnvironmentVariable("UBOARDSIM_WIFI_BOARDS_SKETCH");
            Assert.SkipUnless(null != sketch && File.Exists(sketch), "UBOARDSIM_WIFI_BOARDS_SKETCH does not name a built sketch.");
            var symbols = FirmwareSymbols.Beside(sketch);
            Assert.SkipUnless(null != symbols, "The sketch's .elf file is not beside it.");
            Network = new WirelessNetwork(router);
            byte[] romImage = File.ReadAllBytes(rom!);
            var plan = FlashLoader.FromFile(sketch!, EspChip.Esp32S3, FeatherEsp32S3Tft.FlashSize);
            foreach (string name in names)
            {
                var board = new FirmwareFeather(romImage, plan, mac: [0x7C, 0xDF, 0xA1, 0, 1, (byte)(16 * boards.Count)]);
                Assert.Empty(board.Radio.EnableWifi(symbols!, Network));
                var printed = new StringBuilder();
                board.SerialReceived += text => printed.Append(text);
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

    /// <summary>The milliseconds before <paramref name="text"/> in what a board printed.</summary>
    private static int At(string printed, string text)
    {
        var match = Regex.Match(printed, @"(?m)^(\d+) " + Regex.Escape(text));
        Assert.True(match.Success, $"\"{text}\" is not in: {printed}");
        return int.Parse(match.Groups[1].Value);
    }

    [Fact(DisplayName = "Wi-Fi between boards: boards join one's access point, reach it and one another by TCP, UDP, and broadcast, and are refused, lose it, and find it again as three ESP32 boards did")]
    public void BoardsAccessPoint()
    {
        var room = new Room(new VirtualAccessPoint { Ssid = "elsewhere" }, "a", "b", "c");
        var said = room.Do("a", 3, "join uBoardBench secret123");
        Assert.InRange(At(said["a"], "sta disconnected reason=201"), 2300, 2700);
        room.Do("a", 1, "leave");
        said = room.Do("c", 1, "ap uBoardBench secret123");
        At(said["c"], "ap start");
        said = room.Do("a", 4, "only uBoardBench");
        At(said["a"], "found uBoardBench channel=1 auth=3");
        said = room.Do("a", 2.5, "join uBoardBench secret123");
        Assert.InRange(At(said["a"], "sta connected channel=1 auth=3"), 80, 400);
        Assert.InRange(At(said["a"], "sta ip 192.168.4."), 900, 2000);
        At(said["c"], "ap station joined aid=");
        At(said["c"], "ap leased 192.168.4.");
        string first = Regex.Match(said["a"], @"sta ip (\S+)").Groups[1].Value;
        said = room.Do("b", 2.5, "join uBoardBench secret123");
        string second = Regex.Match(said["b"], @"sta ip (\S+)").Groups[1].Value;
        Assert.Equal(["192.168.4.2", "192.168.4.3"], new[] { first, second });

        At(room.Do("a", 2, "tcp 192.168.4.1 hello")["a"], "tcp HELLO");
        At(room.Do("a", 2, $"tcp {second} hello")["a"], "tcp HELLO");
        At(room.Do("b", 2, $"tcp {first} hello")["b"], "tcp HELLO");
        At(room.Do("a", 1.5, $"udp {second} hello")["a"], $"udp HELLO from {second}");
        said = room.Do("a", 1.5, "udp 192.168.4.255 hello");
        At(said["a"], "udp HELLO from 192.168.4.1");
        At(said["a"], $"udp HELLO from {second}");

        said = room.Do("b", 1, "leave");
        At(said["b"], "sta disconnected reason=8");
        At(said["c"], "ap station left aid=");
        At(room.Do("a", 6, $"tcp {second} hello")["a"], "tcp no connection");
        said = room.Do("b", 4, "join uBoardBench wrongpass");
        Assert.InRange(At(said["b"], "sta disconnected reason=15"), 2900, 3500);
        Assert.DoesNotContain("reason=36", said["b"]);
        room.Do("b", 1, "leave");

        said = room.Do("c", 12, "stop");
        At(said["c"], "ap station left aid=");
        Assert.Contains("sta disconnected reason=200", said["a"]);
        Assert.DoesNotMatch(@"reason=200\n\d+ sta disconnected reason=36", said["a"]);
        Assert.Contains("sta disconnected reason=201", said["a"]);
        said = room.Do("c", 5, "ap uBoardBench secret123");
        Assert.Contains("sta connected channel=1 auth=3", said["a"]);
        At(room.Do("a", 2, "tcp 192.168.4.1 again")["a"], "tcp AGAIN");
        At(room.Do("c", 1, "ip")["c"], "sta ");
    }

    [Fact(DisplayName = "Wi-Fi between boards: on the router, boards under one network name reach one another, a board under another name does not, and one that joined before the name's board started moves to it")]
    public void Router()
    {
        var room = new Room(new VirtualAccessPoint(), "a", "b", "c");
        string Address(string name, string network) =>
            Regex.Match(room.Do(name, 2.5, $"join {network} secret123")[name], @"sta ip (\S+)").Groups[1].Value;
        string a = Address("a", "Lab"), b = Address("b", "Lab"), c = Address("c", "Home");
        Assert.Equal(["192.168.50.2", "192.168.50.3", "192.168.50.4"], new[] { a, b, c });
        At(room.Do("a", 2, $"tcp {b} hello")["a"], "tcp HELLO");
        At(room.Do("b", 2, $"tcp {a} hello")["b"], "tcp HELLO");
        At(room.Do("a", 6, $"tcp {c} hello")["a"], "tcp no connection");
        said(room.Do("a", 1.5, "udp 192.168.50.255 hello")["a"]);
        void said(string text)
        {
            At(text, $"udp HELLO from {b}");
            Assert.DoesNotContain(c, text);
        }
        room.Do("c", 1, "leave");
        var moved = room.Do("c", 5, "ap Lab secret123");
        Assert.Contains("sta ip 192.168.4.", moved["a"]);
        Assert.Contains("sta ip 192.168.4.", moved["b"]);
    }
}
