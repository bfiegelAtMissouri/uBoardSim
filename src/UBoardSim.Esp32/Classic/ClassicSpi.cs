// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/spi_reg.h and the transaction sequence of
// components/hal/spi_hal_iram.c and hal/esp32/include/hal/spi_ll.h.

using System.Buffers.Binary;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// One of the classic ESP32's general-purpose SPI controllers (SPI2 at 0x3FF64000, SPI3 at 0x3FF65000) as a master,
/// with its own DMA engine. Setting SPI_CMD_REG's USR bit (18) runs a transaction: the command phase
/// (SPI_USER_REG bit 31; SPI_USER2_REG's length in bits 28 to 31 and value, low byte first, as ESP-IDF swaps it), the
/// address phase (bit 30; SPI_USER1_REG's length in bits 26 to 31, SPI_ADDR_REG most significant byte first), the dummy
/// phase (bit 29; SPI_USER1_REG's length in bits 0 to 7), the
/// MOSI phase (bit 27; SPI_MOSI_DLEN_REG + 1 bits), and the MISO phase (bit 28; SPI_MISO_DLEN_REG + 1 bits), which in
/// full duplex (SPI_USER_REG DOUTDIN, bit 0) is clocked during the MOSI phase and otherwise after it with the line
/// idle high. A phase may have any number of bits; each byte goes most significant bit first, or least with SPI_CTRL_REG's
/// WR_BIT_ORDER and RD_BIT_ORDER. MOSI data comes from the descriptors at SPI_DMA_OUT_LINK_REG when OUTLINK_START (bit 29)
/// was set since
/// the last transaction, else from W0 to W15 (0x80 to 0xBC); MISO data goes to the descriptors at SPI_DMA_IN_LINK_REG
/// when INLINK_START was set, else into W0 to W15. A descriptor (lldesc_t) holds its size, length, EOF and owner bits,
/// buffer address, and next descriptor; the link registers hold its address's low 20 bits, in DRAM at 0x3FF00000.
/// The transaction takes its bits at SPI_CLOCK_REG's rate and the chip select's setup and hold times
/// (<see cref="SpiLayout.Timed"/>), and then SPI_SLAVE_REG's TRANS_DONE (bit 4) is set, the received data is stored, and USR
/// clears; the interrupts are TRANS_DONE with TRANS_INTEN (bit 9) and the DMA engine's. The
/// ESP32-S2's SPI2 and SPI3 work the same way at other offsets and bits (<see cref="SpiLayout.Esp32S2"/>, from ESP-IDF
/// soc/esp32s2/register/soc/spi_reg.h).
/// </summary>
public sealed class ClassicSpi : EspDevice
{
    const uint TransDone = 1u << 4, TransInten = 1u << 9;
    const uint DramBase = 0x3FF0_0000;
    const uint LeastBitFirstOut = 1u << 26, LeastBitFirstIn = 1u << 25;

    readonly SpiLayout layout;
    readonly RegRam ram;
    bool outStarted, inStarted;

    public ClassicSpi(SpiLayout? layout = null)
    {
        this.layout = layout ?? SpiLayout.Classic;
        ram = new RegRam { ResetValues = this.layout.ResetValues };
        ram.ModuleReset();
    }

    protected override void Clear()
    {
        ram.ModuleReset();
        running = null;
        ResetDma();
    }

    /// <summary>Ends the DMA engine's work on both links.</summary>
    public void ResetDma() => outStarted = inStarted = false;

    /// <summary>The device on the bus: given the bytes the controller clocks out, each one's first bit the most significant, the
    /// bytes it receives at the same time. It is asked when the transaction starts.</summary>
    public Func<byte[], byte[]>? Device { get; set; }

    /// <summary>Reads a byte of memory, for DMA.</summary>
    public Func<uint, byte>? ReadMemory { get; set; }

    /// <summary>Writes a byte of memory, for DMA.</summary>
    public Action<uint, byte>? WriteMemory { get; set; }

    public ulong Transfers { get; private set; }

    uint DmaInterrupts => ram.Read(layout.DmaInterruptRaw) & ram.Read(layout.DmaInterruptRaw - 4);

    /// <summary>The controller's interrupt, and in bit 1 its DMA engine's.</summary>
    public override ulong InterruptSources =>
        ((TransDone | TransInten) == (ram.Read(layout.Slave) & (TransDone | TransInten)) ? 1ul : 0) | (0 != DmaInterrupts ? 2ul : 0);

