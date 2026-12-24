// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/gpspi.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A general-purpose SPI controller (SPI2 or SPI3). As a master, setting USR runs a user transaction: the command,
/// address and MOSI data phases are gathered into bytes and handed to <see cref="Device"/>, whose reply fills the
/// buffer words for a MISO phase (the bytes past it keep their values), and TRANS_DONE is raised when the transaction's clocks have passed at the rate of
/// SPI_CLOCK (<see cref="Timed"/>). A transaction whose MOSI data comes by DMA waits for the DMA controller to supply the
/// data. GpSpi.Lines.cs has the lines, which carry the transaction bit by bit when something on them follows it. As a
/// full-duplex slave (SPI_SLAVE SLAVE_MODE), setting USR arms a transaction
/// that the next <see cref="SlaveExchange"/> completes.
/// </summary>
public sealed partial class GpSpi : EspDevice
{
    const uint UpdateBit = 1u << 23;
    const uint UserBit = 1u << 24;
    const uint TransDone = 1u << 12;

    readonly RegRam registers = new();
    readonly uint[] buffer = new uint[16];
    uint interruptRaw, interruptEnable;
    Transfer? pending;
    bool slaveArmed;
    int dmaDataBits;

    sealed class Transfer
    {
        public readonly List<byte> Tx = [];
        public int RxLength, DataLength, RxWordBase;
        public bool FullDuplex;

        /// <summary>The bits of each phase; those of the data are clocked twice in half duplex, out and then in.</summary>
        public int CommandBits, AddressBits, DummyBits, OutBits, InBits;
    }

    /// <summary>The device on the bus: receives the bytes the controller sent and the number of bytes it reads back,
    /// and returns those bytes (missing bytes read as 0xFF). Null: nothing is attached.</summary>
    public Func<byte[], int, byte[]>? Device { get; set; }

    /// <summary>A transaction waits for its MOSI data from DMA; the value is the data length in bits.</summary>
    public int? DmaTxPending => null != pending && 0 < dmaDataBits ? dmaDataBits : null;

    /// <summary>A transaction reads its MISO data into DMA rather than the buffer words.</summary>
    public bool DmaRxEnabled => 0 != (registers.Read(0x30) & (1u << 27));

    /// <summary>The MISO bytes of the last transaction that read by DMA, for the DMA controller to store.</summary>
    public byte[]? DmaRx { get; set; }

    public ulong Transfers { get; private set; }

    /// <summary>SPI_DMA_INT_RAW takes writes (R/W/WTC/SS on the ESP32-C3, which has no SPI_DMA_INT_SET and whose
    /// ESP-IDF driver sets TRANS_DONE through it); on the ESP32-S3 and ESP32-C6 the raw bits are set through
    /// SPI_DMA_INT_SET.</summary>
    public bool RawWritable { get; init; }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    protected override void Clear()
    {
        registers.ModuleReset();
        Array.Clear(buffer);
        interruptRaw = interruptEnable = 0;
        pending = running = null;
        slaveArmed = onLines = keptSelected = false;
        dmaDataBits = 0;
        DmaRx = null;
    }

    // The registers that Write only keeps matter when a transaction starts.
    public override bool IsQuiet(uint offset, bool write) =>
        !write || (null == pending && null == running && !slaveArmed && offset is not (0x00 or SlaveConf or (>= 0x34 and <= 0x44)));

