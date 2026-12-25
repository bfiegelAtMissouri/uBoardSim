// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 30 (SPI Controller): 30.5.9 (the slave's full-duplex and half-duplex
// communication and its commands); register fields from ESP-IDF soc/esp32s3/register/soc/spi_reg.h. What it does with each edge:
// tools/measurements/esp_spi_device, on a XIAO ESP32C3, an ESP32-C6, and a Feather
// ESP32-S3 TFT.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The controller as a slave (SPI_SLAVE SLAVE_MODE): it follows the clock, CS0, and the data lines on its pins. RSCK_I_EDGE has
/// it take a bit at the clock's fall instead of its rise, TSCK_I_EDGE has it put one out at the rise instead of the fall (with
/// RSCK_DATA_OUT, at the edge that takes one), and with CLK_MODE_13 the first bit waits for the first of those edges instead of
/// coming with chip select.
///
/// Full duplex (DOUTDIN): it answers whether or not USR armed it, USR_MISO and USR_MOSI notwithstanding, and MISO is driven while it
/// is selected. The bytes to send go through a FIFO of 8, which fills from the buffer when BUF_AFIFO_RST empties it and as a transaction
/// ends, so what the program writes to the buffer afterwards is sent from the ninth byte on. Bytes received go into the buffer as
/// they come; those past byte 63 go to byte 63.
///
/// Half duplex: a command and an address of 8 bits, 8 dummy cycles, and data, on the lines that the command names. By DMA the bytes of successive
/// transactions follow one another.
/// </summary>
public sealed partial class GpSpi
{
    const uint DmaConf = 0x30;
    const uint RxFifoReset = 1u << 29, BufferFifoReset = 1u << 30, DmaFifoReset = 1u << 31, DmaTxEnable = 1u << 28, DmaRxEnable = 1u << 27, Segments = 1u << 18;
    const uint SoftReset = 1u << 27, IsSlave = 1u << 26, RsckDataOut = 1u << 3, ClockMode13 = 1u << 2;
    const uint QuadThroughout = 1u << 3;
    const uint InFifoFull = 1u << 0, CommandError = 1u << 16, BufferAddressError = 1u << 15;
    const int BufferBytes = 64, FifoBytes = 8;

    /// <summary>A half-duplex command's operation: its low four bits, or <see cref="LeaveQuad"/>.</summary>
    const int WriteBuffer = 1, ReadBuffer = 2, WriteDma = 3, ReadDma = 4, EndSegment = 5, EnterQuad = 6, EndWriting = 7, LeaveQuad = 0xDD;

    /// <summary>The ESP32-C3's slave puts the last whole byte in the place of a last byte that is not whole, where the others keep the
    /// bits that came with those before them, and counts a single clock, which the others do not.</summary>
    public bool RepeatsWholeByte { get; init; }

    /// <summary>BUF_ADDR_ERR tells of a byte past the buffer only, as on the ESP32-C6; else of the buffer's last too.</summary>
    public bool ErrorsPastBufferOnly { get; init; }

    /// <summary>Takes up to the given number of MISO bytes from the bound GDMA OUT channel.</summary>
    public Func<int, byte[]>? PullDma { get; set; }

    /// <summary>Hands MOSI bytes to the bound GDMA IN channel, the last of a frame or not; false if it has no room.</summary>
    public Func<byte[], bool, bool>? PushDma { get; set; }

    Gpio? slavePins;
    int[] slaveInputs = [];
    bool slaveArmed, slaveSelected, slaveClock;

    // The transaction: the clock's edges that took bits, the data's bits, and the data's bytes that are done.
    int slaveClocks, slaveBits, bytesIn, bytesOut;
    int shift, wholeByte;

    // The byte that goes out: how many of its bits have, and the levels and drives of the data lines.
    int bitsOut;
    bool sending;
    uint slaveLevels;
    int slaveWidth = 1;

    // Half duplex: the command and its address, the clocks before its data, and its lines; the operation is 0 for a wrong command.
    int command, operation, address, addressWidth, headClocks;

    // What waits to go out: from the buffer, and from DMA with the last 8 bytes that came by it.
    readonly Queue<byte> fifo = new();
    int fifoNext;
    byte? dmaAhead;
    readonly byte[] dmaPast = new byte[FifoBytes];
    int dmaPulled;

    /// <summary>The last byte received for DMA, kept back until it is known whether it ends the frame.</summary>
    byte? dmaHeld;

