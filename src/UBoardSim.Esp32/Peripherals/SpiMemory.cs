// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/spi_mem.rs, sha.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The SPI memory controller: SPI1 runs commands against the flash on CS0 and the PSRAM on CS1; SPI0 is the cache's
/// path, whose command bit does nothing. The flash is a quad SPI chip (JEDEC ID 20 40 log2(size)); the PSRAM answers
/// the AP Memory quad commands (read ID 0x9F) and octal commands (mode register read 0x4040 and write 0xC0C0, sync read
/// 0x0000 and write 0x8080), with mode register 2's density following the PSRAM's size
/// (<see cref="OctalDensityRegister"/>). Erases and programs need the flash's write-enable latch. With a
/// <see cref="FlashChip"/> that has times, the flash is busy (status bit 0, WIP) while it erases and programs, when it
/// answers nothing but status reads, and SPI1's command bit stays set for as long as the transaction's clocks take. What
/// a command reads or writes moves when the transaction starts.
/// </summary>
public sealed class SpiMemory : EspDevice
{
    public readonly RegRam Registers = new();
    readonly uint[] w = new uint[16];
    const uint WriteInProgress = 1, WriteEnabled = 2;
    const double TicksPerMicrosecond = 16;
    readonly bool isSpi1;
    readonly FlashChip chip;
    uint pendingCommand;
    uint status = 0x200;
    /// <summary>SPI_MEM_RD_STATUS: the flash's status when the controller last read it.</summary>
    uint statusRead = 0x200;
    uint runningCommand;
    ulong now, commandEnds, flashReady;
    public byte[] Jedec;
    readonly byte[] psramModeRegisters = [0x09, 0x0D, 0x8B, 0x00, 0x20, 0, 0, 0, 0x03];

    /// <param name="isSpi1">Whether this is SPI1, which runs commands.</param>
    /// <param name="chip">The flash on CS0, or null for <see cref="FlashChip.Untimed"/>.</param>
    public SpiMemory(bool isSpi1, FlashChip? chip = null)
    {
        this.isSpi1 = isSpi1;
        this.chip = chip ?? FlashChip.Untimed;
        Jedec = [this.chip.Manufacturer, this.chip.MemoryType, 0x17];
        if (isSpi1)
        {
            Registers.Set(0x18, 1u << 31);
            Registers.Set(0x20, 7u << 28);
        }
    }

    /// <summary>Whether the address register is MSB-aligned, as on the classic ESP32: a user command's address is the
    /// first of its address bits (the flash sees the top 24 of them), and a dedicated flash command's is bits 0 to
    /// 23.</summary>
    public bool AddressMsbAligned { get; init; }

    /// <summary>How many 80 MHz clocks an SPI clock takes, from the clock register; null for SPI_MEM_CLOCK's fields.</summary>
    public Func<uint, uint>? ClockDivider { get; init; }

    /// <summary>What the status register's copy reads before the controller has read the flash's.</summary>
    public uint StatusReadAtReset { init => statusRead = value; }

    /// <summary>Sets the flash size the JEDEC ID reports.</summary>
    public void SetFlashSize(int bytes) => Jedec = [chip.Manufacturer, chip.MemoryType, (byte)System.Numerics.BitOperations.TrailingZeroCount(bytes)];

    /// <summary>The fixed 16 MHz clock, since the flash's times do not follow the CPU's; none for SPI0 or a flash without
    /// times.</summary>
    public override ClockDomain? Clock => isSpi1 && chip.IsTimed ? ClockDomain.Systimer : null;

    public override void Tick(ulong ticks) => now += ticks;

    /// <summary>The flash's status register, with WIP while it erases or programs.</summary>
    uint Status => flashReady > now ? status | WriteInProgress | WriteEnabled : status;

    /// <summary>Whether the flash takes an erase or a program now: the write-enable latch is set. Taking it clears the
    /// latch.</summary>
    bool TakeWriteEnable()
    {
        bool enabled = 0 != (status & WriteEnabled);
        status &= ~WriteEnabled;
        return enabled;
    }

    void Busy(double microseconds) => flashReady = Math.Max(now, commandEnds) + (ulong)(microseconds * TicksPerMicrosecond);

