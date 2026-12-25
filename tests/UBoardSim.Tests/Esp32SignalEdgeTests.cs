// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32;
using UBoardSim.Esp32.C3;

namespace UBoardSim.Tests;

/// <summary>What a peripheral of an ESP32-S3 or ESP32-C3 drives on a pin, reaching what listens to that pin inside the chip.
/// The sketch tests are skipped unless UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32C3_ROM_ELF name the mask ROMs and
/// UBOARDSIM_FEATHER_LOOP_SKETCH and UBOARDSIM_XIAO_LOOP_SKETCH tests/Sketches/SignalLoop's .ino.merged.bin for each board.</summary>
public class Esp32SignalEdgeTests
{
    private const uint Gpio = 0x6000_4000, Rmt = 0x6001_6000, Pcnt = 0x6001_7000, Ledc = 0x6001_9000, Pwm0 = 0x6001_E000, Uart1 = 0x6001_0000;
    private const int Pin = 13;

    private static Esp32S3Peripherals S3()
    {
        var chip = new Esp32S3Peripherals([1, 2, 3, 4, 5, 6]);
        chip.Write32(0x600C_0060, 1u << 10); // the PLL clocks the chip, and APB runs at 80 MHz
        foreach (uint clocks in new[] { 0x600C_0018u, 0x600C_001Cu }) chip.Write32(clocks, uint.MaxValue);
        return chip;
    }

    // GPIO_FUNCn_OUT_SEL_CFG with the pin's output enabled, and GPIO_FUNCn_IN_SEL_CFG through the matrix (the S3's bit 7).
    private static void Route(Esp32S3Peripherals chip, uint outSignal, params int[] inSignals)
    {
        chip.Write32(Gpio + 0x554 + 4 * Pin, outSignal);
        chip.Write32(Gpio + 0x24, 1u << Pin);
        foreach (int signal in inSignals) chip.Write32(Gpio + 0x154 + 4 * (uint)signal, 0x80 | Pin);
    }

    // LEDC channel 0 on timer 0: the APB clock over a divider in 256ths, 2^bits counts, and a duty.
    private static void Wave(Esp32S3Peripherals chip, uint bits, uint divider, uint duty)
    {
        chip.Write32(Ledc + 0xD0, 1);
        chip.Write32(Ledc + 0xA0, bits | divider << 4 | 1u << 25);
        chip.Write32(Ledc + 0x08, duty << 4);
        chip.Write32(Ledc + 0x0C, 1u << 31);
        chip.Write32(Ledc + 0x00, 1u << 2 | 1u << 4);
    }

    private static void Run(Esp32S3Peripherals chip, double seconds, ulong round = 64)
    {
        for (ulong left = (ulong)(seconds * Esp32S3Peripherals.CpuHz); 0 < left; left -= Math.Min(left, round)) chip.Tick(Math.Min(left, round));
    }

    [Theory(DisplayName = "ESP32-S3: PCNT counts every edge of an LEDC wave on its own pin, up to several in a round of the cores")]
    [InlineData(8u, 80_000_000.0 / 256, 0.01)] // 312.5 kHz
    [InlineData(4u, 5_000_000.0, 0.002)]
    [InlineData(1u, 40_000_000.0, 0.0005)]
    public void PcntCounts(uint bits, double hz, double seconds)
    {
        var chip = S3();
        Route(chip, 73, 33);
        chip.Write32(Pcnt + 0x60, 0); // the counters leave their reset
        chip.Write32(Pcnt, 1u << 16 | 1u << 18); // channel 0 counts both edges up
        Wave(chip, bits, 256, 1u << (int)(bits - 1));
        Run(chip, seconds);
        int count = (short)chip.Read32(Pcnt + 0x30);
        Assert.InRange((ushort)count, 2 * hz * seconds - 3, 2 * hz * seconds + 3);
    }

    [Fact(DisplayName = "ESP32-S3: an LEDC wave on its own pin raises the pin's rising-edge and low-level interrupts, and no pin's without one")]
    public void PinInterrupts()
    {
        var chip = S3();
        Route(chip, 73);
        Wave(chip, 8, 256 * 10, 64); // 31.25 kHz, a quarter high
        chip.Write32(Gpio + 0x74 + 4 * Pin, 1u << 7 | 1u << 13);
        int edges = 0;
        for (int i = 0; 240_000 / 64 > i; ++i)
        {
            chip.Tick(64);
            if (0 == (chip.Read32(Gpio + 0x44) & 1u << Pin)) continue;
            ++edges;
            Assert.True(chip.Gpio.InterruptSources is 1);
            chip.Write32(Gpio + 0x4C, 1u << Pin);
        }
        Assert.InRange(edges, 31, 32);
        chip.Write32(Gpio + 0x74 + 4 * Pin, 4u << 7 | 1u << 13);
        int low = 0;
        for (int i = 0; 240_000 / 64 > i; ++i)
        {
            chip.Tick(64);
            chip.Write32(Gpio + 0x4C, 1u << Pin); // the status keeps a level that has ended until it is cleared
            low += (int)chip.Gpio.InterruptSources;
        }
        Assert.InRange(low * 64 / 240_000.0, 0.74, 0.76);
    }

