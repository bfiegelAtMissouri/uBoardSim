// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: MFRC522 Standard performance MIFARE and NTAG frontend data sheet, rev. 3.9 (NXP); ISO/IEC 14443-3
// (REQA, WUPA, anticollision, SELECT, HLTA, and CRC_A).

namespace UBoardSim.Components;

/// <summary>
/// An MFRC522 RFID reader on SPI (as on the RC522 modules) and a MIFARE Classic 1K card with a 4-byte UID that can be
/// held at it. On SPI, a transaction starts with NSS low; its first byte is an address, (register &lt;&lt; 1) with bit 7
/// set for a read. In a read, each later byte is the next address, and the reader answers each with the register
/// named before it; in a write, each later byte is data for the register. Modeled: VersionReg (0x92, version 2.0), the
/// soft reset, the FIFO (64 bytes, FIFOLevelReg, flush), ComIrqReg and DivIrqReg with their set and clear writes,
/// ErrorReg, ControlReg's RxLastBits, the CalcCRC command (CRC_A, preset 0x6363), and the Transceive command started
/// by BitFramingReg's StartSend. The card answers REQA and WUPA (ATQA 0x0004), anticollision, SELECT (SAK 0x08, with
/// its CRC_A), and HLTA. A frame the card does not answer, or any frame while no card is present, sets the timer
/// interrupt, as the reader's timeout would. MIFARE authentication and the card's memory are not modeled, so
/// MFAuthent fails. Commands take no time, and the other registers are memory.
/// </summary>
public sealed class Mfrc522 : ISpiDevice
{
    private const int CommandReg = 0x01, ComIrqReg = 0x04, DivIrqReg = 0x05, ErrorReg = 0x06, Status2Reg = 0x08,
        FifoDataReg = 0x09, FifoLevelReg = 0x0A, ControlReg = 0x0C, BitFramingReg = 0x0D, CrcResultRegH = 0x21,
        CrcResultRegL = 0x22, VersionReg = 0x37;
    private const byte Idle = 0x00, CalcCrc = 0x03, Transceive = 0x0C, MfAuthent = 0x0E, SoftReset = 0x0F;

    private enum CardState
    {
        Idle,
        Ready,
        Active,
        Halted,
    }

    private readonly IDigitalPin select;
    private readonly byte[] registers = new byte[64];
    private readonly Queue<byte> fifo = new();
    private int? address;
    private bool reading;
    private CardState card;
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

    /// <summary>The card's 4-byte UID.</summary>
    public byte[] Uid { get; set; } = [0xDE, 0xAD, 0xBE, 0xEF];

    /// <summary>True while a card is held at the reader. Taking it away and back resets it.</summary>
    public bool CardPresent
    {
        get => cardPresent;
        set
        {
            if (value != cardPresent)
            {
                card = CardState.Idle;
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
        registers[0x14] = 0x80; // TxControlReg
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
            case VersionReg or ControlReg or Status2Reg or CrcResultRegH or CrcResultRegL:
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
                ushort crc = CrcA(fifo.ToArray());
                fifo.Clear();
                registers[CrcResultRegL] = (byte)crc;
                registers[CrcResultRegH] = (byte)(crc >> 8);
                registers[DivIrqReg] |= 0x04;
                registers[CommandReg] = Idle;
                break;
            }
            case MfAuthent:
                // Authentication is not modeled: the command ends without turning Crypto1 on.
                fifo.Clear();
                registers[ComIrqReg] |= 0x10;
                registers[CommandReg] = Idle;
                break;
        }
    }

    /// <summary>Sends the FIFO's bytes to the card (the last with BitFramingReg's TxLastBits bits) and puts its answer
    /// in the FIFO.</summary>
    private void Transmit()
    {
        byte[] frame = fifo.ToArray();
        fifo.Clear();
        int lastBits = registers[BitFramingReg] & 7;
        byte[]? answer = cardPresent ? Answer(frame, lastBits) : null;
        registers[ErrorReg] = 0;
        if (null == answer)
        {
            registers[ComIrqReg] |= 0x01; // TimerIRq: no answer before the timeout
            return;
        }
        foreach (byte value in answer)
        {
            fifo.Enqueue(value);
        }
        registers[ControlReg] = (byte)(registers[ControlReg] & ~7);
        registers[ComIrqReg] |= 0x30; // RxIRq and IdleIRq
    }

    private byte[]? Answer(byte[] frame, int lastBits)
    {
        if (1 == frame.Length && 7 == lastBits && (0x26 == frame[0] || 0x52 == frame[0]))
        {
            // REQA wakes an idle card; WUPA also a halted one.
            if (CardState.Idle == card || (0x52 == frame[0] && CardState.Halted == card))
            {
                card = CardState.Ready;
                return [0x04, 0x00];
            }
            return null;
        }
        if (2 <= frame.Length && 0x50 == frame[0] && 0x00 == frame[1])
        {
            card = CardState.Halted;
            return null;
        }
        if (2 <= frame.Length && 0x93 == frame[0] && CardState.Ready <= card && CardState.Halted != card)
        {
            byte[] uidAndCheck = [.. Uid, (byte)(Uid[0] ^ Uid[1] ^ Uid[2] ^ Uid[3])];
            if (0x70 == frame[1] && 7 <= frame.Length && frame.AsSpan(2, 5).SequenceEqual(uidAndCheck))
            {
                card = CardState.Active;
                ushort crc = CrcA([0x08]);
                return [0x08, (byte)crc, (byte)(crc >> 8)];
            }
            // Anticollision: the card sends the bytes of its UID and check byte after the ones the reader names.
            int known = Math.Clamp((frame[1] >> 4) - 2, 0, 5);
            return uidAndCheck[known..];
        }
        return null;
    }

    /// <summary>ISO/IEC 14443-3 CRC_A: preset 0x6363, polynomial x^16 + x^12 + x^5 + 1, bits least significant
    /// first.</summary>
    public static ushort CrcA(ReadOnlySpan<byte> data)
    {
        int crc = 0x6363;
        foreach (byte value in data)
        {
            int b = value ^ (crc & 0xFF);
            b = (b ^ (b << 4)) & 0xFF;
            crc = (crc >> 8) ^ (b << 8) ^ (b << 3) ^ (b >> 4);
        }
        return (ushort)crc;
    }
}
