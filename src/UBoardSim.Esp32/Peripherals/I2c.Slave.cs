// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 27 (I2C Controller): 27.4.4 (SCL stretching), 27.4.12 (slave
// addressing), and 27.5 (programming); register fields from ESP-IDF soc/esp32s3/register/soc/i2c_reg.h. What each edge of the
// lines does to the registers is as tools/measurements/s3_i2c_slave found it on a Feather ESP32-S3 TFT.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The controller as a slave (CTR's MS_MODE clear), following SCL and SDA edge by edge. It acknowledges SLAVE_ADDR's address of 7
/// or 10 bits, or a general call with ADDR_BROADCASTING_EN, and puts what a master writes in the receive FIFO. A byte to send is
/// taken from the transmit FIFO before its turn comes: the first as the address matches, and each next one once the master has
/// acknowledged a byte. With an empty FIFO the first byte out is the address byte, still in the shift register, and the others are
/// 0xFF. With SLAVE_SCL_STRETCH_EN the slave holds SCL low once it is addressed for reading, when it has nothing to send, when the
/// receive FIFO is full, and, with SLAVE_BYTE_ACK_CTL_EN, before each acknowledgment, until the program sets SLAVE_SCL_STRETCH_CLR.
/// The classic ESP32's slave (its TRM's chapter 21) has no stretching and no general call; the rest is taken to be the same.
/// </summary>
public sealed partial class I2c
{
    const uint StretchRegister = 0x84, TransmitRam = 0x100, ReceiveRam = 0x180, GeneralCall = 1u << 17;
    const uint CauseAddressed = 0, CauseTransmitEmpty = 1, CauseReceiveFull = 2, CauseNone = 3;
    const uint MainAddress = 1, MainAckAddress = 2;
    const int RamBytes = 32;

    // The FIFOs' memory, which FIFO_CONF's FIFO_ADDR_CFG_EN lets a master address.
    readonly byte[] transmitRam = new byte[RamBytes];
    readonly byte[] receiveRam = new byte[RamBytes];

    // What SCL_STRETCH_CONF was at the last CONF_UPGATE.
    uint stretchSettings;
    uint stretchCause = CauseNone;
    bool followedScl = true, followedSda = true;
    // Whether the master reads (SR's SLAVE_RW), the slave is addressed (SLAVE_ADDRESSED), a 10-bit address's first byte or all of
    // it has matched, the shift register has a byte to send, and SCL is held low.
    bool slaveReads, slaveAddressed, firstMatched, tenBitsMatched, shiftLoaded, holding, ramAddressed;
    int slaveBit, ramPlace;
    byte shift;
    // The level SDA takes at a time in APB ticks, and when SCL is let go.
    (ulong At, bool Level)? sdaDue;
    ulong? releaseAt;

    /// <summary>Whether the controller follows the lines as a slave.</summary>
    public bool IsSlave => OnLines && !MasterOnly && 0 == (registers.Read(0x04) & 1u << 4);

    bool Stretches => 0 != (stretchSettings & 1u << 10);

    bool ProgramAcknowledges => 0 != (stretchSettings & 1u << 12);

    bool RamByAddress => 0 != (registers.Read(0x18) & 1u << 11);

    // SR's STRETCH_CAUSE outlasts CTR's FSM_RST, as measured.
    void ResetSlave()
    {
        slaveReads = slaveAddressed = firstMatched = tenBitsMatched = shiftLoaded = holding = ramAddressed = stopped = startAfterStop = false;
        slaveBit = 0;
        sdaDue = null;
        releaseAt = null;
    }

    // When the edge that the slave is following came.
    ulong edgeAt;

    /// <summary>Looks at the lines, one of which may have changed <paramref name="age"/> seconds ago, as a slave does.</summary>
    public void FollowLines(double age = 0)
    {
        edgeAt = now - Math.Min(now, (ulong)Math.Round(age * Hz));
        if (!IsSlave)
        {
            (followedScl, followedSda) = (SclHigh, SdaHigh);
            return;
        }
        bool scl = SclHigh, sda = SdaHigh;
        if (scl == followedScl && sda == followedSda) return;
        bool wasHigh = followedScl, changed = sda != followedSda;
        (followedScl, followedSda) = (scl, sda);
        if (wasHigh && scl && changed)
        {
            if (sda) SlaveStop();
            else SlaveStart();
        }
        else if (scl && !wasHigh) SlaveRise(sda);
        else if (wasHigh && !scl) SlaveFall();
    }

