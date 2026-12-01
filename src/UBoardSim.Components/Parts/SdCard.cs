// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Components;

/// <summary>
/// A microSD card (SDHC: block addressed, 512-byte blocks) holding a disk image, in SD bus mode (for a host
/// controller, through <see cref="Command"/>, <see cref="ReadData"/>, and <see cref="WriteData"/>) and in SPI mode (as
/// an <see cref="ISpiDevice"/> with its own chip select). It answers the commands that ESP-IDF's sdmmc driver,
/// CircuitPython's sdcardio, and the Arduino SD library send: CMD0, 2, 3, 6, 7, 8, 9, 10, 12, 13, 16, 17, 18, 24, 25,
/// 55, 58, and 59, and ACMD6, 13, 41, and 51. SDIO commands (CMD5, 52, 53) get no response, as from a memory card.
/// The CRCs a host sends are not checked; in SPI mode, a read block ends with its CRC-16, which ESP-IDF's sdspi driver
/// checks. Transfers take no time.
/// </summary>
public sealed class SdCard : ISpiDevice
{
    public const int BlockSize = 512;
    private const uint Rca = 0x1234;
    // Card states (card status bits 9 to 12).
    private const uint Idle = 0, Ready = 1, Identification = 2, Standby = 3, TransferState = 4, Data = 5, Receive = 6;
    private const uint ReadyForData = 1u << 8, AppCommandStatus = 1u << 5, IllegalCommand = 1u << 22, OutOfRange = 1u << 31;

    private readonly byte[] image;
    private readonly IDigitalPin? chipSelect;
    private uint state = Idle;
    private bool appCommand;
    private uint errors;

    // A data transfer in progress: the block address of a read or write and whether it continues past one block, or
    // a register read (SCR, SD status, switch status, CID, or CSD).
    private long dataBlock = -1;
    private bool multiple, writing;
    private byte[]? register;

    /// <summary>The card's contents: a whole number of 512-byte blocks, at least 1024 of them.</summary>
    public byte[] Image => image;

    /// <param name="image">The disk image; its length must be a multiple of 512 KB.</param>
    /// <param name="spi">The SPI bus to answer on, or null for a card only on an SD host.</param>
    /// <param name="chipSelect">The card's chip select pin in SPI mode.</param>
    public SdCard(byte[] image, ISpiBus? spi = null, IDigitalPin? chipSelect = null)
    {
        if (0 == image.Length || 0 != image.Length % (1024 * BlockSize))
        {
            throw new ArgumentException("The image must be a whole number of 512 KB.", nameof(image));
        }
        this.image = image;
        this.chipSelect = chipSelect;
        if (null != chipSelect)
        {
            chipSelect.DriveChanged += _ =>
            {
                if (!SpiSelected)
                {
                    spiCommand.Clear();
                }
            };
        }
        spi?.AddDevice(this);
    }

    /// <summary>The CSD register (version 2.0): TRAN_SPEED 25 MHz, READ_BL_LEN and WRITE_BL_LEN 9, C_SIZE from the
    /// image's size.</summary>
    public UInt128 Csd
    {
        get
        {
            UInt128 csd = 0;
            Set(ref csd, 127, 126, 1);
            Set(ref csd, 119, 112, 0x0E);
            Set(ref csd, 103, 96, 0x32);
            Set(ref csd, 95, 84, 0x5B5);
            Set(ref csd, 83, 80, 9);
            Set(ref csd, 69, 48, (ulong)(image.Length / BlockSize / 1024 - 1));
            Set(ref csd, 46, 46, 1);
            Set(ref csd, 45, 39, 0x7F);
            Set(ref csd, 28, 26, 2);
            Set(ref csd, 25, 22, 9);
            Set(ref csd, 0, 0, 1);
            return csd;
        }
    }

    /// <summary>The CID register: manufacturer 0x02, OEM "UB", product "USIM1", revision 1.0, made in November 2026.
    /// </summary>
    public UInt128 Cid
    {
        get
        {
            UInt128 cid = 0;
            Set(ref cid, 127, 120, 0x02);
            Set(ref cid, 119, 104, (ulong)('U' << 8 | 'B'));
            ulong name = 0;
            foreach (byte b in Encoding.ASCII.GetBytes("USIM1"))
            {
                name = name << 8 | b;
            }
            Set(ref cid, 103, 64, name);
            Set(ref cid, 63, 56, 0x10);
            Set(ref cid, 55, 24, 0x0000_2026);
            Set(ref cid, 19, 8, 26 << 4 | 11);
            Set(ref cid, 0, 0, 1);
            return cid;
        }
    }