    public override uint Read(uint offset) => offset switch
    {
        // UPDATE completes at once; USR stays set until the transaction completes.
        0x00 => (registers.Read(0) & ~(UpdateBit | UserBit)) | (null != pending || null != running || slaveArmed ? UserBit : 0),
        0x34 => interruptEnable,
        0x3C => interruptRaw,
        0x40 => interruptRaw & interruptEnable,
        >= 0x98 and <= 0xD4 => buffer[(offset - 0x98) / 4],
        0xF0 => 0x2101_0100,
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                registers.Write(0, value & ~(UpdateBit | UserBit));
                if (0 != (value & UserBit) && SlaveMode) slaveArmed = true;
                else if (0 != (value & UserBit) && null == pending && null == running) Start();
                break;
            case SlaveConf:
                // SOFT_RESET (bit 27) returns at once and drops an armed transaction.
                registers.Write(offset, value & ~(1u << 27));
                if (0 != (value & (1u << 27))) slaveArmed = false;
                break;
            case 0x34: interruptEnable = value; break;
            case 0x38: interruptRaw &= ~value; break;
            case 0x3C when RawWritable: interruptRaw = value; break;
            case 0x44: interruptRaw |= value; break;
            case >= 0x98 and <= 0xD4: buffer[(offset - 0x98) / 4] = value; break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    void Start()
    {
        uint user = registers.Read(0x10), user1 = registers.Read(0x14), user2 = registers.Read(0x18);
        int dataBits = (int)(registers.Read(0x1C) & 0x3FFFF) + 1;
        var transfer = new Transfer();
        dmaDataBits = 0;
        if (0 != (user & (1u << 31)))
        {
            // Command phase, low byte first.
            transfer.CommandBits = (int)((user2 >> 28) & 0xF) + 1;
            int bytes = (transfer.CommandBits + 7) / 8;
            for (int i = 0; bytes > i; ++i) transfer.Tx.Add(Sent((byte)((user2 & 0xFFFF) >> (8 * i))));
        }
        if (0 != (user & (1u << 30)))
        {
            // Address phase, most significant byte first from the top of ADDR.
            transfer.AddressBits = (int)(user1 >> 27) + 1;
            int bytes = (transfer.AddressBits + 7) / 8;
            uint address = registers.Read(0x04);
            for (int i = 0; bytes > i; ++i) transfer.Tx.Add(Sent((byte)(address >> (24 - 8 * i))));
        }
        if (0 != (user & (1u << 29))) transfer.DummyBits = (int)(user1 & 0xFF) + 1;
        if (0 != (user & (1u << 27)))
        {
            transfer.OutBits = dataBits;
            int bytes = (dataBits + 7) / 8;
            transfer.DataLength = bytes;
            if (0 != (registers.Read(0x30) & (1u << 28))) dmaDataBits = dataBits;
            else
            {
                int baseWord = 0 != (user & (1u << 25)) ? 8 : 0;
                for (int i = 0; Math.Min(bytes, (16 - baseWord) * 4) > i; ++i)
                    transfer.Tx.Add(Sent((byte)(buffer[baseWord + i / 4] >> (8 * (i % 4)))));
            }
        }
        transfer.RxLength = 0 != (user & (1u << 28)) ? (dataBits + 7) / 8 : 0;
        transfer.RxWordBase = 0 != (user & (1u << 24)) ? 8 : 0;
        transfer.FullDuplex = 0 != (user & 1);
        transfer.InBits = 0 < transfer.RxLength ? dataBits : 0;
        pending = transfer;
        if (0 == dmaDataBits) StartClock();
    }

    /// <summary>The DMA controller supplies the MOSI data of the waiting transaction, which then completes.</summary>
    public void CompleteDmaTx(ReadOnlySpan<byte> data)
    {
        if (null == pending) return;
        dmaDataBits = 0;
        foreach (byte b in data[..Math.Min(data.Length, pending.DataLength)]) pending.Tx.Add(Sent(b));
        StartClock();
    }

    void Finish(Transfer transfer, byte[]? sampled)
    {
        // In half duplex (DOUTDIN clear) the MISO phase follows the others: the clock runs on.
        if (!transfer.FullDuplex && 0 < transfer.RxLength) transfer.Tx.AddRange(Enumerable.Repeat((byte)0xFF, transfer.RxLength));
        byte[] rx = Device?.Invoke(transfer.Tx.ToArray(), transfer.RxLength) ?? [];
        if (0 != transfer.RxLength)
        {
            if (null != sampled) rx = sampled;
            else
            {
                rx = rx.Length >= transfer.RxLength ? rx[..transfer.RxLength] : PadRx(rx, transfer.RxLength);
                // The bits of the last byte that were not clocked read 0.
                if (0 != transfer.InBits % 8) rx[^1] &= (byte)(0xFF << (8 - transfer.InBits % 8));
                if (ReadsLeastBitFirst) rx = [.. rx.Select(Reversed)];
            }
            if (DmaRxEnabled) DmaRx = rx;
            else
            {
                int capacity = (16 - transfer.RxWordBase) * 4;
                for (int i = 0; Math.Min(transfer.RxLength, capacity) > i; ++i)
                {
                    uint b = rx[i];
                    int word = transfer.RxWordBase + i / 4, shift = 8 * (i % 4);
                    buffer[word] = (buffer[word] & ~(0xFFu << shift)) | (b << shift);
                }
            }
        }
        ++Transfers;
        interruptRaw |= TransDone;
    }

    const uint SlaveConf = 0xE0, SlaveStatus = 0xE4;

    /// <summary>SPI_SLAVE SLAVE_MODE (bit 26).</summary>
    public bool SlaveMode => 0 != (registers.Read(SlaveConf) & (1u << 26));

    /// <summary>Takes up to the given number of MISO bytes from the bound GDMA OUT channel (slave mode).</summary>
    public Func<int, byte[]>? PullDma { get; set; }

    /// <summary>Hands MOSI bytes to the bound GDMA IN channel, ending a DMA frame (slave mode).</summary>
    public Action<byte[]>? PushDma { get; set; }

    /// <summary>
    /// An external master clocks a full-duplex transaction: returns the bytes the slave sends (MISO) for the
    /// <paramref name="mosi"/> bytes it receives. The MISO bytes come from DMA when DMA_TX_ENA is set, otherwise from
    /// the buffer words; the MOSI bytes go to DMA when DMA_RX_ENA is set, otherwise to the buffer words. SLAVE1
    /// DATA_BITLEN records the bits transferred and TRANS_DONE is raised. With no armed transaction, or not in slave
    /// mode, the controller does not answer: MISO reads 0xFF.
    /// </summary>
    public byte[] SlaveExchange(ReadOnlySpan<byte> mosi)
    {
        var miso = new byte[mosi.Length];
        Array.Fill(miso, (byte)0xFF);
        if (!SlaveMode || !slaveArmed) return miso;
        slaveArmed = false;
        uint dma = registers.Read(0x30);
        if (0 != (dma & (1u << 28))) (PullDma?.Invoke(mosi.Length) ?? []).CopyTo(miso, 0);
        else
            for (int i = 0; Math.Min(mosi.Length, 64) > i; ++i) miso[i] = (byte)(buffer[i / 4] >> (8 * (i % 4)));
        if (0 != (dma & (1u << 27))) PushDma?.Invoke(mosi.ToArray());
        else
            for (int i = 0; Math.Min(mosi.Length, 64) > i; ++i)
            {
                int shift = 8 * (i % 4);
                buffer[i / 4] = (buffer[i / 4] & ~(0xFFu << shift)) | (uint)mosi[i] << shift;
            }
        registers.Write(SlaveStatus, (registers.Read(SlaveStatus) & ~0x3FFFFu) | (uint)(8 * mosi.Length) & 0x3FFFF);
        ++Transfers;
        interruptRaw |= TransDone;
        return miso;
    }

    static byte[] PadRx(byte[] rx, int length)
    {
        var padded = new byte[length];
        Array.Fill(padded, (byte)0xFF);
        rx.CopyTo(padded, 0);
        return padded;
    }
}
