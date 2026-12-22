// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Net;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// A computer on the board's Wi-Fi, seen as the Ethernet frames the board's network stack exchanges with its Wi-Fi
/// driver: ARP, IPv4, UDP, and TCP. <see cref="VirtualStation"/> joins the board's access point;
/// <see cref="VirtualAccessPoint"/> is the access point the board joins. Frames for the board go to
/// <see cref="Transmit"/>; the board's come in through <see cref="Receive"/>. Timers run on the board's time, through
/// <see cref="Poll"/>. All members may be called from any thread.
/// </summary>
public abstract class NetworkHost
{
    internal const int Mss = 1460;

    private protected readonly object gate = new();
    private readonly byte[] mac;
    private readonly Dictionary<uint, byte[]> arp = [];
    private readonly List<VirtualTcp> connections = [];
    private protected readonly Random random = new(1);
    private ushort nextPort = 49152;
    private ushort ipIdentification;

    /// <summary>This host's IPv4 address, as a big-endian number; 0 while it has none.</summary>
    private protected uint address;

    /// <summary>Called with each frame for the board.</summary>
    public Action<byte[]>? Transmit { get; set; }

    /// <summary>Called with a sentence about what happened (an address leased).</summary>
    public event Action<string>? Log;

    public byte[] Mac => mac;

    public static Action<byte[]>? DebugSniff;

    private protected NetworkHost(byte[] mac) => this.mac = mac;

    internal void Report(string text) => Log?.Invoke(text);

    // The time of the board furthest ahead: several boards may share this host.
    private double latest;

    /// <summary>Runs the timers at board time <paramref name="now"/> (seconds).</summary>
    public void Poll(double now)
    {
        lock (gate)
        {
            now = latest = Math.Max(latest, now);
            PollHost(now);
            if (0 == address) return;
            foreach (var connection in connections.ToArray())
            {
                connection.Poll(now);
                if (connection.Finished) connections.Remove(connection);
            }
        }
    }

    private protected virtual void PollHost(double now)
    {
    }

    /// <summary>Ends every TCP connection without a word to the board, as after the board resets.</summary>
    public void Reset()
    {
        lock (gate)
        {
            var ended = connections.ToArray();
            connections.Clear();
            foreach (var connection in ended) connection.Drop();
            ResetHost();
        }
    }

    private protected virtual void ResetHost()
    {
    }

    /// <summary>Ends the TCP connections with <paramref name="remote"/> without a word to it, as after that board
    /// resets.</summary>
    private protected void DropConnections(uint remote)
    {
        foreach (var connection in connections.Where(connection => remote == connection.RemoteAddress).ToArray())
        {
            connections.Remove(connection);
            connection.Drop();
        }
    }

    /// <summary>Takes a frame the board sent.</summary>
    public void Receive(ReadOnlySpan<byte> frame, double now)
    {
        lock (gate)
        {
            DebugSniff?.Invoke(frame.ToArray());
            now = latest = Math.Max(latest, now);
            if (14 > frame.Length) return;
            var destination = frame[..6];
            if (!destination.SequenceEqual(mac) && 0 == (destination[0] & 1)) return;
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(frame[12..]);
            if (0x0806 == type) ReceiveArp(frame[14..]);
            else if (0x0800 == type) ReceiveIp(frame[6..12], frame[14..], now);
        }
    }

    /// <summary>Whether this host answers ARP for <paramref name="ip"/> (its own address; a gateway answers for its
    /// other addresses too).</summary>
    private protected virtual bool Answers(uint ip) => 0 != address && ip == address;

