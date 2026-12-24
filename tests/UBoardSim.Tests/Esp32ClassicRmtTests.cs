// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's RMT on its pads (ESP32 Technical Reference Manual chapter 30): channel 0 sends on GPIO4 and channel 1 receives from
/// GPIO5, or from GPIO4 itself, with an 80 MHz APB clock.
/// </summary>
public class Esp32ClassicRmtTests
{
    const uint Rmt = 0x3FF5_6000, Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070;
    const uint Conf0 = 0x20, Conf1 = 0x24, Channel = 8, Status = 0x60, IntRaw = 0xA0, IntClear = 0xAC, CarrierDuty = 0xB0, Memory = 0x800, Block = 0x100;
    const uint TxStart = 1, RxEnable = 1u << 1, WriteReset = 1u << 2, OwnedByReceiver = 1u << 5, Continuous = 1u << 6, FilterOn = 1u << 7,
        ApbClock = 1u << 17, IdleHigh = 1u << 18, IdleOn = 1u << 19;
    const uint OneBlock = 1u << 24, CarrierOn = 1u << 28, CarrierOnHigh = 1u << 29;
    const uint RxEnd1 = 1u << 4, Error1 = 1u << 5, TxEnd0 = 1;
    const int TxPin = 4, RxPin = 5;

    readonly Esp32Peripherals chip = new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
    readonly List<(double At, bool Level)> edges = [];

    public Esp32ClassicRmtTests()
    {
        chip.Write32(ClockConfig, 1u << 27);
        foreach (uint mux in new[] { 0x48u, 0x6Cu }) chip.Write32(IoMux + mux, 2u << 12 | 1u << 9);
        chip.Write32(Gpio + 0x24, 1u << TxPin);
        chip.Write32(Gpio + 0x530 + 4 * TxPin, Esp32Peripherals.SignalRmt0);
        chip.Gpio.FollowedPins = 1ul << TxPin;
        chip.Gpio.PadChanged = (_, level) => edges.Add((Microseconds - chip.Gpio.EdgeAge * 1e6, true == level));
    }

    double Microseconds => chip.Elapsed / 240.0;

    /// <summary>Counts time in steps of <paramref name="step"/> microseconds.</summary>
    void Run(double microseconds, double step = 0.5)
    {
        for (; 0 < microseconds; microseconds -= step) chip.Tick((ulong)Math.Round(240 * step));
    }

    void Listen(int pin, uint idle = 100, uint conf1 = 0)
    {
        chip.Write32(Gpio + 0x130 + 4 * 84, (uint)pin | 1u << 7);
        chip.Write32(Rmt + Conf0 + Channel, OneBlock | idle << 8 | 80);
        chip.Write32(Rmt + Conf1 + Channel, conf1 | WriteReset | OwnedByReceiver | ApbClock);
        chip.Write32(Rmt + Conf1 + Channel, conf1 | RxEnable | OwnedByReceiver | ApbClock);
    }

    uint Received(uint index) => chip.Read32(Rmt + Memory + Block + 4 * index);
    uint WriteAddress => chip.Read32(Rmt + Status + 4) & 0x3FF;
    uint Raw => chip.Read32(Rmt + IntRaw);

    static uint Symbol(uint high, uint low) => high | 1u << 15 | low << 16;

    void Send(uint conf0, uint conf1, params uint[] symbols)
    {
        for (uint i = 0; symbols.Length > i; ++i) chip.Write32(Rmt + Memory + 4 * i, symbols[i]);
        chip.Write32(Rmt + Conf0, OneBlock | conf0);
        chip.Write32(Rmt + Conf1, conf1 | ApbClock);
        chip.Write32(Rmt + Conf1, conf1 | ApbClock | TxStart);
    }

    void Pulse(bool level, double microseconds)
    {
        chip.Gpio.SetInput(RxPin, level);
        Run(microseconds);
    }

    [Fact(DisplayName = "ESP32: an RMT channel receives what another sends on the same pad, symbol for symbol, and ends with RX_END after IDLE_THRES")]
    public void SendAndReceive()
    {
        foreach (double step in new[] { 0.5, 7, 40 })
        {
            chip.Write32(Rmt + IntClear, ~0u);
            Listen(TxPin);
            Send(80, 0, Symbol(9, 45), Symbol(5, 6), Symbol(5, 17), Symbol(5, 0));
            Run(92 + 60, step);
            Assert.Equal(TxEnd0, Raw & (TxEnd0 | RxEnd1));
            Assert.Equal(3u << 24, chip.Read32(Rmt + Status + 4) & 7u << 24);  // receiving
            Run(60, step);
            Assert.Equal(TxEnd0 | RxEnd1, Raw & (TxEnd0 | RxEnd1 | Error1));
            Assert.Equal([Symbol(9, 45), Symbol(5, 6), Symbol(5, 17), Symbol(5, 0)], Enumerable.Range(0, 4).Select(i => Received((uint)i)));
            Assert.Equal(64u + 4, WriteAddress);
            Assert.Equal(0u, chip.Read32(Rmt + Status + 4) & 7u << 24);
        }
    }

