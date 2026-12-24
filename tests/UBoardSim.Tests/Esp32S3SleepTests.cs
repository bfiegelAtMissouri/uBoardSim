// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>What an ESP32-S3 keeps and how long it takes in light sleep, deep sleep, and a restart, against what a Feather
/// ESP32-S3 TFT printed (tools/measurements/s3_sleep). Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_SLEEP_SKETCH the .ino.merged.bin of that folder's SleepTimes.</summary>
public class Esp32S3SleepTests
{
    [Fact(DisplayName = "ESP32-S3: light sleep, deep sleep, and a restart take the times and keep the memory and pins that they do on a real Feather")]
    public void AsMeasured()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_SLEEP_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_SLEEP_SKETCH does not name the built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
        simulation.PowerOn();
        for (int t = 0; 120 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        string text = string.Join('\n', said);
        Assert.Contains("end", said);
        Assert.Contains("SOF in 100 ms 100, frames 100", text);
        // The board's light sleeps of 100 and 500 ms took 100130 to 100142 and 500131 to 500142 us; the simulator's end about 45 us later.
        var sleeps = Regex.Matches(text, @"light sleep of (\d+) us took (\d+) us by the RTC, \d+ us by esp_timer; returned (\w+)");
        Assert.Equal(8, sleeps.Count);
        Assert.Equal(["102", "102"], sleeps.Take(2).Select(s => s.Groups[3].Value)); // too short to sleep
        foreach (var sleep in sleeps.Skip(4))
            Assert.InRange(int.Parse(sleep.Groups[2].Value) - int.Parse(sleep.Groups[1].Value), 100, 200);
        // esp_timer starts with the application, whose setup() came at 6.77 ms.
        Assert.All(Regex.Matches(text, @"setup\(\) at (\d+) us"), at => Assert.InRange(int.Parse(at.Groups[1].Value), 6_000, 7_500));
        // Deep sleep loses the SRAM and the pins; the restart keeps both.
        Assert.Contains("start 2: reset causes 5 5, esp_reset_reason 8, wakeup cause 4, SRAM", text);
        Assert.DoesNotContain("SRAM c0de0001, RTC memory 41", text);
        Assert.Contains("RTC memory 41\nGPIO_OUT 00200000, GPIO_ENABLE 00200000", text);
        Assert.Contains("start 3: reset causes 12 12, esp_reset_reason 3, wakeup cause 0, SRAM c0de0002, RTC memory 7\nGPIO_OUT 00202000, GPIO_ENABLE 00202000", text);
        var random = Regex.Matches(text, @"random (\w+) (\w+) (\w+)");
        Assert.Equal(3, random.Select(r => r.Value).Distinct().Count());
    }
}