    /// <summary>The time a transaction takes on SPI1's lines, in ticks: SPI_MEM_CLOCK divides the 80 MHz core clock;
    /// SPI_MEM_CTRL's FREAD bits (reads) and SPI_MEM_USER's FWRITE bits (writes) give the address and data more
    /// lines.</summary>
    ulong TransactionTicks(uint command, int misoBytes, int mosiBytes)
    {
        uint clock = Registers.Read(0x14), control = Registers.Read(0x8), user = Registers.Read(0x18), user1 = Registers.Read(0x1C);
        uint divider = ClockDivider?.Invoke(clock) ?? (0 != (clock >> 31) ? 1 : ((clock >> 16) & 0xFF) + 1);
        int addressBits = (int)((user1 >> 26) & 0x3F) + 1;
        bool isUser = 0 != (command & (1u << 18));
        bool reads = isUser ? 0 != (user & (1u << 28)) : 0 != (command & ((1u << 31) | (1u << 28) | (1u << 27)));
        bool writes = isUser ? 0 != (user & (1u << 27)) : 0 != (command & (1u << 25));
        bool addresses = isUser ? 0 != (user & (1u << 30)) : 0 != (command & ((1u << 31) | (1u << 25) | (1u << 24) | (1u << 23)));
        int addressLines = 1, dataLines = 1;
        if (reads && 0 != (control & (1u << 13)))
        {
            addressLines = 0 != (control & (1u << 24)) ? 4 : 0 != (control & (1u << 23)) ? 2 : 1;
            dataLines = 0 != (control & ((1u << 24) | (1u << 20))) ? 4 : 0 != (control & ((1u << 23) | (1u << 14))) ? 2 : 1;
        }
        else if (writes)
        {
            addressLines = 0 != (user & (1u << 15)) ? 4 : 0 != (user & (1u << 14)) ? 2 : 1;
            dataLines = 0 != (user & ((1u << 15) | (1u << 13))) ? 4 : 0 != (user & ((1u << 14) | (1u << 12))) ? 2 : 1;
        }
        int clocks = 8;
        if (addresses) clocks += addressBits / addressLines;
        if (isUser && 0 != (user & (1u << 29))) clocks += (int)(user1 & 0x3F) + 1;
        if (reads) clocks += misoBytes * 8 / dataLines;
        if (writes) clocks += mosiBytes * 8 / dataLines;
        return (ulong)Math.Round(clocks * divider * TicksPerMicrosecond / 80);
    }

    /// <summary>The bits of this controller's registers that read 0 whatever is written, by offset.</summary>
    public IReadOnlyDictionary<uint, uint> Missing { get; init; } = new Dictionary<uint, uint>();

    public override bool IsQuiet(uint offset, bool write) => !write;

    public override uint Read(uint offset) => ReadWhole(offset) & ~Missing.GetValueOrDefault(offset);

    uint ReadWhole(uint offset)
    {
        if (0x58 <= offset && 0x94 >= offset) return w[(offset - 0x58) / 4];
        return offset switch
        {
            0x0 => commandEnds > now ? runningCommand : 0,
            0x2C => statusRead,
            0x54 => 0,
            0xA4 => 0,
            0x3FC => 0x0210_1040,
            _ => Registers.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset)
        {
            pendingCommand = value;
            return isSpi1 && 0 != (value & 0xFFFF_0003) ? WriteEffect.SpiExecute : WriteEffect.None;
        }
        if (0x2C == offset) return WriteEffect.None;
        if (0x58 <= offset && 0x94 >= offset) w[(offset - 0x58) / 4] = value;
        else Registers.Set(offset, value);
        return WriteEffect.None;
    }

    byte[] WBytes(int n)
    {
        var bytes = new byte[n];
        for (int i = 0; n > i; ++i) bytes[i] = (byte)(w[(i / 4) & 15] >> (i % 4 * 8));
        return bytes;
    }

    void SetWBytes(ReadOnlySpan<byte> data)
    {
        Array.Clear(w);
        for (int i = 0; data.Length > i && 64 > i; ++i) w[i / 4] |= (uint)data[i] << (i % 4 * 8);
    }

    void Fill(int count, byte value) => SetWBytes(Enumerable.Repeat(value, count).ToArray());