    public override uint Read(uint offset) =>
        0 == offset && null != running ? ram.Read(offset) | layout.UserBit
        : layout.DmaInterruptRaw + 4 == offset ? DmaInterrupts : ram.Read(offset);

    /// <summary>APB ticks one SPI clock takes: 1 with CLK_EQU_SYSCLK (bit 31), else (CLKDIV_PRE + 1) * (CLKCNT_N + 1).
    /// </summary>
    public ulong ClockTicks
    {
        get
        {
            uint clock = ram.Read(0x18);
            return 0 != (clock & (1u << 31)) ? 1 : (((clock >> 18) & 0x1FFF) + 1) * (((clock >> 12) & 0x3F) + 1);
        }
    }

    public override ClockDomain? Clock => layout.Timed ? ClockDomain.Apb : null;

    public override ulong? NextDeadline => null == running ? null : Math.Max(1, ticksLeft);

    public override void Tick(ulong ticks)
    {
        if (null == running) return;
        if (ticksLeft > ticks) ticksLeft -= ticks;
        else Finish();
    }

    /// <summary>The bits the running transaction received, whose data comes in when it ends.</summary>
    bool[]? running;
    ulong ticksLeft;

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset)
        {
            ram.Set(offset, value & ~layout.UserBit);
            if (0 != (value & layout.UserBit) && null == running) Start();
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

    /// <summary>Appends <paramref name="count"/> bits of <paramref name="bytes"/>, each byte from its most significant bit or
    /// its least.</summary>
    static void AppendBits(List<bool> bits, ReadOnlySpan<byte> bytes, int count, bool leastFirst)
    {
        for (int i = 0; count > i; ++i) bits.Add(0 != (bytes[i / 8] & (leastFirst ? 1 << (i % 8) : 0x80 >> (i % 8))));
    }

    static byte[] ToBytes(IReadOnlyList<bool> bits, int start, int count, bool leastFirst)
    {
        var bytes = new byte[(count + 7) / 8];
        for (int i = 0; count > i; ++i)
            if (bits.Count <= start + i || bits[start + i]) bytes[i / 8] |= (byte)(leastFirst ? 1 << (i % 8) : 0x80 >> (i % 8));
        return bytes;
    }

    int DataBits(uint phaseBit, uint lengthRegister) =>
        0 != (ram.Read(layout.User) & phaseBit) ? (int)(ram.Read(lengthRegister) & 0xFFFFFF) + 1 : 0;

    int MisoBits => DataBits(1u << 28, layout.MosiLength + 4);

    void Start()
    {
        uint user = ram.Read(layout.User), user1 = ram.Read(layout.User + 4), user2 = ram.Read(layout.User + 8);
        bool fullDuplex = 0 != (user & 1), leastFirst = 0 != (ram.Read(8) & LeastBitFirstOut);
        var sent = new List<bool>();
        if (0 != (user & (1u << 31))) AppendBits(sent, [(byte)user2, (byte)(user2 >> 8)], (int)(user2 >> 28) + 1, leastFirst);
        int commandBits = sent.Count;
        if (0 != (user & (1u << 30)))
        {
            // The classic chip's address continues in SPI_SLV_WR_STATUS_REG (0x30); the S2's is SPI_ADDR_REG alone.
            var address = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(address, (ulong)ram.Read(0x04) << 32 | (layout.AddressLowWord ? ram.Read(0x30) : 0));
            AppendBits(sent, address, (int)(user1 >> layout.AddressBitsShift) + 1, leastFirst);
        }
        int addressBits = sent.Count - commandBits;
        int dummyBits = 0 != (user & (1u << 29)) ? (int)(user1 & 0xFF) + 1 : 0;
        for (int i = 0; dummyBits > i; ++i) sent.Add(true);
        int prefix = sent.Count, mosiBits = DataBits(1u << 27, layout.MosiLength), misoBits = MisoBits;
        int mosiBytes = (mosiBits + 7) / 8;
        AppendBits(sent, outStarted ? ReadDescriptors(ram.Read(layout.OutLink), mosiBytes) : ReadWords(mosiBytes), mosiBits, leastFirst);
        misoStart = fullDuplex ? prefix : sent.Count;
        while (sent.Count < misoStart + misoBits) sent.Add(true);
        var answer = new List<bool>();
        byte[] received = Device?.Invoke(ToBytes(sent, 0, sent.Count, false)) ?? [];
        AppendBits(answer, received, 8 * received.Length, false);
        running = [.. answer];
        uint dataBits = (uint)(fullDuplex ? Math.Max(mosiBits, misoBits) : 0);
        ticksLeft = ClockTicks * (ulong)(commandBits + dummyBits + addressBits / AddressLines(user) + SelectTicks(user)
            + (fullDuplex ? dataBits : mosiBits / OutputLines(user) + misoBits / InputLines()));
        if (!layout.Timed) Finish();
    }

    int misoStart;

    // The data lines of the phases, by SPI_USER_REG's FWRITE bits and SPI_CTRL_REG's FREAD bits.
    static int AddressLines(uint user) => 0 != (user & (1u << 15)) ? 4 : 0 != (user & (1u << 14)) ? 2 : 1;

    static int OutputLines(uint user) => 0 != (user & (1u << 15 | 1u << 13)) ? 4 : 0 != (user & (1u << 14 | 1u << 12)) ? 2 : 1;

    int InputLines()
    {
        uint control = ram.Read(8);
        return 0 != (control & (1u << 24 | 1u << 20)) ? 4 : 0 != (control & (1u << 23 | 1u << 14)) ? 2 : 1;
    }

    /// <summary>The SPI clocks of the chip select's setup (CS_SETUP, SPI_CTRL2_REG's SETUP_TIME) and hold (CS_HOLD, HOLD_TIME).
    /// </summary>
    int SelectTicks(uint user)
    {
        uint control2 = ram.Read(0x14);
        return (int)((0 != (user & (1u << 5)) ? control2 & 0xF : 0) + (0 != (user & (1u << 4)) ? (control2 >> 4) & 0xF : 0));
    }

    void Finish()
    {
        byte[] miso = ToBytes(running!, misoStart, MisoBits, 0 != (ram.Read(8) & LeastBitFirstIn));
        running = null;
        if (0 < miso.Length)
        {
            if (inStarted) WriteDescriptors(ram.Read(layout.InLink), miso);
            else WriteWords(miso);
        }
        uint dmaRaw = ram.Read(layout.DmaInterruptRaw);
        if (outStarted) dmaRaw |= layout.OutDone;
        if (inStarted) dmaRaw |= layout.InDone;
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
/// <param name="InDone">DMA_INT_RAW's bits for a finished IN link.</param>
/// <param name="OutDone">DMA_INT_RAW's bits for a finished OUT link.</param>
/// <param name="Timed">A transaction takes its time; else it ends as it starts.</param>
public sealed record SpiLayout(uint UserBit, uint User, int AddressBitsShift, bool AddressLowWord, uint MosiLength,
    uint Slave, uint Buffer, int BufferBytes, uint OutLink, uint InLink, uint DmaInterruptRaw, uint DmaInterruptClear,
    uint InDone, uint OutDone, bool Timed, (uint, uint)[] ResetValues)
{
    /// <summary>The reset values of the classic ESP32's spi_reg.h, which all four controllers share: CTRL, CTRL1, CTRL2, CLOCK
    /// (the APB clock), USER, USER1, USER2, PIN, SLAVE (TRANS_INTEN), SLAVE1, CACHE_SCTRL, EXT0, EXT1, DMA_CONF, and DATE.
    /// </summary>
    public static readonly (uint, uint)[] ClassicResetValues =
    [
        (0x08, 0x0020_A400), (0x0C, 0x5FFF_0000), (0x14, 0x11), (0x18, 0x8000_3043), (0x1C, 0x8000_0040), (0x20, 0x5C00_0007),
        (0x24, 0x7000_0000), (0x34, 0x6), (0x38, 0x200), (0x3C, 0x0200_0000), (0x54, 0x15C0_4830), (0xF0, 0x800A_0050),
        (0xF4, 0x800F_0000), (0x100, 0x200), (0x3FC, 0x0160_4270),
    ];

    /// <summary>The classic ESP32's (ESP-IDF v4.4.7 soc/esp32/include/soc/spi_reg.h), with IN_DONE and IN_SUC_EOF, and OUT_DONE,
    /// OUT_EOF, and OUT_TOTAL_EOF.</summary>
    public static readonly SpiLayout Classic = new(1u << 18, 0x1C, 26, true, 0x28, 0x38, 0x80, 64, 0x104, 0x108, 0x114,
        0x11C, 1u << 3 | 1u << 5, 7u << 6, true, ClassicResetValues);

    /// <summary>The ESP32-S2's (ESP-IDF soc/esp32s2/register/soc/spi_reg.h).</summary>
    public static readonly SpiLayout Esp32S2 = new(1u << 24, 0x18, 27, false, 0x24, 0x30, 0x98, 72, 0x50, 0x54, 0x5C,
        0x64, 1u << 3 | 1u << 5, 3u << 6, false, []);
}