    private void ReceiveArp(ReadOnlySpan<byte> packet)
    {
        if (28 > packet.Length) return;
        ushort operation = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        uint senderIp = BinaryPrimitives.ReadUInt32BigEndian(packet[14..]);
        uint targetIp = BinaryPrimitives.ReadUInt32BigEndian(packet[24..]);
        if (0 != senderIp) arp[senderIp] = packet[8..14].ToArray();
        if (1 == operation && Answers(targetIp))
        {
            var reply = new byte[28];
            BinaryPrimitives.WriteUInt16BigEndian(reply, 1);
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), 0x0800);
            reply[4] = 6;
            reply[5] = 4;
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(6), 2);
            mac.CopyTo(reply, 8);
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(14), targetIp);
            packet[8..14].CopyTo(reply.AsSpan(18));
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(24), senderIp);
            SendFrame(packet[8..14].ToArray(), 0x0806, reply);
        }
    }

    private void ReceiveIp(ReadOnlySpan<byte> sourceMac, ReadOnlySpan<byte> packet, double now)
    {
        if (20 > packet.Length || 4 != packet[0] >> 4) return;
        int headerLength = (packet[0] & 15) * 4;
        int total = Math.Min(packet.Length, BinaryPrimitives.ReadUInt16BigEndian(packet[2..]));
        if (headerLength > total) return;
        // Fragments are not reassembled; the board's stack does not fragment what it sends.
        if (0 != (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) & 0x3FFF)) return;
        byte protocol = packet[9];
        uint source = BinaryPrimitives.ReadUInt32BigEndian(packet[12..]);
        uint destination = BinaryPrimitives.ReadUInt32BigEndian(packet[16..]);
        if (0 != source) arp[source] = sourceMac.ToArray();
        var payload = packet[headerLength..total];
        if (17 == protocol && 8 <= payload.Length)
        {
            ushort sourcePort = BinaryPrimitives.ReadUInt16BigEndian(payload);
            ushort destinationPort = BinaryPrimitives.ReadUInt16BigEndian(payload[2..]);
            int length = Math.Min(payload.Length, BinaryPrimitives.ReadUInt16BigEndian(payload[4..]));
            if (8 <= length) ReceiveUdp(sourceMac, source, sourcePort, destination, destinationPort, payload[8..length], now);
        }
        else if (6 == protocol && 20 <= payload.Length)
        {
            ReceiveTcp(source, destination, payload, now);
        }
        else if (1 == protocol && 8 <= payload.Length)
        {
            ReceiveIcmp(source, destination, payload);
        }
    }

    private protected virtual void ReceiveIcmp(uint source, uint destination, ReadOnlySpan<byte> message)
    {
    }

    /// <summary>Sends an ICMP echo reply to the board's echo request <paramref name="request"/>, from
    /// <paramref name="source"/>.</summary>
    private protected void SendEchoReply(uint source, uint destination, ReadOnlySpan<byte> request)
    {
        var reply = request.ToArray();
        reply[0] = 0;
        reply[2] = 0;
        reply[3] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), Checksum(reply, 0));
        SendIp(source, destination, 1, reply);
    }

    private protected abstract void ReceiveUdp(ReadOnlySpan<byte> sourceMac, uint source, ushort sourcePort,
        uint destination, ushort destinationPort, ReadOnlySpan<byte> data, double now);

    // ---- TCP ---------------------------------------------------------------------------------------------------

    /// <summary>Opens a TCP connection from this host to <paramref name="remote"/>:<paramref name="port"/> on the
    /// board. It connects once this host has an address.</summary>
    private protected VirtualTcp Open(Func<uint> remote, ushort port)
    {
        lock (gate)
        {
            if (65000 < nextPort) nextPort = 49152;
            var connection = new VirtualTcp(this, gate, () => address, ++nextPort, remote, port, (uint)random.Next(), false);
            connections.Add(connection);
            return connection;
        }
    }

    private void ReceiveTcp(uint source, uint destination, ReadOnlySpan<byte> segment, double now)
    {
        ushort sourcePort = BinaryPrimitives.ReadUInt16BigEndian(segment);
        ushort destinationPort = BinaryPrimitives.ReadUInt16BigEndian(segment[2..]);
        foreach (var connection in connections)
        {
            if (connection.LocalPort == destinationPort && connection.RemotePort == sourcePort &&
                connection.LocalAddress == destination && connection.RemoteAddress == source)
            {
                connection.Receive(segment, now);
                return;
            }
        }
        byte flags = segment[13];
        // A new connection from the board: a SYN without ACK, to an address and port this host takes.
        if (0x02 == (flags & 0x12) && Accepts(destination, destinationPort))
        {
            uint sequence = BinaryPrimitives.ReadUInt32BigEndian(segment[4..]);
            var connection = new VirtualTcp(this, gate, () => destination, destinationPort, () => source, sourcePort,
                (uint)random.Next(), true);
            connections.Add(connection);
            connection.Accept(sequence, segment, now);
            Accepted(connection);
            return;
        }
        // A segment for no connection: reset it, unless it is a reset.
        if (0 == (flags & 0x04))
        {
            uint ack = BinaryPrimitives.ReadUInt32BigEndian(segment[8..]);
            int headerLength = (segment[12] >> 4) * 4;
            uint length = (uint)Math.Max(0, segment.Length - headerLength) + (0 != (flags & 0x03) ? 1u : 0u);
            uint sequence = BinaryPrimitives.ReadUInt32BigEndian(segment[4..]);
            if (0 != (flags & 0x10)) SendTcp(destination, source, destinationPort, sourcePort, ack, 0, 0x04, 0, []);
            else SendTcp(destination, source, destinationPort, sourcePort, 0, sequence + length, 0x14, 0, []);
        }
    }

    /// <summary>Whether this host takes a connection from the board to <paramref name="destination"/>:
    /// <paramref name="port"/>.</summary>
    private protected virtual bool Accepts(uint destination, ushort port) => false;

    /// <summary>A connection from the board that <see cref="Accepts"/> took, in its SYN-received state.</summary>
    private protected virtual void Accepted(VirtualTcp connection)
    {
    }

    internal void SendTcp(uint source, uint destination, ushort sourcePort, ushort destinationPort, uint sequence,
        uint acknowledgment, byte flags, ushort window, ReadOnlySpan<byte> data, bool mssOption = false)
    {
        int headerLength = mssOption ? 24 : 20;
        var segment = new byte[headerLength + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(segment, sourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), destinationPort);
        BinaryPrimitives.WriteUInt32BigEndian(segment.AsSpan(4), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(segment.AsSpan(8), acknowledgment);
        segment[12] = (byte)(headerLength / 4 << 4);
        segment[13] = flags;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(14), window);
        if (mssOption)
        {
            segment[20] = 2;
            segment[21] = 4;
            BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(22), Mss);
        }
        data.CopyTo(segment.AsSpan(headerLength));
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(16), Checksum(segment, PseudoHeaderSum(source, destination, 6, segment.Length)));
        SendIp(source, destination, 6, segment);
    }

    // ---- IP, UDP, Ethernet -------------------------------------------------------------------------------------

    private protected void SendUdp(byte[]? destinationMac, uint source, uint destination, ushort sourcePort,
        ushort destinationPort, ReadOnlySpan<byte> data)
    {
        var datagram = new byte[8 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(datagram, sourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(2), destinationPort);
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(4), (ushort)datagram.Length);
        data.CopyTo(datagram.AsSpan(8));
        ushort checksum = Checksum(datagram, PseudoHeaderSum(source, destination, 17, datagram.Length));
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(6), 0 == checksum ? (ushort)0xFFFF : checksum);
        if (null != destinationMac) SendFrame(destinationMac, 0x0800, IpPacket(source, destination, 17, datagram));
        else SendIp(source, destination, 17, datagram);
    }

    private protected void SendIp(uint source, uint destination, byte protocol, byte[] payload)
    {
        if (!arp.TryGetValue(destination, out var destinationMac))
        {
            // The board has nearly always sent to this host first; ask anyway.
            SendArpRequest(source, destination);
            return;
        }
        SendFrame(destinationMac, 0x0800, IpPacket(source, destination, protocol, payload));
    }

    private void SendArpRequest(uint source, uint target)
    {
        var request = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(request, 1);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), 0x0800);
        request[4] = 6;
        request[5] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6), 1);
        mac.CopyTo(request, 8);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(14), source);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(24), target);
        SendFrame([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], 0x0806, request);
    }

    private byte[] IpPacket(uint source, uint destination, byte protocol, byte[] payload)
    {
        var packet = new byte[20 + payload.Length];
        packet[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), ++ipIdentification);
        packet[8] = 64;
        packet[9] = protocol;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), source);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(16), destination);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), Checksum(packet.AsSpan(0, 20), 0));
        payload.CopyTo(packet, 20);
        return packet;
    }

    private protected void SendFrame(byte[] destinationMac, ushort type, byte[] payload)
    {
        var frame = new byte[14 + payload.Length];
        destinationMac.CopyTo(frame, 0);
        mac.CopyTo(frame, 6);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(12), type);
        payload.CopyTo(frame, 14);
        Transmit?.Invoke(frame);
    }

    private static uint PseudoHeaderSum(uint source, uint destination, byte protocol, int length) =>
        (source >> 16) + (source & 0xFFFF) + (destination >> 16) + (destination & 0xFFFF) + protocol + (uint)length;

    internal static ushort Checksum(ReadOnlySpan<byte> data, uint sum)
    {
        int i = 0;
        for (; data.Length - 1 > i; i += 2) sum += BinaryPrimitives.ReadUInt16BigEndian(data[i..]);
        if (i < data.Length) sum += (uint)data[i] << 8;
        while (0 != sum >> 16) sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }

    private protected static byte[] BigEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private protected static IPAddress ToIp(uint value) => new(BigEndian(value));

    private protected static uint FromIp(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
}
