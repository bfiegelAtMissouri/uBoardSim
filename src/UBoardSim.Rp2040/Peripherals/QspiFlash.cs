// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.10 (SSI); Winbond W25Q16JV datasheet (commands); the RP2040 boot ROM and
// pico-sdk boot_stage2 (how they drive the flash).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A Winbond W25Q16JV-style SPI flash, as the Raspberry Pi Pico carries: read (03h), fast read (0Bh), the status
/// registers (05h, 35h, 15h, 01h, 31h), write enable and disable, page program (02h), sector, block, and chip erase,
/// JEDEC ID (9Fh), unique ID (4Bh), device ID (90h, ABh), power-down and release (B9h, ABh), and reset (66h then 99h).
/// Other commands are ignored. With
/// <see cref="TimePicoseconds"/> set, a program, erase, or status register write keeps status BUSY set for its
/// duration and clears WEL when it ends, and the flash ignores every command but the status reads while BUSY;
/// without it they finish at once.
/// </summary>
public sealed class QspiFlash(int size = 2 << 20)
{
    public byte[] Data { get; } = Enumerable.Repeat((byte)0xFF, size).ToArray();

    byte status1, status2 = 0x02, status3 = 0x60;
    bool selected, poweredDown, resetEnabled;
    int command = -1;
    int count;
    uint address;
    const int IgnoredCommand = 0x100;
    static readonly byte[] UniqueId = [0xE6, 0x60, 0x58, 0x38, 0x83, 0x48, 0x2B, 0x2F];
    readonly List<byte> statusWrite = [];
    bool writeCommand;

    // Durations of the operations that set BUSY. The defaults for a sector erase and a page program are fitted to a
    // Raspberry Pi Pico, whose pico-sdk flash_range_erase of one sector took 31779 us and flash_range_program of one
    // page 594 us, less the simulator's time for the boot ROM routines around them and the XIP cache misses after them
    // (134 us and 225 us). The block erases, the chip erase, and the status register write take Winbond's typical times
    // for the W25Q16JV.

    /// <summary>How long a 4 KB sector erase keeps BUSY set.</summary>
    public ulong SectorErasePicoseconds { get; init; } = 31_645_000_000;

    /// <summary>How long a page program keeps BUSY set, whatever its length.</summary>
    public ulong PageProgramPicoseconds { get; init; } = 369_000_000;

    const ulong Block32ErasePicoseconds = 120_000_000_000, Block64ErasePicoseconds = 150_000_000_000;
    const ulong ChipErasePicoseconds = 5_000_000_000_000, StatusWritePicoseconds = 10_000_000_000;

    // Winbond's capacity code: log2 of the size in bytes (0x15 for 2 MB, 0x16 for 4 MB), and the device ID one less.
    byte CapacityCode => (byte)System.Numerics.BitOperations.Log2((uint)Data.Length);

    /// <summary>Whether the flash is on the chip's QSPI pins with its supply. Without it the data lines read high.</summary>
    public bool Connected { get; set; } = true;

    /// <summary>The current time in picoseconds, which times programs and erases; null finishes them at once.</summary>
    public Func<ulong>? TimePicoseconds { get; set; }

    ulong busyUntil;
    bool operating;

    bool WriteEnabled => 0 != (status1 & 2);

    /// <summary>Whether a program, erase, or status register write is under way, which status bit 0 (BUSY) shows.
    /// When one ends, WEL clears.</summary>
    bool Busy
    {
        get
        {
            if (!operating) return false;
            if (TimePicoseconds is { } now && now() < busyUntil) return true;
            operating = false;
            status1 &= 0xFD;
            return false;
        }
    }

    void StartOperation(ulong picoseconds)
    {
        if (TimePicoseconds is not { } now)
        {
            status1 &= 0xFD;
            return;
        }
        busyUntil = now() + picoseconds;
        operating = true;
    }

    /// <summary>Whether a command is under way: from <see cref="Select"/> to <see cref="Deselect"/>.</summary>
    public bool Selected => selected;

    /// <summary>What a loss of power does: the command and any program or erase end, and the volatile bits clear.</summary>
    public void PowerOff()
    {
        selected = false;
        Reset();
    }

    void Reset()
    {
        command = -1;
        status1 &= 0xFC;
        operating = poweredDown = resetEnabled = false;
    }

    public void Select()
    {
        if (selected || !Connected) return;
        selected = true;
        command = -1;
        count = 0;
        address = 0;
        statusWrite.Clear();
        writeCommand = false;
    }