    /// <summary>Erases the <paramref name="size"/> bytes around <paramref name="address"/>. Returns whether the flash took
    /// the command.</summary>
    bool Erase(byte[] flash, int address, int size)
    {
        if (!TakeWriteEnable()) return false;
        int start = Math.Min(address & ~(size - 1), flash.Length);
        Span<byte> erased = flash.AsSpan(start, Math.Min(size, flash.Length - start));
        bool isBlank = !erased.ContainsAnyExcept((byte)0xFF);
        erased.Fill(0xFF);
        Busy(0x1000 == size
            ? isBlank ? chip.BlankSectorErase : chip.SectorErase
            : (isBlank ? chip.BlankBlockErase : chip.BlockErase) * size / 0x10000);
        return true;
    }

    /// <summary>Programs <paramref name="data"/>, which can only clear bits. Returns whether the flash took the command.
    /// </summary>
    bool Program(byte[] flash, uint address, byte[] data)
    {
        if (!TakeWriteEnable()) return false;
        for (int i = 0; data.Length > i; ++i)
            if (flash.Length > address + (long)i) flash[address + i] &= data[i];
        Busy(chip.ProgramBase + chip.ProgramPerByte * data.Length);
        return true;
    }

    /// <summary>Runs the pending command against the flash and PSRAM arrays. Returns whether the flash changed.
    /// </summary>
    public bool Execute(byte[] flash, byte[] psram)
    {
        uint command = pendingCommand;
        pendingCommand = 0;
        uint user = Registers.Read(0x18), user1 = Registers.Read(0x1C), user2 = Registers.Read(0x20);
        uint addressRegister = Registers.Read(0x4);
        int misoBytes = ((int)(Registers.Read(0x28) & 0x3FF) + 8) / 8;
        int mosiBytes = ((int)(Registers.Read(0x24) & 0x3FF) + 8) / 8;
        uint addressBits = ((user1 >> 26) & 0x3F) + 1;
        uint address = AddressMsbAligned
            ? (24 <= addressBits ? addressRegister >> 8 : addressRegister >> (int)(32 - addressBits))
            : 24 < addressBits ? addressRegister : addressRegister & 0xFF_FFFF;
        // Dedicated flash commands take the address from bits 0 to 23 on the classic ESP32.
        uint fixedAddress = AddressMsbAligned ? addressRegister & 0xFF_FFFF : address;
        byte FlashByte(long x) => flash.Length > x ? flash[x] : (byte)0xFF;
        byte[] FlashRead(uint a, int n) => Enumerable.Range(0, n).Select(i => FlashByte(a + (long)i)).ToArray();
        uint misc = Registers.Read(0x34);
        if (chip.IsTimed)
        {
            runningCommand = command;
            commandEnds = now + TransactionTicks(command, misoBytes, mosiBytes);
        }
        bool hasMiso = 0 != (user & (1u << 28));
        bool hasMosi = 0 != (user & (1u << 27));
        if (0 != (command & (1u << 18)) && 0 != (misc & 1) && 0 == (misc & 2))
        {
            ExecutePsram(user2 & 0xFFFF, address, hasMiso, hasMosi, misoBytes, mosiBytes, psram);
            return false;
        }
        if (0 != (command & (1u << 18)))
        {
            byte c = 0 != (user & (1u << 31)) ? (byte)(user2 & 0xFF) : (byte)0;
            uint eraseAddress = address;
            if (hasMosi && 24 > addressBits)
                foreach (byte b in WBytes((int)((24 - addressBits) / 8))) eraseAddress = (eraseAddress << 8) | b;
            if (flashReady > now && 0x05 != c && 0x35 != c && 0x15 != c)
            {
                if (hasMiso) Fill(misoBytes, 0);
                return false;
            }
            switch (c)
            {
                case 0x03: case 0x0B: case 0x3B: case 0x6B: case 0xBB: case 0xEB:
                    SetWBytes(FlashRead(address, misoBytes));
                    break;
                case 0x9F: SetWBytes(Jedec); break;
                case 0x05: SetWBytes([(byte)Status]); break;
                case 0x35: SetWBytes([(byte)(status >> 8)]); break;
                case 0x06: status |= WriteEnabled; break;
                case 0x04: case 0x01: case 0x31: case 0x11: status &= ~WriteEnabled; break;
                case 0x15: SetWBytes([0]); break;
                case 0x02: case 0x32: case 0x38: return Program(flash, address, WBytes(mosiBytes));
                case 0x20: return Erase(flash, (int)eraseAddress, 0x1000);
                case 0x52: return Erase(flash, (int)eraseAddress, 0x8000);
                case 0xD8: return Erase(flash, (int)eraseAddress, 0x10000);
                case 0xC7: case 0x60: return Erase(flash, 0, flash.Length);
                default: if (hasMiso) Fill(misoBytes, 0); break;
            }
            return false;
        }
        address = fixedAddress;
        if (0 != (command & (1u << 27))) statusRead = Status;
        if (flashReady > now) return false;
        bool changed = false;
        if (0 != (command & (1u << 31))) SetWBytes(FlashRead(address, misoBytes));
        if (0 != (command & (1u << 28))) SetWBytes(Jedec);
        if (0 != (command & (1u << 30))) status |= WriteEnabled;
        if (0 != (command & ((1u << 29) | (1u << 26)))) status &= ~WriteEnabled;
        if (0 != (command & (1u << 25)))
        {
            int count = 0 != addressRegister >> 24 ? (int)(addressRegister >> 24) : mosiBytes;
            changed = Program(flash, address & 0xFF_FFFF, WBytes(count));
        }
        if (0 != (command & (1u << 24))) changed = Erase(flash, (int)address, 0x1000);
        if (0 != (command & (1u << 23))) changed = Erase(flash, (int)address, 0x10000);
        if (0 != (command & (1u << 22))) changed = Erase(flash, 0, flash.Length);
        return changed;
    }

