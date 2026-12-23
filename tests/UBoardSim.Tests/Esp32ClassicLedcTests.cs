// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>The classic ESP32's LED PWM controller as ESP32 Technical Reference Manual chapter 28 describes it: the timers and
/// their clocks, the pulses' phase, the fades, and the interrupts.</summary>
public class Esp32ClassicLedcTests
{
    const uint TickSelect = 1u << 25, TimerUpdate = 1u << 26, Reset = 1u << 24, Pause = 1u << 23;
    const uint OutputEnable = 1u << 2, ChannelUpdate = 1u << 4, DutyStart = 1u << 31, Increase = 1u << 30;
    const uint HighTimer0 = 0x140, LowTimer0 = 0x160, LowChannel0 = 0xA0, IntRaw = 0x180, IntEnable = 0x188, IntClear = 0x18C, Conf = 0x190;

    /// <summary>The parameters of a timer: its resolution in bits and a whole divider.</summary>
    static uint Timer(int bits, uint divider) => (uint)bits | divider << 13;

    /// <summary>The high-speed channel 0 on timer 0 with 8 bits at the APB clock, its duty in effect at a period's start.
    /// </summary>
    static ClassicLedc Running(uint duty, uint highPoint = 0, uint fade = 0)
    {
        var ledc = new ClassicLedc();
        ledc.Write(HighTimer0, Timer(8, 1) | TickSelect);
        ledc.Write(0x0, OutputEnable);
        ledc.Write(0x4, highPoint);
        ledc.Write(0x8, duty << 4);
        ledc.Write(0xC, DutyStart | fade);
        ledc.Tick(256);
        return ledc;
    }

    /// <summary>The output's level in each count of a period.</summary>
    static string Period(ClassicLedc ledc, int counts = 256)
    {
        var levels = new char[counts];
        for (int count = 0; counts > count; ++count)
        {
            levels[count] = ledc.SignalLevel(ClassicLedc.HighSpeedSignal0) ? '1' : '0';
            ledc.Tick(1);
        }
        return new string(levels);
    }

    [Fact(DisplayName = "ESP32: a LEDC output rises at HPOINT and falls DUTY counts later in its timer's period; a pulse past the period's end never falls")]
    public void PulsePhase()
    {
        Assert.Equal(new string('0', 40) + new string('1', 100) + new string('0', 116), Period(Running(100, 40)));
        Assert.Equal(new string('0', 256), Period(Running(0, 40)));
        Assert.Equal(new string('1', 256), Period(Running(256)));
        Assert.Equal(new string('1', 256), Period(Running(230, 40)));

        var ledc = Running(100, 40);
        Assert.Equal(40ul, ledc.TicksToEdge(ClassicLedc.HighSpeedSignal0));
        ledc.Tick(40);
        Assert.Equal(100ul, ledc.TicksToEdge(ClassicLedc.HighSpeedSignal0));
        ledc.Tick(100);
        Assert.Equal(116ul + 40, ledc.TicksToEdge(ClassicLedc.HighSpeedSignal0));
    }

    [Fact(DisplayName = "ESP32: a LEDC timer's RST holds its count at 0 and PAUSE keeps it; TICK_SEL and APB_CLK_SEL choose REF_TICK, the APB clock, or the low-speed timers' 8 MHz")]
    public void Timers()
    {
        var ledc = new ClassicLedc();
        uint Count(uint timer) => ledc.Read(timer + 4);
        ledc.Write(HighTimer0, Timer(10, 1) | TickSelect);
        ledc.Tick(100);
        Assert.Equal(100u, Count(HighTimer0));
        ledc.Write(HighTimer0, Timer(10, 1) | TickSelect | Pause);
        ledc.Tick(100);
        Assert.Equal(100u, Count(HighTimer0));
        Assert.Equal(0, ledc.ChannelOutput(false, 0).Hz);
        ledc.Write(HighTimer0, Timer(10, 1) | TickSelect | Reset);
        ledc.Tick(100);
        Assert.Equal(0u, Count(HighTimer0));
        ledc.Write(HighTimer0, Timer(10, 1));
        ledc.Tick(800);
        Assert.Equal(10u, Count(HighTimer0));                                  // REF_TICK

        ledc.Write(LowTimer0, Timer(10, 1) | TickSelect);
        ledc.Tick(100);
        Assert.Equal(0u, Count(LowTimer0));                                    // without PARA_UP nothing has changed
        ledc.Write(LowTimer0, Timer(10, 1) | TickSelect | TimerUpdate);
        ledc.Tick(100);
        Assert.Equal(10u, Count(LowTimer0));                                   // RC_FAST_CLK
        ledc.Write(Conf, 1);
        ledc.Tick(100);
        Assert.Equal(110u, Count(LowTimer0));
    }

