// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// Reads 8N1 serial characters from a pin's level changes, as a terminal on that pin would: a falling edge on an idle
/// line starts a character, each data bit is sampled in the middle of its bit time, and a character whose stop bit is
/// low is dropped (a framing error). Times are clk_sys cycles, as <see cref="IPinBank.CycleCount"/> gives them.
/// </summary>
public sealed class UartPinDecoder(int baud)
{
    bool level = true, receiving;
    ulong lastCycle, startCycle;
    int value;

    /// <summary>Called with each character read.</summary>
    public Action<byte>? Received { get; set; }

    /// <summary>The baud rate.</summary>
    public int Baud { get; set; } = baud;

    /// <summary>Takes the pin's level from cycle <paramref name="cycle"/> on, at clk_sys
    /// <paramref name="systemHz"/>.</summary>
    public void Level(bool newLevel, ulong cycle, ulong systemHz)
    {
        Advance(cycle, systemHz);
        if (!receiving && level && !newLevel)
        {
            receiving = true;
            startCycle = cycle;
            value = 0;
        }
        level = newLevel;
    }

    /// <summary>Samples the bits whose middle falls before <paramref name="cycle"/>, with the level the pin had since
    /// the last change.</summary>
    public void Advance(ulong cycle, ulong systemHz)
    {
        if (cycle < lastCycle) cycle = lastCycle;
        if (receiving && 0 != systemHz && 0 < Baud)
        {
            double bitCycles = (double)systemHz / Baud;
            for (int bit = 0; 9 >= bit; ++bit)
            {
                ulong sample = startCycle + (ulong)((bit + 0.5) * bitCycles);
                if (sample <= lastCycle) continue;
                if (sample > cycle) break;
                if (0 == bit && level)
                {
                    // A start bit that did not last: noise.
                    receiving = false;
                    break;
                }
                if (1 <= bit && 8 >= bit && level) value |= 1 << (bit - 1);
                if (9 == bit)
                {
                    receiving = false;
                    if (level) Received?.Invoke((byte)value);
                }
            }
        }
        lastCycle = cycle;
    }
}
