// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/i2s_reg.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's I2S0 transmitter in FIFO mode (0x3FF4F000), as FluidNC's I2S stepping engine drives it: the
/// CPU writes 32-bit words to I2S_FIFO_WR_REG, and the transmitter sends one word every 32 BCK periods. BCK is the
/// 160 MHz PLL_D2 clock divided by I2S_CLKM_DIV_NUM + DIV_B / DIV_A and then by I2S_TX_BCK_DIV_NUM. With the FIFO
/// empty the transmitter repeats its last word, unless I2S_TX_STOP_EN is set. I2S_TX_PUT_DATA_INT (bit 1) holds
/// while the FIFO has I2S_TX_DATA_NUM words or fewer, so an interrupt handler that refills it and clears the bit
/// sees it again only after the FIFO drains.
/// </summary>
public sealed class ClassicI2s : IEspDevice
{
    public const int FifoLength = 64;
    const uint PutDataBit = 1u << 1, EmptyBit = 1u << 5;

    readonly RegRam ram = new();
    readonly Queue<uint> fifo = new();
    ulong scaledTicks;

    /// <summary>The word the transmitter sends now.</summary>
    public uint Word { get; private set; }

    /// <summary>The number of words sent since reset.</summary>
    public ulong WordsSent { get; private set; }

    /// <summary>Called when the word the transmitter sends changes.</summary>
    public Action<uint>? WordChanged;

    public ClockDomain? Clock => ClockDomain.Apb;

    bool Started => 0 != (ram.Read(0x08) & (1u << 4));
    bool StopWhenEmpty => 0 != (ram.Read(0xA0) & (1u << 8));
    uint Threshold => (ram.Read(0x20) >> 6) & 0x3F;

    /// <summary>The words waiting in the FIFO.</summary>
    public int Count => fifo.Count;

    /// <summary>The time one word takes, in units of 1 / (2 * DIV_A) APB ticks (an 80 MHz APB clock, half the 160
    /// MHz I2S clock), and that unit's size.</summary>
    (ulong Period, ulong Scale) WordTime()
    {
        uint clkm = ram.Read(0xAC);
        ulong n = clkm & 0xFF, b = (clkm >> 8) & 0x3F, a = (clkm >> 14) & 0x3F;
        if (0 == a) (a, b) = (1, 0);
        if (2 > n) n = 2;
        ulong bck = ram.Read(0xB0) & 0x3F;
        if (2 > bck) bck = 2;
        return (32 * bck * (n * a + b), 2 * a);
    }

    uint Raw()
    {
        uint raw = ram.Read(0x0C) & ~(PutDataBit | EmptyBit);
        if (Started && Threshold >= fifo.Count) raw |= PutDataBit;
        if (0 == fifo.Count) raw |= EmptyBit;
        return raw;
    }

    public ulong InterruptSources => 0 != (Raw() & ram.Read(0x14)) ? 1ul : 0;

    public uint Read(uint offset) => offset switch
    {
        0x0C => Raw(),
        0x10 => Raw() & ram.Read(0x14),
        _ => ram.Read(offset),
    };

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                if (FifoLength > fifo.Count) fifo.Enqueue(value);
                return WriteEffect.None;
            case 0x08:
                // TX_RESET (bit 0) and TX_FIFO_RESET (bit 2) empty the FIFO.
                if (0 != (value & 0b101))
                {
                    fifo.Clear();
                    scaledTicks = 0;
                }
                break;
            case 0x18:
                ram.Set(0x0C, ram.Read(0x0C) & ~value);
                return WriteEffect.None;
        }
        ram.Set(offset, value);
        return WriteEffect.None;
    }

    public void Tick(ulong ticks)
    {
        if (!Started) return;
        var (period, scale) = WordTime();
        scaledTicks += ticks * scale;
        while (period <= scaledTicks)
        {
            scaledTicks -= period;
            if (0 == fifo.Count)
            {
                // With the FIFO empty the last word repeats for the rest of the time.
                ulong repeats = 1 + scaledTicks / period;
                scaledTicks %= period;
                if (!StopWhenEmpty) WordsSent += repeats;
                return;
            }
            uint next = fifo.Dequeue();
            ++WordsSent;
            if (next == Word) continue;
            Word = next;
            WordChanged?.Invoke(next);
        }
    }

    public ulong? NextDeadline
    {
        get
        {
            if (!Started || 0 == (ram.Read(0x14) & PutDataBit)) return null;
            if (Threshold >= fifo.Count) return 0;
            var (period, scale) = WordTime();
            ulong scaled = (ulong)(fifo.Count - (int)Threshold) * period - scaledTicks;
            return (scaled + scale - 1) / scale;
        }
    }
}
