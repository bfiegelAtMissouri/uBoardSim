// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// A XIAO ESP32C3 and a Feather ESP32-S3 TFT in a design, on its Wi-Fi and its Bluetooth, each running
/// tests/Sketches/BleBoards or WifiBoards built for it. Skipped without the mask ROMs or the sketches' .ino.merged.bin with
/// their .elf beside them (UBOARDSIM_XIAO_BLE_SKETCH, UBOARDSIM_BLE_BOARDS_SKETCH, UBOARDSIM_XIAO_WIFI_SKETCH,
/// UBOARDSIM_WIFI_BOARDS_SKETCH).
/// </summary>
public class XiaoRadioTests
{
    private sealed class Pair
    {
        private readonly CircuitSimulation simulation;
        private readonly Dictionary<string, StringBuilder> printed = new() { ["xiao"] = new(), ["feather"] = new() };

        public CircuitSimulation Simulation => simulation;

        /// <param name="xiaoSketch">The variable that names the XIAO's sketch: a XIAO ESP32C6's if it says so, else a XIAO ESP32C3's.</param>
        public Pair(string xiaoSketch, string featherSketch, IReadOnlyDictionary<string, BoardMemory>? memories = null)
        {
            string File(string variable)
            {
                string? path = Environment.GetEnvironmentVariable(variable);
                Assert.SkipUnless(null != path && System.IO.File.Exists(path), $"{variable} does not name a file.");
                return path!;
            }
            bool c6 = xiaoSketch.Contains("C6", StringComparison.Ordinal);
            string xiaoRom = File(c6 ? "UBOARDSIM_ESP32C6_ROM_ELF" : "UBOARDSIM_ESP32C3_ROM_ELF"), s3Rom = File("UBOARDSIM_ESP32S3_ROM_ELF");
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "xiao", Type = c6 ? EspParts.XiaoEsp32C6 : EspParts.XiaoEsp32C3, X = 0, Y = 0, Program = File(xiaoSketch) });
            project.Parts.Add(new PartInstance { Id = "feather", Type = EspParts.FeatherS3Tft, X = 0, Y = 60, Program = File(featherSketch) });
            simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => System.IO.File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? s3Rom : xiaoRom), memories: memories);
            Assert.Empty(simulation.Warnings);
            Action<byte[]> print = data => printed["xiao"].Append(Encoding.ASCII.GetString(data));
            if (c6) simulation.C6Boards["xiao"].Chip.UsbConsoleWritten += print;
            else simulation.EspBoards["xiao"].Chip.UsbConsoleWritten += print;
            simulation.Feathers["feather"].SerialReceived += text => printed["feather"].Append(text);
            simulation.PowerOn();
            simulation.RunMilliseconds(1200);
        }

        /// <summary>Types a command to a board, runs the design, and returns what each board printed.</summary>
        public (string Xiao, string Feather) Do(string name, double seconds, string command)
        {
            foreach (var text in printed.Values) text.Clear();
            byte[] typed = Encoding.ASCII.GetBytes(command + "\n");
            if (simulation.C6Boards.TryGetValue(name, out var c6)) c6.SendUsbSerial(typed);
            else if ("xiao" == name) simulation.EspBoards[name].SendUsbSerial(typed);
            else simulation.Feathers[name].Type(command + "\n");
            simulation.RunMilliseconds(1000 * seconds);
            foreach (var (who, text) in printed)
                foreach (string line in text.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    TestContext.Current.TestOutputHelper?.WriteLine($"{who}: {line}");
            return (printed["xiao"].ToString().Replace("\r", ""), printed["feather"].ToString().Replace("\r", ""));
        }
    }

    [Theory(DisplayName = "Bluetooth in a design between a XIAO ESP32C3 or C6 and a Feather ESP32-S3: one finds the other by its service, connects, reads, writes, is notified, reads what needs encryption, and leaves")]
    [InlineData("xiao", "feather", "UBOARDSIM_XIAO_BLE_SKETCH")]
    [InlineData("feather", "xiao", "UBOARDSIM_XIAO_BLE_SKETCH")]
    [InlineData("xiao", "feather", "UBOARDSIM_XIAO_C6_BLE_SKETCH")]
    [InlineData("feather", "xiao", "UBOARDSIM_XIAO_C6_BLE_SKETCH")]
    public void Bluetooth(string server, string client, string xiaoSketch)
    {
        var pair = new Pair(xiaoSketch, "UBOARDSIM_BLE_BOARDS_SKETCH");
        (string Server, string Client) Do(string name, double seconds, string command)
        {
            var (xiao, feather) = pair.Do(name, seconds, command);
            return "xiao" == server ? (xiao, feather) : (feather, xiao);
        }
        Assert.Contains("serving", Do(server, 1, "serve uB one").Server);
        Assert.Contains($"found uB one {pair.Simulation.EspRadios[server].BluetoothAddress}", Do(client, 4, "find 3").Client);
        var said = Do(client, 4, "connect uB one");
        Assert.Contains("services took", said.Client);
        Assert.Contains("client connected", said.Client);
        Assert.Contains("server connected", said.Server);
        Assert.Contains(" length=300 ", Do(client, 1, "read long").Client);
        Assert.Contains("notify on", Do(client, 1, "notify on").Client);
        said = Do(client, 1, "write hello");
        Assert.Contains("server got hello", said.Server);
        Assert.Contains("echo HELLO", said.Client);
        Assert.InRange(Regex.Matches(said.Client, @"counter \d+").Count, 3, 6);
        Do(client, 1, "notify off");
        Assert.Contains("read hidden", Do(client, 4, "read secret").Client + Do(client, 2, "read secret").Client);
        said = Do(client, 1, "leave");
        Assert.Contains("client disconnected", said.Client);
        Assert.Contains("server disconnected", said.Server);
    }

    [Fact(DisplayName = "Bluetooth bonds stay from one run of a design to the next, as in the flash of real boards: the boards read what needs encryption without pairing again")]
    public void Bond()
    {
        // The packets by which two boards agree on a new key: the Security Manager's Pairing Public Key.
        const int ChannelAt = 7, SecurityManager = 6, CodeAt = 9, PairingPublicKey = 0x0C;
        static (Pair Pair, int Keys) Connect(IReadOnlyDictionary<string, BoardMemory>? memories)
        {
            var pair = new Pair("UBOARDSIM_XIAO_BLE_SKETCH", "UBOARDSIM_BLE_BOARDS_SKETCH", memories);
            int keys = 0;
            pair.Simulation.EspRadios["feather"].Bluetooth!.Passed += (_, packet) =>
                keys += CodeAt < packet.Length && 2 == packet[0] && SecurityManager == packet[ChannelAt] && 0 == packet[ChannelAt + 1] && PairingPublicKey == packet[CodeAt] ? 1 : 0;
            pair.Do("xiao", 1, "serve uB one");
            Assert.Contains("read hidden", pair.Do("feather", 4, "connect uB one").Feather + pair.Do("feather", 4, "read secret").Feather);
            pair.Do("feather", 1, "leave");
            return (pair, keys);
        }
        var (first, keys) = Connect(null);
        Assert.Equal(2, keys);
        Assert.Equal(0, Connect(first.Simulation.Memories()).Keys);
    }

    [Theory(DisplayName = "Wi-Fi in a design between a XIAO ESP32C3 or C6 and a Feather ESP32-S3: each reaches the other by TCP through the router, and the Feather joins the XIAO's access point and reaches it by TCP and UDP")]
    [InlineData("UBOARDSIM_XIAO_WIFI_SKETCH")]
    [InlineData("UBOARDSIM_XIAO_C6_WIFI_SKETCH")]
    public void Wifi(string xiaoSketch)
    {
        var pair = new Pair(xiaoSketch, "UBOARDSIM_WIFI_BOARDS_SKETCH");
        static string Address(string text) => Regex.Match(text, @"sta ip (\S+)").Groups[1].Value;
        string xiao = Address(pair.Do("xiao", 2.5, "join Lab secret123").Xiao);
        string feather = Address(pair.Do("feather", 2.5, "join Lab secret123").Feather);
        Assert.Equal(["192.168.50.2", "192.168.50.3"], new[] { xiao, feather });
        Assert.Contains("tcp HELLO", pair.Do("xiao", 2, $"tcp {feather} hello").Xiao);
        Assert.Contains("tcp HELLO", pair.Do("feather", 2, $"tcp {xiao} hello").Feather);
        Assert.Contains("sta disconnected reason=8", pair.Do("xiao", 1, "leave").Xiao);
        pair.Do("feather", 1, "leave");
        Assert.Contains("ap start", pair.Do("xiao", 1, "ap uBoardBench secret123").Xiao);
        var said = pair.Do("feather", 2.5, "join uBoardBench secret123");
        Assert.Contains("ap station joined", said.Xiao);
        Assert.Contains("sta ip 192.168.4.2", said.Feather);
        Assert.Contains("tcp HELLO", pair.Do("feather", 2, "tcp 192.168.4.1 hello").Feather);
        Assert.Contains("udp HELLO from 192.168.4.1", pair.Do("feather", 1.5, "udp 192.168.4.1 hello").Feather);
    }
}