    private static void Set(ref UInt128 value, int high, int low, ulong field)
    {
        UInt128 mask = ((UInt128.One << (high - low + 1)) - 1) << low;
        value = (value & ~mask) | (((UInt128)field << low) & mask);
    }

    private static byte[] BigEndian(UInt128 value)
    {
        var bytes = new byte[16];
        for (int i = 0; 16 > i; ++i)
        {
            bytes[i] = (byte)(value >> (8 * (15 - i)));
        }
        return bytes;
    }

    private uint Status => state << 9 | (TransferState == state || Standby == state ? ReadyForData : 0)
        | (appCommand ? AppCommandStatus : 0) | errors;

    /// <summary>
    /// An SD bus command. Returns the response, or null if the card does not respond: one word for R1, R3, R6, and R7
    /// (the token's bits 39 to 8), or four for R2 (the register's 128 bits, least significant word first). A command
    /// that moves data leaves the card ready for <see cref="ReadData"/> or <see cref="WriteData"/>.
    /// </summary>
    public uint[]? Command(int index, uint argument)
    {
        bool app = appCommand;
        appCommand = false;
        errors = 0;
        if (app)
        {
            switch (index)
            {
                case 6:
                    return Short();
                case 13:
                    register = new byte[64];
                    StartRegisterRead();
                    return Short();
                case 41:
                    if (0 != argument)
                    {
                        state = Ready;
                    }
                    // OCR: powered up (bit 31), high capacity (bit 30), 2.7 to 3.6 V.
                    return [0xC0FF_8000];
                case 51:
                    register = [0x02, 0x35, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00];
                    StartRegisterRead();
                    return Short();
            }
        }
        switch (index)
        {
            case 0:
                state = Idle;
                dataBlock = -1;
                register = null;
                return null;
            case 2:
                state = Identification;
                return Long(Cid);
            case 3:
                state = Standby;
                uint status = Status;
                return [Rca << 16 | (status >> 8 & 0xC000) | (status >> 6 & 0x2000) | (status & 0x1FFF)];
            case 6:
            {
                // Switch function: group 1 supports default and high speed; other groups their defaults.
                var bits = new byte[64];
                bits[0] = 0x00;
                bits[1] = 0x64;
                for (int group = 0; 5 > group; ++group)
                {
                    bits[3 + 2 * group] = 0x01;
                }
                bits[12] = 0x80;
                bits[13] = 0x03;
                uint requested = argument & 0xF;
                bits[16] = (byte)(0xF == requested ? 0 : 1 >= requested ? requested : 0xF);
                bits[17] = 1;
                register = bits;
                StartRegisterRead();
                return Short();
            }
            case 7:
                state = Rca == argument >> 16 ? TransferState : Standby;
                return Short();
            case 8:
                return [argument & 0xFFF];
            case 9:
                return Long(Csd);
            case 10:
                return Long(Cid);
            case 12:
                dataBlock = -1;
                register = null;
                state = TransferState;
                return Short();
            case 13:
                return Short();
            case 16:
                return Short();
            case 17:
            case 18:
            case 24:
            case 25:
                if (image.Length / BlockSize <= argument)
                {
                    errors = OutOfRange;
                    return Short();
                }
                dataBlock = argument;
                multiple = 18 == index || 25 == index;
                writing = 24 <= index;
                register = null;
                state = writing ? Receive : Data;
                return Short();
            case 55:
                appCommand = true;
                return Short();
            case 5:
            case 52:
            case 53:
                return null;
            default:
                errors = IllegalCommand;
                return Short();
        }
    }

    private uint[] Short() => [Status];

    private static uint[] Long(UInt128 value) =>
        [(uint)value, (uint)(value >> 32), (uint)(value >> 64), (uint)(value >> 96)];

    private void StartRegisterRead()
    {
        dataBlock = -1;
        writing = false;
        state = Data;
    }

