// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.3.1 (SIO).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The single-cycle IO block, which each core sees at 0xD0000000 with its own CPUID, divider, and interpolators: the
/// GPIO registers (shared), the two inter-core FIFOs (8 words each way), the 32 spinlocks, and each core's
/// divider, whose results are ready at once (the hardware takes 8 cycles; DIV_CSR READY always reads 1). The
/// interpolators' registers are memory: their lanes do not compute.
/// </summary>
public sealed class Sio(Gpio gpio, IoQspi qspi)
{
    readonly Queue<uint>[] fifoTo = [new(), new()];
    readonly bool[] writeOverflow = new bool[2], readUnderflow = new bool[2];
    uint spinlocks;
    uint highOut, highOutputEnable;
    readonly Divider[] dividers = [new(), new()];
    readonly RegisterMemory[] interpolators = [new(), new()];

    /// <summary>Called when a core writes its outbound FIFO, with the receiving core; the chip signals its event input.
    /// </summary>
    public Action<int>? FifoWritten { get; set; }

    /// <summary>SIO_IRQ_PROCn: the core's inbound FIFO holds data, or an overflow or underflow is flagged.</summary>
    public bool Interrupt(int core) => 0 < fifoTo[core].Count || writeOverflow[core] || readUnderflow[core];

    sealed class Divider
    {
        public uint Dividend, Divisor, Quotient, Remainder;
        public bool Dirty;

        public void Run(bool signed)
        {
            Dirty = true;
            if (0 == Divisor)
            {
                Quotient = signed ? (0 > (int)Dividend ? 1u : 0xFFFF_FFFF) : 0xFFFF_FFFF;
                Remainder = Dividend;
                return;
            }
            if (signed)
            {
                int dividend = (int)Dividend, divisor = (int)Divisor;
                if (int.MinValue == dividend && -1 == divisor)
                {
                    Quotient = 0x8000_0000;
                    Remainder = 0;
                    return;
                }
                Quotient = (uint)(dividend / divisor);
                Remainder = (uint)(dividend % divisor);
            }
            else
            {
                Quotient = Dividend / Divisor;
                Remainder = Dividend % Divisor;
            }
        }
    }


    public uint Read(int core, uint offset)
    {
        var divider = dividers[core];
        switch (offset)
        {
            case 0x000: return (uint)core;
            case 0x004: return gpio.InputBits;
            case 0x008: return qspi.InputBits;
            case 0x010: return gpio.SioOut;
            case 0x020: return gpio.SioOutputEnable;
            case 0x030: return highOut;
            case 0x040: return highOutputEnable;
            case 0x050:
            {
                int other = 1 - core;
                return (0 < fifoTo[core].Count ? 1u : 0) | (8 > fifoTo[other].Count ? 2u : 0)
                    | (writeOverflow[core] ? 4u : 0) | (readUnderflow[core] ? 8u : 0);
            }
            case 0x058:
                if (0 == fifoTo[core].Count)
                {
                    readUnderflow[core] = true;
                    return 0;
                }
                return fifoTo[core].Dequeue();
            case 0x05C: return spinlocks;
            case 0x060: return divider.Dividend;
            case 0x064: return divider.Divisor;
            case 0x068: return divider.Dividend;
            case 0x06C: return divider.Divisor;
            case 0x070:
                divider.Dirty = false;
                return divider.Quotient;
            case 0x074: return divider.Remainder;
            case 0x078: return 1 | (divider.Dirty ? 2u : 0);
            case >= 0x080 and <= 0x0FC: return interpolators[core].Read(offset);
            case >= 0x100 and <= 0x17C:
            {
                uint bit = 1u << (int)((offset - 0x100) / 4);
                if (0 != (spinlocks & bit)) return 0;
                spinlocks |= bit;
                return bit;
            }
            default: return 0;
        }
    }

    public void Write(int core, uint offset, uint value)
    {
        var divider = dividers[core];
        bool gpioChanged = true;
        switch (offset)
        {
            case 0x010: gpio.SioOut = value & 0x3FFF_FFFF; break;
            case 0x014: gpio.SioOut |= value & 0x3FFF_FFFF; break;
            case 0x018: gpio.SioOut &= ~value; break;
            case 0x01C: gpio.SioOut ^= value & 0x3FFF_FFFF; break;
            case 0x020: gpio.SioOutputEnable = value & 0x3FFF_FFFF; break;
            case 0x024: gpio.SioOutputEnable |= value & 0x3FFF_FFFF; break;
            case 0x028: gpio.SioOutputEnable &= ~value; break;
            case 0x02C: gpio.SioOutputEnable ^= value & 0x3FFF_FFFF; break;
            default: gpioChanged = false; break;
        }
        if (gpioChanged)
        {
            gpio.Update();
            return;
        }
        switch (offset)
        {
            case 0x030: highOut = value & 0x3F; break;
            case 0x034: highOut |= value & 0x3F; break;
            case 0x038: highOut &= ~value; break;
            case 0x03C: highOut ^= value & 0x3F; break;
            case 0x040: highOutputEnable = value & 0x3F; break;
            case 0x044: highOutputEnable |= value & 0x3F; break;
            case 0x048: highOutputEnable &= ~value; break;
            case 0x04C: highOutputEnable ^= value & 0x3F; break;
            case 0x050:
                writeOverflow[core] = false;
                readUnderflow[core] = false;
                break;
            case 0x054:
            {
                int other = 1 - core;
                if (8 <= fifoTo[other].Count) writeOverflow[core] = true;
                else fifoTo[other].Enqueue(value);
                FifoWritten?.Invoke(other);
                break;
            }
            case 0x060: divider.Dividend = value; divider.Run(false); break;
            case 0x064: divider.Divisor = value; divider.Run(false); break;
            case 0x068: divider.Dividend = value; divider.Run(true); break;
            case 0x06C: divider.Divisor = value; divider.Run(true); break;
            // Writing QUOTIENT or REMAINDER restores a saved divider state.
            case 0x070: divider.Quotient = value; divider.Dirty = true; break;
            case 0x074: divider.Remainder = value; divider.Dirty = true; break;
            case >= 0x080 and <= 0x0FC: interpolators[core].Write(offset, value); break;
            case >= 0x100 and <= 0x17C: spinlocks &= ~(1u << (int)((offset - 0x100) / 4)); break;
        }
    }
}