    [Fact(DisplayName = "ESP32: the RMT's receiver starts at a low level too, counts REF_TICK, and filters out pulses shorter than RX_FILTER_THRES APB cycles")]
    public void LowStartAndFilter()
    {
        chip.Gpio.SetInput(RxPin, true);
        Run(5);
        Listen(RxPin, 50, 0);
        chip.Write32(Rmt + Conf0 + Channel, OneBlock | 50u << 8 | 2);          // REF_TICK, 1 MHz, by 2
        chip.Write32(Rmt + Conf1 + Channel, RxEnable | OwnedByReceiver | FilterOn | 200u << 8);
        Pulse(false, 40);
        Pulse(true, 2);                                                        // 160 cycles: no pulse
        Pulse(false, 18);
        Pulse(true, 20);
        Pulse(false, 6);
        Pulse(true, 200);
        Assert.Equal(RxEnd1, Raw & (RxEnd1 | Error1));
        Assert.Equal(30u | (10u | 1u << 15) << 16, Received(0));
        Assert.Equal(3u | 1u << 31, Received(1));
        Assert.Equal(64u + 2, WriteAddress);
    }

    [Fact(DisplayName = "ESP32: a frame longer than the RMT channel's memory raises ERR until MEM_WR_RST, and so does one that MEM_OWNER leaves to the transmitter")]
    public void ReceiveErrors()
    {
        chip.Gpio.SetInput(RxPin, false);
        Run(1);
        Listen(RxPin);
        for (int n = 0; 70 > n; ++n)
        {
            Pulse(true, 2);
            Pulse(false, 3);
        }
        Run(200);
        Assert.Equal(RxEnd1 | Error1, Raw & (RxEnd1 | Error1));
        Assert.Equal(1u << 28, chip.Read32(Rmt + Status + 4) & 7u << 27);      // MEM_FULL
        Assert.Equal(Symbol(2, 3), Received(63));
        Assert.Equal(0u, chip.Read32(Rmt + Memory + 2 * Block));
        chip.Write32(Rmt + IntClear, ~0u);
        Assert.Equal(Error1, Raw & (RxEnd1 | Error1));
        chip.Write32(Rmt + Conf1 + Channel, WriteReset | OwnedByReceiver | ApbClock);
        chip.Write32(Rmt + IntClear, ~0u);
        Assert.Equal(0u, Raw & (RxEnd1 | Error1));

        chip.Write32(Rmt + Conf1 + Channel, RxEnable | ApbClock);
        Pulse(true, 2);
        Pulse(false, 200);
        Assert.Equal(RxEnd1 | Error1, Raw & (RxEnd1 | Error1));
        Assert.Equal(1u << 27, chip.Read32(Rmt + Status + 4) & 7u << 27);      // MEM_OWNER_ERR
        Assert.Equal(64u, WriteAddress);
    }

    [Fact(DisplayName = "ESP32: the RMT puts its carrier on the high or the low level, its times counted in APB cycles, whatever DIV_CNT is")]
    public void Carrier()
    {
        chip.Write32(Rmt + CarrierDuty, 400u << 16 | 800);                     // high 5 us, low 10 us
        Send(CarrierOn | CarrierOnHigh | 80, 0, Symbol(40, 50), 0);
        double began = Microseconds;
        Run(120, 3);
        Assert.Equal([(0, true), (5, false), (15, true), (20, false), (30, true), (35, false)], edges.Select(edge => (Math.Round(edge.At - began, 3), edge.Level)));
        edges.Clear();
        Send(CarrierOn | 80, 0, Symbol(40, 28), 0);
        began = Microseconds;
        Run(120);
        // The low level is low for 10 us and high for 5 us.
        Assert.Equal([(0, true), (40, false), (50, true), (55, false), (65, true), (68, false)], edges.Select(edge => (Math.Round(edge.At - began, 3), edge.Level)));
        // Without anything on the pad, OutputLevel gives the same.
        chip.Gpio.FollowedPins = 0;
        Send(CarrierOn | CarrierOnHigh | 80, 0, Symbol(40, 50), 0);
        foreach (bool level in new[] { true, false, false, true, false, false, true, false, false })
        {
            Run(2.5);
            Assert.Equal(level, chip.Rmt.OutputLevel(0));
            Run(2.5);
        }
    }

    [Fact(DisplayName = "ESP32: an idle RMT channel gives IDLE_OUT_LV with IDLE_OUT_EN and the end marker's level without, and one in continuous mode one tick of it between repeats")]
    public void IdleLevels()
    {
        chip.Write32(Rmt + Conf1, ApbClock | IdleOn | IdleHigh);
        Assert.Equal([true], edges.Select(edge => edge.Level));
        chip.Write32(Rmt + Conf1, ApbClock);
        Assert.Equal([true, false], edges.Select(edge => edge.Level));
        edges.Clear();
        Send(80, 0, Symbol(10, 10), 1u << 15);
        double began = Microseconds;
        Run(50, 3);
        Assert.Equal([(0, true), (10, false), (20, true)], edges.Select(edge => (Math.Round(edge.At - began, 3), edge.Level)));
        edges.Clear();
        Send(80, Continuous | IdleOn, 10 | 10u << 16 | 1u << 31, 0);
        began = Microseconds;
        Run(45, 3);
        Assert.Equal([(0, false), (10, true), (20, false), (31, true), (41, false)], edges.Select(edge => (Math.Round(edge.At - began, 3), edge.Level)).ToArray()[^5..]);
    }
}
