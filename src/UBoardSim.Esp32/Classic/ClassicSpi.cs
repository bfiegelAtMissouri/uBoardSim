// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/spi_reg.h and the transaction sequence of
// components/hal/spi_hal_iram.c and hal/esp32/include/hal/spi_ll.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// One of the classic ESP32's general-purpose SPI controllers (SPI2 at 0x3FF64000, SPI3 at 0x3FF65000) as a master,
/// with its own DMA engine. Setting SPI_CMD_REG's USR bit (18) runs a transaction at once: the command phase
/// (SPI_USER_REG bit 31; SPI_USER2_REG's length in bits 28 to 31 and value, low byte first, as ESP-IDF swaps it), the
/// address phase (bit 30; SPI_USER1_REG's length in bits 26 to 31, SPI_ADDR_REG most significant byte first), the
/// MOSI phase (bit 27; SPI_MOSI_DLEN_REG + 1 bits), and the MISO phase (bit 28; SPI_MISO_DLEN_REG + 1 bits), which in
/// full duplex (SPI_USER_REG DOUTDIN, bit 0) is clocked during the MOSI phase and otherwise after it with the line
/// idle high. MOSI data comes from the descriptors at SPI_DMA_OUT_LINK_REG when OUTLINK_START (bit 29) was set since
/// the last transaction, else from W0 to W15 (0x80 to 0xBC); MISO data goes to the descriptors at SPI_DMA_IN_LINK_REG
/// when INLINK_START was set, else into W0 to W15. A descriptor (lldesc_t) holds its size, length, EOF and owner bits,
/// buffer address, and next descriptor; the link registers hold its address's low 20 bits, in DRAM at 0x3FF00000.
/// Then SPI_SLAVE_REG's TRANS_DONE (bit 4) is set and USR clears; the interrupt is TRANS_DONE with TRANS_INTEN (bit
/// 9). Only byte-multiple phases and most significant bit first are modeled, and transfers take no time.
/// </summary>
public sealed class ClassicSpi : IEspDevice
{
    const uint TransDone = 1u << 4, TransInten = 1u << 9;
    const uint DramBase = 0x3FF0_0000;

    readonly RegRam ram = new();
    bool outStarted, inStarted;

    /// <summary>The device on the bus: given the bytes the controller sends, the bytes it receives at the same time.
    /// </summary>
    public Func<byte[], byte[]>? Device { get; set; }

    /// <summary>Reads a byte of memory, for DMA.</summary>
    public Func<uint, byte>? ReadMemory { get; set; }

    /// <summary>Writes a byte of memory, for DMA.</summary>
    public Action<uint, byte>? WriteMemory { get; set; }

    public ulong Transfers { get; private set; }

    public ulong InterruptSources => (TransDone | TransInten) == (ram.Read(0x38) & (TransDone | TransInten)) ? 1ul : 0;

