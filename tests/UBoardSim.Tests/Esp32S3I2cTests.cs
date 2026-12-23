// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's I2C0 as a master against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_i2c): the edges of its
/// lines and its raw interrupts in transactions with nothing on the bus, with a line held low, and with one that stays high; the
/// bus clear; a lost arbitration; the FIFOs' ends; and what Wire returns. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask
/// ROM and UBOARDSIM_FEATHER_I2C_BUS_SKETCH and UBOARDSIM_FEATHER_I2C_MORE_SKETCH the folder's sketches. I2C0 as a slave is compared with
/// tools/measurements/s3_i2c_slave's printout, with UBOARDSIM_FEATHER_I2C_SLAVE_SKETCH.</summary>
public partial class Esp32S3I2cTests
{
    /// <summary>One transaction of a printout: its name, its lines' edges, when each raw interrupt rose, and what followed.</summary>
    record Case(string Name, List<(double At, string Lines)> Edges, Dictionary<uint, double> Raised, string Registers);

    [GeneratedRegex(@"(\d+\.\d):(?:([01]{2})|\[([0-9a-f]+)\])")]
    private static partial Regex Event();

    static List<Case> Cases(IReadOnlyList<string> lines)
    {
        List<Case> cases = [];
        for (int n = 0; lines.Count > n; ++n)
        {
            int name = lines[n].IndexOf(": lines ", StringComparison.Ordinal);
            if (0 > name && !lines[n].StartsWith("clear", StringComparison.Ordinal) && !lines[n].StartsWith("second part", StringComparison.Ordinal)) continue;
            var found = new Case(lines[n][..(0 > name ? lines[n].IndexOf(':') : name)], [], [], "");
            for (int k = 0 > name ? n : n + 1; lines.Count > k; ++k)
            {
                if (lines[k].StartsWith("  ", StringComparison.Ordinal))
                {
                    cases.Add(found with { Registers = lines[k] });
                    break;
                }
                foreach (Match match in Event().Matches(lines[k]))
                {
                    double at = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (match.Groups[2].Success) found.Edges.Add((at, match.Groups[2].Value));
                    else
                        for (uint raised = uint.Parse(match.Groups[3].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture); 0 != raised; raised &= raised - 1)
                            found.Raised.TryAdd(raised & ~(raised - 1), at);
                }
            }
        }
        return cases;
    }

    // Each of these follows a transaction that a stuck line had stopped, and the board began it with what that one had left in the
    // controller, although the program had reset it (GAPS.md S3-17).
    static readonly string[] Leftovers = ["SCL low from bit 5", "SDA high from bit 1", "arbitration, nothing on the bus"];

    /// <summary>The edges but for the first, which the program sees or misses by when it begins to look, and for a line that comes
    /// back within a microsecond, which it does when the program holds it just as the controller moves it.</summary>
    static List<(double At, string Lines)> Settled(List<(double At, string Lines)> edges)
    {
        List<(double At, string Lines)> settled = [];
        foreach (var edge in edges.Where(edge => 3 < edge.At))
        {
            if (2 <= settled.Count && 1 > edge.At - settled[^1].At && settled[^2].Lines == edge.Lines) settled.RemoveAt(settled.Count - 1);
            else settled.Add(edge);
        }
        return settled;
    }

    static void Compare(IReadOnlyList<string> printed, IReadOnlyList<string> said)
    {
        List<Case> measured = Cases(printed), simulated = Cases(said);
        Assert.Equal(measured.Select(one => one.Name), simulated.Select(one => one.Name));
        HashSet<string> compared = [];
        foreach (var (board, had) in measured.Zip(simulated))
        {
            if (Leftovers.Contains(board.Name)) continue;
            // The second time, the program holds SCL within a microsecond of the end of its wait, after which the hold is no stretch.
            if (!compared.Add(board.Name) && "SCL low 25 us from a low time" == board.Name) continue;
            List<(double At, string Lines)> wanted = Settled(board.Edges), got = Settled(had.Edges);
            Assert.True(1 >= Math.Abs(wanted.Count - got.Count), $"{board.Name}: {got.Count} edges, {wanted.Count} on the board");
            foreach (var (one, other) in wanted.Zip(got))
                Assert.True(one.Lines == other.Lines && 2.5 >= Math.Abs(one.At - other.At), $"{board.Name}: {other.Lines} at {other.At}, {one.Lines} at {one.At} on the board");
            // What rises as the program stops looking is seen or not.
            double last = Math.Max(board.Edges.Select(edge => edge.At).DefaultIfEmpty().Max(), board.Raised.Values.DefaultIfEmpty().Max()) - 2.5;
            static IEnumerable<uint> Before(Case one, double end) => one.Raised.Where(raised => end > raised.Value).Select(raised => raised.Key).Order();
            Assert.Equal(Before(board, last), Before(had, last));
            // The long time-outs count from an edge that the board's loop sees up to a few microseconds late.
            foreach (var (raised, at) in board.Raised.Where(raised => last > raised.Value)) Assert.InRange(had.Raised[raised], at - 8, at + 8);
            // Registers read while the controller still tries depend on the moment.
            if (board.Registers.StartsWith("  after:", StringComparison.Ordinal) && !board.Name.EndsWith("for good", StringComparison.Ordinal)) Assert.Equal(board.Registers, had.Registers);
        }
    }