    [Theory(DisplayName = "ESP32-S3: an RMT receiver and an MCPWM capture channel time an LEDC wave on its own pin to the tick, whatever the length of the cores' rounds")]
    [InlineData(64ul)]
    [InlineData(512ul)]
    public void Durations(ulong round)
    {
        var chip = S3();
        Route(chip, 73, 81, 166);
        chip.Write32(Rmt + 0xC0, 1u << 24 | 1u << 26); // the group clock is APB
        chip.Write32(Rmt + 0x30, 1u | 0x7FFFu << 8 | 1u << 24); // 12.5 ns a tick
        chip.Write32(Rmt + 0x34, 1 | 1u << 13);
        chip.Write32(Pwm0 + 0xE8, 1); // the capture timer runs
        chip.Write32(Pwm0 + 0xF0, 1 | 1u << 2); // capture 0 on rising edges
        Wave(chip, 8, 256 * 3 + 128, 77); // 896 APB ticks a period, 269.5 high
        var captures = new List<uint>();
        for (int i = 0; 60_000 > i * (int)round; ++i)
        {
            chip.Tick(round);
            uint captured = chip.Read32(Pwm0 + 0xFC);
            if (0 == captures.Count || captures[^1] != captured) captures.Add(captured);
        }
        var symbols = Enumerable.Range(1, 10).Select(i => chip.Read32(Rmt + 0x800 + 4 * (4 * 48 + (uint)i))).ToList();
        Assert.All(symbols, symbol =>
        {
            int first = (int)(symbol & 0x7FFF), second = (int)(symbol >> 16 & 0x7FFF);
            Assert.InRange(0 != (symbol & 0x8000) ? first : second, 269, 270);
            Assert.InRange(first + second, 895, 897);
        });
        Assert.InRange(captures.Count, 10, 24);
        Assert.All(captures.Skip(2).Zip(captures.Skip(3), (one, next) => next - one), step => Assert.True(1 >= Math.Abs((int)(step % 896)) || 895 <= step % 896, $"{step}"));
    }

    [Fact(DisplayName = "ESP32-S3: PCNT counts the edges of UART1's bytes and of the RMT's symbols on their pins, and a pin driven from outside keeps its own")]
    public void OtherSources()
    {
        var chip = S3();
        Route(chip, 15, 33); // U1TXD_OUT_IDX
        chip.Write32(Pcnt + 0x60, 0); // the counters leave their reset
        chip.Write32(Pcnt, 1u << 16); // falling edges
        chip.Write32(Uart1 + 0x14, 694); // 115200 baud from 80 MHz
        chip.Write32(Uart1 + 0x20, 3u << 2 | 1u << 4); // 8 data bits, a stop bit
        foreach (byte value in "UU"u8) chip.Write32(Uart1, value);
        Run(chip, 0.001);
        Assert.Equal(10u, chip.Read32(Pcnt + 0x30)); // a start bit and four zeros of each 0x55
        Route(chip, 81, 33); // RMT_SIG_OUT0_IDX
        for (uint i = 0; 20 > i; ++i) chip.Write32(Rmt + 0x800 + 4 * i, 0x0004_8004);
        chip.Write32(Rmt + 0x800 + 4 * 20, 0);
        chip.Write32(Rmt + 0x20, 1u << 8 | 1u << 16);
        chip.Write32(Rmt + 0x20, 1u << 8 | 1u << 16 | 1);
        Run(chip, 0.0001);
        Assert.Equal(30u, chip.Read32(Pcnt + 0x30)); // 20 pulses of 50 ns
        chip.Gpio.SetInput(Pin, false);
        Wave(chip, 8, 256, 128);
        Route(chip, 73, 33);
        Run(chip, 0.001);
        Assert.InRange(chip.Read32(Pcnt + 0x30), 30u, 31u);
    }