    public uint Read(uint offset) => ram.Read(offset);

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                ram.Set(offset, value & ~(1u << 18));
                if (0 != (value & (1u << 18))) Run();
                return WriteEffect.None;
            case 0x104:
                if (0 != (value & (1u << 29))) outStarted = true;
                if (0 != (value & (1u << 28))) outStarted = false;
                ram.Set(offset, value & 0xFFFFF);
                return WriteEffect.None;
            case 0x108:
                if (0 != (value & (1u << 29))) inStarted = true;
                if (0 != (value & (1u << 28))) inStarted = false;
                ram.Set(offset, value & 0xFFFFF);
                return WriteEffect.None;
            case 0x11C:
                ram.Set(0x114, ram.Read(0x114) & ~value);
                return WriteEffect.None;
        }
        ram.Set(offset, value);
        return WriteEffect.None;
    }

    void Run()
    {
        uint user = ram.Read(0x1C);
        bool fullDuplex = 0 != (user & 1);
        var sent = new List<byte>();
        if (0 != (user & (1u << 31)))
        {
            int bytes = (int)(((ram.Read(0x24) >> 28) & 0xF) + 1) / 8;
            uint command = ram.Read(0x24) & 0xFFFF;
            for (int i = 0; bytes > i; ++i) sent.Add((byte)(command >> (8 * i)));
        }
        if (0 != (user & (1u << 30)))
        {
            int bytes = (int)(((ram.Read(0x20) >> 26) & 0x3F) + 1) / 8;
            ulong address = (ulong)ram.Read(0x04) << 32 | ram.Read(0x30);
            for (int i = 0; bytes > i; ++i) sent.Add((byte)(address >> (56 - 8 * i)));
        }
        int prefix = sent.Count;
        int mosiBytes = 0 != (user & (1u << 27)) ? (int)((ram.Read(0x28) & 0xFFFFFF) + 8) / 8 : 0;
        int misoBytes = 0 != (user & (1u << 28)) ? (int)((ram.Read(0x2C) & 0xFFFFFF) + 8) / 8 : 0;
        byte[] mosi = outStarted ? ReadDescriptors(ram.Read(0x104), mosiBytes) : ReadWords(mosiBytes);
        sent.AddRange(mosi);
        int misoStart = fullDuplex ? prefix : sent.Count;
        if (!fullDuplex)
            for (int i = 0; misoBytes > i; ++i) sent.Add(0xFF);
        else
            while (sent.Count < misoStart + misoBytes) sent.Add(0xFF);
        byte[] received = Device?.Invoke(sent.ToArray()) ?? [];
        var miso = new byte[misoBytes];
        for (int i = 0; misoBytes > i; ++i) miso[i] = misoStart + i < received.Length ? received[misoStart + i] : (byte)0xFF;
        if (0 < misoBytes)
        {
            if (inStarted) WriteDescriptors(ram.Read(0x108), miso);
            else WriteWords(miso);
        }
        // OUT_DONE (bit 6), OUT_EOF (bit 7), IN_DONE (bit 4), IN_SUC_EOF (bit 5).
        uint dmaRaw = ram.Read(0x114);
        if (outStarted) dmaRaw |= 3u << 6;
        if (inStarted) dmaRaw |= 3u << 4;
        ram.Set(0x114, dmaRaw);
        outStarted = inStarted = false;
        ram.Set(0x38, ram.Read(0x38) | TransDone);
        ++Transfers;
    }

    byte[] ReadWords(int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i && 64 > i; ++i) bytes[i] = (byte)(ram.Read(0x80 + (uint)(i & ~3)) >> (8 * (i & 3)));
        return bytes;
    }

    void WriteWords(byte[] data)
    {
        for (int i = 0; data.Length > i && 64 > i; ++i)
        {
            uint at = 0x80 + (uint)(i & ~3);
            int shift = 8 * (i & 3);
            ram.Set(at, (ram.Read(at) & ~(0xFFu << shift)) | (uint)data[i] << shift);
        }
    }

    uint Word(uint address) => (uint)(ReadMemory!(address) | ReadMemory(address + 1) << 8 | ReadMemory(address + 2) << 16
        | ReadMemory(address + 3) << 24);

    void PutWord(uint address, uint value)
    {
        for (int i = 0; 4 > i; ++i) WriteMemory!(address + (uint)i, (byte)(value >> (8 * i)));
    }

    /// <summary>The bytes of the descriptor chain at <paramref name="link"/>, up to <paramref name="count"/>.</summary>
    byte[] ReadDescriptors(uint link, int count)
    {
        var bytes = new List<byte>(count);
        if (null == ReadMemory) return new byte[count];
        uint descriptor = 0 == link ? 0 : DramBase | link;
        for (int guard = 0; 0 != descriptor && count > bytes.Count && 4096 > guard; ++guard)
        {
            uint control = Word(descriptor), buffer = Word(descriptor + 4);
            int length = (int)((control >> 12) & 0xFFF);
            for (int i = 0; length > i && count > bytes.Count; ++i) bytes.Add(ReadMemory(buffer + (uint)i));
            if (0 != (control & (1u << 30))) break;
            descriptor = Word(descriptor + 8);
        }
        while (count > bytes.Count) bytes.Add(0);
        return bytes.ToArray();
    }

    /// <summary>Stores <paramref name="data"/> in the descriptor chain at <paramref name="link"/>, setting each used
    /// descriptor's length, giving it back to the CPU (owner 0), and marking the last one EOF.</summary>
    void WriteDescriptors(uint link, byte[] data)
    {
        if (null == ReadMemory || null == WriteMemory || 0 == link) return;
        uint descriptor = DramBase | link;
        int at = 0;
        for (int guard = 0; 0 != descriptor && 4096 > guard; ++guard)
        {
            uint control = Word(descriptor), buffer = Word(descriptor + 4);
            int size = (int)(control & 0xFFF);
            if (0 == size) size = 4096;
            int take = Math.Min(size, data.Length - at);
            for (int i = 0; take > i; ++i) WriteMemory(buffer + (uint)i, data[at + i]);
            at += take;
            bool last = data.Length <= at;
            control = (control & 0xFFF) | (uint)take << 12 | (last ? 1u << 30 : 0);
            PutWord(descriptor, control);
            if (last) return;
            descriptor = Word(descriptor + 8);
        }
    }
}