    /// <summary>
    /// The octal PSRAM's mode register 2 for a PSRAM of <paramref name="bytes"/>: the reset value's generation and
    /// good-die bits with the density code (bits 0 to 2) ESP-IDF's octal driver reads the size from (1 for 4 MB, 3 for
    /// 8 MB, 5 for 16 MB, 7 for 32 MB). Other sizes, such as the 2 MB of a quad PSRAM, keep the reset value's code.
    /// </summary>
    public byte OctalDensityRegister(int bytes) => bytes switch
    {
        4 << 20 => (byte)(psramModeRegisters[2] & ~7 | 1),
        8 << 20 => (byte)(psramModeRegisters[2] & ~7 | 3),
        16 << 20 => (byte)(psramModeRegisters[2] & ~7 | 5),
        32 << 20 => (byte)(psramModeRegisters[2] & ~7 | 7),
        _ => psramModeRegisters[2],
    };

    void ExecutePsram(uint command, uint address, bool hasMiso, bool hasMosi, int misoBytes, int mosiBytes, byte[] psram)
    {
        if (0 == psram.Length)
        {
            if (hasMiso) Fill(misoBytes, 0xFF);
            return;
        }
        switch (command)
        {
            case 0x9F:
            {
                byte? density = psram.Length switch { 0x200000 => 0x02, 0x400000 => 0x22, 0x800000 => 0x42, _ => null };
                if (null == density) Fill(misoBytes, 0xFF);
                else SetWBytes(new byte[] { 0x0D, 0x5D, density.Value }.AsSpan(0, Math.Min(3, misoBytes)));
                break;
            }
            case 0x4040:
            {
                int index = (int)(address & 0xF);
                SetWBytes(Enumerable.Range(0, misoBytes)
                    .Select(k => 2 == index + k ? OctalDensityRegister(psram.Length)
                        : psramModeRegisters.Length > index + k ? psramModeRegisters[index + k] : (byte)0).ToArray());
                break;
            }
            case 0xC0C0:
            {
                byte[] data = WBytes(mosiBytes);
                int index = (int)(address & 0xF);
                for (int k = 0; data.Length > k; ++k)
                    if (0 == index + k || 8 == index + k) psramModeRegisters[index + k] = data[k];
                break;
            }
            case 0x02: case 0x38: case 0x8080:
            {
                byte[] data = WBytes(mosiBytes);
                for (int k = 0; data.Length > k; ++k)
                    if (psram.Length > address + (long)k) psram[address + k] = data[k];
                break;
            }
            case 0x03: case 0x0B: case 0xEB: case 0x0000:
                SetWBytes(Enumerable.Range(0, misoBytes)
                    .Select(k => psram.Length > address + (long)k ? psram[address + k] : (byte)0).ToArray());
                break;
            default:
                if (hasMiso) Fill(misoBytes, 0);
                break;
        }
    }
}

