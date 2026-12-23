// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's pulse counter (ESP32 Technical Reference Manual chapter 23): edges from the GPIO matrix, the control
/// signals, the glitch filter, the limits and thresholds with their interrupt, and CTRL's reset and pause.
/// </summary>
public class Esp32ClassicCounterTests
{
    const uint Pcnt = 0x3FF5_7000, Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000;
    const uint Count0 = Pcnt + 0x60, IntRaw = Pcnt + 0x80, IntEnable = Pcnt + 0x88, IntClear = Pcnt + 0x8C, Status0 = Pcnt + 0x90,
        Control = Pcnt + 0xB0, InSelect0 = Gpio + 0x130;
    const uint InputOn = 1u << 9 | 2u << 12, Routed = 1u << 7;
    const uint PulsePad = IoMux + 0x70, ControlPad = IoMux + 0x74;              // GPIO18 and GPIO19
    const int PulsePin = 18, ControlPin = 19;
    // CONF0 fields of channels 0 and 1.
    const uint Negative0Up = 1u << 16, Negative0Down = 2u << 16, Positive0Up = 1u << 18, Positive0Down = 2u << 18, Low0Reverses = 1u << 22,
        High0Holds = 2u << 20, Negative1Down = 2u << 24, Positive1Up = 1u << 26, Low1Reverses = 1u << 30;

