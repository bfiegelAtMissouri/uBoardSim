// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's motor control PWM units (ESP32 Technical Reference Manual chapter 29) on its GPIO matrix, and its CAN
/// controller, TWAI (chapter 21), with that chip's bit timing.
/// </summary>
public class Esp32ClassicMotorAndCanTests
{
    const uint Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, InSelect0 = Gpio + 0x130, OutSelect0 = Gpio + 0x530;
    const uint InputOn = 1u << 9 | 2u << 12, Routed = 1u << 7;
    const int PwmPin = 18, CapturePin = 19;

    static Esp32Peripherals New()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        // The PLL's 80 MHz APB clock (SOC_CLK_SEL 1).
        peripherals.Rtc.Ram.Set(0x70, peripherals.Rtc.Ram.Read(0x70) & ~(3u << 27) | 1u << 27);
        peripherals.Write32(IoMux + 0x70, InputOn);
        peripherals.Write32(IoMux + 0x74, InputOn);
        return peripherals;
    }

    /// <summary>Advances the time by <paramref name="ticks"/> of the reference clock, from deadline to deadline as the chip
    /// does.</summary>
    static void Pass(Esp32Peripherals peripherals, ulong ticks)
    {
        for (ulong left = ticks; 0 < left;)
        {
            ulong step = Math.Clamp(peripherals.CyclesUntilDeadline() ?? left, 1, left);
            peripherals.Tick(step);
            left -= step;
        }
    }

    [Fact(DisplayName = "ESP32: each MCPWM unit drives its PWM on a pin, and its capture channels time the edges of a pin, their interrupts at sources 39 and 40")]
    public void Mcpwm()
    {
        for (int unit = 0; 2 > unit; ++unit)
        {
            var peripherals = New();
            uint pwm = 0 == unit ? 0x3FF5_E000u : 0x3FF6_C000;
            Assert.Equal(34_632_240u, peripherals.Read32(pwm + 0x124));
            Assert.Equal(0xFF00u, peripherals.Read32(pwm + 0x04));
            // Timer 0 at 160 MHz / 16 / 10 = 1 MHz counts 0 to 99 (10 kHz); generator A is high from zero to 30.
            peripherals.Write32(pwm, 15);
            peripherals.Write32(pwm + 0x04, 9 | 99u << 8);
            peripherals.Write32(pwm + 0x40, 30);
            peripherals.Write32(pwm + 0x50, 2 | 1u << 4);
            peripherals.Write32(OutSelect0 + 4 * PwmPin, 0 == unit ? 32u : 108);
            peripherals.Write32(Gpio + 0x24, 1u << PwmPin);
            // Capture channel 1 latches both edges of the pin.
            peripherals.Write32(InSelect0 + 4 * (0 == unit ? 110u : 113), Routed | PwmPin);
            peripherals.Write32(pwm + 0xE8, 1);
            peripherals.Write32(pwm + 0xF4, 1 | 3u << 1);
            peripherals.Write32(pwm + 0x110, 1u << 28);
            peripherals.Write32(pwm + 0x08, 2 | 1u << 3);                      // run, counting up

            var edges = new List<(bool Rising, uint Time)>();
            while (5 > edges.Count)
            {
                Pass(peripherals, 3);
                Assert.True(200_000 > peripherals.Elapsed);
                if (0 == (peripherals.Read32(pwm + 0x114) & (1u << 28))) continue;
                Assert.Equal(1u << (39 + unit - 32), peripherals.SourceStatus(0)[1]);
                peripherals.Write32(pwm + 0x11C, 1u << 28);
                bool rising = 0 == (peripherals.Read32(pwm + 0x108) & 2);
                Assert.Equal(rising, peripherals.Gpio.Level(PwmPin));
                edges.Add((rising, peripherals.Read32(pwm + 0x100)));
            }
            Assert.Equal([true, false, true, false, true], edges.Select(edge => edge.Rising));
            // 30 us and 70 us of the 80 MHz capture timer.
            Assert.Equal([2400u, 5600u, 2400u, 5600u], edges.Zip(edges.Skip(1), (first, second) => second.Time - first.Time));
        }
    }

    [Fact(DisplayName = "ESP32: a rising edge on a pin routed to PWM0_SYNC0 sets a MCPWM timer to its phase")]
    public void McpwmSync()
    {
        var peripherals = New();
        const uint pwm = 0x3FF5_E000;
        peripherals.Gpio.SetInput(CapturePin, false);
        peripherals.Write32(InSelect0 + 4 * 31, Routed | CapturePin);
        peripherals.Write32(pwm + 0x04, 9 | 9999u << 8);
        peripherals.Write32(pwm + 0x0C, 1 | 5000u << 4);                       // SYNCI_EN, PHASE
        peripherals.Write32(pwm + 0x34, 4);                                    // timer 0 takes SYNC0
        peripherals.Gpio.SetInput(CapturePin, true);
        Assert.Equal(5000u, peripherals.Read32(pwm + 0x10) & 0xFFFF);
    }

    [Fact(DisplayName = "ESP32: TWAI sends a frame to itself in self-test mode over a pad at the bit rate BUS_TIMING_0's 6-bit prescaler gives, half of it with BRP_DIV, raising source 45")]
    public void Twai()
    {
        foreach (bool divided in new[] { false, true })
        {
            var peripherals = New();
            // TX and RX on one pad.
            peripherals.Write32(OutSelect0 + 4 * PwmPin, 123);
            peripherals.Write32(Gpio + 0x24, 1u << PwmPin);
            peripherals.Write32(InSelect0 + 4 * 94, Routed | PwmPin);
            const uint twai = 0x3FF6_B000;
            // 500 kbit/s, as ESP-IDF's TWAI_TIMING_CONFIG_500KBITS: BRP 8, TSEG1 15, TSEG2 4, SJW 3.
            peripherals.Write32(twai + 0x7C, 0x80);
            peripherals.Write32(twai + 0x18, 3 | 2u << 6);
            peripherals.Write32(twai + 0x1C, 14 | 3u << 4);
            Assert.Equal(3 | 2u << 6, peripherals.Read32(twai + 0x18));
            for (uint i = 0; 4 > i; ++i) peripherals.Write32(twai + 0x50 + 4 * i, 0xFF);
            peripherals.Write32(twai, 4);                                      // self-test mode, out of reset
            peripherals.Write32(twai + 0x10, 1 | (divided ? 0x10u : 0));
            Assert.Equal(divided ? 4e-6 : 2e-6, peripherals.Twai.BitSeconds, 9);
            uint[] frame = [2, 0x123 >> 3, (0x123 & 7) << 5, 0xAB, 0xCD];
            for (int i = 0; frame.Length > i; ++i) peripherals.Write32(twai + 0x40 + 4 * (uint)i, frame[i]);
            peripherals.Write32(twai + 0x04, 0x10);                            // self reception request
            // 11 bits until the bus counts as idle; then 60 bits with two data bytes, a stuff bit among them, to the sample of the last.
            double bit = peripherals.Twai.BitSeconds * Esp32Peripherals.ReferenceHz;
            int bits = 0;
            for (; 100 > bits && 0 == peripherals.Read32(twai + 0x74); ++bits) Pass(peripherals, (ulong)bit);
            Assert.Equal(73, bits);
            Assert.Equal(1u << (45 - 32), peripherals.SourceStatus(0)[1]);
            Assert.Equal(frame, Enumerable.Range(0, 5).Select(i => peripherals.Read32(twai + 0x40 + 4 * (uint)i)));
            Assert.Equal(1u, peripherals.Read32(twai + 0x74));
        }
    }
}
