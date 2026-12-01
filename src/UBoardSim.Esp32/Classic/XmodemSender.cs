// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// Sends a file over a serial line with XMODEM-CRC (128-byte blocks, CRC-16/XMODEM), as FluidNC's
/// $Xmodem/Receive command and its fluidterm tool expect: the sender waits for the receiver's 'C', sends each block
/// (SOH, block number, its complement, 128 bytes padded with 0x1A, CRC high byte first), sends it again on NAK, sends
/// EOT after the last block is acknowledged, and is done when EOT is acknowledged. Bytes from the receiver that are not
/// part of the protocol are ignored.
/// </summary>
public sealed class XmodemSender
{
    const byte Soh = 0x01, Eot = 0x04, Ack = 0x06, Nak = 0x15, Can = 0x18, Pad = 0x1A;
    const int BlockSize = 128;

    readonly byte[] data;
    readonly Action<byte[]> send;
    int block = -1;
    bool sentEot;

    /// <summary>The transfer finished: the receiver acknowledged EOT.</summary>
    public bool Done { get; private set; }

    /// <summary>The receiver cancelled the transfer.</summary>
    public bool Cancelled { get; private set; }

    /// <param name="data">The file's bytes.</param>
    /// <param name="send">Sends bytes to the receiver.</param>
    public XmodemSender(byte[] data, Action<byte[]> send) => (this.data, this.send) = (data, send);

    int Blocks => Math.Max(1, (data.Length + BlockSize - 1) / BlockSize);

    /// <summary>Takes a byte the receiver sent.</summary>
    public void Receive(byte b)
    {
        if (Done || Cancelled) return;
        switch (b)
        {
            case (byte)'C' when 0 > block:
                block = 0;
                SendBlock();
                break;
            case Ack when sentEot:
                Done = true;
                break;
            case Ack when 0 <= block:
                if (Blocks <= ++block)
                {
                    sentEot = true;
                    send([Eot]);
                }
                else SendBlock();
                break;
            case Nak when sentEot:
                send([Eot]);
                break;
            case Nak when 0 <= block:
                SendBlock();
                break;
            case Can:
                Cancelled = true;
                break;
        }
    }

    void SendBlock()
    {
        var packet = new byte[3 + BlockSize + 2];
        packet[0] = Soh;
        packet[1] = (byte)(block + 1);
        packet[2] = (byte)~(block + 1);
        int start = block * BlockSize;
        for (int i = 0; BlockSize > i; ++i) packet[3 + i] = data.Length > start + i ? data[start + i] : Pad;
        ushort crc = Crc16(packet.AsSpan(3, BlockSize));
        packet[^2] = (byte)(crc >> 8);
        packet[^1] = (byte)crc;
        send(packet);
    }

    /// <summary>CRC-16/XMODEM: polynomial 0x1021, initial value 0.</summary>
    public static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        int crc = 0;
        foreach (byte b in bytes)
        {
            crc ^= b << 8;
            for (int i = 0; 8 > i; ++i) crc = 0 != (crc & 0x8000) ? (crc << 1) ^ 0x1021 : crc << 1;
        }
        return (ushort)crc;
    }
}