    [Fact(DisplayName = "ESP32-S3: I2C0's lines, interrupts, and time-outs with a stretched, stuck, or free bus are as on a real Feather, and so is what Wire returns")]
    public void BusAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_I2C_BUS_SKETCH", "I2cBus");
        string[] printed = FeatherMeasurement.Printed("s3_i2c", "measured_bus_feather_esp32s3_tft.txt");
        Compare(printed, said);
        // Wire's calls: their results, and which of them wait for its 50 ms.
        static string[] Calls(IEnumerable<string> lines) =>
            [.. lines.Where(line => line.StartsWith("  Wire, ", StringComparison.Ordinal)).Select(line => Regex.Replace(line, @"after (\d+) us", match => 40_000 < int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) ? "timed out" : "at once"))];
        string[] wanted = Calls(printed), had = Calls(said);
        Assert.Equal(16, wanted.Length);
        // After its first time-outs at the first Wire.begin, the board's calls went on failing (GAPS.md S3-17).
        Assert.Equal(wanted[..3], had[..3]);
        Assert.Equal(wanted[8..], had[8..]);
    }

    [Fact(DisplayName = "ESP32-S3: I2C0's repeated STARTs, bus clear, arbitration, FIFO ends, bit order, and transactions in parts are as on a real Feather")]
    public void MoreAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_I2C_MORE_SKETCH", "I2cMore");
        string[] printed = FeatherMeasurement.Printed("s3_i2c", "measured_more_feather_esp32s3_tft.txt");
        Compare(printed, said);
        static string[] Fifos(IEnumerable<string> lines) =>
            [.. lines.SkipWhile(line => !line.StartsWith("two bytes of four", StringComparison.Ordinal)).Where(line => line.Contains("FIFO_ST", StringComparison.Ordinal) || line.Contains("received", StringComparison.Ordinal) || line.Contains("two more", StringComparison.Ordinal))];
        Assert.Equal(Fifos(printed), Fifos(said));
    }

    [GeneratedRegex(@" after (\d+) us$")]
    private static partial Regex Held();

    [Fact(DisplayName = "ESP32-S3: I2C0 as a slave answers its address, takes and sends bytes, and holds SCL as a real Feather does, register by register")]
    public void SlaveAsMeasured()
    {
        List<string> said = FeatherMeasurement.Run("UBOARDSIM_FEATHER_I2C_SLAVE_SKETCH", "I2cSlave");
        string[] printed = FeatherMeasurement.Printed("s3_i2c_slave", "measured_feather_esp32s3_tft.txt");
        // The last two transactions address the FIFOs' memory, where FIFO_ST and the memory's own registers read what no rule was
        // found for (GAPS.md S3-17): of those, what went over the lines.
        int memory = Array.FindIndex(printed, line => line.StartsWith("RAM", StringComparison.Ordinal));
        Assert.True(memory < said.Count);
        for (int n = 1; 5 > n; ++n)
        {
            double[] wanted = Times(printed[n]), had = Times(said[n]);
            Assert.InRange(had[0], wanted[0] - 0.3, wanted[0] + 0.3);
            Assert.InRange(had[1], wanted[1] - 0.5, wanted[1] + 0.3);
        }
        for (int n = 5; memory > n; ++n)
        {
            Match wanted = Held().Match(printed[n]), had = Held().Match(said[n]);
            Assert.True(Held().Replace(printed[n], "") == Held().Replace(said[n], ""), $"line {n + 1}: {said[n]}, {printed[n]} on the board");
            Assert.Equal(wanted.Success, had.Success);
            if (wanted.Success) Assert.InRange(int.Parse(had.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(wanted.Groups[1].Value, CultureInfo.InvariantCulture) - 4, int.Parse(wanted.Groups[1].Value, CultureInfo.InvariantCulture) + 4);
        }
        static string[] Memory(IEnumerable<string> lines) => [.. lines.Where(line => line.StartsWith("RAM", StringComparison.Ordinal))];
        Assert.Equal(Memory(printed), Memory(said));

        static double[] Times(string line) =>
            [.. Regex.Matches(line, @"(\d+\.\d+) us").Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))];
    }
}
