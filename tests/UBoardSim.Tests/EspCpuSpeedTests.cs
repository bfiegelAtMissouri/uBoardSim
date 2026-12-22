// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>The CPU frequencies a program selects on a Feather, against what a real one printed
/// (tools/measurements/cpu_speeds). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM
/// and UBOARDSIM_FEATHER_CLOCK_SKETCH tests/Sketches/CpuSpeeds's .ino.merged.bin.</summary>
public class EspCpuSpeedTests
{
    [Fact(DisplayName = "Feather ESP32-S3 TFT: setCpuFrequencyMhz sets the cycles counted in delay() and delayMicroseconds(), a loop's time, and the APB clock")]
    public void Speeds()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_CLOCK_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_CLOCK_SKETCH does not name the built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
        simulation.PowerOn();
        for (int t = 0; 60 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', said));
        foreach (var (mhz, loop) in new[] { (240, 417), (160, 626), (80, 1263), (40, 2552), (20, 5248), (10, 11057) })
        {
            string line = said.Single(l => l.StartsWith($"{mhz} MHz:", StringComparison.Ordinal));
            var values = Regex.Match(line, @"([\d.]+) cycles/us in delay, (\d+) cycles in 1 ms, loop (\d+) us, APB (\d+)").Groups.Values.Skip(1)
                .Select(g => double.Parse(g.Value, CultureInfo.InvariantCulture)).ToList();
            Assert.InRange(values[0], mhz * 0.998, mhz * 1.002);
            // The call and the timer's reads take longer, against the wait, the slower the CPU: 2 % on a real one at 10 MHz.
            Assert.InRange(values[1], mhz * 995.0, mhz * 1000.0 + 350);
            Assert.InRange(values[2], loop * 0.99, loop * 1.01);
            Assert.Equal(Math.Min(80, mhz) * 1e6, values[3]);
            string registers = mhz switch
            {
                240 => "a8400, CPU_PER_CONF 6",
                160 => "a8400, CPU_PER_CONF 5",
                80 => "a8400, CPU_PER_CONF 4",
                40 => "a8000, CPU_PER_CONF 6",
                20 => "a8001, CPU_PER_CONF 6",
                _ => "a8003, CPU_PER_CONF 6",
            };
            Assert.EndsWith($"SYSCLK_CONF {registers}", line);
        }
    }
}
