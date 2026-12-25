// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 12.14 (QSPI memory interface, QMI) and 4.4 (XIP); pico-sdk
// src/rp2350/hardware_regs (qmi.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The QSPI memory interface in front of the flash on chip select 0 (nothing answers on chip select 1). Direct mode
/// (DIRECT_CSR.EN) passes each DIRECT_TX write to the flash, 8 or 16 bits whatever the bus width, and queues what
/// comes back in DIRECT_RX unless NOPUSH is set; chip select follows ASSERT_CS0N, or each write when AUTO_CS0N is
/// set. DIRECT_TX entries wait in the transmit FIFO until EN is set with ASSERT_CS0N or AUTO_CS0N: the boot ROM's
/// flash routines write a command with EN clear and then set EN and ASSERT_CS0N together. Direct transfers finish at once.
/// Memory-mapped reads through the XIP window go through the address translation (ATRANS0 to ATRANS3) to the flash,
/// whatever read format M0_RFMT and M0_RCMD set; the flash is taken to answer them the way the boot ROM and pico-sdk
/// configure it. <see cref="TransferCycles"/> gives the time of such a read.
/// </summary>
public sealed class Qmi(QspiFlash flash) : IRpDevice
{
    readonly RegisterBlock registers = new(RegisterTables.Qmi);
    readonly Queue<uint> receive = new(), transmit = new();
    bool selected;

    public QspiFlash Flash => flash;

    public void Reset()
    {
        registers.Reset();
        receive.Clear();
        transmit.Clear();
        if (selected) flash.Deselect();
        selected = false;
    }

    uint Csr => registers[0x00];

    void UpdateChipSelect()
    {
        bool assert = 0 != (Csr & 1) && 0 != (Csr & 4);
        if (assert == selected) return;
        selected = assert;
        if (assert)
        {
            flash.Select();
            while (0 < transmit.Count) Transfer(transmit.Dequeue());
        }
        else flash.Deselect();
    }

    /// <summary>Shifts one DIRECT_TX entry to the flash and queues what comes back unless NOPUSH is set.</summary>
    void Transfer(uint value)
    {
        bool auto = !selected && 0 != (Csr & 0x40);
        if (auto) flash.Select();
        uint result;
        // A 16-bit entry sends its least-significant byte first, and the first byte back is the result's low byte.
        if (0 != (value & (1u << 18)))
        {
            uint first = flash.Exchange((byte)value);
            result = first | (uint)flash.Exchange((byte)(value >> 8)) << 8;
        }
        else result = flash.Exchange((byte)value);
        if (auto) flash.Deselect();
        if (0 == (value & (1u << 20)) && 8 > receive.Count) receive.Enqueue(result);
    }

    /// <summary>The flash offset an XIP window offset (0 to 16 MB) reaches through the address translation, or null
    /// when it is outside every translated window.</summary>
    public uint? Translate(uint windowOffset)
    {
        int window = (int)(windowOffset >> 22);
        if (4 <= window) return null;
        uint atrans = registers[0x34 + 4 * (uint)window];
        uint baseOffset = (atrans & 0xFFF) << 12, size = ((atrans >> 16) & 0x7FF) << 12;
        uint within = windowOffset & 0x3F_FFFF;
        if (within >= size) return null;
        return baseOffset + within;
    }

    /// <summary>A byte of the flash through the XIP window (0xFF where the translation or the flash ends).</summary>
    public byte ReadXip(uint windowOffset)
    {
        return Translate(windowOffset) is uint offset ? ReadStorage(offset) : (byte)0xFF;
    }

    /// <summary>A byte of the flash at its own address (0xFF where it ends, or without a flash that answers).</summary>
    public byte ReadStorage(uint address) => flash.Connected && (uint)flash.Data.Length > address ? flash.Data[address] : (byte)0xFF;

    /// <summary>The address after the last transfer's, where a read can go on in the same burst, the cycle the last
    /// transfer ended, and the cycle its chip select is released.</summary>
    uint nextAddress = uint.MaxValue;
    ulong transferEnd, releaseCycle;

