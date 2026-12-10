// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.5 (PWM); RP2350 Datasheet, section 12.5 (PWM).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The PWM block: 8 slices on the RP2040, 12 on the RP2350, each with a 16-bit counter, a fractional clock divider
/// from clk_sys, two compare channels (A and B) with their output inversion, free-running and phase-correct counting,
/// and the B pin as a gate or edge input to the divider. CC and TOP are double-buffered: a write takes effect at the
/// next wrap, or at once while the slice is stopped. Each wrap raises the slice's interrupt and pulses its DREQ. The
/// counters advance in the steps the chip runs (64 cycles of clk_sys), so a pin's level is the compare result for the
/// counter at the end of a step, and the B input is sampled once a step.
/// </summary>
public sealed class Pwm : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => false;

    public const uint Function = 4;
    readonly bool rp2350;
    readonly IPinBank pins;
    readonly uint globals;
    readonly uint[] csr, divider, compare, compareBuffer, top, topBuffer, position, fraction;
    readonly bool[] lastB;
    uint raw;
    ulong stateCycle;
    readonly uint[] enable = new uint[2], force = new uint[2];

    public int Slices { get; }

    /// <summary>Receives a pulse of DREQ_PWM_WRAPn at each wrap.</summary>
    public IDreqSink? Dreq { get; set; }

    /// <summary>The DREQ number of slice 0's wrap.</summary>
    public int FirstDreq { get; }

    public Pwm(IPinBank pins, bool rp2350)
    {
        this.pins = pins;
        this.rp2350 = rp2350;
        Slices = rp2350 ? 12 : 8;
        globals = rp2350 ? 0xF0u : 0xA0u;
        FirstDreq = rp2350 ? 32 : 24;
        csr = new uint[Slices];
        divider = Enumerable.Repeat(0x10u, Slices).ToArray();
        compare = new uint[Slices];
        compareBuffer = new uint[Slices];
        top = Enumerable.Repeat(0xFFFFu, Slices).ToArray();
        topBuffer = Enumerable.Repeat(0xFFFFu, Slices).ToArray();
        position = new uint[Slices];
        fraction = new uint[Slices];
        lastB = new bool[Slices];
    }

    /// <summary>The slice that drives GPIO <paramref name="pin"/>.</summary>
    public static int SliceOf(int pin) => 32 > pin ? (pin >> 1) & 7 : 8 + ((pin >> 1) & 3);

    /// <summary>The B pin a slice takes as its input: GPIO 2n + 1 for slices 0 to 7, GPIO 33 + 2(n - 8) for 8 to 11.
    /// The other pin of the same channel (16 GPIOs higher) is not read.</summary>
    static int InputPin(int slice) => 8 > slice ? 2 * slice + 1 : 33 + 2 * (slice - 8);

    bool Running(int slice) => 0 != (csr[slice] & 1);
    bool PhaseCorrect(int slice) => 0 != (csr[slice] & 2);
    uint Mode(int slice) => (csr[slice] >> 4) & 3;

    /// <summary>The counter value.</summary>
    public uint Counter(int slice)
    {
        uint value = position[slice];
        if (PhaseCorrect(slice) && value > top[slice]) value = 2 * top[slice] + 1 - value;
        return value;
    }

    /// <summary>The counter value <paramref name="cycles"/> cycles of clk_sys after the last step, for a slice that
    /// counts freely (a gated slice, or one that will wrap and take new buffered values, keeps its last value).</summary>
    uint CounterAfter(int slice, ulong cycles)
    {
        if (0 == cycles || !Running(slice) || 0 != Mode(slice)) return Counter(slice);
        ulong counts = (fraction[slice] + 16 * cycles) / Divisor(slice);
        ulong period = Period(slice);
        if (position[slice] + counts >= period && (compare[slice] != compareBuffer[slice] || top[slice] != topBuffer[slice]))
            return Counter(slice);
        uint value = (uint)((position[slice] + counts) % period);
        if (PhaseCorrect(slice) && value > top[slice]) value = 2 * top[slice] + 1 - value;
        return value;
    }

    /// <summary>The level of channel A (0) or B (1) of a slice, at the cycle the pins are at
    /// (<see cref="IPinBank.CycleCount"/>), which can be within the step the slices have not yet advanced through.
    /// </summary>
    public bool Channel(int slice, int channel)
    {
        uint level = 0 == channel ? compare[slice] & 0xFFFF : compare[slice] >> 16;
        ulong ahead = pins.CycleCount > stateCycle ? pins.CycleCount - stateCycle : 0;
        bool high = CounterAfter(slice, ahead) < level;
        return high ^ (0 != (csr[slice] & (0 == channel ? 4u : 8u)));
    }

    /// <summary>The output of a pin with the PWM function: channel A always drives; channel B drives only while the
    /// slice counts freely (its other modes take B as an input).</summary>
    public (bool Output, bool Enable)? Output(int pin)
    {
        int slice = SliceOf(pin), channel = pin & 1;
        if (Slices <= slice) return null;
        if (1 == channel && 0 != Mode(slice)) return (false, false);
        return (Channel(slice, channel), true);
    }

    /// <summary>The share of each period that channel A (0) or B (1) is high, for showing a dimmed LED.</summary>
    public double DutyCycle(int slice, int channel)
    {
        uint level = Math.Min(0 == channel ? compare[slice] & 0xFFFF : compare[slice] >> 16, top[slice] + 1);
        double duty = level / (double)(top[slice] + 1);
        return 0 != (csr[slice] & (0 == channel ? 4u : 8u)) ? 1 - duty : duty;
    }

    /// <summary>Whether a running slice takes its B pin as an input, which is sampled once per call to
    /// <see cref="Tick"/>, so the caller should call it often.</summary>
    public bool SamplesInput
    {
        get
        {
            for (int slice = 0; Slices > slice; ++slice)
                if (Running(slice) && 0 != Mode(slice)) return true;
            return false;
        }
    }

    /// <summary>Whether a running slice can raise an interrupt.</summary>
    public bool Busy
    {
        get
        {
            uint running = 0;
            for (int slice = 0; Slices > slice; ++slice)
                if (Running(slice)) running |= 1u << slice;
            return 0 != (running & (enable[0] | enable[1]));
        }
    }

    public bool Interrupt(int line) => 0 != ((raw | force[line]) & enable[line]);

    /// <summary>Advances the running slices by <paramref name="systemCycles"/> cycles of clk_sys, from cycle
    /// <paramref name="firstCycle"/> (counted since power-on).</summary>
    public void Tick(ulong systemCycles, ulong firstCycle = 0)
    {
        stateCycle = firstCycle + systemCycles;
        bool changed = false;
        for (int slice = 0; Slices > slice; ++slice)
        {
            if (!Running(slice)) continue;
            uint mode = Mode(slice);
            ulong sixteenths;
            if (0 == mode) sixteenths = 16 * systemCycles;
            else
            {
                int pin = InputPin(slice);
                bool b = pins.Count > pin && pins.Input(pin);
                if (1 == mode) sixteenths = b ? 16 * systemCycles : 0;
                else sixteenths = (2 == mode ? b && !lastB[slice] : !b && lastB[slice]) ? 16u : 0u;
                lastB[slice] = b;
            }
            uint divisor = Divisor(slice);
            ulong total = fraction[slice] + sixteenths;
            ulong counts = total / divisor;
            fraction[slice] = (uint)(total % divisor);
            if (0 == counts) continue;
            Count(slice, counts);
            changed = true;
        }
        if (changed) pins.Update();
    }

    uint Divisor(int slice)
    {
        uint value = divider[slice];
        uint whole = (value >> 4) & 0xFF;
        if (0 == whole) whole = 256;
        return Math.Max(16u, whole * 16 + (value & 0xF));
    }

    /// <summary>The counter's period in counts: TOP + 1, or 2 (TOP + 1) when phase-correct, where the counter counts
    /// 0 to TOP and back down to 0, holding TOP and 0 for two counts each.</summary>
    uint Period(int slice) => PhaseCorrect(slice) ? 2 * (top[slice] + 1) : top[slice] + 1;

    void Count(int slice, ulong counts)
    {
        ulong period = Period(slice);
        ulong toWrap = period - position[slice] % period;
        if (counts < toWrap)
        {
            position[slice] = (uint)((position[slice] + counts) % period);
            return;
        }
        counts -= toWrap;
        Wrap(slice, 1);
        period = Period(slice);
        ulong wraps = counts / period;
        if (0 != wraps) Wrap(slice, wraps);
        position[slice] = (uint)(counts % period);
    }

    void Wrap(int slice, ulong times)
    {
        compare[slice] = compareBuffer[slice];
        top[slice] = topBuffer[slice];
        raw |= 1u << slice;
        for (ulong i = 0; Math.Min(times, 64UL) > i; ++i) Dreq?.Pulse(FirstDreq + slice);
    }

    public uint Read(uint offset)
    {
        if (globals > offset)
        {
            int slice = (int)(offset / 0x14);
            if (Slices <= slice) return 0;
            return (offset % 0x14) switch
            {
                0x00 => csr[slice],
                0x04 => divider[slice],
                0x08 => Counter(slice),
                0x0C => compareBuffer[slice],
                _ => topBuffer[slice],
            };
        }
        uint all = (1u << Slices) - 1;
        uint running = 0;
        for (int slice = 0; Slices > slice; ++slice)
            if (Running(slice)) running |= 1u << slice;
        switch (offset - globals)
        {
            case 0x00: return running;
            case 0x04: return raw;
        }
        if (!rp2350)
            return (offset - globals) switch { 0x08 => enable[0], 0x0C => force[0], 0x10 => (raw | force[0]) & enable[0] & all, _ => 0 };
        return (offset - globals) switch
        {
            0x08 => enable[0], 0x0C => force[0], 0x10 => (raw | force[0]) & enable[0] & all,
            0x14 => enable[1], 0x18 => force[1], 0x1C => (raw | force[1]) & enable[1] & all,
            _ => 0,
        };
    }

    public void Write(uint offset, uint value)
    {
        if (globals > offset)
        {
            int slice = (int)(offset / 0x14);
            if (Slices <= slice) return;
            switch (offset % 0x14)
            {
                case 0x00: WriteControl(slice, value); break;
                case 0x04: divider[slice] = value & 0xFFF; break;
                case 0x08:
                    position[slice] = value & 0xFFFF;
                    fraction[slice] = 0;
                    break;
                case 0x0C:
                    compareBuffer[slice] = value;
                    if (!Running(slice)) compare[slice] = value;
                    break;
                default:
                    topBuffer[slice] = value & 0xFFFF;
                    if (!Running(slice)) top[slice] = value & 0xFFFF;
                    break;
            }
            pins.Update();
            return;
        }
        uint all = (1u << Slices) - 1;
        switch (offset - globals)
        {
            case 0x00:
                for (int slice = 0; Slices > slice; ++slice)
                    WriteControl(slice, (csr[slice] & ~1u) | ((value >> slice) & 1));
                pins.Update();
                return;
            case 0x04: raw &= ~value; return;
            case 0x08: enable[0] = value & all; return;
            case 0x0C: force[0] = value & all; return;
            case 0x14 when rp2350: enable[1] = value & all; return;
            case 0x18 when rp2350: force[1] = value & all; return;
        }
    }

    void WriteControl(int slice, uint value)
    {
        if (!Running(slice) && 0 != (value & 1))
        {
            compare[slice] = compareBuffer[slice];
            top[slice] = topBuffer[slice];
        }
        // PH_ADV (bit 7) advances the counter by one count; PH_RET (bit 6) holds it back by one. Both clear
        // themselves.
        if (0 != (value & 0x80)) Count(slice, 1);
        if (0 != (value & 0x40)) position[slice] = (position[slice] + Period(slice) - 1) % Period(slice);
        bool phaseChanged = 0 != ((csr[slice] ^ value) & 2);
        csr[slice] = value & 0x3F;
        if (phaseChanged) position[slice] %= Period(slice);
    }
}
