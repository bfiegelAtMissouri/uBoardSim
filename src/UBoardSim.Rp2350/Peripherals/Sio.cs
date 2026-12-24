// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 3.1 (SIO); pico-sdk src/rp2350/hardware_regs (sio.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The single-cycle IO block, which each core sees at 0xD0000000 with its own CPUID and interpolators: the GPIO
/// registers (shared; GPIO_HI covers GPIO 32 to 47 and, for input, the QSPI and USB pins), the two inter-core FIFOs
/// (4 words each way), the 32 spinlocks, the doorbells, and the RISC-V platform timer (MTIME, counting the TICKS
/// block's RISC-V ticks while MTIME_CTRL.EN is set, with a comparator for each core), and the RISC-V cores' software
/// interrupts. The FIFOs, spinlocks, and doorbells exist once for each security state; the Non-secure state sees only the
/// GPIOs that ACCESSCTRL gives it, no timer, and the interpolators and the TMDS encoder only as PERI_NONSEC assigns them. Each core has two <see cref="Interpolator"/>s and a
/// <see cref="TmdsEncoder"/>. The RP2040's hardware divider is gone. The spinlocks' registers are decoded at +0x80 too for
/// writes, so a write to a register from 0x180 to 0x1FC also releases a spinlock (erratum RP2350-E2, seen on a Pico 2 W).
/// </summary>
public sealed class Sio(Gpio gpio, QspiBank qspi)
{
    const int FifoDepth = 4;

    /// <summary>What each security state has its own copy of.</summary>
    sealed class Bank
    {
        public readonly CoreFifo[] FifoTo = [new(FifoDepth), new(FifoDepth)];
        public readonly bool[] WriteOverflow = new bool[2], ReadUnderflow = new bool[2];
        public readonly uint[] Doorbells = new uint[2];
        public uint Spinlocks;
    }

    Bank secure = new(), nonSecureBank = new();

    Bank Of(bool nonSecure) => nonSecure ? nonSecureBank : secure;

    // PERI_NONSEC of each core: the interpolators and the TMDS encoder that belong to the Non-secure bank.
    const uint NonSecureInterpolator0 = 1, NonSecureEncoder = 1 << 5, PeripheralsNonSecureMask = 0x23;
    readonly uint[] peripheralsNonSecure = new uint[2];

    uint mtimeControl = 0xD, softwareInterrupts;
    ulong mtime;
    readonly ulong[] mtimeCompare = [ulong.MaxValue, ulong.MaxValue];
    Interpolator[][] interpolators = NewInterpolators();
    TmdsEncoder[] encoders = [new(), new()];

    static Interpolator[][] NewInterpolators() => [[new(0, true), new(1, true)], [new(0, true), new(1, true)]];

    public void Reset()
    {
        secure = new Bank();
        nonSecureBank = new Bank();
        Array.Clear(peripheralsNonSecure);
        softwareInterrupts = 0;
        mtimeControl = 0xD;
        mtime = 0;
        Array.Fill(mtimeCompare, ulong.MaxValue);
        interpolators = NewInterpolators();
        encoders = [new(), new()];
    }

    /// <summary>Called when a core writes its outbound FIFO, with the receiving core; the chip signals its event input.
    /// </summary>
    public Action<int>? FifoWritten { get; set; }

    /// <summary>SIO_IRQ_FIFO (or SIO_IRQ_FIFO_NS) for a core: its inbound FIFO holds data, or an overflow or underflow is
    /// flagged.</summary>
    public bool FifoInterrupt(int core, bool nonSecure = false)
    {
        var bank = Of(nonSecure);
        return 0 < bank.FifoTo[core].Count || bank.WriteOverflow[core] || bank.ReadUnderflow[core];
    }

    /// <summary>SIO_IRQ_BELL (or SIO_IRQ_BELL_NS) for a core: a doorbell is set.</summary>
    public bool DoorbellInterrupt(int core, bool nonSecure = false) => 0 != Of(nonSecure).Doorbells[core];

    /// <summary>Whether an access ends in a bus error: to an interpolator or the TMDS encoder of the other bank.</summary>
    public bool Refuses(int core, uint offset, bool nonSecure)
    {
        const uint interpolators = 0x080, interpolatorsEnd = 0x100, encoder = 0x1C0;
        uint bit = offset is >= interpolators and < interpolatorsEnd ? NonSecureInterpolator0 << (int)((offset - interpolators) / Interpolator.Size)
            : encoder <= offset ? NonSecureEncoder : 0;
        return 0 != bit && nonSecure != (0 != (peripheralsNonSecure[core] & bit));
    }