    void SlaveStart()
    {
        interruptRaw |= StartDetected;
        busBusy = true;
        startAfterStop = stopped;
        stopped = false;
        mainState = MainAddress;
        // The first fall of SCL belongs to the START.
        slaveBit = -1;
        firstMatched = ramAddressed = false;
        shift = 0;
        sdaDue = null;
        SdaOut = true;
    }

    void SlaveStop()
    {
        if (!busBusy) return;
        interruptRaw |= TransComplete;
        busBusy = slaveAddressed = firstMatched = tenBitsMatched = false;
        slaveBit = 0;
        sdaDue = null;
        stopped = true;
    }

    bool Receives => MainAddress == mainState || MainRead == mainState;

    void SlaveRise(bool sda)
    {
        if (!busBusy) return;
        if (8 > slaveBit)
        {
            if (!Receives) return;
            // The address comes with its highest bit first, whatever the order of the data.
            bool lowestFirst = MainRead == mainState && 0 != (registers.Read(0x04) & 1u << 7);
            int weight = lowestFirst ? 1 << slaveBit : 0x80 >> slaveBit;
            if (sda) shift |= (byte)weight;
            // The program decides on the acknowledgment with the byte in the FIFO.
            if (7 == slaveBit && MainRead == mainState && ProgramAcknowledges) StoreByte();
            return;
        }
        // A byte that ended the slave's part leaves it waiting for the next START.
        if (8 < slaveBit) return;
        switch (mainState)
        {
            case MainAckAddress:
                interruptRaw |= SlaveByteDone;
                slaveAddressed = matched;
                break;
            case MainSendAck:
                interruptRaw |= SlaveByteDone;
                if (sda) interruptRaw |= Nack;
                else nacked = true;
                acknowledged = !sda;
                break;
            case MainWaitAck:
                interruptRaw |= SlaveByteDone;
                // RESP_REC is 1 for a slave whose byte was acknowledged.
                nacked = acknowledged = !sda;
                if (sda) interruptRaw |= Nack;
                else if (!shiftLoaded) LoadShift();
                break;
        }
    }

    // Whether a STOP came since the last START, and whether the last START came after one: BUS_BUSY then stays 0 until a repeated
    // START, as measured.
    bool stopped, startAfterStop;

    // Whether the address is the slave's, and the last data byte was acknowledged.
    bool matched, acknowledged;

    void SlaveFall()
    {
        if (!busBusy) return;
        ++slaveBit;
        if (8 > slaveBit)
        {
            if (MainWrite == mainState) SendBit();
            return;
        }
        if (8 == slaveBit)
        {
            switch (mainState)
            {
                case MainAddress: AddressByte(); break;
                case MainRead:
                    if (!ProgramAcknowledges) StoreByte();
                    mainState = MainSendAck;
                    if (ProgramAcknowledges && Stretches) Hold(stretchCause);
                    DriveSda(ProgramAcknowledges && 0 != (stretchSettings & 1u << 13));
                    break;
                case MainWrite:
                    mainState = MainWaitAck;
                    shiftLoaded = false;
                    shift = 0xFF;
                    if (nacked) LoadShift();
                    DriveSda(true);
                    break;
            }
            return;
        }
        // The fall after the ninth bit.
        switch (mainState)
        {
            case MainAckAddress when matched && slaveReads:
                stretchCause = CauseAddressed;
                interruptRaw |= Stretched;
                if (Stretches) Hold(CauseAddressed);
                else BeginSending();
                break;
            case MainAckAddress when matched:
                NextByte(MainRead);
                break;
            case MainAckAddress when firstMatched:
                NextByte(MainAddress);
                break;
            case MainAckAddress:
                DriveSda(true);
                break;
            case MainSendAck when !acknowledged:
                // Without an acknowledgment on the line the slave stays at this bit.
                slaveBit = 8;
                break;
            case MainSendAck:
                if (RamBytes <= receive.Count)
                {
                    stretchCause = CauseReceiveFull;
                    interruptRaw |= Stretched;
                    if (Stretches)
                    {
                        Hold(CauseReceiveFull);
                        DriveSda(true);
                        break;
                    }
                }
                NextByte(MainRead);
                break;
            case MainWaitAck when !acknowledged:
                DriveSda(true);
                break;
            case MainWaitAck:
                // With nothing to send the slave holds the clock or, if it may not, takes no further part: the master reads 0xFF.
                if (shiftLoaded) BeginSending();
                else if (Stretches) Hold(CauseTransmitEmpty);
                else DriveSda(true);
                break;
        }
    }