    /// <summary>SPI_SLAVE SLAVE_MODE (bit 26).</summary>
    public bool SlaveMode => 0 != (registers.Read(SlaveConf) & IsSlave);

    bool FullDuplexSlave => 0 != (registers.Read(UserRegister) & 1);

    bool Quad => 0 != (registers.Read(UserRegister) & QuadThroughout);

    bool SendsByDma => FullDuplexSlave ? 0 != (registers.Read(DmaConf) & DmaTxEnable) : ReadDma == operation;

    bool TakesByDma => FullDuplexSlave ? 0 != (registers.Read(DmaConf) & DmaRxEnable) : WriteDma == operation;

    void WriteSlaveConf(uint value)
    {
        bool wasSlave = SlaveMode;
        registers.Write(SlaveConf, value & ~SoftReset);
        if (0 != (value & SoftReset))
        {
            slaveArmed = false;
            fifoNext = 0;
            RestartSlave();
        }
        if (SlaveMode == wasSlave || null == slavePins) return;
        if (SlaveMode)
        {
            slavePins.AnswerOn(slaveInputs);
            slaveClock = SlaveInput(SpiLine.Clock);
            slaveSelected = false;
            FollowSlaveLines(0);
        }
        else
        {
            slavePins.StopAnswering(slaveInputs);
            slaveSelected = false;
            RestartSlave();
        }
        ReportSlaveLines(0);
    }

    void WriteDmaConf(uint value)
    {
        registers.Write(DmaConf, value & ~(RxFifoReset | BufferFifoReset | DmaFifoReset));
        if (0 != (value & BufferFifoReset)) RefillFifo(0);
        if (0 != (value & DmaFifoReset)) dmaAhead = null;
        if (0 != (value & (DmaFifoReset | RxFifoReset))) dmaHeld = null;
    }

    void ClearSlave()
    {
        if (SlaveMode) slavePins?.StopAnswering(slaveInputs);
        slaveArmed = slaveSelected = false;
        fifo.Clear();
        (fifoNext, dmaPulled, wholeByte, shift) = (0, 0, 0, 0);
        Array.Clear(dmaPast);
        dmaAhead = dmaHeld = null;
        slaveLevels = 0;
        RestartSlave();
    }

    /// <summary>Empties the FIFO and fills it from the buffer's byte <paramref name="first"/> on.</summary>
    void RefillFifo(int first)
    {
        fifo.Clear();
        fifoNext = first;
        while (FifoBytes > fifo.Count) FetchByte();
    }

    void FetchByte()
    {
        int at = Math.Min(fifoNext++, BufferBytes - 1);
        fifo.Enqueue((byte)(buffer[at / 4] >> 8 * (at % 4)));
    }

    bool SlaveInput(SpiLine line) => slavePins!.InputSignal((uint)slaveInputs[(int)line]);

    /// <summary>An input pin has changed, <paramref name="age"/> seconds ago.</summary>
    internal void FollowSlave(double age)
    {
        if (null != slavePins && SlaveMode) FollowSlaveLines(age);
    }

    void FollowSlaveLines(double age)
    {
        // The slave's CS0 and clock are the inputs whose numbers are the outputs'.
        bool selected = !SlaveInput(SpiLine.Select0), clock = SlaveInput(SpiLine.Clock);
        if (selected != slaveSelected)
        {
            if (selected)
            {
                RestartSlave();
                slaveSelected = true;
                if (FullDuplexSlave && 0 == (registers.Read(SlaveConf) & ClockMode13)) PutOut();
            }
            else
            {
                FinishSlave();
                slaveSelected = false;
            }
            ReportSlaveLines(age);
        }
        if (clock == slaveClock) return;
        slaveClock = clock;
        if (!slaveSelected) return;
        uint user = registers.Read(UserRegister);
        bool takes = clock != (0 != (user & 1u << 8));
        bool puts = 0 != (registers.Read(SlaveConf) & RsckDataOut) ? takes : clock == (0 != (user & 1u << 5));
        if (takes) TakeIn();
        if (puts && (FullDuplexSlave || (operation is ReadBuffer or ReadDma && headClocks <= slaveClocks))) PutOut();
        if (puts) ReportSlaveLines(age);
    }

    void RestartSlave()
    {
        slaveClocks = slaveBits = bytesIn = bytesOut = bitsOut = 0;
        (command, operation, address, headClocks, slaveWidth) = (0, 0, 0, 0, 1);
        sending = false;
    }

