// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The SD/MMC host controller (SDHOST, a Synopsys DesignWare mobile storage host; ESP-IDF
/// soc/esp32s3/include/soc/sdmmc_struct.h) with two card slots (<see cref="Cards"/>). Setting CMD START_CMD sends
/// the command to the slot CARD_NUMBER names at once: a clock update only clears START_CMD; otherwise the response
/// goes to RESP0 to RESP3 with RINTSTS command done, or a response timeout without a card or a reply. Data moves
/// through the internal DMA controller (BMOD DE): its descriptors (DES0 OWN, LD, ER, CH; DES1 buffer size; DES2 the
/// buffer; DES3 the next descriptor) are followed from DBADDR, stopping with IDSTS DU at one the CPU owns until
/// PLDMND; the end of the transfer raises RINTSTS data transfer over (and auto command done after SEND_AUTO_STOP)
/// and IDSTS RI or TI. Transfers take no time; the clock dividers, bus width, and FIFO mode are not modeled.
/// </summary>
public sealed class SdHost : EspDevice
{
    const uint Control = 0x00, CardDetect = 0x50, WriteProtect = 0x54, Command = 0x2C, Argument = 0x28;
    const uint Response0 = 0x30, IntMask = 0x24, MaskedStatus = 0x40, RawStatus = 0x44, Status = 0x48, ByteCount = 0x20;
    const uint BlockSize = 0x1C, VersionId = 0x6C, HardwareConfig = 0x70, BusMode = 0x80, PollDemand = 0x84;
    const uint DescriptorBase = 0x88, DmaStatus = 0x8C, DmaInterruptEnable = 0x90, CurrentDescriptor = 0x94;
    const uint TransferredBytes = 0x5C;

    // RINTSTS bits.
    const uint CommandDone = 1u << 2, DataOver = 1u << 3, ResponseTimeout = 1u << 8, AutoCommandDone = 1u << 14;
    // IDSTS bits.
    const uint TransmitDone = 1, ReceiveDone = 2, DescriptorUnavailable = 1u << 4, NormalSummary = 1u << 8, AbnormalSummary = 1u << 9;

    readonly RegRam registers = new();
    readonly uint[] response = new uint[4];
    uint rawStatus, dmaStatus;

    /// <summary>Reads and writes memory for the internal DMA controller.</summary>
    public IXtensaBus? Memory { get; set; }

    /// <summary>The cards in slots 0 and 1, or null for an empty slot.</summary>
    public SdCard?[] Cards { get; } = new SdCard?[2];

    // A data transfer waiting for descriptors: whether it writes, and the bytes left.
    bool pendingWrite, pendingAutoStop;
    int pendingBytes;
    SdCard? pendingCard;
    uint descriptor;

    public override ulong InterruptSources =>
        0 != (rawStatus & registers.Read(IntMask)) && 0 != (registers.Read(Control) & (1u << 4))
        || 0 != (dmaStatus & registers.Read(DmaInterruptEnable)) ? 1ul : 0ul;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case Control: return registers.Read(Control) & ~7u;     // the resets finish at once
            case Command: return registers.Read(Command) & ~(1u << 31);
            case >= Response0 and < Response0 + 16: return response[(offset - Response0) / 4];
            case RawStatus: return rawStatus;
            case MaskedStatus: return rawStatus & registers.Read(IntMask);
            case Status: return 0x0000_0106;                         // FIFO empty, data idle
            case CardDetect: return (null == Cards[0] ? 1u : 0) | (null == Cards[1] ? 2u : 0);
            case WriteProtect: return 0;
            case VersionId: return 0x5432_270A;
            case HardwareConfig: return 0x03C4_CC41;
            case DmaStatus: return dmaStatus;
            case CurrentDescriptor: return descriptor;
            default: return registers.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case RawStatus: rawStatus &= ~value; break;
            case DmaStatus: dmaStatus &= ~value; break;
            case Command:
                registers.Write(offset, value & ~(1u << 31));
                if (0 != (value & (1u << 31))) Execute(value);
                break;
            case DescriptorBase:
                registers.Write(offset, value);
                descriptor = value;
                break;
            case PollDemand: Resume(); break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    void Execute(uint command)
    {
        // UPDATE_CLOCK_REGISTERS_ONLY (bit 21): nothing is sent.
        if (0 != (command & (1u << 21))) return;
        int index = (int)(command & 0x3F);
        var card = Cards[(command >> 16) & 1];
        uint[]? reply = card?.Command(index, registers.Read(Argument));
        bool expectResponse = 0 != (command & (1u << 6)), longResponse = 0 != (command & (1u << 7));
        Array.Clear(response);
        if (expectResponse && null == reply)
        {
            rawStatus |= ResponseTimeout | CommandDone;
            return;
        }
        if (expectResponse) reply!.AsSpan(0, longResponse ? 4 : 1).CopyTo(response);
        rawStatus |= CommandDone;
        if (0 == (command & (1u << 9)) || null == card) return;
        // DATA_EXPECTED: READ_WRITE (bit 10) 1 writes to the card.
        pendingCard = card;
        pendingWrite = 0 != (command & (1u << 10));
        pendingAutoStop = 0 != (command & (1u << 12));
        pendingBytes = (int)registers.Read(ByteCount);
        registers.Write(TransferredBytes, 0);
        descriptor = registers.Read(DescriptorBase);
        Resume();
    }

    /// <summary>Moves data through the descriptors the DMA owns, until the transfer ends or a descriptor is the CPU's.
    /// </summary>
    void Resume()
    {
        if (null == pendingCard || null == Memory || 0 == (registers.Read(BusMode) & (1u << 7))) return;
        var card = pendingCard;
        for (int step = 0; 0 < pendingBytes && 1024 > step; ++step)
        {
            uint des0, size, buffer, next;
            try
            {
                des0 = Memory.Read32(descriptor);
                size = Memory.Read32(descriptor + 4) & 0x1FFF;
                buffer = Memory.Read32(descriptor + 8);
                next = Memory.Read32(descriptor + 12);
            }
            catch (XtensaBusException)
            {
                dmaStatus |= AbnormalSummary | (1u << 2);
                pendingCard = null;
                return;
            }
            if (0 == (des0 & (1u << 31)))
            {
                dmaStatus |= DescriptorUnavailable | AbnormalSummary;
                return;
            }
            int count = Math.Min(pendingBytes, (int)size);
            if (pendingWrite)
            {
                var data = new byte[count];
                for (int i = 0; count > i; ++i) data[i] = Memory.Read8(buffer + (uint)i);
                card.WriteData(data);
            }
            else
            {
                byte[] data = card.ReadData(count);
                for (int i = 0; count > i; ++i) Memory.Write8(buffer + (uint)i, data[i]);
            }
            pendingBytes -= count;
            registers.Write(TransferredBytes, registers.Read(TransferredBytes) + (uint)count);
            Memory.Write32(descriptor, des0 & ~(1u << 31));
            bool last = 0 != (des0 & (1u << 2));
            descriptor = 0 != (des0 & (1u << 5)) ? registers.Read(DescriptorBase) : 0 != (des0 & (1u << 4)) ? next : descriptor + 16;
            if (last) break;
        }
        if (0 < pendingBytes) return;
        if (pendingAutoStop)
        {
            card.Command(12, 0);
            rawStatus |= AutoCommandDone;
        }
        pendingCard = null;
        rawStatus |= DataOver;
        dmaStatus |= (pendingWrite ? TransmitDone : ReceiveDone) | NormalSummary;
    }
}
