// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>
/// The CAN transceiver part: its levels on a bench supply, and a Feather and a XIAO on one bus with tests/Sketches/CanBoards. The latter
/// is skipped unless UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32C3_ROM_ELF name the mask ROMs, and UBOARDSIM_FEATHER_CAN_SKETCH and
/// UBOARDSIM_XIAO_CAN_SKETCH the sketch's .ino.merged.bin for each board.
/// </summary>
public class CanTransceiverTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private static Project Parts(params (string Id, string Type, string? Program, (string Name, double Value)[] Settings)[] parts)
    {
        var project = new Project();
        foreach (var (id, type, program, settings) in parts)
        {
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = type, X = 100 * project.Parts.Count, Y = 0, Program = program,
                Params = settings.ToDictionary(setting => setting.Name, setting => Project.Value(setting.Value)),
            });
        }
        return project;
    }

    private static void Wire(Project project, params (string From, string To)[] wires)
    {
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = from, To = to });
    }

    /// <summary>Two transceivers on a bus, the first one's TX and SLNT on switches that give 3.3 V at first, and 0 V.</summary>
    private static CircuitSimulation Pair(double termination)
    {
        var project = Parts(("vcc", "dc-supply", null, [("volts", 3.3)]), ("a", "can-pal", null, [("termination", termination)]),
            ("b", "can-pal", null, [("termination", termination)]), ("tx", "slide-switch", null, [("position", 0)]),
            ("silent", "slide-switch", null, [("position", 1)]));
        Wire(project, ("vcc.+", "a.VCC"), ("vcc.+", "b.VCC"), ("vcc.-", "a.GND"), ("vcc.-", "b.GND"), ("a.CANH", "b.CANH"), ("a.CANL", "b.CANL"),
            ("vcc.+", "tx.1"), ("vcc.-", "tx.3"), ("tx.2", "a.TX"), ("vcc.+", "silent.1"), ("vcc.-", "silent.3"), ("silent.2", "a.SLNT"));
        return new CircuitSimulation(project, Library);
    }

    private static double V(CircuitSimulation simulation, string pin) => simulation.Volts(PinRef.Parse(pin));

    [Fact(DisplayName = "CAN transceiver: 3.5 V and 1.5 V dominant, 2.5 V recessive, RX at both ends, SLNT, and the 1 ms limit on a low TX")]
    public void Levels()
    {
        var simulation = Pair(1);
        Assert.Empty(simulation.Warnings);
        var tx = simulation.Part<IPartControls>("tx");
        void Bus(double high, double low, double rx)
        {
            Assert.Equal(high, V(simulation, "a.CANH"), 1);
            Assert.Equal(low, V(simulation, "a.CANL"), 1);
            Assert.Equal(rx, V(simulation, "a.RX"), 2);
            Assert.Equal(rx, V(simulation, "b.RX"), 2);
        }
        simulation.PowerOn();
        Bus(2.5, 2.5, 3.3);
        tx.Set(0, 1);
        Bus(3.5, 1.5, 0);
        simulation.RunMilliseconds(0.9);
        Bus(3.5, 1.5, 0);
        simulation.RunMilliseconds(0.2);
        Bus(2.5, 2.5, 3.3);
        tx.Set(0, 0);
        tx.Set(0, 1);
        Bus(3.5, 1.5, 0);
        simulation.Part<IPartControls>("silent").Set(0, 0);
        Bus(2.5, 2.5, 3.3);
    }

    [Fact(DisplayName = "CAN transceiver: a bus without termination gets a warning")]
    public void Termination()
    {
        Assert.Equal(2, Pair(0).Warnings.Count(warning => warning.Contains("CANH and CANL")));
    }

    private static string Existing(string variable)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{variable} does not name a file.");
        return path!;
    }

    private static (string Id, string Type, string? Program, (string, double)[] Settings) Board(string id) => "feather" == id
        ? (id, EspParts.FeatherS3Tft, Existing("UBOARDSIM_FEATHER_CAN_SKETCH"), [])
        : (id, EspParts.XiaoEsp32C3, Existing("UBOARDSIM_XIAO_CAN_SKETCH"), []);

    private static readonly (string From, string To)[] FeatherWires =
        [("feather.D5", "a.TX"), ("feather.D6", "a.RX"), ("feather.3V", "a.VCC"), ("feather.GND", "a.GND")];

    private static CircuitSimulation Boards(Project project)
    {
        byte[] s3 = File.ReadAllBytes(Existing("UBOARDSIM_ESP32S3_ROM_ELF")), c3 = File.ReadAllBytes(Existing("UBOARDSIM_ESP32C3_ROM_ELF"));
        var simulation = new CircuitSimulation(project, Library, espFirmware: file => FirmwareStore.Esp32C3Rom == file ? c3 : s3);
        Assert.True(0 == simulation.Warnings.Count, string.Join("\n", simulation.Warnings));
        return simulation;
    }

    private static List<string> Lines(CircuitSimulation simulation, string id)
    {
        var lines = new List<string>();
        simulation.Terminals[id].LineReceived += line => lines.Add(line.Trim());
        return lines;
    }

    [Fact(DisplayName = "CAN bus: a Feather ESP32-S3 and a XIAO ESP32C3 with ESP-IDF's driver at 500 kbit/s receive each other's frames, none lost")]
    public void TwoBoards()
    {
        var project = Parts(Board("feather"), Board("xiao"), ("a", "can-pal", null, []), ("b", "can-pal", null, []));
        Wire(project, [.. FeatherWires, ("xiao.D2", "b.TX"), ("xiao.D3", "b.RX"), ("xiao.3V3", "b.VCC"), ("xiao.GND", "b.GND"), ("feather.GND", "xiao.GND"),
            ("a.CANH", "b.CANH"), ("a.CANL", "b.CANL")]);
        var simulation = Boards(project);
        List<string> feather = Lines(simulation, "feather"), xiao = Lines(simulation, "xiao");
        simulation.PowerOn();
        simulation.RunMilliseconds(2000);
        static int[] Counts(List<string> lines, string from) => [.. lines.Select(line => Regex.Match(line, $"^heard {from}: 8 bytes, count (\\d+)$"))
            .Where(match => match.Success).Select(match => int.Parse(match.Groups[1].Value))];
        foreach (int[] counts in new[] { Counts(feather, "x1abcde"), Counts(xiao, "100") })
        {
            Assert.True(20 <= counts.Length, string.Join("\n", feather) + "\n--\n" + string.Join("\n", xiao));
            Assert.Equal(Enumerable.Range(counts[0], counts.Length), counts);
        }
        // The first board to start finds no one to acknowledge its frames; with both running, no more errors come.
        foreach (var lines in new[] { feather, xiao })
        {
            var errors = lines.Select(line => Regex.Match(line, @"^sent \d+, state 1, errors \d+ 0, bus errors (\d+),")).Where(match => match.Success)
                .Select(match => match.Groups[1].Value).ToList();
            Assert.True(5 < errors.Count && errors[^5] == errors[^1], string.Join("\n", lines));
        }
    }

    [Fact(DisplayName = "CAN bus: a Feather alone on the bus hears no acknowledgment and stays error passive at 128 errors")]
    public void Alone()
    {
        var project = Parts(Board("feather"), ("a", "can-pal", null, []));
        Wire(project, FeatherWires);
        var simulation = Boards(project);
        var lines = Lines(simulation, "feather");
        simulation.PowerOn();
        simulation.RunMilliseconds(1700);
        Assert.Matches(@"^sent \d+, state 1, errors 128 0,", lines.Last(line => line.StartsWith("sent")));
        Assert.DoesNotContain(lines, line => line.StartsWith("heard"));
    }
}