/// <summary>
/// The SHA accelerator: SHA-1, SHA-224, SHA-256, SHA-384, SHA-512, SHA-512/224, and SHA-512/256 (MODE 0 to 6). In
/// register mode START (from the initial hash) or CONTINUE (from H_MEM) hashes the block in M_MEM. In DMA mode
/// DMA_START or DMA_CONTINUE hashes DMA_BLOCK_NUM blocks that the chip moves from the GDMA OUT channel bound to the
/// SHA (trigger 7; see <see cref="Esp32S3Bus"/>) and raises the interrupt. SHA-512/t (MODE 7) is not modeled.
/// </summary>
public sealed class Sha : EspDevice
{
    readonly RegRam ram = new();
    uint mode = 2;
    readonly uint[] h = new uint[16];
    readonly uint[] m = new uint[32];
    uint blockCount;
    bool interrupt;
    bool fromInitial;

    /// <summary>The APB ticks that a block from the message registers takes, by MODE; none by default.</summary>
    public Func<uint, ulong>? BlockTime { get; init; }

    /// <summary>The APB ticks that blocks by DMA take, by MODE and their number; none by default.</summary>
    public Func<uint, int, ulong>? DmaTime { get; init; }

    readonly EngineTimer timer = new();

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks) => timer.Tick(ticks);

    public override bool KeepsDeadline => true;

    public override ulong? NextDeadline => timer.Deadline;

    protected override void Clear()
    {
        ram.ModuleReset();
        (mode, blockCount) = (2, 0);
        Array.Clear(h);
        Array.Clear(m);
        interrupt = false;
        timer.Cancel();
        DmaBytesPending = null;
    }

    /// <summary>Bytes a DMA-mode operation waits to read, or null.</summary>
    public int? DmaBytesPending { get; private set; }

    public override ulong InterruptSources => interrupt && 0 != (ram.Read(0x28) & 1) ? 1ul : 0ul;

    int BlockBytes => 3 <= mode ? 128 : 64;

    /// <summary>Works on the blocks of a DMA-mode operation; called by the bus with the bytes from the OUT channel.</summary>
    public void RunDma(byte[] data)
    {
        DmaBytesPending = null;
        timer.Start(DmaTime?.Invoke(mode, data.Length / BlockBytes) ?? 0, () => Hash(data));
    }

    void Hash(ReadOnlySpan<byte> data)
    {
        if (fromInitial) Initialize();
        for (int at = 0; data.Length >= at + BlockBytes; at += BlockBytes)
        {
            for (int i = 0; BlockBytes / 4 > i; ++i) m[i] = BitConverter.ToUInt32(data[(at + 4 * i)..]);
            Compress(m);
        }
        interrupt = true;
    }

    void Initialize()
    {
        Array.Clear(h);
        switch (mode)
        {
            case 0: new uint[] { 0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476, 0xC3D2E1F0 }.CopyTo(h, 0); break;
            case 1: new uint[] { 0xC1059ED8, 0x367CD507, 0x3070DD17, 0xF70E5939, 0xFFC00B31, 0x68581511, 0x64F98FA7, 0xBEFA4FA4 }.CopyTo(h, 0); break;
            case 2: new uint[] { 0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19 }.CopyTo(h, 0); break;
            case 5:
                SetH64([0x8C3D37C819544DA2, 0x73E1996689DCD4D6, 0x1DFAB7AE32FF9C82, 0x679DD514582F9FCF,
                    0x0F6D2B697BD44DA8, 0x77E36F7304C48942, 0x3F9D85A86A1D36C8, 0x1112E6AD91D692A1]);
                break;
            case 6:
                SetH64([0x22312194FC2BF72C, 0x9F555FA3C84C64C2, 0x2393B86B6F53B151, 0x963877195940EABD,
                    0x96283EE2A88EFFE3, 0xBE5E1E2553863992, 0x2B0199FC2C85B8AA, 0x0EB72DDC81C52CA2]);
                break;
            case 3:
                SetH64([0xCBBB9D5DC1059ED8, 0x629A292A367CD507, 0x9159015A3070DD17, 0x152FECD8F70E5939,
                    0x67332667FFC00B31, 0x8EB44A8768581511, 0xDB0C2E0D64F98FA7, 0x47B5481DBEFA4FA4]);
                break;
            default:
                SetH64([0x6A09E667F3BCC908, 0xBB67AE8584CAA73B, 0x3C6EF372FE94F82B, 0xA54FF53A5F1D36F1,
                    0x510E527FADE682D1, 0x9B05688C2B3E6C1F, 0x1F83D9ABFB41BD6B, 0x5BE0CD19137E2179]);
                break;
        }
    }

    void SetH64(ulong[] values)
    {
        for (int i = 0; 8 > i; ++i)
        {
            h[2 * i] = (uint)(values[i] >> 32);
            h[2 * i + 1] = (uint)values[i];
        }
    }

    /// <summary>Works on the block in the message registers as it is now: the ESP32-C3's and ESP32-C6's mask ROMs write the next one
    /// while the engine is busy.</summary>
    void StartBlock()
    {
        uint[] block = [.. m];
        timer.Start(BlockTime?.Invoke(mode) ?? 0, () => Compress(block));
    }

    void Compress(uint[] block)
    {
        if (3 <= mode)
        {
            var w = new ulong[16];
            for (int j = 0; 16 > j; ++j)
                w[j] = ((ulong)System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(block[2 * j]) << 32)
                    | System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(block[2 * j + 1]);
            var state = new ulong[8];
            for (int i = 0; 8 > i; ++i) state[i] = ((ulong)h[2 * i] << 32) | h[2 * i + 1];
            ShaCompression.Sha512(state, w);
            SetH64(state);
        }
        else
        {
            var w = new uint[16];
            for (int i = 0; 16 > i; ++i) w[i] = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(block[i]);
            if (0 == mode) ShaCompression.Sha1(h, w);
            else ShaCompression.Sha256(h, w);
        }
    }

    public override uint Read(uint offset)
    {
        if (0x40 <= offset && 0x7C >= offset) return System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(h[(offset - 0x40) / 4]);
        if (0x80 <= offset && 0xFC >= offset) return m[(offset - 0x80) / 4];
        return offset switch
        {
            0x0 => mode,
            0xC => blockCount,
            0x18 => timer.Busy || null != DmaBytesPending ? 1u : 0,
            0x2C => 0x2019_0402,
            _ => ram.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x40 <= offset && 0x7C >= offset) h[(offset - 0x40) / 4] = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value);
        else if (0x80 <= offset && 0xFC >= offset) m[(offset - 0x80) / 4] = value;
        else if (0 == offset) mode = value & 7;
        else if (0xC == offset) blockCount = value & 0x3F;
        else if (0x10 == offset)
        {
            Initialize();
            StartBlock();
        }
        else if (0x14 == offset) StartBlock();
        else if (0x1C == offset || 0x20 == offset)
        {
            fromInitial = 0x1C == offset;
            DmaBytesPending = (int)blockCount * BlockBytes;
        }
        else if (0x24 == offset) interrupt = false;
        else ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>The SHA-1, SHA-256, and SHA-512 compression functions (FIPS 180-4).</summary>
