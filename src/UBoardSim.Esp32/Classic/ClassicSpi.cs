// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/spi_reg.h and the transaction sequence of
// components/hal/spi_hal_iram.c and hal/esp32/include/hal/spi_ll.h.

using System.Buffers.Binary;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// One of the classic ESP32's general-purpose SPI controllers (SPI2 at 0x3FF64000, SPI3 at 0x3FF65000) as a master,
/// with its DMA channel (ClassicSpi.Slave.cs has the slave). Setting SPI_CMD_REG's USR bit (18) runs a transaction: the command phase
/// (SPI_USER_REG bit 31; SPI_USER2_REG's length in bits 28 to 31 and value, low byte first, as ESP-IDF swaps it), the
/// address phase (bit 30; SPI_USER1_REG's length in bits 26 to 31, SPI_ADDR_REG most significant byte first), the dummy
/// phase (bit 29; SPI_USER1_REG's length in bits 0 to 7), the
/// MOSI phase (bit 27; SPI_MOSI_DLEN_REG + 1 bits), and the MISO phase (bit 28; SPI_MISO_DLEN_REG + 1 bits), which in
/// full duplex (SPI_USER_REG DOUTDIN, bit 0) is clocked during the MOSI phase and otherwise after it with the line
/// idle high. A phase may have any number of bits; each byte goes most significant bit first, or least with SPI_CTRL_REG's
/// WR_BIT_ORDER and RD_BIT_ORDER. The bytes of a buffer word go from the lowest, or with SPI_USER_REG's WR_BYTE_ORDER (11) and
/// RD_BYTE_ORDER (10) from the highest, as the command's two do; the address and the data of DMA keep their order. MOSI data comes from the descriptors at SPI_DMA_OUT_LINK_REG when OUTLINK_START (bit 29)
/// was set since
/// the last transaction, else from W0 to W15 (0x80 to 0xBC), or W8 to W15 with USR_MOSI_HIGHPART; MISO data goes to the descriptors at SPI_DMA_IN_LINK_REG
/// when INLINK_START was set, else into W0 to W15, or W8 to W15 with USR_MISO_HIGHPART. A descriptor (lldesc_t) holds its size, length, EOF and owner bits,
/// buffer address, and next descriptor; the link registers hold its address's low 20 bits, in DRAM at 0x3FF00000.
/// The transaction takes its bits at SPI_CLOCK_REG's rate and the chip select's setup and hold times
/// (<see cref="SpiLayout.Timed"/>), and then SPI_SLAVE_REG's TRANS_DONE (bit 4) is set, the received data is stored, and USR
/// clears; the interrupts are TRANS_DONE with TRANS_INTEN (bit 9) and the DMA engine's. The
/// ESP32-S2's SPI2 and SPI3 work the same way at other offsets and bits (<see cref="SpiLayout.Esp32S2"/>, from ESP-IDF
/// soc/esp32s2/register/soc/spi_reg.h).
/// </summary>
public sealed partial class ClassicSpi : EspDevice
{
    const uint TransDone = 1u << 4, InterruptBits = 0x1F;
    const int InterruptEnables = 5;
    const uint OperationCount = 0xFu << 23, SlaveReadOnly = 0x3FFu << 17;
    const uint WriteBigEndian = 1u << 11, ReadBigEndian = 1u << 10, MosiHighPart = 1u << 25, MisoHighPart = 1u << 24;
    const uint DmaConfig = 0x100, OutReset = 1u << 3, InReset = 1u << 2;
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
        answer = null;
        keptSelected = onLines = false;
        ResetDma();
        FollowSlaveLines();
        if (null != gpio) ReportLines(0);
    }

    /// <summary>Whether DPORT_SPI_DMA_CHAN_SEL gives the controller a DMA channel; without one its links move nothing.</summary>
    public Func<bool> HasDmaChannel { get; set; } = () => true;

    bool OutByDma => outStarted && HasDmaChannel();
    bool InByDma => inStarted && HasDmaChannel();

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
        (0 != (ram.Read(layout.Slave) & ram.Read(layout.Slave) >> InterruptEnables & Interrupts) ? 1ul : 0) | (0 != DmaInterrupts ? 2ul : 0);

    /// <summary>SPI_SLAVE_REG's interrupts: TRANS_DONE, and on the classic chip the slave's four in half duplex too.</summary>
    uint Interrupts => layout.HasSlave ? InterruptBits : TransDone;

    public override uint Read(uint offset) =>
        0 == offset && (Running || armed) ? ram.Read(offset) | layout.UserBit
        : layout.DmaInterruptRaw + 4 == offset ? DmaInterrupts : ram.Read(offset);

    /// <summary>APB ticks one SPI clock takes by SPI_CLOCK_REG: 1 with CLK_EQU_SYSCLK (bit 31), else (CLKDIV_PRE + 1) *
    /// (CLKCNT_N + 1).</summary>
    public static uint ClockDivider(uint clock) =>
        0 != (clock & (1u << 31)) ? 1 : (((clock >> 18) & 0x1FFF) + 1) * (((clock >> 12) & 0x3F) + 1);

    public override ClockDomain? Clock => layout.Timed ? ClockDomain.Apb : null;

    // What drives an input may answer an edge of the transaction, so each one is an event of its own while the inputs are sampled.
    public override ulong? NextDeadline => SlaveMode ? SlaveDeadline
        : !Running ? null : (ulong)Math.Max(1, Math.Ceiling((onLines && null != sampled ? Math.Min(TimeOf(nextStep), deselectAt) : deselectAt) - passed));

    public override void Tick(ulong ticks)
    {
        if (SlaveMode) SlaveTick(ticks);
        if (!Running) return;
        passed += ticks;
        if (onLines) TakeStepsTo(passed);
        if (deselectAt > passed) return;
        double age = passed - deselectAt;
        Finish();
        EndOnLines(age);
    }

    /// <summary>The bits a device sends during the running transaction, whose data comes in when it ends; null between transactions.
    /// </summary>
    bool[]? answer;
    bool Running => null != answer;

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset)
        {
            ram.Set(offset, value & ~layout.UserBit);
            if (0 == (value & layout.UserBit) || Running) return WriteEffect.None;
            if (SlaveMode) Arm();
            else Start();
        }
        else if (layout.OutLink == offset || layout.InLink == offset)
        {
            bool started = 0 != (value & (1u << 29)) || (0 == (value & (1u << 28)) && (layout.OutLink == offset ? outStarted : inStarted));
            if (layout.OutLink == offset) outStarted = started;
            else inStarted = started;
            ram.Set(offset, value & 0xFFFFF);
        }
        else if (layout.DmaInterruptClear == offset) ram.Set(layout.DmaInterruptRaw, ram.Read(layout.DmaInterruptRaw) & ~value);
        else if (layout.HasSlave && layout.Slave == offset) WriteSlave(value);
        else
        {
            ram.Set(offset, value);
            if (layout.HasSlave && DmaConfig == offset)
            {
                outStarted &= 0 == (value & OutReset);
                inStarted &= 0 == (value & InReset);
            }
            // The idle levels of the clock and the chip selects are in PIN.
            if (Pin == offset && Watched) ReportLines(0);
        }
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
        sent.Clear();
        if (0 != (user & (1u << 31)))
            AppendBits(sent, 0 == (user & WriteBigEndian) ? [(byte)user2, (byte)(user2 >> 8)] : [(byte)(user2 >> 8), (byte)user2],
                (int)(user2 >> 28) + 1, leastFirst);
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
        AppendBits(sent, OutByDma ? ReadDescriptors(ram.Read(layout.OutLink), mosiBytes)
            : ReadWords(mosiBytes, MosiHighPart), mosiBits, leastFirst);
        misoStart = fullDuplex ? prefix : sent.Count;
        while (sent.Count < misoStart + misoBits) sent.Add(true);
        LayPhases(user, commandBits, addressBits, dummyBits, mosiBits, misoBits);
        answer = [];
        if (layout.Timed) StartOnLines();
        var received = new List<bool>();
        byte[] bytes = Device?.Invoke(ToBytes(sent, 0, sent.Count, false)) ?? [];
        AppendBits(received, bytes, 8 * bytes.Length, false);
        answer = [.. received];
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

    void Finish()
    {
        bool leastFirst = 0 != (ram.Read(8) & LeastBitFirstIn);
        byte[] miso = null != sampled ? ToBytes(sampled, 0, MisoBits, leastFirst) : ToBytes(answer!, misoStart, MisoBits, leastFirst);
        answer = null;
        sampled = null;
        if (0 < miso.Length)
        {
            if (InByDma) WriteDescriptors(ram.Read(layout.InLink), miso);
            else WriteWords(miso, MisoHighPart);
        }
        RaiseDone(OutByDma, InByDma, TransDone);
    }

    /// <summary>A transaction has ended: raises its interrupts and the links' that it used, and counts it.</summary>
    void RaiseDone(bool outDone, bool inDone, uint interrupts)
    {
        uint dmaRaw = ram.Read(layout.DmaInterruptRaw);
        if (outDone) dmaRaw |= layout.OutDone;
        if (inDone) dmaRaw |= layout.InDone;
        ram.Set(layout.DmaInterruptRaw, dmaRaw);
        outStarted = inStarted = false;
        uint slave = ram.Read(layout.Slave) | interrupts;
        if (layout.HasSlave) slave = slave & ~OperationCount | slave + (1u << 23) & OperationCount;
        ram.Set(layout.Slave, slave);
        ++Transfers;
    }

    /// <summary>The buffer word's place and the shift of byte <paramref name="i"/> of a transfer, or null past the buffer.</summary>
    (uint At, int Shift)? BufferPlace(int i, uint highPart, uint bigEndian)
    {
        uint user = ram.Read(layout.User);
        int at = i + (0 != (user & highPart) ? 32 : 0);
        if (layout.BufferBytes <= at) return null;
        return (layout.Buffer + (uint)(at & ~3), 8 * (0 != (user & bigEndian) ? 3 - (at & 3) : at & 3));
    }

    /// <summary>Bytes to send from the buffer words, from W8 on if SPI_USER_REG's bit <paramref name="highPart"/> is set.</summary>
    byte[] ReadWords(int count, uint highPart)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i && BufferPlace(i, highPart, WriteBigEndian) is var (at, shift); ++i) bytes[i] = (byte)(ram.Read(at) >> shift);
        return bytes;
    }

    void WriteWords(byte[] data, uint highPart)
    {
        for (int i = 0; data.Length > i && BufferPlace(i, highPart, ReadBigEndian) is var (at, shift); ++i)
            ram.Set(at, (ram.Read(at) & ~(0xFFu << shift)) | (uint)data[i] << shift);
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
    /// descriptor's length, giving it back to the CPU (owner 0), and marking the last one EOF. A transfer that was cut short
    /// (<paramref name="ends"/> false) leaves the descriptor it had not filled with the DMA engine.</summary>
    void WriteDescriptors(uint link, byte[] data, bool ends = true)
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
            bool last = data.Length <= at && ends;
            if (!last && size > take) return;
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
/// <param name="HasSlave">SLAVE_MODE makes the controller a slave on its lines, with the classic chip's slave registers.</param>
public sealed record SpiLayout(uint UserBit, uint User, int AddressBitsShift, bool AddressLowWord, uint MosiLength,
    uint Slave, uint Buffer, int BufferBytes, uint OutLink, uint InLink, uint DmaInterruptRaw, uint DmaInterruptClear,
    uint InDone, uint OutDone, bool Timed, bool HasSlave, (uint, uint)[] ResetValues)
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
        0x11C, 1u << 3 | 1u << 5, 7u << 6, true, true, ClassicResetValues);

    /// <summary>The ESP32-S2's (ESP-IDF soc/esp32s2/register/soc/spi_reg.h).</summary>
    public static readonly SpiLayout Esp32S2 = new(1u << 24, 0x18, 27, false, 0x24, 0x30, 0x98, 72, 0x50, 0x54, 0x5C,
        0x64, 1u << 3 | 1u << 5, 3u << 6, false, false, []);
}