    /// <summary>The cycles a read of <paramref name="size"/> bytes at a window offset takes from cycle
    /// <paramref name="now"/>, with the wait for a transfer under way; 0 when that is null. Fitted to a Pico 2 W
    /// (tools/measurements/rp2350_bus) for halfwords, words, and lines at CLKDIV 3 and 4 (at 5 the chip is a
    /// cycle quicker, unexplained): a read that goes on from the last one's
    /// address while the chip select is held takes its data's SCK periods and 2 cycles; any other read takes the
    /// command's, address's, suffix's, and dummy phase's too, and 3 cycles and MIN_DESELECT more when the chip select must
    /// first be released.</summary>
    public int TransferCycles(uint offset, int size, ulong? now)
    {
        const int fixedCycles = 2, releaseCycles = 3;
        if (now is not ulong cycle) return 0;
        bool second = 0x0100_0000 <= offset;
        uint timing = registers[second ? 0x20u : 0x0C], format = registers[second ? 0x24u : 0x10];
        int divisor = 0 == (timing & 0xFF) ? 256 : (int)(timing & 0xFF);
        ulong start = Math.Max(cycle, transferEnd);
        uint page = ((timing >> 28) & 3) switch { 1 => 256, 2 => 1024, 3 => 4096, _ => 0 };
        bool held = start < releaseCycle, sequential = held && offset == nextAddress && (0 == page || 0 != offset % page);
        int dataRate = 0 != (format & (1u << 28)) ? 1 : 0;
        int periods = Periods(8 * size, format >> 8);
        int cycles;
        if (sequential) cycles = divisor * periods + fixedCycles;
        else
        {
            int prefix = 0 != (format & (1u << 12)) ? Periods(8, format) : 0;
            int dummy = Periods(4 * (int)((format >> 16) & 7), format >> 6);
            periods += Periods(24, format >> 2) + Periods(4 * (int)((format >> 14) & 3), format >> 4);
            // With DTR an SCK period lasts 2 * CLKDIV and carries two bits a line in the address, suffix, and data.
            cycles = divisor * (periods + ((prefix + dummy) << dataRate)) + fixedCycles;
            if (held) cycles += releaseCycles + (int)((timing >> 12) & 0x1F);
        }
        transferEnd = start + (ulong)cycles;
        uint cooldown = timing >> 30;
        releaseCycle = transferEnd + (0 == cooldown ? 0 : 64 * cooldown + (uint)(divisor + 1) / 2);
        nextAddress = offset + (uint)size;
        streaming = false;
        return (int)(transferEnd - cycle);
    }

    /// <summary>The cycles until a streaming read's next word, which starts <paramref name="cooldown"/> cycles after the
    /// last other transfer.</summary>
    public int StreamCycles(uint offset, ulong now, int cooldown)
    {
        const int wordSize = 4;
        ulong start = streaming && offset == nextAddress ? now : Math.Max(now, transferEnd + (ulong)cooldown);
        int cycles = TransferCycles(offset, wordSize, start);
        streaming = true;
        return (int)(start - now) + cycles;
    }

    /// <summary>Whether the last transfer was a streaming read's.</summary>
    bool streaming;

    /// <summary>The SCK periods of a phase of <paramref name="bits"/> bits on 1, 2, or 4 lines, as the two low bits of
    /// <paramref name="width"/> say.</summary>
    static int Periods(int bits, uint width) => bits >> (int)Math.Min(2, width & 3);

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00:
            {
                int level = Math.Min(receive.Count, 4);
                return (Csr & 0xFFC0_00CD) | (0 == transmit.Count ? 1u << 11 : 0) | (4 <= transmit.Count ? 1u << 10 : 0)
                    | (0 == receive.Count ? 1u << 16 : 0)
                    | (4 <= receive.Count ? 1u << 17 : 0) | (uint)(level & 7) << 18;
            }
            case 0x08: return 0 < receive.Count ? receive.Dequeue() : 0;
            default: return registers.Read(offset);
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                registers.Write(0x00, value);
                UpdateChipSelect();
                if (0 != (Csr & 1) && !selected && 0 != (Csr & 0x40))
                    while (0 < transmit.Count) Transfer(transmit.Dequeue());
                break;
            case 0x04:
            {
                if (0 == (Csr & 1) || (!selected && 0 == (Csr & 0x40)))
                {
                    if (4 > transmit.Count) transmit.Enqueue(value);
                    break;
                }
                Transfer(value);
                break;
            }
            default: registers.Write(offset, value); break;
        }
    }
}
