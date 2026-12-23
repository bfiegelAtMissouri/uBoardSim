// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>What the GPIO interrupts take from a pad, and the bus keeper, as measured on a Pico 2 W
/// (tools/measurements/rp2350_shared).</summary>
public class RpGpioInterruptTests
{
    const int Pin = 1, OtherPin = 0;
    const uint InputEnable = 0x40, BothPulls = 0xC, InterruptOverride = 28, InputOverride = 16;
    const uint LevelLow = 1, LevelHigh = 2, EdgeLow = 4, EdgeHigh = 8;

    /// <summary>A bank of either chip, by its registers.</summary>
    sealed class Bank
    {
        readonly Gpio? first;
        readonly UBoardSim.Rp2350.Peripherals.Gpio? second;
        readonly IRpDevice io, pads;
        readonly uint rawInterrupts;
        public IPinBank Pins { get; }

        public Bank(bool rp2350)
        {
            if (rp2350)
            {
                second = new();
                (Pins, io, pads, rawInterrupts) = (second, second.IoBank0, second.PadsBank0, 0x230);
            }
            else
            {
                first = new();
                (Pins, io, pads, rawInterrupts) = (first, new IoBank0(first), new PadsBank0(first), 0xF0);
            }
            Drive(OtherPin, false);
            Drive(Pin, true);
            SetPad(OtherPin, InputEnable);
            SetPad(Pin, InputEnable);
            SetControl(OtherPin, 0);
            SetControl(Pin, 0);
            Clear();
        }

        public void Drive(int pin, bool? level)
        {
            first?.Drive(pin, level);
            second?.Drive(pin, level);
        }

        public void SetPad(int pin, uint value) => pads.Write(4 + 4 * (uint)pin, value);
        public void SetControl(int pin, uint value) => io.Write(4 + 8 * (uint)pin, value | 0x1F);
        public uint Status(int pin) => io.Read(8 * (uint)pin);
        public uint Raw(int pin) => (io.Read(rawInterrupts) >> (4 * pin)) & 0xF;
        public void Clear() => io.Write(rawInterrupts, 0xFFFF_FFFF);
    }

    [Theory(DisplayName = "GPIO: IRQOVER replaces the pad's level for the interrupts, its change makes edges, and INOVER does not reach them")]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptOverrides(bool rp2350)
    {
        var bank = new Bank(rp2350);
        Assert.Equal((LevelLow, LevelHigh), (bank.Raw(OtherPin), bank.Raw(Pin)));
        bank.SetControl(OtherPin, 1u << (int)InterruptOverride);
        bank.SetControl(Pin, 1u << (int)InterruptOverride);
        Assert.Equal((LevelHigh | EdgeHigh, LevelLow | EdgeLow), (bank.Raw(OtherPin), bank.Raw(Pin)));
        const uint toProcessor = 1u << 26;
        Assert.Equal((toProcessor, 0u), (bank.Status(OtherPin) & toProcessor, bank.Status(Pin) & toProcessor));
        bank.SetControl(OtherPin, 2u << (int)InterruptOverride);
        bank.SetControl(Pin, 3u << (int)InterruptOverride);
        Assert.Equal((LevelLow, LevelHigh), (bank.Raw(OtherPin) & 3, bank.Raw(Pin) & 3));
        bank.SetControl(OtherPin, 0);
        bank.SetControl(Pin, 0);
        bank.Clear();
        for (uint inputOverride = 1; 3 >= inputOverride; ++inputOverride)
        {
            bank.SetControl(OtherPin, inputOverride << (int)InputOverride);
            bank.SetControl(Pin, inputOverride << (int)InputOverride);
            Assert.Equal((LevelLow, LevelHigh), (bank.Raw(OtherPin), bank.Raw(Pin)));
        }
        bank.SetPad(Pin, 0);
        Assert.Equal(LevelLow | EdgeLow, bank.Raw(Pin));
        bank.SetPad(Pin, InputEnable);
        Assert.Equal(LevelHigh | EdgeLow | EdgeHigh, bank.Raw(Pin));
    }

    [Theory(DisplayName = "GPIO: with both pulls enabled a pad holds the last level driven")]
    [InlineData(false)]
    [InlineData(true)]
    public void BusKeeper(bool rp2350)
    {
        var bank = new Bank(rp2350);
        foreach (bool level in new[] { false, true, false })
        {
            bank.SetPad(Pin, InputEnable | BothPulls);
            bank.Drive(Pin, level);
            bank.Drive(Pin, null);
            Assert.Equal(level, bank.Pins.Level(Pin));
            Assert.Equal(level, bank.Pins.Input(Pin));
        }
    }
}
