// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: MF1S50yyX/V1 MIFARE Classic EV1 1K data sheet (NXP): memory organization, access conditions, and memory
// operations; ISO/IEC 14443-3 (REQA, WUPA, anticollision, SELECT, HLTA, and CRC_A).

namespace UBoardSim.Components;

/// <summary>
/// A MIFARE Classic 1K card with a 4-byte or a 7-byte UID: 16 sectors of four 16-byte blocks, the last of each holding key A, the
/// access bits, and key B. It is delivered with both keys FF FF FF FF FF FF, the access bits FF 07 80 69, and zeros in the
/// data blocks. It answers REQA, WUPA, anticollision, SELECT, HLTA, authentication with either key, and, in the sector
/// authenticated, read, write, increment, decrement, restore, and transfer as the access bits allow. The cipher between
/// reader and card (Crypto1) is left out, since neither the reader's registers nor the card's memory show it; a frame says
/// whether it was sent enciphered. An answer takes no time.
/// </summary>
public sealed class MifareClassicCard
{
    /// <summary>What a card sends back: bytes, the last with <see cref="LastBits"/> bits (0: all eight).</summary>
    public readonly record struct Reply(byte[] Bytes, int LastBits = 0);

    private enum State
    {
        Idle,
        Ready,
        ReadyForLevel2, // a 7-byte UID's first part selected
        Active,
        Halted,
    }

    /// <summary>The answers of 4 bits: done, an operation not allowed, and a frame whose CRC is wrong.</summary>
    private const byte Acknowledge = 0x0A, NotAllowed = 0x04, WrongCrc = 0x05;

    private const byte RequestIdle = 0x26, WakeUp = 0x52, SelectCascade1 = 0x93, SelectCascade2 = 0x95, CascadeTag = 0x88, Halt = 0x50, ReadBlock = 0x30, WriteBlock = 0xA0,
        Decrement = 0xC0, Increment = 0xC1, Restore = 0xC2, Transfer = 0xB0;

    public const byte AuthenticateWithKeyA = 0x60, AuthenticateWithKeyB = 0x61;

    private const int Blocks = 64, BlockLength = 16, KeyLength = 6, AccessBits = 6, KeyB = 10;

    private readonly byte[] memory = new byte[Blocks * BlockLength];
    private State state;
    private bool wokenFromHalt;
    private int? sector; // the one authenticated
    private bool withKeyB;
    private (byte Command, int Block)? pending; // a command whose data comes in the next frame
    private readonly byte[] transferBuffer = new byte[BlockLength];

    public MifareClassicCard()
    {
        for (int trailer = 3; Blocks > trailer; trailer += 4)
        {
            Block(trailer).Fill(0xFF);
            ((ReadOnlySpan<byte>)[0xFF, 0x07, 0x80, 0x69]).CopyTo(Block(trailer)[AccessBits..]);
        }
        Uid = [0xDE, 0xAD, 0xBE, 0xEF];
    }

    /// <summary>The UID of 4 or 7 bytes, which starts block 0: 4 bytes with their check byte, and then the SAK and the ATQA.</summary>
    public byte[] Uid
    {
        get => Block(0)[..uidLength].ToArray();
        set
        {
            uidLength = 7 == value.Length ? 7 : 4;
            Block(0)[..8].Clear();
            value.AsSpan(0, uidLength).CopyTo(Block(0));
            int next = uidLength;
            if (4 == uidLength) Block(0)[next++] = (byte)(value[0] ^ value[1] ^ value[2] ^ value[3]);
            Block(0)[next++] = 0x08;
            RequestAnswer.CopyTo(Block(0)[next..]);
        }
    }

    private int uidLength = 4;

    /// <summary>The ATQA: 0004h, or 0044h for a UID of two cascade levels.</summary>
    private byte[] RequestAnswer => [(byte)(7 == uidLength ? 0x44 : 0x04), 0x00];

    /// <summary>The card has been selected and waits for a command.</summary>
    public bool IsSelected => State.Active == state;

    /// <summary>A block's 16 bytes as they are in the memory, whatever the access bits.</summary>
    public Span<byte> Block(int block) => memory.AsSpan(BlockLength * block, BlockLength);

    /// <summary>The card leaves the reader's field: it forgets everything but its memory.</summary>
    public void LoseField()
    {
        state = State.Idle;
        wokenFromHalt = false;
        sector = null;
        pending = null;
    }

    /// <summary>Authenticates with a key for a block's sector, on a card that is selected; it does not answer a wrong one.
    /// </summary>
    public bool Authenticate(byte command, int block, ReadOnlySpan<byte> key, ReadOnlySpan<byte> uid)
    {
        sector = null;
        pending = null;
        if (State.Active != state)
        {
            return false;
        }
        bool keyB = AuthenticateWithKeyB == command;
        if (Blocks <= block || !uid.SequenceEqual(Block(0).Slice(uidLength - 4, 4))
            || !key.SequenceEqual(Block(block | 3).Slice(keyB ? KeyB : 0, KeyLength)))
        {
            Fail();
            return false;
        }
        sector = block / 4;
        withKeyB = keyB;
        return true;
    }

