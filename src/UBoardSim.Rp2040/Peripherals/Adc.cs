// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.9 (ADC and temperature sensor); RP2350 Datasheet, section 12.4 (ADC).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The 12-bit ADC: its analog inputs on the ADC GPIOs (GPIO 26 to 29, or 40 to 47 on the RP2350B) and the
/// temperature sensor (the last channel), one-shot and free-running conversion with round robin, the 8-sample FIFO
/// with its shift, threshold, interrupt, and DREQ. Each conversion takes 96 cycles of clk_adc. Free-running conversions
/// follow one another with DIV's INT 0; otherwise a pacing timer ticks each 1 + INT + FRAC/256 cycles on average, and a
/// tick in the 96 cycles of a conversion, or at their end, is lost, so INT 95 gives a conversion each 192 cycles (measured
/// on a Pico 2 W, tools/measurements/rp2350_shared). A conversion reads the input's voltage
/// against a 3.3 V reference: the voltage set with <see cref="SetVoltage"/>, else 3.3 V or 0 V for the pin's digital
/// level. The temperature sensor gives 0.706 V at 27 °C, falling 1.721 mV per degree. Conversions are exact (no noise,
/// offset, or nonlinearity), so ERR is never set.
/// </summary>
public sealed class Adc : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x0C == offset;

    public const int ConversionCycles = 96, FifoDepth = 8;
    public const double ReferenceVolts = 3.3;
    readonly IPinBank pins;
    readonly bool rp2350;
    readonly double?[] voltages;
    readonly Queue<ushort> fifo = new();
    uint cs, fcs, div, result, enable, force;
    bool converting, fifoUnderflow, fifoOverflow;
    ulong cyclesLeft, cyclesToNextStart;

    /// <summary>The part of a cycle, in 256ths, by which the pacing timer's next tick is later than the cycle before the
    /// conversion it starts.</summary>
    uint tickFraction;

    /// <summary>The first ADC pin.</summary>
    public int BasePin { get; }

    /// <summary>The number of channels: the analog pins and the temperature sensor.</summary>
    public int Channels { get; }

    /// <summary>The die temperature the sensor reads, in degrees Celsius.</summary>
    public double TemperatureCelsius { get; set; } = 27;

    /// <summary>The DREQ number of the ADC.</summary>
    public int DreqNumber { get; }

    /// <param name="pins">The GPIOs.</param>
    /// <param name="rp2350">The RP2350 (wider AINSEL and RROBIN fields).</param>
    /// <param name="basePin">GPIO 26, or 40 on the RP2350B.</param>
    /// <param name="analogPins">4, or 8 on the RP2350B.</param>
    public Adc(IPinBank pins, bool rp2350, int basePin = 26, int analogPins = 4, double?[]? voltages = null)
    {
        this.pins = pins;
        this.rp2350 = rp2350;
        BasePin = basePin;
        Channels = analogPins + 1;
        this.voltages = voltages ?? new double?[analogPins];
        DreqNumber = rp2350 ? 48 : 36;
    }

    /// <summary>Applies <paramref name="volts"/> to ADC input <paramref name="channel"/>; null leaves the pin's digital
    /// level to decide.</summary>
    public void SetVoltage(int channel, double? volts) => voltages[channel] = volts;

    /// <summary>The voltages set on the analog inputs.</summary>
    public double?[] Voltages => voltages;

    /// <summary>The voltage a conversion of <paramref name="channel"/> reads.</summary>
    public double Voltage(int channel)
    {
        if (Channels - 1 == channel) return 0 != (cs & 2) ? 0.706 - (TemperatureCelsius - 27) * 0.001721 : 0;
        if (Channels - 1 < channel) return 0;
        return voltages[channel] ?? (pins.Level(BasePin + channel) ? ReferenceVolts : 0);
    }

    bool Enabled => 0 != (cs & 1);

    /// <summary>Whether a conversion is running or free-running conversion is on.</summary>
    public bool Busy => Enabled && (converting || 0 != (cs & 8));
    uint AinselMask => rp2350 ? 0xFu : 7u;
    uint RoundRobin => (cs >> 16) & (rp2350 ? 0x1FFu : 0x1Fu);
    int Threshold => (int)((fcs >> 24) & 0xF);

    /// <summary>Whether the ADC requests DMA: DREQ_EN with data in the FIFO.</summary>
    public bool DreqReady => 0 != (fcs & 8) && 0 < fifo.Count;

    bool RawInterrupt => fifo.Count >= Threshold && 0 != (fcs & 1);

    public bool Interrupt => 0 != ((RawInterrupt ? 1u : 0) | force) && 0 != (enable & 1);

    /// <summary>Advances conversions by <paramref name="adcCycles"/> cycles of clk_adc.</summary>
    public void Tick(ulong adcCycles)
    {
        if (!Enabled) return;
        while (0 < adcCycles)
        {
            if (converting)
            {
                ulong step = Math.Min(adcCycles, cyclesLeft);
                cyclesLeft -= step;
                if (0 != cyclesToNextStart) cyclesToNextStart -= Math.Min(step, cyclesToNextStart);
                adcCycles -= step;
                if (0 == cyclesLeft) Complete();
                continue;
            }
            if (0 == (cs & 8)) return;
            ulong wait = Math.Min(adcCycles, cyclesToNextStart);
            cyclesToNextStart -= wait;
            adcCycles -= wait;
            if (0 == cyclesToNextStart) Start();
        }
    }

    void Start()
    {
        converting = true;
        cyclesLeft = ConversionCycles;
        const uint fractions = 256;
        uint period = fractions + (div & 0xFF_FFFF);
        if (fractions * 2 > period)
        {
            cyclesToNextStart = ConversionCycles;
            return;
        }
        // From this conversion's start, which is its tick rounded up to a whole cycle.
        ulong tick = (0 == tickFraction ? 0 : (ulong)tickFraction - fractions) + period;
        while (ConversionCycles * fractions >= tick) tick += period;
        cyclesToNextStart = (tick + fractions - 1) / fractions;
        tickFraction = (uint)(tick % fractions);
    }

    void Complete()
    {
        converting = false;
        int channel = (int)((cs >> 12) & AinselMask);
        double fraction = Math.Clamp(Voltage(channel) / ReferenceVolts, 0, 1);
        result = (uint)Math.Min(4095, Math.Round(fraction * 4096));
        if (0 != (fcs & 1))
        {
            ushort value = (ushort)(0 != (fcs & 2) ? result >> 4 : result);
            if (FifoDepth <= fifo.Count) fifoOverflow = true;
            else fifo.Enqueue(value);
        }
        uint robin = RoundRobin;
        if (0 != robin)
        {
            for (int step = 1; Channels >= step; ++step)
            {
                int next = (channel + step) % Channels;
                if (0 == (robin & (1u << next))) continue;
                cs = (cs & ~(AinselMask << 12)) | ((uint)next << 12);
                break;
            }
        }
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return cs | (Enabled && !converting ? 0x100u : 0);
            case 0x04: return result;
            case 0x08:
                return fcs | (0 == fifo.Count ? 0x100u : 0) | (FifoDepth <= fifo.Count ? 0x200u : 0)
                    | (fifoUnderflow ? 0x400u : 0) | (fifoOverflow ? 0x800u : 0) | ((uint)fifo.Count << 16);
            case 0x0C:
                if (0 != fifo.Count) return fifo.Dequeue();
                fifoUnderflow = true;
                return 0;
            case 0x10: return div;
            case 0x14: return RawInterrupt ? 1u : 0;
            case 0x18: return enable;
            case 0x1C: return force;
            case 0x20: return Interrupt ? 1u : 0;
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                uint mask = 0xB | (AinselMask << 12) | ((rp2350 ? 0x1FFu : 0x1Fu) << 16);
                bool wasFreeRunning = 0 != (cs & 8);
                cs = value & mask;
                if (!Enabled)
                {
                    converting = false;
                    cs &= ~8u;
                    return;
                }
                if (0 != (value & 4) && !converting) Start();
                if (0 != (value & 8) && !wasFreeRunning)
                {
                    tickFraction = 0;
                    if (!converting) Start();
                }
                return;
            case 0x08:
                fcs = value & 0x0F00_000F;
                if (0 != (value & 0x400)) fifoUnderflow = false;
                if (0 != (value & 0x800)) fifoOverflow = false;
                return;
            case 0x10: div = value & 0xFF_FFFF; return;
            case 0x18: enable = value & 1; return;
            case 0x1C: force = value & 1; return;
        }
    }
}
