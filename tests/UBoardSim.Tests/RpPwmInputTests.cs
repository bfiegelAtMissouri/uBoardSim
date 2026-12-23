// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>PWM's B input, phase bits, and stopped outputs, as measured on a Pico 2 W
/// (tools/measurements/rp2350_shared).</summary>
public class RpPwmInputTests
{
    const uint Slice = 0x14, Csr = 0x00, Divider = 0x04, Counter = 0x08, Compare = 0x0C, Top = 0x10;
    const uint Enable = 1, HighGate = 1 << 4, RisingEdges = 2 << 4, FallingEdges = 3 << 4;
    const int LowPin = 3, HighPin = 19;

    static (Gpio Gpio, Pwm Pwm) Block()
    {
        var gpio = new Gpio();
        var pwm = new Pwm(gpio, false);
        gpio.FunctionOutput = (pin, function) => Pwm.Function == function ? pwm.Output(pin) : null;
        foreach (int pin in new[] { LowPin, HighPin })
        {
            gpio.Control[pin] = Pwm.Function;
            gpio.Drive(pin, false);
        }
        return (gpio, pwm);
    }

    [Theory(DisplayName = "PWM: a slice counts every edge of its B input within a step, from either of its B pins")]
    [InlineData(LowPin, RisingEdges, 10)]
    [InlineData(HighPin, RisingEdges, 10)]
    [InlineData(HighPin, FallingEdges, 9)]
    public void Edges(int pin, uint mode, uint expected)
    {
        var (gpio, pwm) = Block();
        pwm.Write(Slice + Csr, Enable | mode);
        for (ulong i = 0; 19 > i; ++i)
        {
            gpio.CycleCount = 2 * i;
            gpio.Drive(pin, 0 == (i & 1));
        }
        pwm.Tick(64);
        Assert.Equal(expected, pwm.Read(Slice + Counter));
        // The other B pin adds no edge while the input is high, being ORed with it.
        gpio.Drive(LowPin + HighPin - pin, true);
        pwm.Tick(64);
        Assert.Equal(expected, pwm.Read(Slice + Counter));
    }

    [Fact(DisplayName = "PWM: a gated slice counts exactly the cycles its B input is high, though a change is reported after its step")]
    public void Gate()
    {
        var (gpio, pwm) = Block();
        pwm.Write(Slice + Csr, Enable | HighGate);
        gpio.CycleCount = 10;
        gpio.Drive(LowPin, true);
        gpio.CycleCount = 25;
        gpio.Drive(LowPin, false);
        pwm.Tick(64);
        Assert.Equal(15u, pwm.Read(Slice + Counter));
        gpio.CycleCount = 100;
        gpio.Drive(LowPin, true);
        pwm.Tick(64);
        Assert.Equal(15u + 28, pwm.Read(Slice + Counter));
        gpio.CycleCount = 120;
        gpio.Drive(LowPin, false);
        pwm.Tick(64);
        Assert.Equal(15u + 28, pwm.Read(Slice + Counter));
        gpio.CycleCount = 192;
        gpio.Drive(LowPin, true);
        pwm.Tick(64);
        Assert.Equal(15u + 20 + 64, pwm.Read(Slice + Counter));
    }

    [Fact(DisplayName = "PWM: PH_RET reads 1 until it has held back a count, and PH_ADV adds one at once")]
    public void Phase()
    {
        const uint advance = 0x80, retard = 0x40;
        var (_, pwm) = Block();
        pwm.Write(Divider, 10 << 4);
        pwm.Write(Csr, Enable);
        pwm.Tick(50);
        pwm.Write(Csr, Enable | retard);
        Assert.Equal((Enable | retard, 5u), (pwm.Read(Csr), pwm.Read(Counter)));
        pwm.Tick(10);
        Assert.Equal((Enable, 5u), (pwm.Read(Csr), pwm.Read(Counter)));
        pwm.Tick(10);
        Assert.Equal(6u, pwm.Read(Counter));
        pwm.Write(Csr, Enable | advance);
        Assert.Equal((Enable, 7u), (pwm.Read(Csr), pwm.Read(Counter)));
    }

    [Fact(DisplayName = "PWM: a stopped slice's pins hold their levels, whatever is written to it, until it runs again")]
    public void Stopped()
    {
        const int output = 2;
        var (gpio, pwm) = Block();
        gpio.Control[output] = Pwm.Function;
        pwm.Write(Slice + Compare, 100);
        Assert.False(gpio.Level(output));
        pwm.Write(Slice + Csr, Enable);
        Assert.True(gpio.Level(output));
        pwm.Write(Slice + Csr, 0);
        pwm.Write(Slice + Compare, 0);
        pwm.Write(Slice + Counter, 50);
        pwm.Write(Slice + Top, 60);
        Assert.True(gpio.Level(output));
        pwm.Write(Slice + Csr, Enable);
        Assert.False(gpio.Level(output));
    }
}
