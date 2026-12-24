// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.3.1 (SIO).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The single-cycle IO block, which each core sees at 0xD0000000 with its own CPUID, divider, and interpolators: the
/// GPIO registers (shared; GPIO_IN reads each input through a 2-cycle synchronizer unless SYSCFG PROC_IN_SYNC_BYPASS
/// bypasses it), the two inter-core FIFOs (8 words each way), the 32 spinlocks, and each core's divider
/// (<see cref="SioDivider"/>), which takes 8 cycles of its core, and two interpolators (<see cref="Interpolator"/>).
/// </summary>
public sealed class Sio(Gpio gpio, IoQspi qspi)
{
    readonly CoreFifo[] fifoTo = [new(8), new(8)];
    readonly bool[] writeOverflow = new bool[2], readUnderflow = new bool[2];
    uint spinlocks;
    uint highOut, highOutputEnable;
    readonly SioDivider?[] dividers = new SioDivider?[2];
    readonly Interpolator[][] interpolators = [[new(0, false), new(1, false)], [new(0, false), new(1, false)]];

    /// <summary>Called when a core writes its outbound FIFO, with the receiving core; the chip signals its event input.
    /// </summary>
    public Action<int>? FifoWritten { get; set; }

    /// <summary>SYSCFG PROC_IN_SYNC_BYPASS: the GPIOs whose input reaches GPIO_IN without the 2-cycle synchronizer.
    /// </summary>
    public Func<uint>? InputSyncBypass { get; set; }

    /// <summary>SIO_IRQ_PROCn: the core's inbound FIFO holds data, or an overflow or underflow is flagged.</summary>
    public bool Interrupt(int core) => 0 < fifoTo[core].Count || writeOverflow[core] || readUnderflow[core];

    /// <summary>Each core's cycle count, for its divider's timing; null makes each division finish at once.</summary>
    public Func<int, ulong>? CoreCycles { get; set; }

    SioDivider Divider(int core) => dividers[core] ??= new SioDivider(() => CoreCycles?.Invoke(core));

    public uint Read(int core, uint offset)
    {
        var divider = Divider(core);
        switch (offset)
        {
            case 0x000: return (uint)core;
            case 0x004: return gpio.SynchronizedInputBits(InputSyncBypass?.Invoke() ?? 0);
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
                    return fifoTo[core].Next;
                }
                return fifoTo[core].Dequeue();
            case 0x05C: return spinlocks;
            case 0x060: return divider.Dividend;
            case 0x064: return divider.Divisor;
            case 0x068: return divider.Dividend;
            case 0x06C: return divider.Divisor;
            case 0x070: return divider.ReadQuotient();
            case 0x074: return divider.Remainder;
            case 0x078: return (divider.Ready ? 1u : 0) | (divider.Dirty ? 2u : 0);
            case >= 0x080 and <= 0x0FC: return interpolators[core][(offset - 0x080) / Interpolator.Size].Read(offset % Interpolator.Size);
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
        var divider = Divider(core);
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
            case 0x060: divider.WriteDividend(value, false); break;
            case 0x064: divider.WriteDivisor(value, false); break;
            case 0x068: divider.WriteDividend(value, true); break;
            case 0x06C: divider.WriteDivisor(value, true); break;
            // Writing QUOTIENT or REMAINDER restores a saved divider state.
            case 0x070: divider.RestoreQuotient(value); break;
            case 0x074: divider.RestoreRemainder(value); break;
            case >= 0x080 and <= 0x0FC:
                interpolators[core][(offset - 0x080) / Interpolator.Size].Write(offset % Interpolator.Size, value);
                break;
            case >= 0x100 and <= 0x17C: spinlocks &= ~(1u << (int)((offset - 0x100) / 4)); break;
        }
    }
}
