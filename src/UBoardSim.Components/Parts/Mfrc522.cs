// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: MFRC522 Standard performance MIFARE and NTAG frontend data sheet, rev. 3.9 (NXP).

namespace UBoardSim.Components;

/// <summary>
/// An MFRC522 RFID reader on SPI (as on the RC522 modules) and the <see cref="MifareClassicCard"/> that can be held at it. On SPI, a transaction starts with NSS low; its first byte is an address, (register &lt;&lt; 1) with bit 7
/// set for a read. In a read, each later byte is the next address, and the reader answers each with the register
/// named before it; in a write, each later byte is data for the register. Modeled: VersionReg (0x92, version 2.0), the
/// soft reset, the FIFO (64 bytes, FIFOLevelReg, flush), ComIrqReg and DivIrqReg with their set and clear writes,
/// ErrorReg, ControlReg's RxLastBits, the CalcCRC command (CRC_A, preset 0x6363), the Transceive command started by
/// BitFramingReg's StartSend, the MFAuthent command with Status2Reg's MFCrypto1On, and TxControlReg's antenna bits, without
/// which no card has power. A frame the card does not answer, or any frame while no card is present, sets the timer
/// interrupt, as the reader's timeout would. Commands take no time, and the other registers are memory.
/// </summary>
public sealed class Mfrc522 : ISpiDevice
{
    private const int CommandReg = 0x01, ComIrqReg = 0x04, DivIrqReg = 0x05, ErrorReg = 0x06, Status2Reg = 0x08,
        FifoDataReg = 0x09, FifoLevelReg = 0x0A, ControlReg = 0x0C, BitFramingReg = 0x0D, TxControlReg = 0x14, CrcResultRegH = 0x21,
        CrcResultRegL = 0x22, VersionReg = 0x37;
    private const byte Idle = 0x00, CalcCrc = 0x03, Transceive = 0x0C, MfAuthent = 0x0E, SoftReset = 0x0F;

    /// <summary>Status2Reg's MFCrypto1On.</summary>
    private const byte Enciphering = 0x08;

    private readonly IDigitalPin select;
    private readonly byte[] registers = new byte[64];
    private readonly Queue<byte> fifo = new();
    private int? address;
    private bool reading;
    private bool cardPresent;

    public Mfrc522(IDigitalPin select, DigitalSignal? reset = null)
    {
        this.select = select;
        select.DriveChanged += pin =>
        {
            if (PinDrive.Low != pin.Drive)
            {
                address = null;
            }
        };
        if (null != reset)
        {
            reset.Changed += signal =>
            {
                if (!signal.Level)
                {
                    Reset();
                }
            };
        }
        Reset();
    }

    /// <summary>The card, which is at the reader while <see cref="CardPresent"/>.</summary>
    public MifareClassicCard Card { get; } = new();

    /// <summary>True while a card is held at the reader. Taking it away and back resets it.</summary>
    public bool CardPresent
    {
        get => cardPresent;
        set
        {
            if (value != cardPresent)
            {
                Card.LoseField();
            }
            cardPresent = value;
        }
    }

    private void Reset()
    {
        Array.Clear(registers);
        registers[VersionReg] = 0x92;
        registers[CommandReg] = 0x20;
        registers[0x11] = 0x3F; // ModeReg
        registers[TxControlReg] = 0x80;
        Card.LoseField();
        registers[0x26] = 0x48; // RFCfgReg
        fifo.Clear();
        address = null;
        answer = 0;
    }

    public bool Selected => PinDrive.Low == select.Drive;

    public byte? Outgoing => Selected ? answer : null;

    /// <summary>The register read for the next byte, or 0.</summary>
    private byte answer;

    /// <summary>The first byte is an address and whether to read. Reading, each byte names the register that the next one
    /// answers with; a 0 byte, which ends a read, names none.</summary>
    public void Receive(byte mosi)
    {
        if (null == address)
        {
            address = mosi >> 1 & 0x3F;
            reading = 0 != (mosi & 0x80);
        }
        else if (!reading)
        {
            WriteRegister(address.Value, mosi);
        }
        answer = reading && 0 != (mosi & 0x80) ? ReadRegister(mosi >> 1 & 0x3F) : (byte)0;
    }