    public void Deselect()
    {
        if (!selected) return;
        selected = false;
        if (0 > command) return;
        bool reset = resetEnabled && 0x99 == command && 0 == count;
        resetEnabled = 0x66 == command && 0 == count;
        if (reset)
        {
            Reset();
            return;
        }
        if (0xB9 == command || 0xAB == command) poweredDown = 0xB9 == command;
        if (!WriteEnabled)
        {
            command = -1;
            return;
        }
        switch (command)
        {
            case 0x20: Erase(address & ~0xFFFu, 0x1000, SectorErasePicoseconds); break;
            case 0x52: Erase(address & ~0x7FFFu, 0x8000, Block32ErasePicoseconds); break;
            case 0xD8: Erase(address & ~0xFFFFu, 0x10000, Block64ErasePicoseconds); break;
            case 0xC7: case 0x60: Erase(0, (uint)Data.Length, ChipErasePicoseconds); break;
            case 0x02: StartOperation(PageProgramPicoseconds); break;
            case 0x01:
                if (0 < statusWrite.Count) status1 = (byte)((status1 & 3) | (statusWrite[0] & 0xFC));
                if (1 < statusWrite.Count) status2 = statusWrite[1];
                StartOperation(StatusWritePicoseconds);
                break;
            case 0x31:
                if (0 < statusWrite.Count) status2 = statusWrite[0];
                StartOperation(StatusWritePicoseconds);
                break;
            default:
                if (writeCommand) status1 &= 0xFD;
                break;
        }
        command = -1;
    }

    void Erase(uint start, uint length, ulong picoseconds)
    {
        if (start + length > Data.Length) return;
        Array.Fill(Data, (byte)0xFF, (int)start, (int)length);
        StartOperation(picoseconds);
    }

    /// <summary>The byte the flash shifts out next, or null while it does not drive its output. Reading it changes nothing.</summary>
    public byte? Outgoing
    {
        get
        {
            if (!selected || !Connected || 0 > command) return null;
            switch (command)
            {
                case 0x03: return 3 <= count ? Data[address % (uint)Data.Length] : null;
                case 0x0B: return 4 <= count ? Data[address % (uint)Data.Length] : null;
                case 0x05: return Busy ? (byte)(status1 | 1) : status1;
                case 0x35: return status2;
                case 0x15: return status3;
                case 0x9F: return count switch { 0 => 0xEF, 1 => 0x40, 2 => CapacityCode, _ => null };
                case 0x4B: return 4 <= count && 12 > count ? UniqueId[count - 4] : null;
                case 0x90: return 3 > count ? null : 0 == (count - 3) % 2 ? (byte)0xEF : (byte)(CapacityCode - 1);
                case 0xAB: return 3 > count ? null : (byte)(CapacityCode - 1);
                default: return null;
            }
        }
    }

    /// <summary>Shifts one byte in and returns the byte shifted out at the same time, 0xFF when the flash drives nothing.</summary>
    public byte Exchange(byte input)
    {
        byte output = Outgoing ?? 0xFF;
        Receive(input);
        return output;
    }

    /// <summary>Takes one byte shifted in.</summary>
    public void Receive(byte input)
    {
        if (!selected || !Connected) return;
        if (0 > command)
        {
            count = 0;
            // While BUSY the flash takes only the status reads, and in power-down only the release; it ignores the rest of a
            // command it ignores.
            if ((poweredDown && 0xAB != input) || (Busy && 0x05 != input && 0x35 != input && 0x15 != input))
            {
                command = IgnoredCommand;
                return;
            }
            command = input;
            switch (input)
            {
                case 0x06: status1 |= 2; break;
                case 0x04: status1 &= 0xFD; break;
                case 0x01: case 0x31: case 0x02: case 0x20: case 0x52: case 0xD8: case 0xC7: case 0x60:
                    writeCommand = true;
                    break;
            }
            return;
        }
        int index = count++;
        switch (command)
        {
            case 0x03: case 0x0B:
                if (3 > index) address = (address << 8) | input;
                else if (0x03 == command || 3 < index) ++address;
                break;
            case 0x01: case 0x31:
                statusWrite.Add(input);
                break;
            case 0x02:
                if (3 > index)
                {
                    address = (address << 8) | input;
                }
                else if (WriteEnabled)
                {
                    uint target = (address & ~0xFFu) | ((address + (uint)(index - 3)) & 0xFF);
                    if (target < Data.Length) Data[target] &= input;
                }
                break;
            case 0x20: case 0x52: case 0xD8:
                if (3 > index) address = (address << 8) | input;
                break;
        }
    }

    /// <summary>Reads <paramref name="length"/> bytes from <paramref name="start"/> (a quad or dual read through the
    /// SSI's enhanced mode).</summary>
    public byte[] ReadData(uint start, int length)
    {
        var result = new byte[length];
        for (int i = 0; length > i; ++i) result[i] = Data[(start + (uint)i) % (uint)Data.Length];
        return result;
    }
}

/// <summary>
/// The SSI (Synopsys DW_apb_ssi) that connects the flash. In standard SPI mode each 8-bit frame written to DR0 goes
/// to the flash at once and the byte returned goes to the receive FIFO. Chip select follows the IO_QSPI SS output
/// override when one is set; otherwise the SSI selects the flash for the frames it sends and releases it when software
/// finds the SSI idle (a read of SR) or disables it. In enhanced (dual or quad) mode with TMOD EEPROM-read, the
/// instruction and address frames start a read of CTRLR1.NDF + 1 frames. The XIP window reads the flash directly,
/// whatever the SSI's settings, so cache and SSI timing are not modeled.
/// </summary>
public sealed class Ssi(QspiFlash flash) : IRpDevice
{
    readonly RegisterMemory registers = new((0x00, 0x0007_0000), (0x14, 0), (0xF4, 0x0300_0000));
    readonly Queue<uint> receive = new();
    bool enabled;
    readonly List<uint> enhancedFrames = [];

