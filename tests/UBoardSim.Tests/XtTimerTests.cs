// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C).

using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Tests;

/// <summary>The ATmega4809's timers: TCA0, TCB0 to TCB3, the RTC, the PIT, and the watchdog, with the event system between
/// them.</summary>
public class XtTimerTests
{
    private const int Tca = 0xA00, Tcb = 0xA80, Rtc = 0x140, Events = 0x180, PortMultiplexer = 0x5E0;
    private const int DirectionA = 0x400, DirectionB = 0x420, DirectionD = 0x460;

    private readonly XtTestChip test = new(new XtFuses { Osccfg = 0x01 });

    public XtTimerTests() => test.RunIdle();

    private byte Flags(int address) => test.Fetch(address);

    /// <summary>The cycles of the high and the low part of the next whole period on a pin.</summary>
    private (long High, long Low) Period(string pin)
    {
        test.UntilPin(pin, false);
        long rise = test.UntilPin(pin, true), fall = test.UntilPin(pin, false);
        return (fall - rise, test.UntilPin(pin, true) - fall);
    }

    [Fact]
    public void TcaCountsAndOverflows()
    {
        test.StoreWord(Tca + 0x26, 99);
        test.Store(Tca, 0x07); // DIV8
        test.Cycles(8 * 50);
        Assert.Equal(50, test.FetchWord(Tca + 0x20));
        Assert.Equal(0, Flags(Tca + 0x0B) & 1);
        test.Cycles(8 * 50);
        Assert.Equal(0, test.FetchWord(Tca + 0x20));
        Assert.Equal(1, Flags(Tca + 0x0B) & 1);
        test.Store(Tca + 0x0B, 1);
        Assert.Equal(0, Flags(Tca + 0x0B) & 1);
    }

    [Theory]
    [InlineData(0, 0, 100)]
    [InlineData(25, 25, 75)]
    [InlineData(99, 99, 1)]
    public void TcaSingleSlope(int compare, long high, long low)
    {
        test.Store(DirectionB, 0x01);
        test.Store(PortMultiplexer + 4, 1); // PORTB
        test.StoreWord(Tca + 0x26, 99);
        test.StoreWord(Tca + 0x28, compare);
        test.Store(Tca + 1, 0x13);
        test.Store(Tca, 0x01);
        if (0 == compare)
        {
            test.Cycles(500);
            Assert.False(test.Chip.Pin("PB0").Level);
            return;
        }
        Assert.Equal((high, low), Period("PB0"));
    }

    [Fact]
    public void TcaSingleSlopeAboveTopStaysHigh()
    {
        test.Store(DirectionA, 0x01);
        test.StoreWord(Tca + 0x26, 99);
        test.StoreWord(Tca + 0x28, 100);
        test.Store(Tca + 1, 0x13);
        test.Store(Tca, 0x01);
        test.Cycles(150);
        for (int cycle = 0; 200 > cycle; ++cycle)
        {
            test.Cycles(1);
            Assert.True(test.Chip.Pin("PA0").Level);
        }
    }

    [Theory]
    [InlineData(5)] // the overflow at TOP
    [InlineData(7)] // at BOTTOM
    public void TcaDualSlope(byte mode)
    {
        test.Store(DirectionA, 0x01);
        test.StoreWord(Tca + 0x26, 100);
        test.StoreWord(Tca + 0x28, 30);
        test.Store(Tca + 1, (byte)(0x10 | mode));
        test.Store(Tca, 0x01);
        test.Cycles(150); // the first period begins at BOTTOM, with half of a pulse
        Assert.Equal((60, 140), Period("PA0"));
        test.UntilPin("PA0", false);
        test.Store(Tca + 0x0B, 1);
        test.Cycles(5 == mode ? 60 : 160);
        Assert.Equal(0, Flags(Tca + 0x0B) & 1);
        test.Cycles(20);
        Assert.Equal(1, Flags(Tca + 0x0B) & 1);
    }

    [Fact]
    public void TcaFrequencyTogglesAtCompare0()
    {
        test.Store(DirectionA, 0x01);
        test.StoreWord(Tca + 0x28, 49);
        test.Store(Tca + 1, 0x11);
        test.Store(Tca, 0x01);
        Assert.Equal((50, 50), Period("PA0"));
    }