    /// <summary>Answers a frame whose last byte has <paramref name="lastBits"/> bits (0: all eight), or not (null).</summary>
    public Reply? Answer(byte[] frame, int lastBits, bool enciphered)
    {
        // A card that has authenticated deciphers what it hears, and one that has not does not: either finds nonsense.
        if (enciphered != sector.HasValue)
        {
            Fail();
            return null;
        }
        if (1 == frame.Length && 7 == lastBits && frame[0] is RequestIdle or WakeUp && !enciphered)
        {
            return Request(WakeUp == frame[0]);
        }
        if (2 > frame.Length || 0 != lastBits && frame[0] is not (SelectCascade1 or SelectCascade2))
        {
            Fail();
            return null;
        }
        if (frame[0] is SelectCascade1 or SelectCascade2 && !enciphered)
        {
            return Select(frame);
        }
        if (Halt == frame[0] && null == pending)
        {
            if (State.Active == state)
            {
                LoseField();
                state = State.Halted;
            }
            else
            {
                Fail();
            }
            return null;
        }
        return sector.HasValue ? Operate(frame) : Unexpected();
    }

    /// <summary>A frame the card did not expect, or an error: it waits for REQA again, or WUPA if it had been halted.</summary>
    private void Fail()
    {
        bool halted = wokenFromHalt || State.Halted == state;
        LoseField();
        state = halted ? State.Halted : State.Idle;
    }

    private Reply? Unexpected()
    {
        Fail();
        return null;
    }

    /// <summary>REQA wakes an idle card; WUPA also a halted one. A card that is awake does not answer and goes back.</summary>
    private Reply? Request(bool wakeUp)
    {
        if (State.Idle != state && !(wakeUp && State.Halted == state))
        {
            return Unexpected();
        }
        wokenFromHalt = State.Halted == state;
        state = State.Ready;
        return new Reply(RequestAnswer);
    }

    private Reply? Select(byte[] frame)
    {
        bool isLevel2 = SelectCascade2 == frame[0];
        if ((isLevel2 ? State.ReadyForLevel2 : State.Ready) != state)
        {
            return Unexpected();
        }
        // A 7-byte UID comes in two parts: the cascade tag and 3 bytes, then the other 4 (ISO/IEC 14443-3).
        bool hasMore = 7 == uidLength && !isLevel2;
        byte[] part = hasMore ? [CascadeTag, .. Block(0)[..3]] : Block(0).Slice(uidLength - 4, 4).ToArray();
        byte[] uidAndCheck = [.. part, (byte)(part[0] ^ part[1] ^ part[2] ^ part[3])];
        if (0x70 == frame[1])
        {
            if (7 > frame.Length || !frame.AsSpan(2, 5).SequenceEqual(uidAndCheck))
            {
                return Unexpected();
            }
            state = hasMore ? State.ReadyForLevel2 : State.Active;
            // The SAK: 04h says that the UID goes on.
            return new Reply(WithCrc([(byte)(hasMore ? 0x04 : 0x08)]));
        }
        // Anticollision: the card sends the bytes of its UID and check byte after the ones the reader names.
        int known = Math.Clamp((frame[1] >> 4) - 2, 0, 5);
        return new Reply(uidAndCheck[known..]);
    }

    private Reply? Refuse(byte why)
    {
        Fail();
        return new Reply([why], 4);
    }

    private Reply? Operate(byte[] frame)
    {
        if (4 > frame.Length || CrcA(frame.AsSpan(0, frame.Length - 2)) != (frame[^2] | frame[^1] << 8))
        {
            return Refuse(WrongCrc);
        }
        var body = frame.AsSpan(0, frame.Length - 2);
        if (pending is var (command, target))
        {
            pending = null;
            return Finish(command, target, body);
        }
        int block = body[1];
        if (2 != body.Length || block / 4 != sector)
        {
            return Refuse(NotAllowed);
        }
        switch (body[0])
        {
            case ReadBlock when TryRead(block, out byte[] data):
                return new Reply(WithCrc(data));
            case WriteBlock when 0 != block && MayWrite(block):
            case Increment when Allows(block, Operation.Increment) && IsValue(Block(block)):
            case Decrement or Restore when Allows(block, Operation.Decrement) && IsValue(Block(block)):
                pending = (body[0], block);
                return new Reply([Acknowledge], 4);
            case Transfer when 0 != block && Allows(block, Operation.Decrement):
                transferBuffer.CopyTo(Block(block));
                return new Reply([Acknowledge], 4);
            default:
                return Refuse(NotAllowed);
        }
    }

    /// <summary>The second frame of a write, or of a value operation, whose success the card does not answer.</summary>
    private Reply? Finish(byte command, int block, ReadOnlySpan<byte> data)
    {
        if ((WriteBlock == command ? BlockLength : 4) != data.Length)
        {
            return Refuse(NotAllowed);
        }
        if (WriteBlock == command)
        {
            Store(block, data);
            return new Reply([Acknowledge], 4);
        }
        int value = BitConverter.ToInt32(Block(block)), operand = BitConverter.ToInt32(data);
        value = command switch { Increment => value + operand, Decrement => value - operand, _ => value };
        WriteValue(transferBuffer, value, Block(block)[12]);
        return null;
    }