    /// <summary>Reads <paramref name="count"/> bytes of the data the last command asked for (whole blocks of a block
    /// read, or a register); bytes past the end read as 0xFF.</summary>
    public byte[] ReadData(int count)
    {
        var data = new byte[count];
        Array.Fill(data, (byte)0xFF);
        if (null != register)
        {
            register.AsSpan(0, Math.Min(count, register.Length)).CopyTo(data);
            register = null;
            state = TransferState;
            return data;
        }
        if (0 > dataBlock || writing)
        {
            return data;
        }
        int bytes = multiple ? count : Math.Min(count, BlockSize);
        long start = dataBlock * BlockSize;
        int available = (int)Math.Max(0, Math.Min(bytes, image.Length - start));
        image.AsSpan((int)start, available).CopyTo(data);
        if (multiple)
        {
            dataBlock += bytes / BlockSize;
        }
        else
        {
            dataBlock = -1;
            state = TransferState;
        }
        return data;
    }

    /// <summary>Writes data for the last write command (one block, or blocks until CMD12).</summary>
    public void WriteData(ReadOnlySpan<byte> data)
    {
        if (0 > dataBlock || !writing)
        {
            return;
        }
        int bytes = multiple ? data.Length / BlockSize * BlockSize : Math.Min(data.Length, BlockSize);
        long start = dataBlock * BlockSize;
        int available = (int)Math.Max(0, Math.Min(bytes, image.Length - start));
        data[..available].CopyTo(image.AsSpan((int)start));
        if (multiple)
        {
            dataBlock += bytes / BlockSize;
        }
        else
        {
            dataBlock = -1;
            state = TransferState;
        }
    }

    // SPI mode.
    private readonly List<byte> spiCommand = [];
    private readonly Queue<byte> spiReply = new();
    private readonly List<byte> spiWrite = [];
    private bool spiInitialized, spiReceiving, spiMultipleWrite;

    private bool SpiSelected => null != chipSelect && PinDrive.Low == chipSelect.Drive;

    /// <summary>
    /// SPI mode: commands are 6-byte frames (0x40 | index, the argument most significant byte first, CRC). Responses
    /// follow one byte later: R1 (bit 0 in idle state until ACMD41, bit 2 illegal command), R3 and R7 with 4 more
    /// bytes. Reads send the token 0xFE, the block or register, and its CRC-16 (see <see cref="Crc16"/>); CMD18 sends blocks until CMD12. Writes
    /// take the token 0xFE (0xFC for each block of CMD25, ended by 0xFD), 512 bytes, and 2 CRC bytes, and answer
    /// 0x05 (data accepted).
    /// </summary>
    public byte? Transfer(byte mosi)
    {
        if (!SpiSelected)
        {
            return null;
        }
        if (spiReceiving)
        {
            byte answer = spiReply.Count > 0 ? spiReply.Dequeue() : (byte)0xFF;
            ReceiveWriteByte(mosi);
            return answer;
        }
        byte reply = spiReply.Count > 0 ? spiReply.Dequeue() : (byte)0xFF;
        if (0 == spiCommand.Count && 0x40 != (mosi & 0xC0))
        {
            // Between commands: a multiple-block read keeps sending blocks while the host clocks.
            if (0 == spiReply.Count && 0 <= dataBlock && !writing && multiple)
            {
                QueueReadBlock();
            }
            return reply;
        }
        spiCommand.Add(mosi);
        if (6 == spiCommand.Count)
        {
            int index = spiCommand[0] & 0x3F;
            uint argument = (uint)(spiCommand[1] << 24 | spiCommand[2] << 16 | spiCommand[3] << 8 | spiCommand[4]);
            spiCommand.Clear();
            spiReply.Clear();
            SpiCommand(index, argument);
        }
        return reply;
    }

    private byte R1 => (byte)((spiInitialized ? 0 : 1) | (0 != (errors & IllegalCommand) ? 4 : 0) | (0 != (errors & OutOfRange) ? 0x40 : 0));