    [Fact]
    public void TcaBuffersWaitForUpdate()
    {
        test.StoreWord(Tca + 0x26, 99);
        test.StoreWord(Tca + 0x28, 10);
        test.Store(Tca + 1, 0x13);
        test.Store(Tca, 0x01);
        test.Cycles(20);
        test.StoreWord(Tca + 0x38, 60);
        Assert.Equal(0x02, Flags(Tca + 0x06));
        Assert.Equal(10, test.FetchWord(Tca + 0x28));
        test.Cycles(90);
        Assert.Equal(0, Flags(Tca + 0x06));
        Assert.Equal(60, test.FetchWord(Tca + 0x28));
        test.Store(Tca + 5, 0x02); // LUPD
        test.StoreWord(Tca + 0x38, 70);
        test.Cycles(200);
        Assert.Equal(60, test.FetchWord(Tca + 0x28));
        test.Store(Tca + 5, 0x04); // UPDATE
        Assert.Equal(70, test.FetchWord(Tca + 0x28));
    }

    [Fact]
    public void TcaCountsDown()
    {
        test.StoreWord(Tca + 0x26, 99);
        test.StoreWord(Tca + 0x20, 10);
        test.Store(Tca + 5, 0x01);
        test.Store(Tca, 0x01);
        test.Cycles(4);
        Assert.Equal(6, test.FetchWord(Tca + 0x20));
        test.Cycles(7);
        Assert.Equal(99, test.FetchWord(Tca + 0x20));
        Assert.Equal(1, Flags(Tca + 0x0B) & 1);
        test.Store(Tca + 5, 0x08); // RESTART
        Assert.Equal(0, test.FetchWord(Tca + 0x20));
        Assert.Equal(0, Flags(Tca + 4));
    }

    [Fact]
    public void TcaSplitHasTwoTimers()
    {
        test.Store(DirectionB, 0x3F);
        test.Store(PortMultiplexer + 4, 1);
        test.Store(Tca + 3, 0x01);
        test.Store(Tca + 0x26, 99, 199); // LPER, HPER
        test.Store(Tca + 0x28, 40, 50); // LCMP0, HCMP0
        test.Store(Tca + 1, 0x11);
        test.Store(Tca, 0x01);
        Assert.Equal((40, 60), Period("PB0"));
        Assert.Equal((50, 150), Period("PB3"));
        Assert.Equal(0x73, Flags(Tca + 0x0B)); // the other two compare registers are 0, and match too
    }

    [Fact]
    public void TcaHardResetOnlyWhileDisabled()
    {
        test.StoreWord(Tca + 0x26, 99);
        test.Store(Tca, 0x01);
        test.Store(Tca + 5, 0x0C);
        Assert.Equal(99, test.FetchWord(Tca + 0x26));
        test.Store(Tca, 0x00);
        test.Store(Tca + 5, 0x0C);
        Assert.Equal(0xFFFF, test.FetchWord(Tca + 0x26));
    }

    [Fact]
    public void TcaCountsEvents()
    {
        test.Store(Events + 0x10, 0x43); // channel 0: PA3
        test.Store(Events + 0x20 + 19, 1);
        test.Store(Tca + 9, 0x01);
        test.Store(Tca, 0x01);
        for (int pulse = 0; 5 > pulse; ++pulse)
        {
            test.Chip.Pin("PA3").SetExternal(true);
            test.Cycles(10);
            test.Chip.Pin("PA3").SetExternal(false);
            test.Cycles(10);
        }
        Assert.Equal(5, test.FetchWord(Tca + 0x20));
    }

    [Theory]
    [InlineData(0x01, 1)]
    [InlineData(0x03, 2)]
    public void TcbPeriodicInterrupt(byte control, int division)
    {
        test.StoreWord(Tcb + 0x0C, 999);
        test.Store(Tcb, control);
        test.Cycles(1000 * division - 1);
        Assert.Equal(0, Flags(Tcb + 6));
        test.Cycles(1);
        Assert.Equal(1, Flags(Tcb + 6));
        test.Store(Tcb + 6, 1);
        test.Cycles(1000 * division);
        Assert.Equal(1, Flags(Tcb + 6));
        Assert.Equal(1, Flags(Tcb + 7));
    }

    [Fact]
    public void TcbCountsTheClockOfTca()
    {
        test.StoreWord(Tcb + 0x0C, 0xFFFF);
        test.Store(Tca, 0x0B); // DIV64
        test.Cycles(30);
        test.Store(Tcb, 0x05);
        test.Cycles(34);
        Assert.Equal(1, test.FetchWord(Tcb + 0x0A));
        test.Cycles(64 * 9);
        Assert.Equal(10, test.FetchWord(Tcb + 0x0A));
    }

    [Fact]
    public void TcbPwm8()
    {
        test.Store(DirectionA, 0x04);
        test.StoreWord(Tcb + 0x0C, 64 << 8 | 255);
        test.Store(Tcb + 1, 0x17);
        test.Store(Tcb, 0x01);
        Assert.Equal((64, 192), Period("PA2"));
    }

