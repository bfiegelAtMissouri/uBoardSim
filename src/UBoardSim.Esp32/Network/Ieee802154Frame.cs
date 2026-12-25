// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: IEEE Std 802.15.4-2020, clauses 7.2 (general MAC frame format), 7.2.2.6 and Table 7-2 (PAN ID compression), 9.3 and
// Annex B (CCM*), and 9.4 (auxiliary security header).

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace UBoardSim.Esp32.Network;

/// <summary>The kinds of 802.15.4 MAC frame.</summary>
public enum Ieee802154FrameType
{
    Beacon = 0, Data = 1, Acknowledgment = 2, Command = 3,
}

/// <summary>An 802.15.4 frame's MAC header, read from its bytes (the PSDU, which begins with the frame control field).</summary>
public readonly struct Ieee802154Frame
{
    /// <summary>The PAN ID and the short address that every radio takes.</summary>
    public const ushort Broadcast = 0xFFFF;

    /// <summary>The bytes of the frame check sequence that ends a frame.</summary>
    public const int CheckLength = 2;

    // The address modes: no address, a short one (2 bytes), and an extended one (8 bytes).
    const int ShortMode = 2, ExtendedMode = 3;

    readonly ushort control;

    public Ieee802154FrameType Type => (Ieee802154FrameType)(control & 7);
    public bool Secured => 0 != (control & 1 << 3);
    public bool AcknowledgmentRequested => 0 != (control & 1 << 5);

    /// <summary>The frame version: 0 for 802.15.4-2003, 1 for 2006, 2 for 2015 and later.</summary>
    public int Version => control >> 12 & 3;

    /// <summary>The sequence number; null for a frame without one.</summary>
    public byte? Sequence { get; }

    public ushort? DestinationPan { get; }
    public ushort? DestinationShort { get; }
    public ulong? DestinationExtended { get; }
    public ushort? SourcePan { get; }
    public ushort? SourceShort { get; }
    public ulong? SourceExtended { get; }

    /// <summary>The length of the frame control field, the sequence number, and the addresses: where the auxiliary security header
    /// begins, if there is one.</summary>
    public int AddressedLength { get; }

    /// <summary>Whether the bytes hold the whole header.</summary>
    public bool Complete { get; }

    public Ieee802154Frame(ReadOnlySpan<byte> frame)
    {
        if (2 > frame.Length) return;
        control = BinaryPrimitives.ReadUInt16LittleEndian(frame);
        int at = 2, destination = control >> 10 & 3, source = control >> 14 & 3;
        bool compressed = 0 != (control & 1 << 6), current = 2 == Version;
        if (!(current && 0 != (control & 1 << 8)))
        {
            if (frame.Length <= at) return;
            Sequence = frame[at++];
        }
        bool hasDestinationPan, hasSourcePan;
        if (!current)
        {
            hasDestinationPan = 0 != destination;
            hasSourcePan = 0 != source && !(compressed && hasDestinationPan);
        }
        else
        {
            bool bothExtended = ExtendedMode == destination && ExtendedMode == source;
            hasDestinationPan = 0 != destination ? !(compressed && (0 == source || bothExtended)) : 0 == source && compressed;
            hasSourcePan = 0 != source && !compressed && !bothExtended;
        }
        int size = (hasDestinationPan ? 2 : 0) + SizeOf(destination) + (hasSourcePan ? 2 : 0) + SizeOf(source);
        if (frame.Length < at + size) return;
        if (hasDestinationPan) DestinationPan = Short(frame, ref at);
        if (ShortMode == destination) DestinationShort = Short(frame, ref at);
        if (ExtendedMode == destination) DestinationExtended = Extended(frame, ref at);
        if (hasSourcePan) SourcePan = Short(frame, ref at);
        if (ShortMode == source) SourceShort = Short(frame, ref at);
        if (ExtendedMode == source) SourceExtended = Extended(frame, ref at);
        AddressedLength = at;
        Complete = 1 != destination && 1 != source;
    }

    /// <summary>Whether <paramref name="frame"/>, whose header this is, is the MAC command by which a device asks for the data that waits
    /// for it.</summary>
    public bool RequestsData(ReadOnlySpan<byte> frame)
    {
        const byte DataRequest = 4;
        int at = AddressedLength;
        if (Ieee802154FrameType.Command != Type || !Complete) return false;
        // The auxiliary security header: its control byte, the frame counter unless it is left out, and the key's identifier.
        if (Secured && frame.Length > at) at += 1 + (0 != (frame[at] & 1 << 5) ? 0 : 4) + (frame[at] >> 3 & 3) switch { 1 => 1, 2 => 5, 3 => 9, _ => 0 };
        return frame.Length > at && DataRequest == frame[at];
    }

    static int SizeOf(int mode) => mode switch { ShortMode => 2, ExtendedMode => 8, _ => 0 };

    static ushort Short(ReadOnlySpan<byte> frame, ref int at)
    {
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame[at..]);
        at += 2;
        return value;
    }

    static ulong Extended(ReadOnlySpan<byte> frame, ref int at)
    {
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(frame[at..]);
        at += 8;
        return value;
    }

    /// <summary>The frame check sequence: the ITU-T CRC-16 of the frame's bytes, the least significant bit of each first.</summary>
    public static ushort Check(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; 8 > bit; ++bit) crc = 0 != (crc & 1) ? crc >> 1 ^ 0x8408 : crc >> 1;
        }
        return (ushort)crc;
    }

    /// <summary>Encrypts and authenticates a frame in place as its auxiliary security header asks (CCM*).</summary>
    /// <param name="frame">The frame, without its check sequence, with room for the integrity code at its end.</param>
    /// <param name="payload">Where the part to encrypt begins.</param>
    /// <param name="key">The AES-128 key.</param>
    /// <param name="address">The sender's extended address.</param>
    /// <returns>False if the frame's header does not ask for it, or does not fit.</returns>
    public static bool Secure(Span<byte> frame, int payload, byte[] key, ulong address)
    {
        var header = new Ieee802154Frame(frame);
        int at = header.AddressedLength;
        if (!header.Complete || !header.Secured || frame.Length < at + 5) return false;
        int level = frame[at] & 7;
        int codeLength = (level & 3) switch { 0 => 0, 1 => 4, 2 => 8, _ => 16 };
        bool encrypts = 0 != (level & 4);
        int end = frame.Length - codeLength;
        if (0 == level || 0 != (frame[at] & 1 << 5) || payload < at + 5 || end < payload) return false;

        // The nonce: the address and the frame counter, the most significant byte of each first, and the security level.
        Span<byte> nonce = stackalloc byte[13];
        BinaryPrimitives.WriteUInt64BigEndian(nonce, address);
        BinaryPrimitives.WriteUInt32BigEndian(nonce[8..], BinaryPrimitives.ReadUInt32LittleEndian(frame[(at + 1)..]));
        nonce[12] = (byte)level;

        using var aes = Aes.Create();
        aes.Key = key;
        int authenticated = encrypts ? payload : end;
        var code = 0 == codeLength ? [] : Authenticate(aes, nonce, frame[..authenticated], frame[authenticated..end], codeLength);
        if (encrypts)
        {
            for (int start = payload, block = 1; end > start; start += 16, ++block)
            {
                var stream = Counter(aes, nonce, block);
                for (int i = 0; 16 > i && end > start + i; ++i) frame[start + i] ^= stream[i];
            }
        }
        var mask = Counter(aes, nonce, 0);
        for (int i = 0; codeLength > i; ++i) frame[end + i] = (byte)(code[i] ^ mask[i]);
        return true;
    }

    // CCM's length field takes 2 bytes, so the flags end in 1.
    static byte[] Counter(Aes aes, ReadOnlySpan<byte> nonce, int block)
    {
        var input = new byte[16];
        input[0] = 1;
        nonce.CopyTo(input.AsSpan(1));
        BinaryPrimitives.WriteUInt16BigEndian(input.AsSpan(14), (ushort)block);
        return aes.EncryptEcb(input, PaddingMode.None);
    }

    static byte[] Authenticate(Aes aes, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> clear, ReadOnlySpan<byte> secret, int codeLength)
    {
        static int Padded(int length) => (length + 15) & ~15;
        int clearSize = Padded(2 + clear.Length);
        var input = new byte[16 + clearSize + Padded(secret.Length)];
        input[0] = (byte)(1 << 6 | (codeLength - 2) / 2 << 3 | 1);
        nonce.CopyTo(input.AsSpan(1));
        BinaryPrimitives.WriteUInt16BigEndian(input.AsSpan(14), (ushort)secret.Length);
        BinaryPrimitives.WriteUInt16BigEndian(input.AsSpan(16), (ushort)clear.Length);
        clear.CopyTo(input.AsSpan(18));
        secret.CopyTo(input.AsSpan(16 + clearSize));
        return aes.EncryptCbc(input, new byte[16], PaddingMode.None)[^16..];
    }
}
