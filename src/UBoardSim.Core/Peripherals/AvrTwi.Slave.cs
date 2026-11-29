// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "TWI - 2-wire
// Serial Interface" (slave receiver and slave transmitter modes, multi-master arbitration, the status code tables,
// TWAR and TWAMR).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The TWI's slave modes and arbitration. The TWI watches SDA and SCL: a START (SDA falling while SCL is high) begins
/// an address byte, shifted in on the rising SCL edges. The address matches when the bits that TWAMR does not mask
/// equal TWAR's, or it is the general call (0) with TWGCE set; with TWEA set, the TWI acknowledges it and enters the
/// slave receiver mode (for SLA+W) or the slave transmitter mode (for SLA+R). In the slave receiver mode it
/// acknowledges each byte while TWEA is set; in the slave transmitter mode it sends TWDR, and with TWEA clear that byte
/// is the last. After each byte and its acknowledge bit, TWINT is set with the status code, and the TWI holds SCL low
/// until TWINT is cleared. A STOP or repeated START while addressed gives status 0xA0; a START or STOP inside a byte
/// gives the bus error status 0x00. As a master, the TWI loses arbitration when it leaves SDA high for a 1 and the line
/// is low: it stops driving SDA, clocks out the rest of the byte, and reports 0x38, or, if the other master addressed
/// it, 0x68, 0x78, or 0xB0. A START requested while another master uses the bus waits for its STOP. The clock
/// synchronization of two masters (wired-AND SCL) is not modeled: arbitration is checked on the TWI's own clock, and
/// only in address and data bytes the TWI sends.
/// </summary>
public sealed partial class AvrTwi
{
    // Status codes (datasheet tables "Status Codes for Slave Receiver Mode" and "... Slave Transmitter Mode")
    public const byte StatusBusError = 0x00;
    public const byte StatusArbitrationLost = 0x38;
    public const byte StatusOwnSlawAck = 0x60;
    public const byte StatusArbitrationLostOwnSlawAck = 0x68;
    public const byte StatusGeneralCallAck = 0x70;
    public const byte StatusArbitrationLostGeneralCallAck = 0x78;
    public const byte StatusSlaveDataReceivedAck = 0x80;
    public const byte StatusSlaveDataReceivedNack = 0x88;
    public const byte StatusGeneralCallDataAck = 0x90;
    public const byte StatusGeneralCallDataNack = 0x98;
    public const byte StatusSlaveStop = 0xA0;
    public const byte StatusOwnSlarAck = 0xA8;
    public const byte StatusArbitrationLostOwnSlarAck = 0xB0;
    public const byte StatusSlaveDataSentAck = 0xB8;
    public const byte StatusSlaveDataSentNack = 0xC0;
    public const byte StatusSlaveLastDataSentAck = 0xC8;

    private const byte TWGCE = 0x01; // TWAR: general call recognition enable

    private enum SlaveState
    {
        /// <summary>No transfer on the bus, or one for another device.</summary>
        Idle,

        /// <summary>Shifting in an address byte after a START.</summary>
        Address,

        /// <summary>Addressed with SLA+W or the general call: receiving bytes.</summary>
        Receiving,

        /// <summary>Addressed with SLA+R: sending bytes.</summary>
        Transmitting,
    }

    private SlaveState slaveState;
    private bool lastSda = true;
    private bool lastScl = true;

    /// <summary>The rising SCL edges in the current byte: 1 to 8 for the data bits, 9 for the acknowledge bit.</summary>
    private int clockCount;
    private int shift;
    private bool addressMatched;
    private bool generalCall;
    private bool driveAck;
    private bool masterAcked;
    private byte transmitByte;
    private bool lastByte;

    /// <summary>True while the TWI holds SCL low because TWINT is set in a slave mode.</summary>
    private bool holdingScl;

    /// <summary>True between a START and a STOP on the bus.</summary>
    private bool busBusy;

    /// <summary>True while the TWI is the bus master: from its START until its STOP or a lost arbitration.</summary>
    private bool masterActive;

    /// <summary>True when the TWI lost arbitration in the byte it is sending.</summary>
    private bool arbitrationLost;

    /// <summary>True when a START was requested while another master used the bus.</summary>
    private bool startPending;

    private static bool SlaveStatus(byte status) => status is >= StatusOwnSlawAck and <= StatusSlaveLastDataSentAck;

