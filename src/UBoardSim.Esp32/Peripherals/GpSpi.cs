// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/gpspi.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A general-purpose SPI controller (SPI2 or SPI3) as a master. Setting USR runs a user transaction: the command,
/// address and MOSI data phases are gathered into bytes and handed to <see cref="Device"/>, whose reply fills the
/// buffer words for a MISO phase, and TRANS_DONE is raised. A transaction whose MOSI data comes by DMA waits for the
/// DMA controller to supply the data.
/// </summary>
public sealed class GpSpi : IEspDevice
{
    const uint UpdateBit = 1u << 23;
    const uint UserBit = 1u << 24;
    const uint TransDone = 1u << 12;

    readonly RegRam registers = new();
    readonly uint[] buffer = new uint[16];
    uint interruptRaw, interruptEnable;
    Transfer? pending;
    int dmaDataBits;

    sealed class Transfer
    {
        public readonly List<byte> Tx = [];
        public int RxLength, DataLength, RxWordBase;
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

    public ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    public uint Read(uint offset) => offset switch
    {
        // UPDATE completes at once; USR stays set until the transaction completes.
        0x00 => (registers.Read(0) & ~(UpdateBit | UserBit)) | (null != pending ? UserBit : 0),
        0x34 => interruptEnable,
        0x3C => interruptRaw,
        0x40 => interruptRaw & interruptEnable,
        >= 0x98 and <= 0xD4 => buffer[(offset - 0x98) / 4],
        0xF0 => 0x2101_0100,
        _ => registers.Read(offset),
    };

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                registers.Write(0, value & ~(UpdateBit | UserBit));
                if (0 != (value & UserBit) && null == pending) Start();
                break;
            case 0x34: interruptEnable = value; break;
            case 0x38: interruptRaw &= ~value; break;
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
            int bytes = (int)(((user2 >> 28) & 0xF) + 1 + 7) / 8;
            for (int i = 0; bytes > i; ++i) transfer.Tx.Add((byte)((user2 & 0xFFFF) >> (8 * i)));
        }
        if (0 != (user & (1u << 30)))
        {
            // Address phase, most significant byte first from the top of ADDR.
            int bytes = (int)((user1 >> 27) + 1 + 7) / 8;
            uint address = registers.Read(0x04);
            for (int i = 0; bytes > i; ++i) transfer.Tx.Add((byte)(address >> (24 - 8 * i)));
        }
        if (0 != (user & (1u << 27)))
        {
            int bytes = (dataBits + 7) / 8;
            transfer.DataLength = bytes;
            if (0 != (registers.Read(0x30) & (1u << 28))) dmaDataBits = dataBits;
            else
            {
                int baseWord = 0 != (user & (1u << 25)) ? 8 : 0;
                for (int i = 0; Math.Min(bytes, (16 - baseWord) * 4) > i; ++i)
                    transfer.Tx.Add((byte)(buffer[baseWord + i / 4] >> (8 * (i % 4))));
            }
        }
        transfer.RxLength = 0 != (user & (1u << 28)) ? (dataBits + 7) / 8 : 0;
        transfer.RxWordBase = 0 != (user & (1u << 24)) ? 8 : 0;
        pending = transfer;
        if (0 == dmaDataBits) Finish();
    }

    /// <summary>The DMA controller supplies the MOSI data of the waiting transaction, which then completes.</summary>
    public void CompleteDmaTx(ReadOnlySpan<byte> data)
    {
        if (null == pending) return;
        dmaDataBits = 0;
        foreach (byte b in data[..Math.Min(data.Length, pending.DataLength)]) pending.Tx.Add(b);
        Finish();
    }

    void Finish()
    {
        var transfer = pending!;
        pending = null;
        byte[] rx = Device?.Invoke(transfer.Tx.ToArray(), transfer.RxLength) ?? [];
        if (0 != transfer.RxLength)
        {
            if (DmaRxEnabled) DmaRx = rx.Length >= transfer.RxLength ? rx[..transfer.RxLength] : PadRx(rx, transfer.RxLength);
            else
            {
                for (int k = transfer.RxWordBase; 16 > k; ++k) buffer[k] = 0xFFFF_FFFF;
                int capacity = (16 - transfer.RxWordBase) * 4;
                for (int i = 0; Math.Min(transfer.RxLength, capacity) > i; ++i)
                {
                    uint b = i < rx.Length ? rx[i] : 0xFFu;
                    int word = transfer.RxWordBase + i / 4, shift = 8 * (i % 4);
                    buffer[word] = (buffer[word] & ~(0xFFu << shift)) | (b << shift);
                }
            }
        }
        ++Transfers;
        interruptRaw |= TransDone;
    }

    static byte[] PadRx(byte[] rx, int length)
    {
        var padded = new byte[length];
        Array.Fill(padded, (byte)0xFF);
        rx.CopyTo(padded, 0);
        return padded;
    }
}