    /// <summary>The bits of a pair of GPIO registers that an access reaches: GPIO 0 to 47, the USB pins, and the QSPI pins.
    /// </summary>
    ulong Reached(bool nonSecure) => nonSecure ? NonSecureGpios?.Invoke() ?? 0 : ulong.MaxValue;

    /// <summary>The GPIOs of the Non-secure state, as ACCESSCTRL's GPIO_NSMASK1 and GPIO_NSMASK0 give them.</summary>
    public Func<ulong>? NonSecureGpios { get; set; }

    /// <summary>The registers from RISCV_SOFTIRQ to MTIMECMPH, and PERI_NONSEC, which only the Secure bank has.</summary>
    static bool SecureOnly(uint offset) => offset is >= 0x190 and < 0x1C0;

    /// <summary>SIO_IRQ_MTIMECMP and, for a RISC-V core, mip.MTIP: MTIME has reached the core's MTIMECMP.</summary>
    public bool TimerInterrupt(int core) => mtime >= mtimeCompare[core];

    /// <summary>mip.MSIP for a RISC-V core: its bit in RISCV_SOFTIRQ is set.</summary>
    public bool SoftwareInterrupt(int core) => 0 != (softwareInterrupts & (1u << core));

    /// <summary>The ticks (or cycles, at full speed) until MTIME reaches the MTIMECMP of <paramref name="core"/>; null while
    /// it is past it or stands still.</summary>
    public ulong? TicksToTimerInterrupt(int core) =>
        0 != (mtimeControl & 1) && mtime < mtimeCompare[core] ? mtimeCompare[core] - mtime : null;

    /// <summary>Counts <paramref name="ticks"/> RISC-V platform timer ticks (or clk_sys cycles at full speed).
    /// </summary>
    public void CountTimer(ulong ticks)
    {
        if (0 != (mtimeControl & 1)) mtime += ticks;
    }

    /// <summary>Whether MTIME pauses while the cores are halted by a debugger (MTIME_CTRL.DBGPAUSE_CORE0 or
    /// DBGPAUSE_CORE1, both set at reset; the cores halt together).</summary>
    public bool TimerPausesForDebug => 0 != (mtimeControl & 0xC);

    /// <summary>Whether MTIME counts clk_sys rather than ticks (MTIME_CTRL.FULLSPEED).</summary>
    public bool TimerFullSpeed => 0 != (mtimeControl & 2);

    void ChangeGpio(Action change)
    {
        change();
        gpio.Update();
        qspi.Update();
    }

    public uint Read(int core, uint offset, bool nonSecure = false)
    {
        if (nonSecure && SecureOnly(offset)) return 0;
        var bank = Of(nonSecure);
        ulong reached = Reached(nonSecure);
        switch (offset)
        {
            case 0x000: return (uint)core;
            case 0x004: return (uint)(gpio.SynchronizedInputBits & reached);
            case 0x008: return ((uint)(gpio.SynchronizedInputBits >> 32) | qspi.InputBits) & (uint)(reached >> 32);
            case 0x010: return (uint)(gpio.SioOut & reached);
            case 0x014: return (uint)((gpio.SioOut & reached) >> 32);
            case 0x030: return (uint)(gpio.SioOutputEnable & reached);
            case 0x034: return (uint)((gpio.SioOutputEnable & reached) >> 32);
            case 0x050:
            {
                int other = 1 - core;
                return (0 < bank.FifoTo[core].Count ? 1u : 0) | (FifoDepth > bank.FifoTo[other].Count ? 2u : 0)
                    | (bank.WriteOverflow[core] ? 4u : 0) | (bank.ReadUnderflow[core] ? 8u : 0);
            }
            case 0x058:
                if (0 == bank.FifoTo[core].Count)
                {
                    bank.ReadUnderflow[core] = true;
                    return bank.FifoTo[core].Next;
                }
                return bank.FifoTo[core].Dequeue();
            case 0x05C: return bank.Spinlocks;
            case >= 0x080 and <= 0x0FC: return interpolators[core][(offset - 0x080) / Interpolator.Size].Read(offset % Interpolator.Size);
            case >= 0x100 and <= 0x17C:
            {
                uint bit = 1u << (int)((offset - 0x100) / 4);
                if (0 != (bank.Spinlocks & bit)) return 0;
                bank.Spinlocks |= bit;
                return bit;
            }
            case 0x180 or 0x184: return bank.Doorbells[1 - core];
            case 0x188 or 0x18C: return bank.Doorbells[core];
            case 0x190: return peripheralsNonSecure[core];
            // The set bits and the clear bits both read the flags.
            case 0x1A0: return softwareInterrupts << 8 | softwareInterrupts;
            case 0x1A4: return mtimeControl;
            case 0x1B0: return (uint)mtime;
            case 0x1B4: return (uint)(mtime >> 32);
            case 0x1B8: return (uint)mtimeCompare[core];
            case 0x1BC: return (uint)(mtimeCompare[core] >> 32);
            case >= 0x1C0 and <= 0x1E4: return encoders[core].Read(offset - 0x1C0);
            default: return 0;
        }
    }

