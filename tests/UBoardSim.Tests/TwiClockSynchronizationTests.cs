// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The clock synchronization of two masters on the Uno's I2C bus: SCL is wired-AND, so the combined clock's low period
/// is the longer of the two masters' low periods, and its high period the shorter of their high periods. The TWI
/// counts its high period from the rise of the line and starts its low period when the line falls. Reference:
/// ATmega328P datasheet section "TWI - 2-wire Serial Interface", "Multi-master Bus Systems, Arbitration and
/// Synchronization".
/// </summary>
public class TwiClockSynchronizationTests
{
    /// <summary>The TWI's low and high periods at 100 kHz and 16 MHz: half of 160 cycles.</summary>
    private const long TwiHalf = 80;

    /// <summary>A device at address 0x22 that acknowledges everything and answers reads with 0x5A, then 0xA5.</summary>
    private sealed class Device : II2cDevice
    {
        private int reads;

        public byte Address => 0x22;

        public bool Connect(bool read) => true;

        public bool Write(byte value) => true;

        public byte Read(bool ack) => 0 == reads++ ? (byte)0x5A : (byte)0xA5;

        public void Stop()
        {
        }
    }

    /// <summary>
    /// Another master's clock on SCL (A5), for <paramref name="falls"/> SCL cycles from the first fall after the TWI's
    /// START (SDA falling while SCL is high): on each fall it
    /// holds SCL low for <paramref name="low"/> cycles, and <paramref name="high"/> cycles after the line rises it
    /// pulls it low. It drives SDA not at all. The SCL edges are recorded as (cycle, level).
    /// </summary>
    private sealed class OtherMasterClock
    {
        private readonly ArduinoUno uno;
        private readonly long low;
        private readonly long high;
        private readonly int falls;
        private int fallCount;
        private int riseGeneration;
        private bool started;
        private bool active;

        public List<(long Cycle, bool High)> Edges { get; } = [];

        public OtherMasterClock(ArduinoUno uno, long low, long high, int falls)
        {
            this.uno = uno;
            this.low = low;
            this.high = high;
            this.falls = falls;
            uno.PortC.PinChanged += (pin, level) =>
            {
                if (4 == pin && !level && uno.PortC.PinLevel(5) && !started)
                {
                    started = true;
                    active = true;
                }
                if (5 != pin || !active)
                {
                    return;
                }
                Edges.Add((uno.Cpu.Cycles, level));
                if (level)
                {
                    Rose();
                }
                else
                {
                    Fell();
                }
            };
        }

        private void Fell()
        {
            ++riseGeneration;
            if (falls < ++fallCount)
            {
                active = false;
                uno.PortC.ReleasePin(5); // a fall it caused itself: it lets go at once
                return;
            }
            uno.PortC.SetPin(5, false);
            uno.Cpu.AddClockEvent(() => uno.PortC.ReleasePin(5), low);
        }

        private void Rose()
        {
            int generation = ++riseGeneration;
            uno.Cpu.AddClockEvent(() =>
            {
                if (generation == riseGeneration && active)
                {
                    uno.PortC.SetPin(5, false);
                }
            }, high);
        }
    }

    /// <summary>Runs <see cref="ArduinoUnoTests.I2cProgram"/> with the other master's clock on SCL.</summary>
    private static (ArduinoUno Uno, OtherMasterClock Other) Run(long low, long high)
    {
        var (program, _, _, _) = TestUtilities.AsmProgram(ArduinoUnoTests.I2cProgram);
        var uno = new ArduinoUno();
        var bytes = new byte[program.Length * 2];
        Buffer.BlockCopy(program, 0, bytes, 0, bytes.Length);
        uno.LoadProgram(bytes);
        ((IBoard)uno).I2c.AddDevice(new Device());
        var other = new OtherMasterClock(uno, low, high, 10);
        while (TestUtilities.BreakOpcode != uno.Cpu.ProgramWord(uno.Cpu.PC) && 2_000_000 > uno.Cpu.Cycles)
        {
            uno.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, uno.Cpu.ProgramWord(uno.Cpu.PC));
        return (uno, other);
    }

    /// <summary>The low and high periods of the SCL cycles of the address byte, from the second bit to the sixth.</summary>
    private static List<(long Low, long High)> Periods(OtherMasterClock other)
    {
        var edges = other.Edges;
        var periods = new List<(long, long)>();
        // edges: START's fall, then for each bit a rise and a fall.
        for (int index = 3; 13 >= index + 2; index += 2)
        {
            Assert.True(edges[index].High);
            Assert.False(edges[index + 1].High);
            long lowPeriod = edges[index].Cycle - edges[index - 1].Cycle;
            long highPeriod = edges[index + 1].Cycle - edges[index].Cycle;
            periods.Add((lowPeriod, highPeriod));
        }
        return periods;
    }

    [Fact(DisplayName = "I2C clock synchronization: a master with a longer low period and a shorter high period sets both, and the transfer completes")]
    public void OtherMasterSetsBothPeriods()
    {
        var (uno, other) = Run(low: 120, high: 50);
        foreach (var (lowPeriod, highPeriod) in Periods(other))
        {
            Assert.InRange(lowPeriod, 120, 126);
            Assert.InRange(highPeriod, 50, 56);
        }
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(0xA5, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "I2C clock synchronization: a master with a shorter low period and a longer high period leaves the TWI's periods")]
    public void TwiSetsBothPeriods()
    {
        var (uno, other) = Run(low: 40, high: 150);
        foreach (var (lowPeriod, highPeriod) in Periods(other))
        {
            Assert.InRange(lowPeriod, TwiHalf, TwiHalf + 6);
            Assert.InRange(highPeriod, TwiHalf - 2, TwiHalf + 6);
        }
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(0xA5, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "I2C clock synchronization: when another master ends the high period early, the TWI's low period starts at that fall")]
    public void LowPeriodStartsAtOtherMastersFall()
    {
        var (uno, other) = Run(low: 60, high: 50);
        foreach (var (lowPeriod, highPeriod) in Periods(other))
        {
            Assert.InRange(lowPeriod, TwiHalf, TwiHalf + 6); // not 110: the TWI does not wait out its own high period
            Assert.InRange(highPeriod, 50, 56);
        }
        Assert.Equal(0x5A, uno.Cpu.Data[20]);
        Assert.Equal(0xA5, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "I2C clock synchronization: the TWI counts its high period from the rise, after a longer low period")]
    public void HighPeriodCountsFromRise()
    {
        var (_, other) = Run(low: 200, high: 1000);
        foreach (var (lowPeriod, highPeriod) in Periods(other))
        {
            Assert.InRange(lowPeriod, 200, 206);
            Assert.InRange(highPeriod, TwiHalf - 2, TwiHalf + 6); // a full high period after the late rise
        }
    }
}