    void NextByte(uint state)
    {
        mainState = state;
        slaveBit = 0;
        shift = 0;
        acknowledged = false;
        DriveSda(true);
    }

    void AddressByte()
    {
        uint own = registers.Read(0x10);
        byte received = shift;
        bool reads = 0 != (received & 1);
        mainState = MainAckAddress;
        matched = false;
        if (firstMatched)
        {
            // The second byte of a 10-bit address.
            matched = tenBitsMatched = (own >> 7 & 0xFF) == received;
            firstMatched = false;
        }
        else
        {
            slaveReads = reads;
            bool general = 0 == received;
            if (general) interruptRaw |= GeneralCall;
            bool same = (own & 0x7F) == received >> 1;
            if (0 == (own & 1u << 31)) matched = same;
            else if (reads) matched = same && tenBitsMatched;
            else firstMatched = same;
            matched |= general && !olderLayout && 0 != (registers.Read(0x04) & 1u << 14);
        }
        if (matched && slaveReads) LoadShift();
        DriveSda(!matched && !firstMatched);
    }

    void StoreByte()
    {
        if (RamByAddress)
        {
            if (!ramAddressed)
            {
                ramAddressed = true;
                ramPlace = shift;
                return;
            }
            receiveRam[ramPlace++ % RamBytes] = shift;
            if (olderLayout) return;
        }
        if (RamBytes > receive.Count) Receive(shift);
        else interruptRaw |= ReceiveOverflow;
    }

    /// <summary>Takes the next byte to send, if there is one.</summary>
    void LoadShift()
    {
        if (RamByAddress) shift = transmitRam[ramPlace++ % RamBytes];
        else if (0 == transmit.Count) return;
        else shift = TakeTransmit();
        shiftLoaded = true;
    }

    void BeginSending()
    {
        if (!shiftLoaded) LoadShift();
        mainState = MainWrite;
        slaveBit = 0;
        SendBit();
    }

    void SendBit() => DriveSda(0 != (shift & (0 != (registers.Read(0x04) & 1u << 6) ? 1 << slaveBit : 0x80 >> slaveBit)));

    /// <summary>Changes SDA after SDA_HOLD_TIME, counted from when SCL's fall has reached the controller.</summary>
    void DriveSda(bool level) => sdaDue = (edgeAt + ClockTicks(Period(0x30) + LineLatency), level);

    /// <summary>Holds SCL low until the program lets it go.</summary>
    void Hold(uint cause)
    {
        stretchCause = cause;
        interruptRaw |= Stretched;
        holding = true;
        SclOut = false;
        LinesChanged?.Invoke((now - edgeAt) / Hz);
    }

    /// <summary>SLAVE_SCL_STRETCH_CLR: SCL is let go STRETCH_PROTECT_NUM cycles after SDA has its next level.</summary>
    void LetGo()
    {
        if (!holding) return;
        holding = false;
        edgeAt = now;
        if (MainWaitAck == mainState || MainAckAddress == mainState) BeginSending();
        else if (9 == slaveBit) NextByte(MainRead);
        else DriveSda(0 != (stretchSettings & 1u << 13));
        releaseAt = sdaDue!.Value.At + (0 == (stretchSettings & 0x3FF) ? 0 : ClockTicks(stretchSettings & 0x3FF));
    }

    ulong? SlaveDeadline
    {
        get
        {
            ulong first = Math.Min(sdaDue?.At ?? ulong.MaxValue, releaseAt ?? ulong.MaxValue);
            return ulong.MaxValue == first ? null : first > now ? first - now : 0;
        }
    }

    /// <summary>Carries out the changes of the slave's lines that are due by <paramref name="end"/>.</summary>
    void SlaveUntil(ulong end)
    {
        while (true)
        {
            ulong first = Math.Min(sdaDue?.At ?? ulong.MaxValue, releaseAt ?? ulong.MaxValue);
            if (first > end) return;
            now = Math.Max(now, first);
            if (sdaDue is var (at, level) && at <= first)
            {
                sdaDue = null;
                if (level == SdaOut) continue;
                SdaOut = level;
            }
            else
            {
                releaseAt = null;
                SclOut = true;
            }
            LinesChanged?.Invoke((end - first) / Hz);
            FollowLines();
        }
    }
}
