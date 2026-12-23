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
/// 9). Only byte-multiple phases and most significant bit first are modeled, and transfers take no time. The
/// ESP32-S2's SPI2 and SPI3 work the same way at other offsets and bits (<see cref="SpiLayout.Esp32S2"/>, from ESP-IDF
/// soc/esp32s2/register/soc/spi_reg.h).
/// </summary>
public sealed class ClassicSpi(SpiLayout? layout = null) : EspDevice
{
    const uint TransDone = 1u << 4, TransInten = 1u << 9;
    const uint DramBase = 0x3FF0_0000;

    readonly SpiLayout layout = layout ?? SpiLayout.Classic;
    readonly RegRam ram = new();
    bool outStarted, inStarted;

    protected override void Clear()
    {
        ram.ModuleReset();
        ResetDma();
    }

    /// <summary>Ends the DMA engine's work on both links.</summary>
    public void ResetDma() => outStarted = inStarted = false;

    /// <summary>The device on the bus: given the bytes the controller sends, the bytes it receives at the same time.
    /// </summary>
    public Func<byte[], byte[]>? Device { get; set; }

    /// <summary>Reads a byte of memory, for DMA.</summary>
    public Func<uint, byte>? ReadMemory { get; set; }

    /// <summary>Writes a byte of memory, for DMA.</summary>
    public Action<uint, byte>? WriteMemory { get; set; }

    public ulong Transfers { get; private set; }

    public override ulong InterruptSources =>
        (TransDone | TransInten) == (ram.Read(layout.Slave) & (TransDone | TransInten)) ? 1ul : 0;

    public override uint Read(uint offset) => ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset)
        {
            ram.Set(offset, value & ~layout.UserBit);
            if (0 != (value & layout.UserBit)) Run();
        }
        else if (layout.OutLink == offset || layout.InLink == offset)
        {
            bool started = 0 != (value & (1u << 29)) || (0 == (value & (1u << 28)) && (layout.OutLink == offset ? outStarted : inStarted));
            if (layout.OutLink == offset) outStarted = started;
            else inStarted = started;
            ram.Set(offset, value & 0xFFFFF);
        }
        else if (layout.DmaInterruptClear == offset) ram.Set(layout.DmaInterruptRaw, ram.Read(layout.DmaInterruptRaw) & ~value);
        else ram.Set(offset, value);
        return WriteEffect.None;
    }

    void Run()
    {
        uint user = ram.Read(layout.User);
        bool fullDuplex = 0 != (user & 1);
        var sent = new List<byte>();
        if (0 != (user & (1u << 31)))
        {
            uint user2 = ram.Read(layout.User + 8);
            int bytes = (int)(((user2 >> 28) & 0xF) + 1) / 8;
            uint command = user2 & 0xFFFF;
            for (int i = 0; bytes > i; ++i) sent.Add((byte)(command >> (8 * i)));
        }
        if (0 != (user & (1u << 30)))
        {
            uint user1 = ram.Read(layout.User + 4);
            int bytes = (int)((user1 >> layout.AddressBitsShift) + 1) / 8;
            // The classic chip's address continues in SPI_SLV_WR_STATUS_REG (0x30); the S2's is SPI_ADDR_REG alone.
            ulong address = (ulong)ram.Read(0x04) << 32 | (layout.AddressLowWord ? ram.Read(0x30) : 0);
            for (int i = 0; bytes > i; ++i) sent.Add((byte)(address >> (56 - 8 * i)));
        }
        int prefix = sent.Count;
        int mosiBytes = 0 != (user & (1u << 27)) ? (int)((ram.Read(layout.MosiLength) & 0xFFFFFF) + 8) / 8 : 0;
        int misoBytes = 0 != (user & (1u << 28)) ? (int)((ram.Read(layout.MosiLength + 4) & 0xFFFFFF) + 8) / 8 : 0;
        byte[] mosi = outStarted ? ReadDescriptors(ram.Read(layout.OutLink), mosiBytes) : ReadWords(mosiBytes);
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
            if (inStarted) WriteDescriptors(ram.Read(layout.InLink), miso);
            else WriteWords(miso);
        }
        // OUT_DONE (bit 6), OUT_EOF (bit 7), IN_DONE, and IN_SUC_EOF (bit 5).
        uint dmaRaw = ram.Read(layout.DmaInterruptRaw);
        if (outStarted) dmaRaw |= 3u << 6;
        if (inStarted) dmaRaw |= layout.InDone | 1u << 5;
        ram.Set(layout.DmaInterruptRaw, dmaRaw);
        outStarted = inStarted = false;
        ram.Set(layout.Slave, ram.Read(layout.Slave) | TransDone);
        ++Transfers;
    }

    byte[] ReadWords(int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i && layout.BufferBytes > i; ++i)
            bytes[i] = (byte)(ram.Read(layout.Buffer + (uint)(i & ~3)) >> (8 * (i & 3)));
        return bytes;
    }

    void WriteWords(byte[] data)
    {
        for (int i = 0; data.Length > i && layout.BufferBytes > i; ++i)
        {
            uint at = layout.Buffer + (uint)(i & ~3);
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

/// <summary>Where a general-purpose SPI controller with its own DMA keeps its registers and bits.</summary>
/// <param name="UserBit">SPI_CMD_REG's USR.</param>
/// <param name="User">SPI_USER_REG; SPI_USER1_REG and SPI_USER2_REG follow it.</param>
/// <param name="AddressBitsShift">USER1's USR_ADDR_BITLEN, which runs to bit 31.</param>
/// <param name="AddressLowWord">The address continues in SPI_SLV_WR_STATUS_REG (0x30).</param>
/// <param name="MosiLength">SPI_MOSI_DLEN_REG; SPI_MISO_DLEN_REG follows it.</param>
/// <param name="Slave">SPI_SLAVE_REG, with TRANS_DONE (bit 4) and its interrupt enable (bit 9).</param>
/// <param name="Buffer">SPI_W0_REG.</param>
/// <param name="BufferBytes">The bytes the buffer words hold.</param>
/// <param name="OutLink">SPI_DMA_OUT_LINK_REG.</param>
/// <param name="InLink">SPI_DMA_IN_LINK_REG.</param>
/// <param name="DmaInterruptRaw">SPI_DMA_INT_RAW_REG.</param>
/// <param name="DmaInterruptClear">SPI_DMA_INT_CLR_REG.</param>
/// <param name="InDone">DMA_INT_RAW's IN_DONE.</param>
public sealed record SpiLayout(uint UserBit, uint User, int AddressBitsShift, bool AddressLowWord, uint MosiLength,
    uint Slave, uint Buffer, int BufferBytes, uint OutLink, uint InLink, uint DmaInterruptRaw, uint DmaInterruptClear,
    uint InDone)
{
    /// <summary>The classic ESP32's (ESP-IDF v4.4.7 soc/esp32/include/soc/spi_reg.h).</summary>
    public static readonly SpiLayout Classic = new(1u << 18, 0x1C, 26, true, 0x28, 0x38, 0x80, 64, 0x104, 0x108, 0x114,
        0x11C, 1u << 4);

    /// <summary>The ESP32-S2's (ESP-IDF soc/esp32s2/register/soc/spi_reg.h).</summary>
    public static readonly SpiLayout Esp32S2 = new(1u << 24, 0x18, 27, false, 0x24, 0x30, 0x98, 72, 0x50, 0x54, 0x5C,
        0x64, 1u << 3);
}