    /// <summary>A value block holds the value, its inverse, and the value again, then an address and its inverse, twice.</summary>
    private static bool IsValue(ReadOnlySpan<byte> block)
    {
        for (int i = 0; 4 > i; ++i)
        {
            if (block[i] != block[8 + i] || block[i] != (byte)~block[4 + i])
            {
                return false;
            }
        }
        return block[12] == block[14] && block[13] == block[15] && block[12] == (byte)~block[13];
    }

    private static void WriteValue(Span<byte> block, int value, byte address)
    {
        BitConverter.TryWriteBytes(block, value);
        BitConverter.TryWriteBytes(block[4..], ~value);
        BitConverter.TryWriteBytes(block[8..], value);
        block[12] = block[14] = address;
        block[13] = block[15] = (byte)~address;
    }

    private enum Operation
    {
        Read,
        Write,
        Increment,
        Decrement, // and transfer and restore
    }

    /// <summary>A block's access condition, C1 C2 C3 from bit 2 down, or null when the trailer's copies disagree: the card
    /// then refuses everything in the sector.</summary>
    private int? Condition(int block)
    {
        var trailer = Block(block | 3);
        int c1 = trailer[7] >> 4, c2 = trailer[8] & 0x0F, c3 = trailer[8] >> 4;
        if ((c1 ^ 0x0F) != (trailer[6] & 0x0F) || (c2 ^ 0x0F) != trailer[6] >> 4 || (c3 ^ 0x0F) != (trailer[7] & 0x0F))
        {
            return null;
        }
        int bit = block & 3;
        return (c1 >> bit & 1) << 2 | (c2 >> bit & 1) << 1 | c3 >> bit & 1;
    }

    /// <summary>Key B is data, not a key, while the trailer's condition lets key A read it: a sector opened with it
    /// refuses everything.</summary>
    private bool KeyBReadable(int block) => Condition(block | 3) is 0 or 1 or 2;

    /// <summary>The access conditions for data blocks.</summary>
    private bool Allows(int block, Operation operation)
    {
        if (3 == (block & 3) || withKeyB && KeyBReadable(block))
        {
            return false;
        }
        return (Condition(block), operation) switch
        {
            (0, _) => true,
            (1, Operation.Read or Operation.Decrement) => true,
            (2 or 4 or 6, Operation.Read) => true,
            (4 or 6, Operation.Write) => withKeyB,
            (6, Operation.Increment) => withKeyB,
            (6, Operation.Decrement) => true,
            (3, Operation.Read or Operation.Write) => withKeyB,
            (5, Operation.Read) => withKeyB,
            _ => false,
        };
    }

    /// <summary>The parts of a sector trailer the key used may write.</summary>
    private (bool Keys, bool Access) TrailerWrites(int block)
    {
        if (withKeyB && KeyBReadable(block))
        {
            return (false, false);
        }
        return Condition(block) switch
        {
            0 => (true, false),
            1 => (true, true),
            4 => (withKeyB, false),
            3 => (withKeyB, withKeyB),
            5 => (false, withKeyB),
            _ => (false, false),
        };
    }

    private bool MayWrite(int block) => 3 == (block & 3) ? (false, false) != TrailerWrites(block) : Allows(block, Operation.Write);

    private void Store(int block, ReadOnlySpan<byte> data)
    {
        if (3 != (block & 3))
        {
            data.CopyTo(Block(block));
            return;
        }
        var (keys, access) = TrailerWrites(block);
        if (keys)
        {
            data[..KeyLength].CopyTo(Block(block));
            data[KeyB..].CopyTo(Block(block)[KeyB..]);
        }
        if (access)
        {
            data[AccessBits..KeyB].CopyTo(Block(block)[AccessBits..]);
        }
    }

    /// <summary>A sector trailer reads key A as zeros always, and key B unless it is readable.</summary>
    private bool TryRead(int block, out byte[] data)
    {
        data = Block(block).ToArray();
        if (3 != (block & 3))
        {
            return Allows(block, Operation.Read);
        }
        data.AsSpan(0, KeyLength).Clear();
        if (!KeyBReadable(block))
        {
            data.AsSpan(KeyB).Clear();
        }
        return null != Condition(block) && !(withKeyB && KeyBReadable(block));
    }

    private static byte[] WithCrc(byte[] data)
    {
        ushort crc = CrcA(data);
        return [.. data, (byte)crc, (byte)(crc >> 8)];
    }

    /// <summary>ISO/IEC 14443-3 CRC_A: preset 0x6363, polynomial x^16 + x^12 + x^5 + 1, bits least significant
    /// first.</summary>
    public static ushort CrcA(ReadOnlySpan<byte> data, ushort preset = 0x6363)
    {
        int crc = preset;
        foreach (byte value in data)
        {
            int b = value ^ (crc & 0xFF);
            b = (b ^ (b << 4)) & 0xFF;
            crc = (crc >> 8) ^ (b << 8) ^ (b << 3) ^ (b >> 4);
        }
        return (ushort)crc;
    }
}