    private byte ReadRegister(int register) => register switch
    {
        FifoDataReg => 0 < fifo.Count ? fifo.Dequeue() : (byte)0,
        FifoLevelReg => (byte)fifo.Count,
        _ => registers[register],
    };

    private void WriteRegister(int register, byte value)
    {
        switch (register)
        {
            case CommandReg:
                registers[CommandReg] = (byte)(value & 0x3F);
                Execute((byte)(value & 0x0F));
                break;
            case ComIrqReg or DivIrqReg:
                // Bit 7 set: the 1 bits written are set; clear: they are cleared.
                registers[register] = 0 != (value & 0x80)
                    ? (byte)(registers[register] | (value & 0x7F))
                    : (byte)(registers[register] & ~(value & 0x7F));
                break;
            case FifoDataReg:
                if (64 > fifo.Count)
                {
                    fifo.Enqueue(value);
                }
                break;
            case FifoLevelReg:
                if (0 != (value & 0x80))
                {
                    fifo.Clear();
                }
                break;
            case BitFramingReg:
                registers[BitFramingReg] = (byte)(value & 0x7F);
                if (0 != (value & 0x80) && Transceive == (registers[CommandReg] & 0x0F))
                {
                    Transmit();
                }
                break;
            case Status2Reg:
                // Software can only turn the cipher off.
                registers[Status2Reg] &= (byte)(value | ~Enciphering);
                break;
            case TxControlReg:
                registers[TxControlReg] = value;
                if (!FieldOn)
                {
                    Card.LoseField();
                }
                break;
            case VersionReg or ControlReg or CrcResultRegH or CrcResultRegL:
                break;
            default:
                registers[register] = value;
                break;
        }
    }

    private void Execute(byte command)
    {
        switch (command)
        {
            case SoftReset:
                Reset();
                registers[CommandReg] = Idle;
                break;
            case CalcCrc:
            {
                ushort crc = MifareClassicCard.CrcA(fifo.ToArray());
                fifo.Clear();
                registers[CrcResultRegL] = (byte)crc;
                registers[CrcResultRegH] = (byte)(crc >> 8);
                registers[DivIrqReg] |= 0x04;
                registers[CommandReg] = Idle;
                break;
            }
            case MfAuthent:
                Authenticate(fifo.ToArray());
                break;
        }
    }

    /// <summary>The antenna's drivers are on (TxControlReg Tx1RFEn or Tx2RFEn), which gives a card its power.</summary>
    private bool FieldOn => 0 != (registers[TxControlReg] & 3);

    /// <summary>MFAuthent, with the authentication command, the block, the key, and the card's UID in the FIFO. It ends by
    /// itself only when the card accepts the key.</summary>
    private void Authenticate(byte[] request)
    {
        fifo.Clear();
        registers[ErrorReg] = 0;
        registers[Status2Reg] &= unchecked((byte)~Enciphering);
        if (12 <= request.Length && CardPresent && FieldOn
            && Card.Authenticate(request[0], request[1], request.AsSpan(2, 6), request.AsSpan(8, 4)))
        {
            registers[Status2Reg] |= Enciphering;
            registers[ComIrqReg] |= 0x10; // IdleIRq
            registers[CommandReg] = Idle;
            return;
        }
        registers[ComIrqReg] |= 0x01; // TimerIRq
    }

    /// <summary>Sends the FIFO's bytes to the card (the last with BitFramingReg's TxLastBits bits) and puts its answer
    /// in the FIFO.</summary>
    private void Transmit()
    {
        byte[] frame = fifo.ToArray();
        fifo.Clear();
        int lastBits = registers[BitFramingReg] & 7;
        bool enciphered = 0 != (registers[Status2Reg] & Enciphering);
        var reply = cardPresent && FieldOn ? Card.Answer(frame, lastBits, enciphered) : null;
        registers[ErrorReg] = 0;
        if (reply is not { } received)
        {
            registers[ComIrqReg] |= 0x01; // TimerIRq: no answer before the timeout
            return;
        }
        foreach (byte value in received.Bytes)
        {
            fifo.Enqueue(value);
        }
        registers[ControlReg] = (byte)(registers[ControlReg] & ~7 | received.LastBits);
        registers[ComIrqReg] |= 0x30; // RxIRq and IdleIRq
    }
}
