// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit.Boards;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The two cores of an RP2040 and an RP2350 competing for the bus, as tools/measurements/rp_contention measured them on a
/// Pico and a Pico 2 W.</summary>
public partial class RpContentionTests
{
    const string ProgramsVariable = "UBOARDSIM_RP_CONTENTION";
    const int Port = 7, Core0 = 0, Core1 = 2;

    [Fact(DisplayName = "RP bus: of two cores that ask for a port in one cycle, the one it did not serve last goes first, and the other waits")]
    public void TakesTurns()
    {
        int waits = 0;
        var contest = new CoreContest(false, (_, accesses, _) => waits += accesses);
        Assert.Equal(10ul, contest.Take(Port, Core0, 10, 1));
        Assert.Equal(20ul, contest.Take(Port, Core0, 20, 1));
        // Core 0's access in cycle 20 is put off, since the port served core 0 last.
        Assert.Equal(20ul, contest.Take(Port, Core1, 20, 1));
        Assert.Equal((1, 0, 1), (contest.TakeOwed(Core0), contest.TakeOwed(Core1), waits));
        Assert.Equal(0, contest.TakeOwed(Core0));
        // That one was in cycle 21 then, so core 1 goes first again, unless core 0 has the higher priority.
        Assert.Equal(30ul, contest.Take(Port, Core0, 30, 1));
        contest.Priority = 1;
        Assert.Equal(31ul, contest.Take(Port, Core1, 30, 1));
        Assert.Equal((0, 2), (contest.TakeOwed(Core0), waits));
    }

    [Fact(DisplayName = "RP bus: an access waits for the end of a longer one under way, and another port's does not hold it up")]
    public void WaitsForTheEnd()
    {
        var contest = new CoreContest(false, (_, _, _) => { });
        Assert.Equal(10ul, contest.Take(Port, Core0, 10, 3));
        Assert.Equal(13ul, contest.Take(Port, Core1, 11, 3));
        Assert.Equal(11ul, contest.Take(Port + 1, Core1, 11, 3));
        // An access before one that was made already puts that one off.
        Assert.Equal(20ul, contest.Take(Port, Core1, 20, 1));
        Assert.Equal(18ul, contest.Take(Port, Core0, 18, 3));
        Assert.Equal(1, contest.TakeOwed(Core1));
    }

    [Fact(DisplayName = "RP2040: two cores loading an APB register take turns, 6 cycles for each pair, and one alone takes 4 for each")]
    public void SharedApb()
    {
        const uint sysinfo = 0x4000_0000;
        uint Loads(bool both)
        {
            var chip = new Rp2040Chip();
            for (int c = 0; 2 > c; ++c)
            {
                uint code = 0x2004_0000 + 0x1000 * (uint)c;
                // ldr r1, [r0] 32 times; b .
                for (uint i = 0; 32 > i; ++i) chip.Bus.Write16(0, code + 2 * i, 0x6801);
                chip.Bus.Write16(0, code + 64, 0xE7FE);
                chip.Cores[c].SetRegister(0, sysinfo);
                chip.Cores[c].SetRegister(15, 1 == c && !both ? code + 64 : code);
            }
            uint rounds = 0;
            // Rounds of 64 cycles: 32 loads take 128 alone and 192 against the other core.
            while (0x2004_0040 != chip.Cores[0].Pc && 100 > rounds)
            {
                chip.RunRound();
                ++rounds;
            }
            return rounds;
        }
        Assert.Equal((2u, 3u), (Loads(false), Loads(true)));
    }

    [Theory(DisplayName = "RP bus: the measurement program's two cores take the cycles a Pico's and a Pico 2 W's do")]
    [InlineData(PicoModel.Pico, "UBOARDSIM_RP2040_ROM", "pico.uf2", "measured_rp2040.txt", 4, 30)]
    [InlineData(PicoModel.Pico2, "UBOARDSIM_RP2350_ROM", "pico2_w.uf2", "measured_rp2350.txt", 6, 0)]
    public void MeasuredCycles(PicoModel model, string romVariable, string program, string measurement, int tolerance, int exactLines)
    {
        string? rom = Environment.GetEnvironmentVariable(romVariable), programs = Environment.GetEnvironmentVariable(ProgramsVariable);
        Assert.SkipUnless(File.Exists(rom), $"{romVariable} does not name the boot ROM image.");
        Assert.SkipUnless(Directory.Exists(programs), $"{ProgramsVariable} does not name the folder of rp_contention's programs.");
        var board = new PicoBoard(model, File.ReadAllBytes(rom!));
        var output = new StringBuilder();
        board.UsbWritten += data => output.Append(Encoding.ASCII.GetString(data));
        board.LoadUf2(File.ReadAllBytes(Path.Combine(programs!, program)));
        board.Reset();
        for (int tenth = 0; 60 > tenth && !output.ToString().Contains("== end"); ++tenth) board.Run(0.1);
        var expected = CyclesByTest(File.ReadAllText(Path.Combine(MeasurementFolder(), measurement)));
        var actual = CyclesByTest(output.ToString());
        Assert.Equal(40, expected.Count);
        int exact = 0;
        foreach (var (test, cycles) in expected)
        {
            Assert.True(actual.TryGetValue(test, out int[]? simulated), $"no result for {test}");
            Assert.Equal(cycles.Length, simulated.Length);
            for (int i = 0; cycles.Length > i; ++i)
                Assert.True(tolerance >= Math.Abs(cycles[i] - simulated[i]), $"{test}: {simulated[i]} cycles, not {cycles[i]}, at {i}");
            if (cycles.SequenceEqual(simulated)) ++exact;
        }
        Assert.True(exactLines <= exact, $"{exact} tests have the chip's cycles exactly");
    }

    static string MeasurementFolder([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", "rp_contention");

    /// <summary>Both cores' cycles in each line, by the line's name.</summary>
    static Dictionary<string, int[]> CyclesByTest(string text) => ResultLine().Matches(text).ToDictionary(line => line.Groups[1].Value,
        line => (line.Groups[2].Value + line.Groups[3].Value).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray());

    [GeneratedRegex(@"^(.*?): core 0([ \d]+)(?:; core 1([ \d]+))?;", RegexOptions.Multiline)]
    private static partial Regex ResultLine();
}