    private void AttachBusMonitor()
    {
        foreach (var (port, pin, isSda) in new[] { (SdaPort, config.SdaPin, true), (SclPort, config.SclPin, false) })
        {
            if (null == port)
            {
                continue;
            }
            int watched = pin;
            bool watchingSda = isSda;
            port.PinChanged += (changedPin, high) =>
            {
                if (watched != changedPin)
                {
                    return;
                }
                if (0 == (cpu.Data[config.TWCR] & TWEN))
                {
                    // Disabled: only follow the lines, so the levels are right when the TWI is enabled.
                    if (watchingSda)
                    {
                        lastSda = high;
                    }
                    else
                    {
                        lastScl = high;
                    }
                    return;
                }
                if (watchingSda)
                {
                    SdaChanged(high);
                }
                else
                {
                    SclChanged(high);
                }
            };
        }
        lastSda = SdaPort?.PinLevel(config.SdaPin) ?? true;
        lastScl = SclPort?.PinLevel(config.SclPin) ?? true;
    }

    private bool Addressed => SlaveState.Receiving == slaveState || SlaveState.Transmitting == slaveState;

    /// <summary>True when the TWI answers the bus as a slave: it is not the master, or it lost the arbitration.</summary>
    private bool Responding => !masterActive || arbitrationLost;

    private void SdaChanged(bool high)
    {
        lastSda = high;
        if (!lastScl)
        {
            return;
        }
        // A STOP or repeated START comes in the high period of the first clock of a byte; one after the first clock is
        // at an illegal position.
        bool midByte = 1 < clockCount && (Addressed || SlaveState.Address == slaveState);
        if (midByte && Responding && (Addressed || addressMatched))
        {
            BusError();
            return;
        }
        if (!high)
        {
            // START or repeated START
            if (Addressed && Responding)
            {
                ReleaseSlaveLines();
                SetSlaveStatus(StatusSlaveStop, false);
            }
            busBusy = true;
            slaveState = SlaveState.Address;
            clockCount = 0;
            shift = 0;
            addressMatched = false;
        }
        else
        {
            // STOP
            if (Addressed && Responding)
            {
                ReleaseSlaveLines();
                SetSlaveStatus(StatusSlaveStop, false);
            }
            busBusy = false;
            slaveState = SlaveState.Idle;
            clockCount = 0;
            if (startPending)
            {
                startPending = false;
                busy = true;
                masterActive = true;
                arbitrationLost = false;
                startRepeated = false;
                EventHandler.Start(false);
            }
        }
    }

    private void SclChanged(bool high)
    {
        lastScl = high;
        if (SlaveState.Idle == slaveState)
        {
            return;
        }
        if (high)
        {
            ++clockCount;
            if (8 >= clockCount)
            {
                shift = (shift << 1) | (lastSda ? 1 : 0);
            }
            else if (SlaveState.Transmitting == slaveState)
            {
                masterAcked = !lastSda;
            }
            return;
        }

        // A falling edge.
        if (8 == clockCount)
        {
            AcknowledgeBit();
        }
        else if (9 == clockCount)
        {
            ByteComplete();
            clockCount = 0;
            shift = 0;
        }
        else if (SlaveState.Transmitting == slaveState && Responding)
        {
            DriveSda(0 == (transmitByte & (0x80 >> clockCount))); // the next bit
        }
    }

    /// <summary>After the eighth bit: the acknowledge bit follows.</summary>
    private void AcknowledgeBit()
    {
        bool twea = 0 != (cpu.Data[config.TWCR] & TWEA);
        driveAck = false;
        switch (slaveState)
        {
            case SlaveState.Address:
            {
                int address = shift >> 1;
                bool read = 0 != (shift & 1);
                byte twar = cpu.Data[config.TWAR];
                int mask = cpu.Data[config.TWAMR] >> 1;
                // Address 0 is the general call, never a slave's own address.
                bool own = 0 != address && 0 == ((address ^ (twar >> 1)) & ~mask & 0x7F);
                generalCall = 0 == address && !read && 0 != (twar & TWGCE);
                addressMatched = Responding && twea && (own || generalCall);
                driveAck = addressMatched;
                break;
            }
            case SlaveState.Receiving:
                driveAck = twea;
                break;
            case SlaveState.Transmitting:
                DriveSda(false); // the master acknowledges
                return;
        }
        if (driveAck)
        {
            DriveSda(true);
        }
    }

