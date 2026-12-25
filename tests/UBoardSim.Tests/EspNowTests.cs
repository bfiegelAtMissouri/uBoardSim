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
/// ESP-NOW between a XIAO ESP32C3 (A) and a XIAO ESP32C6 (B) in a design, both running tests/Sketches/EspNowBoards and given the commands of
/// tools/measurements/esp_now/steps.txt: the answers and times are those of the real boards. Skipped unless UBOARDSIM_ESP32C3_ROM_ELF and
/// UBOARDSIM_ESP32C6_ROM_ELF name the mask ROMs and UBOARDSIM_ESP_NOW_SKETCHES a folder with the sketch's .ino.merged.bin and .elf for each
/// chip as c3.bin, c3.elf, c6.bin, and c6.elf.
/// </summary>
public class EspNowTests
{
    private static string Existing(string? path, string what)
    {
        Assert.SkipUnless(null != path && File.Exists(path), $"{what} does not name a file.");
        return path!;
    }

    private static byte[] Rom(string variable) => File.ReadAllBytes(Existing(Environment.GetEnvironmentVariable(variable), variable));

    [Fact(DisplayName = "ESP-NOW: two boards in a design give the answers of a real ESP32-C3 and C6, and take their times")]
    public void AsMeasured()
    {
        const string Sketches = "UBOARDSIM_ESP_NOW_SKETCHES";
        string folder = Environment.GetEnvironmentVariable(Sketches) ?? "";
        byte[] c3 = Rom("UBOARDSIM_ESP32C3_ROM_ELF"), c6 = Rom("UBOARDSIM_ESP32C6_ROM_ELF");
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "a", Type = EspParts.XiaoEsp32C3, X = 0, Y = 0, Program = Existing(Path.Combine(folder, "c3.bin"), Sketches) });
        project.Parts.Add(new PartInstance { Id = "b", Type = EspParts.XiaoEsp32C6, X = 0, Y = 60, Program = Existing(Path.Combine(folder, "c6.bin"), Sketches) });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: file => FirmwareStore.Esp32C3Rom == file ? c3 : c6);
        Assert.Empty(simulation.Warnings);
        var printed = new Dictionary<char, StringBuilder> { ['A'] = new(), ['B'] = new() };
        var (a, b) = (simulation.EspBoards["a"], simulation.C6Boards["b"]);
        a.Chip.UsbConsoleWritten += data => printed['A'].Append(Encoding.ASCII.GetString(data));
        b.Chip.UsbConsoleWritten += data => printed['B'].Append(Encoding.ASCII.GetString(data));
        simulation.PowerOn();
        simulation.RunMilliseconds(1200);
        string[] Ask(char name, string command)
        {
            var text = printed[name].Clear();
            byte[] typed = Encoding.ASCII.GetBytes(command + "\n");
            if ('A' == name) a.SendUsbSerial(typed);
            else b.SendUsbSerial(typed);
            for (int n = 0; 300 > n && !text.ToString().EndsWith("\n.\r\n", StringComparison.Ordinal); ++n) simulation.RunMilliseconds(10);
            string[] lines = text.ToString().Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(0 < lines.Length && "." == lines[^1], $"{name} {command}: {text}");
            return lines[..^1];
        }
        string mac = "";
        foreach (char name in "AB")
        {
            Ask(name, "wifi");
            mac += $"{name} {Ask(name, "mac")[^1]}\n";
            Ask(name, "off");
        }
        foreach (char name in "AB")
            foreach (string known in (mac + "C 02:00:00:00:00:77\n* *").Split('\n')) Ask(name, "name " + known);

        string[] measured = FeatherMeasurement.Printed("esp_now", "measured_c3_c6.txt");
        var differences = new List<string>();
        for (int at = 1; measured.Length > at;)
        {
            string step = measured[at++];
            var expected = new List<string>();
            for (; measured.Length > at && measured[at].StartsWith("    ", StringComparison.Ordinal); ++at) expected.Add(measured[at][4..]);
            string[] answer = Ask(step[0], step[2..]);
            // The library's own messages have the time in them.
            static string Plain(string line) => Regex.Replace(line, @"^E \(\d+\)", "E");
            static bool IsTimes(string line) => line.StartsWith("  #", StringComparison.Ordinal);
            string[] told = [.. answer.Where(line => !IsTimes(line)).Select(Plain)], real = [.. expected.Where(line => !IsTimes(line)).Select(Plain)];
            if (!told.SequenceEqual(real)) differences.Add($"{step}\n  here:  {string.Join(" | ", told)}\n  there: {string.Join(" | ", real)}");
            // "first told after", "last after", and an echo's mean; the call itself returns sooner here.
            static double[] Times(IEnumerable<string> lines) => [.. lines.Where(IsTimes).SelectMany(line => Regex.Matches(line, @"(?:after|mean) (-?\d+) us")).Select(match => double.Parse(match.Groups[1].Value))];
            double[] times = Times(answer), realTimes = Times(expected);
            TestContext.Current.TestOutputHelper?.WriteLine($"{step}: {string.Join(" ", times)} (there {string.Join(" ", realTimes)})");
            Assert.Equal(realTimes.Length, times.Length);
            for (int n = 0; times.Length > n; ++n)
            {
                // The real radio had to send some again, which takes it up to 3 ms longer.
                double late = times[n] - realTimes[n];
                if (800 + 0.05 * realTimes[n] < late || -3000 > late) differences.Add($"{step}: {times[n]} us, there {realTimes[n]}");
            }
        }
        Assert.True(0 == differences.Count, string.Join("\n", differences));
    }

    private const string Asking = """
        import espnow
        import time
        e = espnow.ESPNow()
        everyone = espnow.Peer(mac=b"\xff" * 6)
        e.peers.append(everyone)
        time.sleep(2)
        e.send(b"who is there?", everyone)
        absent = espnow.Peer(mac=b"\x02\0\0\0\0\x77")
        e.peers.append(absent)
        e.send(b"nobody", absent)
        while True:
            if e:
                packet = e.read()
                print("answer", packet.msg, packet.rssi < 0, e.send_success, e.send_failure)
            time.sleep(0.01)
        """, Answering = """
        import espnow
        e = espnow.ESPNow()
        while True:
            if e:
                packet = e.read()
                print("heard", packet.msg)
                peer = espnow.Peer(mac=packet.mac)
                e.peers.append(peer)
                e.send(b"I am", peer)
        """;

    [Fact(DisplayName = "ESP-NOW: CircuitPython's espnow on two Feathers in a design: one's broadcast reaches the other, which answers its sender")]
    public void CircuitPython()
    {
        byte[] rom = File.ReadAllBytes(Existing(CircuitPythonFirmware.RomPath, CircuitPythonFirmware.RomVariable));
        byte[] image = File.ReadAllBytes(Existing(CircuitPythonFirmware.ImagePath, CircuitPythonFirmware.CircuitPythonVariable));
        string folder = Directory.CreateTempSubdirectory("espnow").FullName;
        try
        {
            var project = new Project();
            foreach (var (id, program) in new[] { ("asks", Asking), ("answers", Answering) })
            {
                string path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, id)).FullName, "code.py");
                File.WriteAllText(path, program);
                project.Parts.Add(new PartInstance { Id = id, Type = EspParts.FeatherS3Tft, X = 0, Y = 60 * project.Parts.Count, Program = path });
            }
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: file => FirmwareStore.Esp32S3Rom == file ? rom : image);
            Assert.Empty(simulation.Warnings);
            var printed = new StringBuilder();
            foreach (string id in new[] { "asks", "answers" }) simulation.Feathers[id].SerialReceived += text => printed.Append(text);
            simulation.PowerOn();
            for (int n = 0; 100 > n && !printed.ToString().Contains("answer b", StringComparison.Ordinal); ++n) simulation.RunMilliseconds(100);
            simulation.RunMilliseconds(100);
            Assert.True(printed.ToString().Contains("heard b'who is there?'", StringComparison.Ordinal), printed.ToString());
            Assert.True(printed.ToString().Contains("answer b'I am' True", StringComparison.Ordinal), printed.ToString());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