    private void SpiCommand(int index, uint argument)
    {
        bool app = appCommand;
        spiReply.Enqueue(0xFF);
        switch (index)
        {
            case 0:
                Command(0, argument);
                spiInitialized = false;
                spiReply.Enqueue(1);
                return;
            case 1:
                spiInitialized = true;
                spiReply.Enqueue(R1);
                return;
            case 8:
                spiReply.Enqueue(R1);
                foreach (byte b in BitConverter.GetBytes(argument & 0xFFF).Reverse())
                {
                    spiReply.Enqueue(b);
                }
                return;
            case 58:
                spiReply.Enqueue(R1);
                foreach (byte b in new byte[] { 0xC0, 0xFF, 0x80, 0x00 })
                {
                    spiReply.Enqueue(b);
                }
                return;
            case 59:
                spiReply.Enqueue(R1);
                return;
            case 9:
            case 10:
                spiReply.Enqueue(R1);
                spiReply.Enqueue(0xFF);
                QueueBlock(BigEndian(9 == index ? Csd : Cid));
                return;
            case 12:
                dataBlock = -1;
                spiReply.Clear();
                spiReply.Enqueue(0xFF);
                spiReply.Enqueue(R1);
                return;
        }
        if (app && 41 == index)
        {
            appCommand = false;
            spiInitialized = true;
            spiReply.Enqueue(0);
            return;
        }
        // The rest work as on the SD bus; the card is selected by CS.
        if (TransferState != state && Data != state && Receive != state)
        {
            state = TransferState;
        }
        Command(index, argument);
        spiReply.Enqueue(R1);
        if (0 != errors)
        {
            return;
        }
        if (null != register)
        {
            spiReply.Enqueue(0xFF);
            QueueBlock(ReadData(register.Length));
        }
        else if (0 <= dataBlock && !writing)
        {
            spiReply.Enqueue(0xFF);
            QueueReadBlock();
        }
        else if (0 <= dataBlock && writing)
        {
            spiReceiving = true;
            spiMultipleWrite = multiple;
            spiWrite.Clear();
        }
    }

    private void QueueReadBlock()
    {
        long start = dataBlock * BlockSize;
        QueueBlock(image.AsSpan((int)start, BlockSize).ToArray());
        if (multiple)
        {
            ++dataBlock;
            if (image.Length / BlockSize <= dataBlock)
            {
                dataBlock = -1;
            }
        }
        else
        {
            dataBlock = -1;
            state = TransferState;
        }
    }

    private void QueueBlock(byte[] block)
    {
        spiReply.Enqueue(0xFE);
        foreach (byte b in block)
        {
            spiReply.Enqueue(b);
        }
        ushort crc = Crc16(block);
        spiReply.Enqueue((byte)(crc >> 8));
        spiReply.Enqueue((byte)crc);
    }

    /// <summary>The CRC-16 an SD card sends after a data block: polynomial 0x1021, initial value 0 (CRC-16/XMODEM).
    /// </summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; 8 > bit; ++bit)
            {
                crc = 0 != (crc & 0x8000) ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }
        return crc;
    }

    private void ReceiveWriteByte(byte mosi)
    {
        if (0 == spiWrite.Count)
        {
            if (0xFD == mosi && spiMultipleWrite)
            {
                // Stop transmission token: after a stuff byte the card is busy (MISO low) for a moment, then done.
                spiReceiving = false;
                dataBlock = -1;
                state = TransferState;
                spiReply.Enqueue(0xFF);
                spiReply.Enqueue(0x00);
                spiReply.Enqueue(0x00);
                spiReply.Enqueue(0xFF);
                return;
            }
            if (0xFE == mosi || 0xFC == mosi)
            {
                spiWrite.Add(mosi);
            }
            return;
        }
        spiWrite.Add(mosi);
        if (1 + BlockSize + 2 > spiWrite.Count)
        {
            return;
        }
        if (0 <= dataBlock && image.Length / BlockSize > dataBlock)
        {
            spiWrite.Skip(1).Take(BlockSize).ToArray().CopyTo(image, dataBlock * BlockSize);
        }
        spiWrite.Clear();
        // Data accepted, then busy while programming.
        spiReply.Enqueue(0x05);
        spiReply.Enqueue(0x00);
        spiReply.Enqueue(0x00);
        if (spiMultipleWrite)
        {
            ++dataBlock;
        }
        else
        {
            spiReceiving = false;
            dataBlock = -1;
            state = TransferState;
        }
    }
}