    static Esp32Peripherals New()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        peripherals.Write32(PulsePad, InputOn);
        peripherals.Write32(ControlPad, InputOn);
        peripherals.Gpio.SetInput(PulsePin, false);
        peripherals.Gpio.SetInput(ControlPin, false);
        peripherals.Write32(Control, 0);                                       // releases the counters
        return peripherals;
    }

    static void Route(Esp32Peripherals peripherals, int signal, int pin) =>
        peripherals.Write32(InSelect0 + 4 * (uint)signal, Routed | (uint)pin);

    static short Count(Esp32Peripherals peripherals, int unit) => (short)peripherals.Read32(Count0 + 4 * (uint)unit);

    [Fact(DisplayName = "ESP32: every pulse counter unit counts its own signals' edges, and a control signal's level reverses or holds the count")]
    public void Edges()
    {
        for (int unit = 0; 8 > unit; ++unit)
        {
            var peripherals = New();
            int signal = 5 > unit ? 39 + 4 * unit : 71 + 4 * (unit - 5);
            Route(peripherals, signal, PulsePin);
            Route(peripherals, signal + 2, ControlPin);
            uint config = Pcnt + 12 * (uint)unit;
            void Pulses(int count)
            {
                for (int i = 0; count > i; ++i)
                {
                    peripherals.Gpio.SetInput(PulsePin, true);
                    peripherals.Gpio.SetInput(PulsePin, false);
                }
            }
            peripherals.Write32(config, Positive0Up | Low0Reverses);
            peripherals.Gpio.SetInput(ControlPin, true);
            Pulses(5);
            Assert.Equal(5, Count(peripherals, unit));
            Assert.Equal(3u, peripherals.Read32(Status0 + 4 * (uint)unit));    // positive
            peripherals.Gpio.SetInput(ControlPin, false);
            Pulses(7);
            Assert.Equal(-2, Count(peripherals, unit));
            Assert.Equal(2u, peripherals.Read32(Status0 + 4 * (uint)unit));    // negative
            peripherals.Write32(config, Positive0Up | Negative0Up | High0Holds);
            Pulses(4);
            Assert.Equal(6, Count(peripherals, unit));
            peripherals.Gpio.SetInput(ControlPin, true);
            Pulses(4);
            Assert.Equal(6, Count(peripherals, unit));
            peripherals.Gpio.SetInput(ControlPin, false);
            peripherals.Write32(Control, 2u << (2 * unit));                    // CNT_PAUSE
            Pulses(1);
            Assert.Equal(6, Count(peripherals, unit));
            peripherals.Write32(Control, 1u << (2 * unit));                    // CNT_RST
            Pulses(1);
            Assert.Equal(0, Count(peripherals, unit));
        }
    }

    [Fact(DisplayName = "ESP32: a quadrature encoder on two pins counts up four a cycle one way and down four the other")]
    public void Quadrature()
    {
        var peripherals = New();
        // Channel 0 counts A by B's level, and channel 1 B by A's.
        Route(peripherals, 39, PulsePin);
        Route(peripherals, 41, ControlPin);
        Route(peripherals, 40, ControlPin);
        Route(peripherals, 42, PulsePin);
        peripherals.Write32(Pcnt, Positive0Down | Negative0Up | Low0Reverses | Positive1Up | Negative1Down | Low1Reverses);
        void Cycle(bool forward)
        {
            int first = forward ? PulsePin : ControlPin, second = forward ? ControlPin : PulsePin;
            peripherals.Gpio.SetInput(first, true);
            peripherals.Gpio.SetInput(second, true);
            peripherals.Gpio.SetInput(first, false);
            peripherals.Gpio.SetInput(second, false);
        }
        for (int i = 0; 3 > i; ++i) Cycle(true);
        Assert.Equal(12, Count(peripherals, 0));
        for (int i = 0; 5 > i; ++i) Cycle(false);
        Assert.Equal(-8, Count(peripherals, 0));
    }

    [Fact(DisplayName = "ESP32: a pulse counter's filter drops a pulse shorter than FILTER_THRES cycles of the APB clock and passes a longer one late")]
    public void Filter()
    {
        var peripherals = New();
        Assert.Equal(0x3C10u, peripherals.Read32(Pcnt));                       // on at reset, with 16 cycles
        Route(peripherals, 39, PulsePin);
        peripherals.Write32(Pcnt, 1u << 10 | 100 | Positive0Up);
        ulong cycle = Esp32Peripherals.ReferenceHz / peripherals.ApbHz;
        peripherals.Gpio.SetInput(PulsePin, true);
        peripherals.Tick(99 * cycle);
        peripherals.Gpio.SetInput(PulsePin, false);
        peripherals.Tick(1000 * cycle);
        Assert.Equal(0, Count(peripherals, 0));
        peripherals.Gpio.SetInput(PulsePin, true);
        peripherals.Tick(99 * cycle);
        Assert.Equal(0, Count(peripherals, 0));
        Assert.InRange(peripherals.CyclesUntilDeadline()!.Value, 0ul, cycle);
        peripherals.Tick(cycle);
        Assert.Equal(1, Count(peripherals, 0));
    }

    [Fact(DisplayName = "ESP32: a pulse counter's limits set it back to 0, and they, its thresholds, and zero raise interrupt source 48 with the event in STATUS")]
    public void Events()
    {
        var peripherals = New();
        Route(peripherals, 39, PulsePin);
        const uint Zero = 1u << 11, HighLimit = 1u << 12, LowLimit = 1u << 13, Threshold0 = 1u << 14, Threshold1 = 1u << 15;
        const uint Enables = Zero | HighLimit | LowLimit | Threshold0 | Threshold1;
        peripherals.Write32(Pcnt + 4, 2 | unchecked((uint)-1) << 16);          // THRES0 2, THRES1 -1
        peripherals.Write32(Pcnt + 8, 4 | unchecked((uint)-2) << 16);          // H_LIM 4, L_LIM -2
        peripherals.Write32(IntEnable, 1);
        uint? Pulse()
        {
            peripherals.Gpio.SetInput(PulsePin, true);
            peripherals.Gpio.SetInput(PulsePin, false);
            uint? happened = 0 == peripherals.Read32(IntRaw) ? null : peripherals.Read32(Status0) & 0x7C;
            Assert.Equal(null != happened, 0 != (peripherals.SourceStatus(0)[1] & (1u << (48 - 32))));
            peripherals.Write32(IntClear, 1);
            return happened;
        }
        peripherals.Write32(Pcnt, Enables | Positive0Up);
        Assert.Equal([null, 1u << 3, null, 1u << 5], new[] { Pulse(), Pulse(), Pulse(), Pulse() });
        Assert.Equal(0, Count(peripherals, 0));
        Pulse();
        peripherals.Write32(Pcnt, Enables | Negative0Down);
        Assert.Equal([1u << 6, 1u << 2, 1u << 4], new[] { Pulse(), Pulse(), Pulse() });
        Assert.Equal(0, Count(peripherals, 0));
    }

    [Fact(DisplayName = "ESP32: a pulse counter counts what the chip itself drives on a pin, an RMT channel's symbols included, and starts held at 0")]
    public void OwnSignals()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        Assert.Equal(0x5555u, peripherals.Read32(Control));
        peripherals.Write32(PulsePad, InputOn);
        peripherals.Write32(Gpio + 0x24, 1u << PulsePin);
        Route(peripherals, 39, PulsePin);
        peripherals.Write32(Pcnt, Positive0Up);
        void Toggle()
        {
            peripherals.Write32(Gpio + 0x08, 1u << PulsePin);
            peripherals.Write32(Gpio + 0x0C, 1u << PulsePin);
        }
        Toggle();
        Assert.Equal(0, Count(peripherals, 0));
        peripherals.Write32(Control, 0);
        for (int i = 0; 10 > i; ++i) Toggle();
        Assert.Equal(10, Count(peripherals, 0));

        // An RMT channel's symbols: three pulses of 5 us high and 5 us low at 1 MHz.
        const uint rmt = 0x3FF5_6000;
        peripherals.Write32(Gpio + 0x530 + 4 * PulsePin, Esp32Peripherals.SignalRmt0);
        peripherals.Write32(rmt + 0x24, 0xF20 | 1u << 17);
        peripherals.Write32(rmt + 0x20, 0x0110_0000 | (uint)(peripherals.ApbHz / 1_000_000));
        peripherals.Write32(rmt + 0xF0, 1);
        for (uint i = 0; 3 > i; ++i) peripherals.Write32(rmt + 0x800 + 4 * i, 5 | 1u << 15 | 5u << 16);
        peripherals.Write32(rmt + 0x80C, 0);
        peripherals.Write32(rmt + 0x24, 0xF21 | 1u << 17);
        for (ulong left = Esp32Peripherals.ReferenceHz / 10_000; 0 < left;)
        {
            ulong step = Math.Min(left, Math.Max(1, peripherals.CyclesUntilDeadline() ?? left));
            peripherals.Tick(step);
            left -= step;
        }
        Assert.Equal(13, Count(peripherals, 0));
    }
}