    /// <summary>The next bits of the data go out.</summary>
    void PutOut()
    {
        sending = true;
        bool leastFirst = 0 != (registers.Read(ControlRegister) & LeastBitFirst.Write);
        int value = leastFirst ? Reversed(ByteToSend()) : ByteToSend();
        bitsOut += slaveWidth;
        uint levels = (uint)(value >> 8 - bitsOut) & (1u << slaveWidth) - 1;
        // A single line's bit is on MISO.
        slaveLevels = 1 == slaveWidth ? levels << 1 : levels;
    }

    byte ByteToSend()
    {
        if (!SendsByDma)
        {
            while (FifoBytes > fifo.Count) FetchByte();
            return fifo.Peek();
        }
        if (null == dmaAhead && PullDma?.Invoke(1) is [byte next])
        {
            dmaAhead = next;
            dmaPast[dmaPulled++ % FifoBytes] = next;
        }
        // Without data the FIFO's next place still has what was there 8 bytes before.
        return dmaAhead ?? dmaPast[dmaPulled % FifoBytes];
    }

    /// <summary>The byte that goes out has: the next takes its place, before the byte that came in with it is kept.</summary>
    void ByteSent()
    {
        bitsOut = 0;
        ++bytesOut;
        if (SendsByDma) dmaAhead = null;
        else
        {
            fifo.Dequeue();
            FetchByte();
        }
    }

    /// <summary>The clock's edge that takes a bit from each line in use.</summary>
    void TakeIn()
    {
        ++slaveClocks;
        if (!FullDuplexSlave && !TakeHead()) return;
        slaveBits += slaveWidth;
        if (sending && 0 == slaveBits % 8) ByteSent();
        if (operation is ReadBuffer or ReadDma) return;
        for (int line = slaveWidth - 1; 0 <= line; --line) shift = shift << 1 | (SlaveInput(SpiLine.Mosi + line) ? 1 : 0);
        if (0 != slaveBits % 8) return;
        wholeByte = shift & 0xFF;
        KeepByte((byte)wholeByte);
    }

    /// <summary>Takes the bits of a half-duplex command and address; true once the data has begun.</summary>
    bool TakeHead()
    {
        int commandClocks = 8 / (Quad ? 4 : 1);
        if (commandClocks >= slaveClocks)
        {
            for (int line = Quad ? 3 : 0; 0 <= line; --line) command = command << 1 | (SlaveInput(SpiLine.Mosi + line) ? 1 : 0);
            if (commandClocks == slaveClocks) Decode();
            return false;
        }
        if (0 == operation) return false;
        int addressClocks = 8 / addressWidth;
        if (commandClocks + addressClocks >= slaveClocks)
        {
            for (int line = addressWidth - 1; 0 <= line; --line) address = address << 1 | (SlaveInput(SpiLine.Mosi + line) ? 1 : 0);
            if (commandClocks + addressClocks != slaveClocks) return false;
            headClocks = slaveClocks + 8;
            address &= BufferBytes - 1;
            if (ReadBuffer == operation) RefillFifo(address);
            return false;
        }
        return headClocks < slaveClocks && operation <= ReadDma;
    }

    /// <summary>The high four bits of a command name the lines: 0 one throughout, 1 and 2 the data on two and four, 5 and A the
    /// address too.</summary>
    void Decode()
    {
        int lines = command >> 4, low = command & 0xF;
        operation = LeaveQuad == command ? LeaveQuad
            : (low is >= WriteBuffer and <= ReadDma && lines is 0 or 1 or 2 or 5 or 0xA) || (low is >= EndSegment and <= 0xA && lines is 0 or 0xA) ? low : 0;
        slaveWidth = lines switch { 1 or 5 => 2, 2 or 0xA => 4, _ => 1 };
        addressWidth = Quad || 0xA == lines ? 4 : 5 == lines ? 2 : 1;
        if (0 != operation) headClocks = int.MaxValue; // until the address has come
    }

    void KeepByte(byte value)
    {
        if (0 != (registers.Read(ControlRegister) & LeastBitFirst.Read)) value = Reversed(value);
        if (TakesByDma)
        {
            if (dmaHeld is byte held) PushByte(held, false);
            dmaHeld = value;
        }
        else
        {
            int at = Math.Min((FullDuplexSlave ? 0 : address) + bytesIn, BufferBytes - 1), place = 8 * (at % 4);
            buffer[at / 4] = buffer[at / 4] & ~(0xFFu << place) | (uint)value << place;
        }
        ++bytesIn;
    }