    /// <summary>The chip select override from IO_QSPI: null normal, true forced low (selected), false forced high.
    /// </summary>
    public bool? ChipSelectOverride
    {
        get => chipSelectOverride;
        set
        {
            chipSelectOverride = value;
            if (true == value) flash.Select();
            else if (false == value) flash.Deselect();
        }
    }

    bool? chipSelectOverride;

    uint Control => registers[0x00];

    int FrameBits => (int)((Control >> 16) & 0x1F) + 1;

    uint TransferMode => (Control >> 8) & 3;

    uint FrameFormat => (Control >> 21) & 3;

    /// <summary>The divider of the SSI's clock and the clocks of one word read through the XIP window, by BAUDR, CTRLR0, and
    /// SPI_CTRLR0: the instruction, the address with its mode bits, the wait cycles, and 32 bits of data, on the lines each
    /// uses. Without a divider, as before any program sets the SSI up, those of pico-sdk's boot2 for the Pico's flash.</summary>
    public (uint Divider, uint Clocks) XipTiming
    {
        get
        {
            const uint boot2Divider = 2, boot2Clocks = 20, wordBits = 32;
            uint divider = registers[0x14] & 0xFFFE;
            if (0 == divider) return (boot2Divider, boot2Clocks);
            uint spiControl = registers[0xF4], lines = 1u << (int)FrameFormat;
            uint instructionBits = ((spiControl >> 8) & 3) switch { 0 => 0, 1 => 4, 2 => 8, _ => 16u };
            uint addressBits = ((spiControl >> 2) & 0xF) * 4, waits = (spiControl >> 11) & 0x1F, transferType = spiControl & 3;
            uint instructionLines = 2 == transferType ? lines : 1, addressLines = 0 == transferType ? 1 : lines;
            return (divider, instructionBits / instructionLines + addressBits / addressLines + waits + wordBits / lines);
        }
    }

    void EndAutomaticTransfer()
    {
        if (null == chipSelectOverride) flash.Deselect();
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x08: return enabled ? 1u : 0;
            case 0x20: return 0;
            case 0x24: return (uint)receive.Count;
            case 0x28:
                EndAutomaticTransfer();
                // SR: TFE, TFNF, RFNE when data waits.
                return 0x06 | (0 < receive.Count ? 0x08u : 0);
            case 0x58: return 0x5153_5049;
            case 0x5C: return 0x3430_312A;
            // SPI_CTRLR0's XIP_CMD reads 0 on a Pico, after boot2 has written 0xA0 to it.
            case 0xF4: return registers[offset] & 0x00FF_FFFF;
            case >= 0x60 and <= 0xEC:
                return 0 < receive.Count ? receive.Dequeue() : 0;
            default: return registers[offset];
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x08:
                enabled = 0 != (value & 1);
                if (!enabled)
                {
                    receive.Clear();
                    enhancedFrames.Clear();
                    EndAutomaticTransfer();
                }
                return;
            case >= 0x60 and <= 0xEC:
                if (enabled) Transmit(value);
                return;
            default:
                registers[offset] = value;
                return;
        }
    }

    void Transmit(uint value)
    {
        if (0 == FrameFormat)
        {
            if (null == chipSelectOverride) flash.Select();
            int bytes = (FrameBits + 7) / 8;
            uint result = 0;
            for (int i = bytes - 1; 0 <= i; --i) result = (result << 8) | flash.Exchange((byte)(value >> (8 * i)));
            if (16 > receive.Count) receive.Enqueue(result);
            return;
        }
        // Enhanced mode: the instruction (if INST_L is set) and the address frame, then the data frames.
        uint spiControl = registers[0xF4];
        bool hasInstruction = 0 != ((spiControl >> 8) & 3);
        uint addressBits = ((spiControl >> 2) & 0xF) * 4;
        enhancedFrames.Add(value);
        int needed = (hasInstruction ? 1 : 0) + (0 != addressBits ? 1 : 0);
        if (enhancedFrames.Count < needed || 3 != TransferMode) return;
        uint address = 0 != addressBits ? enhancedFrames[needed - 1] : 0;
        if (24 < addressBits) address >>= (int)(addressBits - 24);
        enhancedFrames.Clear();
        int frames = (int)(registers[0x04] & 0xFFFF) + 1;
        int frameBytes = (FrameBits + 7) / 8;
        byte[] data = flash.ReadData(address & 0xFF_FFFF, frames * frameBytes);
        for (int f = 0; frames > f && 16 > receive.Count; ++f)
        {
            uint frame = 0;
            for (int b = 0; frameBytes > b; ++b) frame = (frame << 8) | data[f * frameBytes + b];
            receive.Enqueue(frame);
        }
    }
}
