// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 12.11.3 (HSTX's bit crossbar) and 12.11.6 (PIO-to-HSTX coupled mode).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>HSTX in time: its clock's cycles within those of clk_sys, its outputs on GPIO 12 to 19 each half cycle, and the
/// PIO outputs that coupled mode takes.</summary>
public sealed class HstxPins(Hstx hstx, Gpio gpio, Clocks clocks, PeripheralSet peripherals) : IChipBlock
{
    const ulong PinMask = ((1UL << Hstx.Pins) - 1) << Hstx.FirstPin;

    /// <summary>How many cycles the blocks run at a time while a DMA channel may feed the FIFO, which can lose a word a
    /// cycle of clk_hstx.</summary>
    const ulong FifoTurnCycles = 4;
    ulong remainder;
    uint shown;

    /// <summary>Whether RESETS holds HSTX in reset.</summary>
    public required Func<bool> InReset { get; init; }

    public bool Active => hstx.Busy;

    int? CoupledPio => hstx.CoupledPio is int block && peripherals.Pio.Length > block && peripherals.Pio[block].Active ? block : null;

    /// <summary>Whether any pin has HSTX's function.</summary>
    bool Connected
    {
        get
        {
            for (int pin = Hstx.FirstPin; Hstx.FirstPin + Hstx.Pins > pin; ++pin)
                if (Hstx.Function == gpio.Function(pin)) return true;
            return false;
        }
    }

    public ulong TurnCycles(bool pioRunning, bool dmaPaced)
    {
        if (null != CoupledPio || (pioRunning && hstx.Moving && Connected)) return 1;
        return dmaPaced && hstx.Busy ? FifoTurnCycles : ulong.MaxValue;
    }

    /// <summary>The output of a pin with HSTX's function.</summary>
    public (bool Output, bool Enable)? Output(int pin)
    {
        int index = pin - Hstx.FirstPin;
        return 0 <= index && Hstx.Pins > index ? (0 != (shown >> index & 1), true) : (false, false);
    }

    void Show(uint outputs, ulong cycle)
    {
        if (outputs == shown) return;
        shown = outputs;
        gpio.CycleCount = cycle;
        gpio.Update(PinMask);
    }

    public void Tick(ulong cycles, ulong firstCycle)
    {
        ulong systemHz = clocks.SystemHz, hstxHz = clocks.HstxHz;
        if (0 == systemHz || InReset()) return;
        if (CoupledPio is int block)
        {
            const uint gpioBaseOffset = 0x168;
            var pio = peripherals.Pio[block];
            int firstOutput = Hstx.FirstPin + (int)pio.Read(gpioBaseOffset);
            uint pioPins = 0;
            for (int pin = 0; Hstx.Pins > pin; ++pin)
                if (pio.Output(firstOutput + pin) is (true, _)) pioPins |= 1u << pin;
            hstx.Couple(pioPins);
            // The PIO block's own change of this cycle is seen from the next one on.
            Show(hstx.Outputs.First, firstCycle + 1);
        }
        else if (!hstx.Moving) Show(hstx.Outputs.First, firstCycle);
        if (0 == hstxHz) return;
        UInt128 total = (UInt128)cycles * hstxHz + remainder;
        ulong hstxCycles = (ulong)(total / systemHz);
        ulong start = remainder;
        remainder = (ulong)(total % systemHz);
        if (!Connected)
        {
            hstx.Tick(hstxCycles);
            return;
        }
        double period = (double)systemHz / hstxHz, offset = -(double)start / hstxHz;
        for (ulong cycle = 0; hstxCycles > cycle && hstx.Moving; ++cycle)
        {
            hstx.Tick(1);
            double begins = offset + (cycle + 1) * period;
            Show(hstx.Outputs.First, firstCycle + (ulong)Math.Max(0, begins));
            Show(hstx.Outputs.Second, firstCycle + (ulong)Math.Max(0, begins + period / 2));
        }
    }
}