    [Fact(DisplayName = "ESP32-C3: an RMT receiver times an LEDC wave on its own pin, and the pin's interrupt sees its edges")]
    public void Compact()
    {
        var chip = new Esp32C3Peripherals([1, 2, 3, 4, 5, 6]);
        const int pin = 3;
        chip.Write32(0x600C_0058, 1u << 10); // the PLL clocks the chip, and APB runs at 80 MHz
        chip.Write32(0x600C_0010, 1u << 9 | 1u << 11); // the RMT's and LEDC's clocks
        chip.Write32(Gpio + 0x554 + 4 * pin, 45);
        chip.Write32(Gpio + 0x24, 1u << pin);
        chip.Write32(Gpio + 0x154 + 4 * 51, 0x40 | pin);
        chip.Write32(Gpio + 0x74 + 4 * pin, 1u << 7 | 1u << 13);
        chip.Write32(Rmt + 0x68, 1u << 24 | 1u << 26);
        chip.Write32(Rmt + 0x18, 80u | 0x7FFFu << 8 | 1u << 23); // 1 us a tick
        chip.Write32(Rmt + 0x1C, 1 | 1u << 13);
        chip.Write32(Ledc + 0xD0, 1);
        chip.Write32(Ledc + 0xA0, 8 | 50_000u << 4 | 1u << 25); // 80 MHz / 195.3125 / 256 = 1.6 kHz
        chip.Write32(Ledc + 0x08, 64u << 4);
        chip.Write32(Ledc + 0x0C, 1u << 31);
        chip.Write32(Ledc + 0x00, 1u << 2 | 1u << 4);
        int edges = 0;
        for (ulong t = 0; Esp32C3Peripherals.ReferenceHz / 50 > t; t += 64)
        {
            chip.Tick(64);
            if (0 == (chip.Read32(Gpio + 0x44) & 1u << pin)) continue;
            ++edges;
            chip.Write32(Gpio + 0x4C, 1u << pin);
        }
        Assert.InRange(edges, 31, 33); // 20 ms
        uint symbol = chip.Read32(Rmt + 0x400 + 4 * (2 * 48 + 3));
        Assert.InRange(symbol & 0x7FFF, 155u, 158u);
        Assert.InRange(symbol >> 16 & 0x7FFF, 467u, 470u);
    }

    [Theory(DisplayName = "ESP32 boards: a sketch counts and times its own LEDC wave with PCNT, attachInterrupt, and the RMT receiver, on its pin and over a wire on another")]
    [InlineData(EspParts.FeatherS3Tft, "UBOARDSIM_ESP32S3_ROM_ELF", "UBOARDSIM_FEATHER_LOOP_SKETCH", "D6", "D5", true)]
    [InlineData(EspParts.XiaoEsp32C3, "UBOARDSIM_ESP32C3_ROM_ELF", "UBOARDSIM_XIAO_LOOP_SKETCH", "D2", "D3", false)]
    public void Sketch(string type, string romVariable, string sketchVariable, string from, string to, bool counts)
    {
        string? rom = Environment.GetEnvironmentVariable(romVariable), program = Environment.GetEnvironmentVariable(sketchVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{romVariable} does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), $"{sketchVariable} does not name a built sketch.");
        byte[] romImage = File.ReadAllBytes(rom!);
        foreach (bool wired in new[] { false, true })
        {
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "board", Type = type, X = 0, Y = 0, Program = program });
            if (wired) project.Wires.Add(new Wire { From = $"board.{from}", To = $"board.{to}" });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
            var said = new List<string>();
            simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
            simulation.PowerOn();
            simulation.RunMilliseconds(1000);
            foreach (var (command, hz, seconds) in wired ? [('w', 100_000, 0.1)] : new[] { ('1', 1_000, 0.1), ('2', 100_000, 0.1), ('3', 1_000_000, 0.01) })
            {
                said.Clear();
                simulation.Terminal.Send(command.ToString());
                for (int t = 0; 60 > t && 0 == said.Count; ++t) simulation.RunMilliseconds(10);
                TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', said));
                var match = Regex.Match(Assert.Single(said), @"pcnt (-?\d+) interrupts (\d+) rmt done \d+:( \d+/\d+)( \d+/\d+)( \d+/\d+)");
                Assert.True(match.Success, said[0]);
                double expected = hz * seconds;
                // delay() ends on a tick of the scheduler, up to 1 ms early.
                if (counts) Assert.InRange(int.Parse(match.Groups[1].Value), expected * 0.985 - 2, expected * 1.015 + 2);
                if (1_000_000 > hz) Assert.InRange(int.Parse(match.Groups[2].Value), expected * 0.985 - 2, expected * 1.015 + 2);
                for (int i = 3; 6 > i; ++i)
                {
                    int[] ticks = [.. match.Groups[i].Value.Trim().Split('/').Select(int.Parse)];
                    Assert.InRange(ticks[1], 10_000_000 / hz - 1, 10_000_000 / hz + 1);
                    Assert.InRange(ticks[0], 2_500_000 / hz - 1, 2_500_000 / hz + 1);
                }
            }
            if (wired || !counts) continue;
            said.Clear();
            simulation.Terminal.Send("s");
            for (int t = 0; 20 > t && 0 == said.Count; ++t) simulation.RunMilliseconds(10);
            Assert.Equal("serial: pcnt 80", Assert.Single(said));
        }
    }
}
