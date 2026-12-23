// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The spacing of the ADC's free-running conversions, as measured on a Pico 2 W
/// (tools/measurements/rp2350_shared).</summary>
public class RpAdcPacingTests
{
    [Theory(DisplayName = "ADC: DIV paces free-running conversions by its fraction too, and a tick during a conversion is lost")]
    [InlineData(0, 0, 96 * 64)]
    [InlineData(50, 0, 102 * 64)]
    [InlineData(95, 0, 192 * 64)]
    [InlineData(96, 0, 97 * 64)]
    [InlineData(99, 0, 100 * 64)]
    [InlineData(99, 64, 100 * 64 + 16)]
    [InlineData(99, 128, 100 * 64 + 32)]
    [InlineData(100, 0, 101 * 64)]
    public void Interval(uint whole, uint fraction, int cyclesOf64)
    {
        const uint control = 0x00, fifoControl = 0x08, fifo = 0x0C, divider = 0x10, freeRunning = 8, notEmpty = 1u << 16;
        var adc = new Adc(new Gpio(), false);
        adc.Write(fifoControl, 1);
        adc.Write(divider, whole << 8 | fraction);
        adc.Write(control, 1 | freeRunning);
        int samples = 0, first = 0, cycle = 0;
        for (; 65 > samples; ++cycle)
        {
            adc.Tick(1);
            if (0 == (adc.Read(fifoControl) & 0xF * notEmpty)) continue;
            adc.Read(fifo);
            if (1 == ++samples) first = cycle;
        }
        Assert.InRange(cycle - 1 - first, cyclesOf64 - 1, cyclesOf64 + 1);
    }
}
