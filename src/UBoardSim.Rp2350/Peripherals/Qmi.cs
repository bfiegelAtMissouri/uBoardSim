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
/// flash routines write a command with EN clear and then set EN and ASSERT_CS0N together. Transfers finish at once. Memory-mapped reads through the XIP window go through the address translation
/// (ATRANS0 to ATRANS3) to the flash, whatever read format M0_RFMT and M0_RCMD set; the flash is taken to answer them
/// the way the boot ROM and pico-sdk configure it.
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
        if (Translate(windowOffset) is not uint offset || offset >= (uint)flash.Data.Length) return 0xFF;
        return flash.Data[offset];
    }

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

/// <summary>
/// XIP_CTRL's streaming read (STREAM_ADDR, STREAM_CTR, STREAM_FIFO) and the XIP_AUX block at 0x50500000. A nonzero
/// write to STREAM_CTR starts a stream of that many words from STREAM_ADDR in the XIP window; the words enter the
/// 2-entry FIFO at once as room allows, STREAM_ADDR advancing and STREAM_CTR counting down, and a write of 0 halts it.
/// The flash is read at the address's offset in the flash, without the QMI's address translation. STREAM_ADDR keeps
/// bits 2 to 25: a Pico 2 W read 0x00000108 back after a stream from 0x10000100 had taken two words. STAT reports
/// FIFO_FULL and FIFO_EMPTY, with bit 0 reading 1 as it does on that board; DREQ_XIP_STREAM is asserted while the FIFO holds data. XIP_AUX's STREAM pops the FIFO,
/// and QMI_DIRECT_TX and QMI_DIRECT_RX reach the QMI's DIRECT_TX and DIRECT_RX. CTRL and the cache counters are kept
/// but the cache is not modeled (GAPS.md RP2350-15).
/// </summary>
public sealed class XipStream
{
    const int FifoDepth = 2;
    readonly Queue<uint> fifo = new();
    readonly RegisterBlock registers = new(RegisterTables.Xip);
    readonly Qmi qmi;

    public XipStream(Qmi qmi)
    {
        this.qmi = qmi;
        Control = new ControlRegisters(this);
        Aux = new AuxRegisters(this);
    }

    /// <summary>XIP_CTRL at 0x400C8000.</summary>
    public IRpDevice Control { get; }

    /// <summary>XIP_AUX at 0x50500000.</summary>
    public IRpDevice Aux { get; }

    /// <summary>DREQ_XIP_STREAM.</summary>
    public bool DreqReady => 0 < fifo.Count;

    public void Reset()
    {
        registers.Reset();
        fifo.Clear();
    }

    void Fill()
    {
        while (FifoDepth > fifo.Count && 0 != registers[0x18])
        {
            uint address = registers[0x14];
            byte[] data = qmi.Flash.Data;
            uint offset = address & 0x00FF_FFFC;
            fifo.Enqueue(offset + 3 < data.Length ? BitConverter.ToUInt32(data, (int)offset) : 0xFFFF_FFFF);
            registers.Write(0x14, (address + 4) & 0x03FF_FFFC);
            registers.Write(0x18, registers[0x18] - 1);
        }
    }

    uint Pop()
    {
        uint value = 0 < fifo.Count ? fifo.Dequeue() : 0;
        Fill();
        return value;
    }

    sealed class ControlRegisters(XipStream xip) : IRpDevice, IRpReadEffects
    {
        public bool ReadHasEffects(uint offset) => 0x1C == offset;

        public uint Read(uint offset) => offset switch
        {
            0x08 => 1u | (FifoDepth == xip.fifo.Count ? 4u : 0) | (0 == xip.fifo.Count ? 2u : 0),
            0x1C => xip.Pop(),
            _ => xip.registers.Read(offset),
        };

        public void Write(uint offset, uint value)
        {
            xip.registers.Write(offset, 0x14 == offset ? value & 0x03FF_FFFC : value);
            if (0x18 == offset) xip.Fill();
        }
    }

    sealed class AuxRegisters(XipStream xip) : IRpDevice, IRpReadEffects
    {
        public bool ReadHasEffects(uint offset) => 0x00 == offset || 0x08 == offset;

        public uint Read(uint offset) => offset switch
        {
            0x00 => xip.Pop(),
            0x08 => xip.qmi.Read(0x08),
            _ => 0,
        };

        public void Write(uint offset, uint value)
        {
            if (0x04 == offset) xip.qmi.Write(0x04, value);
        }
    }
}