    public void Write(int core, uint offset, uint value, bool nonSecure = false)
    {
        var bank = Of(nonSecure);
        const ulong Low = 0xFFFF_FFFF;
        ulong reached = Reached(nonSecure), lowPins = 0xFFFF_FFFF & reached, highPins = Gpio.SioPins & ~0xFFFF_FFFFUL & reached;
        ulong low = value & lowPins, high = (ulong)value << 32 & highPins;
        if (0x180 <= offset && 0x1FC >= offset) bank.Spinlocks &= ~(1u << (int)((offset - 0x180) / 4));
        if (nonSecure && SecureOnly(offset)) return;
        switch (offset)
        {
            case 0x010: ChangeGpio(() => gpio.SioOut = (gpio.SioOut & ~lowPins) | low); break;
            case 0x014: ChangeGpio(() => gpio.SioOut = (gpio.SioOut & ~highPins) | high); break;
            case 0x018: ChangeGpio(() => gpio.SioOut |= low); break;
            case 0x01C: ChangeGpio(() => gpio.SioOut |= high); break;
            case 0x020: ChangeGpio(() => gpio.SioOut &= ~low); break;
            case 0x024: ChangeGpio(() => gpio.SioOut &= ~high); break;
            case 0x028: ChangeGpio(() => gpio.SioOut ^= low); break;
            case 0x02C: ChangeGpio(() => gpio.SioOut ^= high); break;
            case 0x030: ChangeGpio(() => gpio.SioOutputEnable = (gpio.SioOutputEnable & ~lowPins) | low); break;
            case 0x034: ChangeGpio(() => gpio.SioOutputEnable = (gpio.SioOutputEnable & ~highPins) | high); break;
            case 0x038: ChangeGpio(() => gpio.SioOutputEnable |= low); break;
            case 0x03C: ChangeGpio(() => gpio.SioOutputEnable |= high); break;
            case 0x040: ChangeGpio(() => gpio.SioOutputEnable &= ~low); break;
            case 0x044: ChangeGpio(() => gpio.SioOutputEnable &= ~high); break;
            case 0x048: ChangeGpio(() => gpio.SioOutputEnable ^= low); break;
            case 0x04C: ChangeGpio(() => gpio.SioOutputEnable ^= high); break;
            case 0x050:
                bank.WriteOverflow[core] = false;
                bank.ReadUnderflow[core] = false;
                break;
            case 0x054:
            {
                int other = 1 - core;
                if (FifoDepth <= bank.FifoTo[other].Count) bank.WriteOverflow[core] = true;
                else bank.FifoTo[other].Enqueue(value);
                FifoWritten?.Invoke(other);
                break;
            }
            case >= 0x080 and <= 0x0FC:
                interpolators[core][(offset - 0x080) / Interpolator.Size].Write(offset % Interpolator.Size, value);
                break;
            case >= 0x100 and <= 0x17C: bank.Spinlocks &= ~(1u << (int)((offset - 0x100) / 4)); break;
            case 0x180: bank.Doorbells[1 - core] |= value & 0xFF; break;
            case 0x184: bank.Doorbells[1 - core] &= ~value; break;
            case 0x188: bank.Doorbells[core] |= value & 0xFF; break;
            case 0x18C: bank.Doorbells[core] &= ~value; break;
            case 0x190: peripheralsNonSecure[core] = value & PeripheralsNonSecureMask; break;
            case 0x1A0: softwareInterrupts = (softwareInterrupts & ~(value >> 8) | value) & 3; break;
            case 0x1A4: mtimeControl = value & 0xF; break;
            case 0x1B0: mtime = (mtime & ~Low) | value; break;
            case 0x1B4: mtime = (mtime & Low) | (ulong)value << 32; break;
            case 0x1B8: mtimeCompare[core] = (mtimeCompare[core] & ~Low) | value; break;
            case 0x1BC: mtimeCompare[core] = (mtimeCompare[core] & Low) | (ulong)value << 32; break;
            case >= 0x1C0 and <= 0x1E4: encoders[core].Write(offset - 0x1C0, value); break;
        }
    }
}