    void PushByte(byte value, bool endOfFrame)
    {
        if (false == PushDma?.Invoke([value], endOfFrame)) interruptRaw |= InFifoFull;
    }

    /// <summary>Chip select has risen: the transaction ends.</summary>
    void FinishSlave()
    {
        bool fullDuplex = FullDuplexSlave, counts = RepeatsWholeByte || !fullDuplex || 1 != slaveBits;
        bool takes = fullDuplex || operation is WriteBuffer or WriteDma;
        if (takes && counts && 0 != slaveBits % 8) KeepByte((byte)(RepeatsWholeByte ? wholeByte : shift));
        bool sends = fullDuplex || operation is ReadBuffer or ReadDma;
        int reached = (fullDuplex ? 0 : address) + Math.Max(takes && !TakesByDma ? bytesIn : 0, sends && !SendsByDma ? bytesOut : 0);
        if (reached > (ErrorsPastBufferOnly ? BufferBytes : BufferBytes - 1)) interruptRaw |= BufferAddressError;
        uint status = registers.Read(SlaveStatus);
        if (fullDuplex)
        {
            if (0 < slaveBits) status = status & ~0x3FFFFu | (uint)(counts ? slaveBits : 0) & 0x3FFFF;
            if (dmaHeld is byte last) PushByte(last, true);
            dmaHeld = null;
        }
        else if (0 < slaveClocks) status = FinishCommand(status);
        registers.Write(SlaveStatus, status);
        slaveArmed = false;
        ++Transfers;
        interruptRaw |= TransDone;
        RestartSlave();
        if (fullDuplex && 0 == (registers.Read(DmaConf) & DmaTxEnable)) RefillFifo(0);
    }

    /// <summary>The end of a half-duplex command; returns SPI_SLAVE1's new value.</summary>
    uint FinishCommand(uint status)
    {
        if (0 == operation)
        {
            interruptRaw |= CommandError;
            return status;
        }
        interruptRaw |= operation switch
        {
            WriteBuffer => 1u << 11, ReadBuffer => 1u << 10, WriteDma => 1u << 9, ReadDma => 1u << 8,
            EndSegment => 1u << 13, EnterQuad => 1u << 3, LeaveQuad => 1u << 2, _ => 1u << operation - 3,
        };
        uint user = registers.Read(UserRegister);
        if (EnterQuad == operation) registers.Write(UserRegister, user | QuadThroughout);
        if (LeaveQuad == operation) registers.Write(UserRegister, user & ~QuadThroughout);
        bool segments = 0 != (registers.Read(DmaConf) & Segments);
        if (segments ? operation is EndSegment or EndWriting : WriteDma == operation)
        {
            if (dmaHeld is byte last) PushByte(last, true);
            dmaHeld = null;
        }
        // SPI_SLAVE's enables of the length, by operation: RDDMA, WRDMA, RDBUF, and WRBUF from bit 8.
        bool lengthKept = operation <= ReadDma && 0 != (registers.Read(SlaveConf) & 1u << 12 - operation);
        uint length = lengthKept ? (uint)slaveBits & 0x3FFFF : status & 0x3FFFF;
        return (uint)address << 26 | (uint)command << 18 | length;
    }

    bool SlaveLevel(SpiLine line) => line is >= SpiLine.Mosi and <= SpiLine.Hold && 0 != (slaveLevels >> (line - SpiLine.Mosi) & 1);

    /// <summary>MISO is driven while the slave is selected in full duplex; in half duplex the data's lines are while it sends.</summary>
    bool SlaveDrives(SpiLine line) => slaveSelected && (FullDuplexSlave || (sending && 1 == slaveWidth) ? SpiLine.Miso == line
        : sending && line is >= SpiLine.Mosi and <= SpiLine.Hold && slaveWidth > line - SpiLine.Mosi);

    void ReportSlaveLines(double age)
    {
        uint levels = Levels(), changed = levels ^ lastLevels;
        lastLevels = levels;
        for (var line = SpiLine.Mosi; SpiLine.Hold >= line; ++line)
            if (0 != (changed >> 2 * (int)line & 3) && true == slavePins?.Watched((uint)slaveInputs[(int)line])) slavePins.Report((uint)slaveInputs[(int)line], age);
    }
}