    /// <summary>After the acknowledge bit: TWINT and the status code, and SCL held low.</summary>
    private void ByteComplete()
    {
        switch (slaveState)
        {
            case SlaveState.Address:
                if (!addressMatched)
                {
                    slaveState = SlaveState.Idle; // another device's transfer, or the TWI's own
                    return;
                }
                DriveSda(false);
                bool read = 0 != (shift & 1);
                bool lost = masterActive && arbitrationLost;
                if (lost)
                {
                    masterActive = false;
                    busy = false;
                }
                slaveState = read ? SlaveState.Transmitting : SlaveState.Receiving;
                SetSlaveStatus(read
                    ? lost ? StatusArbitrationLostOwnSlarAck : StatusOwnSlarAck
                    : generalCall
                        ? lost ? StatusArbitrationLostGeneralCallAck : StatusGeneralCallAck
                        : lost ? StatusArbitrationLostOwnSlawAck : StatusOwnSlawAck, true);
                break;
            case SlaveState.Receiving:
                DriveSda(false);
                cpu.Data[config.TWDR] = (byte)shift;
                if (!driveAck)
                {
                    slaveState = SlaveState.Idle; // not addressed after a NOT ACK
                }
                SetSlaveStatus(generalCall
                    ? driveAck ? StatusGeneralCallDataAck : StatusGeneralCallDataNack
                    : driveAck ? StatusSlaveDataReceivedAck : StatusSlaveDataReceivedNack, true);
                break;
            case SlaveState.Transmitting:
                DriveSda(false);
                byte status = !masterAcked ? StatusSlaveDataSentNack
                    : lastByte ? StatusSlaveLastDataSentAck : StatusSlaveDataSentAck;
                if (StatusSlaveDataSentAck != status)
                {
                    slaveState = SlaveState.Idle; // not addressed; a master reading on gets ones
                }
                SetSlaveStatus(status, true);
                break;
        }
    }

    private void SetSlaveStatus(byte status, bool holdScl)
    {
        UpdateStatus(status);
        if (holdScl)
        {
            holdingScl = true;
            DriveScl(true);
        }
    }

    private void BusError()
    {
        ReleaseSlaveLines();
        slaveState = SlaveState.Idle;
        clockCount = 0;
        UpdateStatus(StatusBusError);
    }

    private void ReleaseSlaveLines()
    {
        DriveSda(false);
        if (holdingScl)
        {
            holdingScl = false;
            DriveScl(false);
        }
    }

    /// <summary>
    /// The program cleared TWINT in a slave mode: in the slave transmitter mode the first bit of TWDR goes on SDA, and
    /// the TWI releases SCL. TWEA read now decides whether this byte is the last.
    /// </summary>
    private void SlaveTwintCleared(byte twcr)
    {
        if (SlaveState.Transmitting == slaveState)
        {
            transmitByte = cpu.Data[config.TWDR];
            lastByte = 0 == (twcr & TWEA);
            DriveSda(0 == (transmitByte & 0x80));
        }
        if (holdingScl)
        {
            holdingScl = false;
            DriveScl(false);
        }
    }

    /// <summary>
    /// Called by the bus at the rising SCL edge of each bit the TWI sends as master: with SDA released for a 1 and
    /// the line low, another master won the arbitration.
    /// </summary>
    public void CheckArbitration(bool sentOne)
    {
        if (masterActive && sentOne && !arbitrationLost && !SdaLevel)
        {
            arbitrationLost = true;
            DriveSda(false);
        }
    }

    /// <summary>True when the TWI lost arbitration in the byte it is sending: the bus stops driving SDA.</summary>
    public bool ArbitrationLost => arbitrationLost;

    /// <summary>
    /// Called by the bus when a byte in which the TWI lost arbitration has been clocked out: unless the other master
    /// addressed the TWI (which already set the status), the status is 0x38 and the TWI leaves the bus.
    /// </summary>
    public void CompleteLostArbitration()
    {
        busy = false;
        masterActive = false;
        arbitrationLost = false;
        if (Addressed)
        {
            return;
        }
        DriveScl(false);
        DriveSda(false);
        UpdateStatus(StatusArbitrationLost);
    }

    private void ResetSlave()
    {
        slaveState = SlaveState.Idle;
        clockCount = 0;
        shift = 0;
        holdingScl = false;
        busBusy = false;
        masterActive = false;
        arbitrationLost = false;
        startPending = false;
        lastSda = SdaPort?.PinLevel(config.SdaPin) ?? true;
        lastScl = SclPort?.PinLevel(config.SclPin) ?? true;
    }
}