static class ShaCompression
{
    static uint R(uint x, int n) => System.Numerics.BitOperations.RotateRight(x, n);

    static ulong R(ulong x, int n) => System.Numerics.BitOperations.RotateRight(x, n);

    static readonly uint[] K256 =
    [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ];

    static readonly ulong[] K512 =
    [
        0x428a2f98d728ae22, 0x7137449123ef65cd, 0xb5c0fbcfec4d3b2f, 0xe9b5dba58189dbbc, 0x3956c25bf348b538,
        0x59f111f1b605d019, 0x923f82a4af194f9b, 0xab1c5ed5da6d8118, 0xd807aa98a3030242, 0x12835b0145706fbe,
        0x243185be4ee4b28c, 0x550c7dc3d5ffb4e2, 0x72be5d74f27b896f, 0x80deb1fe3b1696b1, 0x9bdc06a725c71235,
        0xc19bf174cf692694, 0xe49b69c19ef14ad2, 0xefbe4786384f25e3, 0x0fc19dc68b8cd5b5, 0x240ca1cc77ac9c65,
        0x2de92c6f592b0275, 0x4a7484aa6ea6e483, 0x5cb0a9dcbd41fbd4, 0x76f988da831153b5, 0x983e5152ee66dfab,
        0xa831c66d2db43210, 0xb00327c898fb213f, 0xbf597fc7beef0ee4, 0xc6e00bf33da88fc2, 0xd5a79147930aa725,
        0x06ca6351e003826f, 0x142929670a0e6e70, 0x27b70a8546d22ffc, 0x2e1b21385c26c926, 0x4d2c6dfc5ac42aed,
        0x53380d139d95b3df, 0x650a73548baf63de, 0x766a0abb3c77b2a8, 0x81c2c92e47edaee6, 0x92722c851482353b,
        0xa2bfe8a14cf10364, 0xa81a664bbc423001, 0xc24b8b70d0f89791, 0xc76c51a30654be30, 0xd192e819d6ef5218,
        0xd69906245565a910, 0xf40e35855771202a, 0x106aa07032bbd1b8, 0x19a4c116b8d2d0c8, 0x1e376c085141ab53,
        0x2748774cdf8eeb99, 0x34b0bcb5e19b48a8, 0x391c0cb3c5c95a63, 0x4ed8aa4ae3418acb, 0x5b9cca4f7763e373,
        0x682e6ff3d6b2b8a3, 0x748f82ee5defb2fc, 0x78a5636f43172f60, 0x84c87814a1f0ab72, 0x8cc702081a6439ec,
        0x90befffa23631e28, 0xa4506cebde82bde9, 0xbef9a3f7b2c67915, 0xc67178f2e372532b, 0xca273eceea26619c,
        0xd186b8c721c0c207, 0xeada7dd6cde0eb1e, 0xf57d4f7fee6ed178, 0x06f067aa72176fba, 0x0a637dc5a2c898a6,
        0x113f9804bef90dae, 0x1b710b35131c471b, 0x28db77f523047d84, 0x32caab7b40c72493, 0x3c9ebe0a15c9bebc,
        0x431d67c49c100d4c, 0x4cc5d4becb3e42b6, 0x597f299cfc657e2a, 0x5fcb6fab3ad6faec, 0x6c44198c4a475817,
    ];

