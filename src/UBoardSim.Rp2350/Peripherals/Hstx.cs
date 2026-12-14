// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 12.11 (HSTX); pico-sdk src/rp2350/hardware_regs (hstx_ctrl.h, hstx_fifo.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The high-speed serial transmit block: its control registers (HSTX_CTRL at 0x400C0000, <see cref="Control"/>) and
/// its FIFO (HSTX_FIFO at 0x50600000, <see cref="Fifo"/>). The FIFO holds 8 words; a write to a full FIFO is dropped
/// and sets STAT.WOF (write one to clear). While CSR.EN is set the shift register shifts once a cycle of clk_hstx and
/// takes the next FIFO word after N_SHIFTS shifts (32 for 0), so a word leaves every N_SHIFTS cycles while data
/// waits; clearing EN stops it and empties nothing. DREQ_HSTX is asserted while the FIFO is not full. Each word the
/// shift register takes is reported to <see cref="WordShifted"/>. With CSR.EXPAND_EN the command expander's commands
/// are not interpreted: words leave at the same rate as without it. The BITx registers, the generated clock, and
/// coupled mode are kept but drive no pin.
/// </summary>
public sealed class Hstx
{
    public const int FifoDepth = 8;
    readonly Queue<uint> fifo = new();
    readonly RegisterBlock registers = new(RegisterTables.HstxCtrl);
    bool overflow;
    ulong cyclesIntoWord;
    bool holding;

    public Hstx()
    {
        Control = new ControlRegisters(this);
        Fifo = new FifoRegisters(this);
    }

    /// <summary>HSTX_CTRL.</summary>
    public IRpDevice Control { get; }

    /// <summary>HSTX_FIFO.</summary>
    public IRpDevice Fifo { get; }

    /// <summary>Called with each word the shift register takes from the FIFO.</summary>
    public Action<uint>? WordShifted { get; set; }

    bool Enabled => 0 != (registers[0x00] & 1);

    ulong ShiftsPerWord
    {
        get
        {
            uint shifts = (registers[0x00] >> 16) & 0x1F;
            return 0 == shifts ? 32u : shifts;
        }
    }

    /// <summary>DREQ_HSTX.</summary>
    public bool DreqReady => FifoDepth > fifo.Count;

    /// <summary>Whether the shift register has words to send.</summary>
    public bool Busy => Enabled && (holding || 0 < fifo.Count);

    public void Reset()
    {
        registers.Reset();
        fifo.Clear();
        (overflow, cyclesIntoWord, holding) = (false, 0, false);
    }

    /// <summary>Runs <paramref name="cycles"/> cycles of clk_hstx.</summary>
    public void Tick(ulong cycles)
    {
        if (!Enabled) return;
        ulong perWord = ShiftsPerWord;
        while (0 < cycles)
        {
            if (!holding)
            {
                if (0 == fifo.Count) return;
                uint word = fifo.Dequeue();
                WordShifted?.Invoke(word);
                holding = true;
                cyclesIntoWord = 0;
            }
            ulong step = Math.Min(cycles, perWord - cyclesIntoWord);
            cyclesIntoWord += step;
            cycles -= step;
            if (perWord <= cyclesIntoWord) holding = false;
        }
    }

    sealed class ControlRegisters(Hstx hstx) : IRpDevice
    {
        public uint Read(uint offset) => hstx.registers.Read(offset);

        public void Write(uint offset, uint value)
        {
            hstx.registers.Write(offset, value);
            if (0x00 == offset && 0 == (value & 1)) (hstx.holding, hstx.cyclesIntoWord) = (false, 0);
        }
    }

    sealed class FifoRegisters(Hstx hstx) : IRpDevice
    {
        // STAT: LEVEL (bits 0 to 7), FULL (8), EMPTY (9), WOF (10).
        public uint Read(uint offset) => 0x00 == offset
            ? (uint)hstx.fifo.Count | (FifoDepth == hstx.fifo.Count ? 1u << 8 : 0) | (0 == hstx.fifo.Count ? 1u << 9 : 0)
                | (hstx.overflow ? 1u << 10 : 0)
            : 0;

        public void Write(uint offset, uint value)
        {
            if (0x00 == offset)
            {
                if (0 != (value & (1u << 10))) hstx.overflow = false;
                return;
            }
            if (0x04 != offset) return;
            if (FifoDepth == hstx.fifo.Count) hstx.overflow = true;
            else hstx.fifo.Enqueue(value);
        }
    }
}