    [Theory]
    [InlineData(3, 1000)] // the frequency
    [InlineData(4, 300)] // the pulse width
    public void TcbMeasuresInput(byte mode, int expected)
    {
        ConnectPinToTcb();
        test.Store(Tcb + 1, mode);
        test.Store(Tcb + 4, 0x01);
        test.Store(Tcb, 0x01);
        for (int pulse = 0; 3 > pulse; ++pulse)
        {
            Pulse(300, 700);
        }
        Assert.Equal(1, Flags(Tcb + 6));
        Assert.InRange(test.FetchWord(Tcb + 0x0C), expected - 1, expected + 1);
        Assert.Equal(0, Flags(Tcb + 6)); // reading CCMP clears it
    }

    [Fact]
    public void TcbMeasuresFrequencyAndPulseWidth()
    {
        ConnectPinToTcb();
        test.Store(Tcb + 1, 5);
        test.Store(Tcb + 4, 0x01);
        test.Store(Tcb, 0x01);
        Pulse(300, 700);
        Assert.Equal(0, Flags(Tcb + 6));
        Pulse(300, 700);
        Assert.Equal(1, Flags(Tcb + 6));
        Assert.Equal(0, Flags(Tcb + 7)); // stopped
        Assert.InRange(test.FetchWord(Tcb + 0x0A), 999, 1001);
        Assert.InRange(test.FetchWord(Tcb + 0x0C), 299, 301);
    }

    [Fact]
    public void TcbSingleShot()
    {
        ConnectPinToTcb();
        test.Store(DirectionA, 0x04);
        test.StoreWord(Tcb + 0x0C, 200);
        test.StoreWord(Tcb + 0x0A, 200); // CNT at TOP: no pulse at the enable
        test.Store(Tcb + 1, 0x16);
        test.Store(Tcb + 4, 0x01);
        test.Store(Tcb, 0x01);
        test.Cycles(300);
        Assert.False(test.Chip.Pin("PA2").Level);
        test.Chip.Pin("PC4").SetExternal(true);
        long rise = test.UntilPin("PA2", true);
        Assert.Equal(200, test.UntilPin("PA2", false) - rise);
        Assert.Equal(1, Flags(Tcb + 6));
    }

    [Fact]
    public void TcbFilterDropsShortPulses()
    {
        ConnectPinToTcb();
        test.Store(Tcb + 1, 2);
        test.Store(Tcb + 4, 0x41);
        test.Store(Tcb, 0x01);
        Pulse(3, 50);
        Assert.Equal(0, Flags(Tcb + 6));
        Pulse(10, 50);
        Assert.Equal(1, Flags(Tcb + 6));
    }

    private void ConnectPinToTcb()
    {
        test.Chip.Pin("PC4").SetExternal(false);
        test.Store(Events + 0x12, 0x44); // channel 2: PC4
        test.Store(Events + 0x20 + 20, 3);
        test.Cycles(5);
    }

    private void Pulse(int high, int low)
    {
        test.Chip.Pin("PC4").SetExternal(true);
        test.Cycles(high);
        test.Chip.Pin("PC4").SetExternal(false);
        test.Cycles(low);
    }

    [Fact]
    public void RtcCountsTheSlowClock()
    {
        test.StoreWord(Rtc + 0x0A, 99);
        test.StoreWord(Rtc + 0x0C, 40);
        test.Store(Rtc, 0x01);
        Assert.Equal(0x0D, Flags(Rtc + 1)); // CMP, PER, and CTRLA are on their way
        test.Chip.RunMilliseconds(0.1);
        Assert.Equal(0, Flags(Rtc + 1));
        test.Chip.RunMilliseconds(1.3);
        Assert.Equal(0x02, Flags(Rtc + 3));
        Assert.InRange(test.FetchWord(Rtc + 8), 41, 46);
        test.Chip.RunMilliseconds(1.8);
        Assert.Equal(0x03, Flags(Rtc + 3));
        Assert.InRange(test.FetchWord(Rtc + 8), 0, 10);
    }

    [Fact]
    public void PitInterruptsEveryPeriod()
    {
        test.Store(Rtc + 0x10, 5 << 3 | 1); // 64 cycles
        var times = new List<double>();
        while (6 > times.Count)
        {
            if (0 != Flags(Rtc + 0x13))
            {
                times.Add(test.Chip.Clock.TimeNanos);
                test.Store(Rtc + 0x13, 1);
            }
            test.Cycles(10);
        }
        for (int index = 1; times.Count > index; ++index)
        {
            Assert.Equal(64e9 / 32768, times[index] - times[index - 1], 1000.0);
        }
    }