    public static void Sha256(uint[] h, uint[] block)
    {
        var w = new uint[64];
        Array.Copy(block, w, 16);
        for (int i = 16; 64 > i; ++i)
        {
            uint s0 = R(w[i - 15], 7) ^ R(w[i - 15], 18) ^ (w[i - 15] >> 3);
            uint s1 = R(w[i - 2], 17) ^ R(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
        for (int i = 0; 64 > i; ++i)
        {
            uint t1 = hh + (R(e, 6) ^ R(e, 11) ^ R(e, 25)) + ((e & f) ^ (~e & g)) + K256[i] + w[i];
            uint t2 = (R(a, 2) ^ R(a, 13) ^ R(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
            hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
        }
        h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
    }

    public static void Sha512(ulong[] h, ulong[] block)
    {
        var w = new ulong[80];
        Array.Copy(block, w, 16);
        for (int i = 16; 80 > i; ++i)
        {
            ulong s0 = R(w[i - 15], 1) ^ R(w[i - 15], 8) ^ (w[i - 15] >> 7);
            ulong s1 = R(w[i - 2], 19) ^ R(w[i - 2], 61) ^ (w[i - 2] >> 6);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        ulong a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
        for (int i = 0; 80 > i; ++i)
        {
            ulong t1 = hh + (R(e, 14) ^ R(e, 18) ^ R(e, 41)) + ((e & f) ^ (~e & g)) + K512[i] + w[i];
            ulong t2 = (R(a, 28) ^ R(a, 34) ^ R(a, 39)) + ((a & b) ^ (a & c) ^ (b & c));
            hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
        }
        h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
    }

    public static void Sha1(uint[] h, uint[] block)
    {
        var w = new uint[80];
        Array.Copy(block, w, 16);
        for (int i = 16; 80 > i; ++i) w[i] = System.Numerics.BitOperations.RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
        uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4];
        for (int i = 0; 80 > i; ++i)
        {
            uint f, k;
            if (20 > i) { f = (b & c) | (~b & d); k = 0x5A827999; }
            else if (40 > i) { f = b ^ c ^ d; k = 0x6ED9EBA1; }
            else if (60 > i) { f = (b & c) | (b & d) | (c & d); k = 0x8F1BBCDC; }
            else { f = b ^ c ^ d; k = 0xCA62C1D6; }
            uint t = System.Numerics.BitOperations.RotateLeft(a, 5) + f + e + k + w[i];
            e = d; d = c; c = System.Numerics.BitOperations.RotateLeft(b, 30); b = a; a = t;
        }
        h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e;
    }
}
