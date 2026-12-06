// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.10 (SSI); Winbond W25Q16JV datasheet (commands); the RP2040 boot ROM and
// pico-sdk boot_stage2 (how they drive the flash).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A Winbond W25Q16JV-style SPI flash, as the Raspberry Pi Pico carries: read (03h), fast read (0Bh), the status
/// registers (05h, 35h, 15h, 01h, 31h), write enable and disable, page program (02h), sector, block, and chip erase,
/// JEDEC ID (9Fh), unique ID (4Bh), and device ID (90h, ABh). Programs and erases finish at once (status BUSY never
/// reads 1). Other commands are ignored.
/// </summary>
public sealed class QspiFlash(int size = 2 << 20)
{
    public byte[] Data { get; } = Enumerable.Repeat((byte)0xFF, size).ToArray();

    byte status1, status2 = 0x02, status3 = 0x60;
    bool selected;
    int command = -1;
    int count;
    uint address;
    static readonly byte[] UniqueId = [0xE6, 0x60, 0x58, 0x38, 0x83, 0x48, 0x2B, 0x2F];
    readonly List<byte> statusWrite = [];
    bool writeCommand;

    bool WriteEnabled => 0 != (status1 & 2);

    public void Select()
    {
        if (selected) return;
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
        if (!WriteEnabled)
        {
            command = -1;
            return;
        }
        switch (command)
        {
            case 0x20: Erase(address & ~0xFFFu, 0x1000); break;
            case 0x52: Erase(address & ~0x7FFFu, 0x8000); break;
            case 0xD8: Erase(address & ~0xFFFFu, 0x10000); break;
            case 0xC7: case 0x60: Erase(0, (uint)Data.Length); break;
            case 0x01:
                if (0 < statusWrite.Count) status1 = (byte)((status1 & 3) | (statusWrite[0] & 0xFC));
                if (1 < statusWrite.Count) status2 = statusWrite[1];
                break;
            case 0x31:
                if (0 < statusWrite.Count) status2 = statusWrite[0];
                break;
        }
        if (writeCommand) status1 &= 0xFD;
        command = -1;
    }

    void Erase(uint start, uint length)
    {
        if (start + length > Data.Length) return;
        Array.Fill(Data, (byte)0xFF, (int)start, (int)length);
    }

    /// <summary>Shifts one byte in and returns the byte shifted out at the same time.</summary>
    public byte Exchange(byte input)
    {
        if (!selected) return 0xFF;
        if (0 > command)
        {
            command = input;
            count = 0;
            switch (input)
            {
                case 0x06: status1 |= 2; break;
                case 0x04: status1 &= 0xFD; break;
                case 0x01: case 0x31: case 0x02: case 0x20: case 0x52: case 0xD8: case 0xC7: case 0x60:
                    writeCommand = true;
                    break;
            }
            return 0xFF;
        }
        int index = count++;
        switch (command)
        {
            case 0x03:
            case 0x0B:
            {
                if (3 > index)
                {
                    address = (address << 8) | input;
                    return 0xFF;
                }
                if (0x0B == command && 3 == index) return 0xFF;
                byte value = Data[address % (uint)Data.Length];
                ++address;
                return value;
            }
            case 0x05: return status1;
            case 0x35: return status2;
            case 0x15: return status3;
            case 0x01: case 0x31:
                statusWrite.Add(input);
                return 0xFF;
            case 0x02:
                if (3 > index)
                {
                    address = (address << 8) | input;
                    return 0xFF;
                }
                if (WriteEnabled)
                {
                    uint target = (address & ~0xFFu) | ((address + (uint)(index - 3)) & 0xFF);
                    if (target < Data.Length) Data[target] &= input;
                }
                return 0xFF;
            case 0x20: case 0x52: case 0xD8:
                if (3 > index) address = (address << 8) | input;
                return 0xFF;
            case 0x9F: return index switch { 0 => 0xEF, 1 => 0x40, 2 => 0x15, _ => 0xFF };
            case 0x4B: return 4 <= index && 12 > index ? UniqueId[index - 4] : (byte)0xFF;
            case 0x90: return 3 > index ? (byte)0xFF : 0 == (index - 3) % 2 ? (byte)0xEF : (byte)0x14;
            case 0xAB: return 3 > index ? (byte)0xFF : (byte)0x14;
            default: return 0xFF;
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