    [Fact]
    public void PitDividesForTheEventSystem()
    {
        test.Store(DirectionD, 0x04);
        test.Store(Events + 0x11, 0x0B); // channel 1: PIT_DIV64
        test.Store(Events + 0x20 + 12, 2); // EVOUTD, on PD2
        test.Store(Rtc + 0x10, 1);
        var (high, low) = Period("PD2");
        Assert.Equal(16e6 * 64 / 32768, high + low, 3.0);
        Assert.Equal(high, low, 3.0);
    }

    [Fact]
    public void SoftwareEventInvertsForACycle()
    {
        test.Store(Events + 0x20 + 19, 4);
        test.Store(Tca + 9, 0x01);
        test.Store(Tca, 0x01);
        test.Store(Events, 0x08);
        test.Cycles(5);
        test.Store(Events, 0x08);
        test.Cycles(5);
        Assert.Equal(2, test.FetchWord(Tca + 0x20));
    }

    [Fact]
    public void WatchdogResets()
    {
        test.StoreProtected(0x100, 0x02); // 16 clocks of 1.024 kHz
        test.Store(0x2800, 0x5A);
        test.Chip.RunMilliseconds(15);
        Assert.Equal(0x01, Flags(0x40)); // the power-on flag only
        test.Chip.RunMilliseconds(5);
        Assert.Equal(0x09, Flags(0x40));
        Assert.Equal(0, Flags(0x100));
        Assert.Equal(0x5A, Flags(0x2800));
    }

    [Fact]
    public void WatchdogWindowResetsOnAnEarlyWdr()
    {
        test.StoreProtected(0x100, 0x33); // 32 clocks closed, 32 open
        test.Chip.RunMilliseconds(10);
        test.Cpu.OnWatchdogReset(); // the first, which begins the closed window
        test.Chip.RunMilliseconds(40);
        test.Cpu.OnWatchdogReset(); // in the open one
        test.Chip.RunMilliseconds(10);
        Assert.Equal(0x01, Flags(0x40));
        test.Cpu.OnWatchdogReset(); // in the closed one
        test.Chip.RunMilliseconds(5);
        Assert.Equal(0x09, Flags(0x40));
    }

    [Fact]
    public void WatchdogOfTheFuseIsLocked()
    {
        var other = new XtTestChip(new XtFuses { Osccfg = 0x01, Wdtcfg = 0x0B });
        other.RunIdle();
        Assert.Equal(0x80, other.Fetch(0x101));
        other.StoreProtected(0x100, 0);
        Assert.Equal(0x0B, other.Fetch(0x100));
    }

    [Fact]
    public void BrownOutHoldsTheChipInReset()
    {
        var other = new XtTestChip(new XtFuses { Osccfg = 0x01, Bodcfg = 0xE4 }); // continuous, 4.3 V
        other.RunIdle();
        other.Chip.SupplyVolts = 4.0;
        other.Chip.RunMilliseconds(1);
        Assert.True(other.Chip.HeldInReset);
        other.Chip.SupplyVolts = 5;
        other.Chip.RunMilliseconds(1);
        Assert.False(other.Chip.HeldInReset);
        Assert.Equal(0x03, other.Fetch(0x40));
    }

    [Fact]
    public void VoltageMonitorWarnsFirst()
    {
        var other = new XtTestChip(new XtFuses { Osccfg = 0x01, Bodcfg = 0xE4 });
        other.RunIdle();
        other.Store(0x89, 0x01);
        other.Chip.SupplyVolts = 4.4;
        other.Chip.RunMilliseconds(0.1);
        Assert.Equal((1, 1), (other.Fetch(0x8A), other.Fetch(0x8B)));
        Assert.False(other.Chip.HeldInReset);
    }

    [Theory]
    [InlineData(1, false)] // Standby without RUNSTDBY
    [InlineData(1, true)]
    [InlineData(2, true)] // Power-Down
    public void SleepStopsTimers(int mode, bool runStandby)
    {
        test.Load($"""
            ldi r16, {mode * 2 + 1}
            sts 0x0050, r16
            sleep
            """);
        test.StoreWord(Tcb + 0x0C, 0xFFFF);
        test.Store(Tcb, (byte)(runStandby ? 0x41 : 0x01));
        test.Steps(3);
        int before = test.FetchWord(Tcb + 0x0A);
        test.Chip.RunCycles(1000);
        Assert.Equal(1 == mode && runStandby ? before + 1000 : before, test.FetchWord(Tcb + 0x0A));
    }
}