    [Fact(DisplayName = "ESP32: a running high-speed LEDC timer takes a new divider at its overflow")]
    public void TimerChange()
    {
        var ledc = Running(128);
        ledc.Tick(100);
        ledc.Write(HighTimer0, Timer(8, 2) | TickSelect);
        ledc.Tick(100);
        Assert.Equal(200u, ledc.Read(HighTimer0 + 4));
        ledc.Tick(56 + 100);
        Assert.Equal(50u, ledc.Read(HighTimer0 + 4));
    }

    [Fact(DisplayName = "ESP32: a LEDC fade adds DUTY_SCALE every DUTY_CYCLE periods, DUTY_NUM times, then raises DUTY_CHNG_END and source 43")]
    public void Fade()
    {
        // Ten steps of 5 counts, one every 3 periods.
        var ledc = Running(20, 0, Increase | 10u << 20 | 3u << 10 | 5);
        Assert.Equal(20u << 4, ledc.Read(0x10));
        ledc.Tick(3 * 256);
        Assert.Equal(25u << 4, ledc.Read(0x10));
        ledc.Write(IntEnable, 1u << 8);
        ledc.Tick(26 * 256);
        Assert.Equal(65u << 4, ledc.Read(0x10));
        Assert.Equal(0u, ledc.Read(IntRaw) & (1u << 8));
        Assert.NotEqual(0u, ledc.Read(0xC) & DutyStart);
        ledc.Tick(256);
        Assert.Equal(70u << 4, ledc.Read(0x10));
        Assert.Equal(1u << 8, ledc.Read(IntRaw) & (1u << 8));
        Assert.Equal(0u, ledc.Read(0xC) & DutyStart);
        Assert.Equal(1ul, ledc.InterruptSources);
        ledc.Write(IntClear, 1u << 8);
        Assert.Equal(0ul, ledc.InterruptSources);
        ledc.Tick(100 * 256);
        Assert.Equal(70u << 4, ledc.Read(0x10));

        // Down, on low-speed channel 0, in one long step of time.
        ledc.Write(Conf, 1);
        ledc.Write(LowTimer0, Timer(8, 1) | TickSelect | TimerUpdate);
        ledc.Write(LowChannel0 + 0x8, 200u << 4);
        ledc.Write(LowChannel0 + 0xC, DutyStart | 40u << 20 | 1u << 10 | 4);
        ledc.Tick(1000);
        Assert.Equal(0u, ledc.Read(LowChannel0 + 0x10));                       // DUTY_START waits for PARA_UP
        ledc.Write(LowChannel0, OutputEnable | ChannelUpdate);
        ledc.Tick(60 * 256);
        Assert.Equal(40u << 4, ledc.Read(LowChannel0 + 0x10));
        Assert.Equal(1u << 16, ledc.Read(IntRaw) & (1u << 16));
    }

    [Fact(DisplayName = "ESP32: a LEDC timer's overflow raises its interrupt at source 43, and an edge interrupt sees a LEDC output's edges")]
    public void Interrupts()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint Ledc = 0x3FF5_9000, Gpio = 0x3FF4_4000;
        ulong tick = Esp32Peripherals.ReferenceHz / peripherals.ApbHz;
        peripherals.Write32(Ledc + HighTimer0 + 8, Timer(8, 1) | TickSelect);
        peripherals.Write32(Ledc + IntEnable, 2);
        bool Asserted() => 0 != (peripherals.SourceStatus(0)[1] & (1u << (Esp32Peripherals.SourceLedc - 32)));
        peripherals.Tick(255 * tick);
        Assert.False(Asserted());
        peripherals.Tick(tick);
        Assert.True(Asserted());

        peripherals.Write32(0x3FF4_9048, 2u << 12 | 1u << 9);                  // GPIO4
        peripherals.Write32(Gpio + 0x24, 1u << 4);
        peripherals.Write32(Gpio + 0x530 + 4 * 4, ClassicLedc.HighSpeedSignal0);
        peripherals.Write32(Ledc + 0x0, OutputEnable | 1);
        peripherals.Write32(Ledc + 0x8, 100u << 4);
        peripherals.Write32(Ledc + 0xC, DutyStart);
        peripherals.Write32(Gpio + 0x88 + 4 * 4, 1u << 7);                     // rising
        int edges = 0;
        for (int n = 0; 2560 > n; ++n)
        {
            peripherals.Tick(tick);
            if (0 == (peripherals.Read32(Gpio + 0x44) & (1u << 4))) continue;
            ++edges;
            peripherals.Write32(Gpio + 0x4C, 1u << 4);
        }
        Assert.Equal(10, edges);
    }
}
