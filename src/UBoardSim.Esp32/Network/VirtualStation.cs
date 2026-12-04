// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Net;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// A computer that has joined the board's Wi-Fi access point, seen as Ethernet frames (the frames the board's network
/// stack hands its Wi-Fi driver): it answers ARP, gets its address from the board's DHCP server, and opens TCP
/// connections to the board. Frames for the board go to <see cref="Transmit"/>; the board's frames come in through
/// <see cref="Receive"/>. Timers (DHCP and TCP retransmission) run on the board's time, through <see cref="Poll"/>.
/// All members may be called from any thread.
/// </summary>
public sealed class VirtualStation
{
    internal const int Mss = 1460;
    private const double DhcpRetrySeconds = 2;

    private readonly object gate = new();
    private readonly byte[] mac;
    private readonly Dictionary<uint, byte[]> arp = [];
    private readonly List<VirtualTcp> connections = [];
    private readonly Random random = new(1);
    private uint address, server, router, offered;
    private uint transaction;
    private double dhcpSentAt = double.NegativeInfinity;
    private bool requested;
    private ushort nextPort = 49152;
    private ushort ipIdentification;

    /// <summary>Called with each frame for the board.</summary>
    public Action<byte[]>? Transmit { get; set; }

    /// <summary>Called with a sentence about what happened (an address leased).</summary>
    public event Action<string>? Log;

    /// <summary>The station's IPv4 address once the board's DHCP server has leased one; null before.</summary>
    public IPAddress? Address => 0 == address ? null : ToIp(address);

    /// <summary>The board's address: the DHCP server's (the access point's own); null before the lease.</summary>
    public IPAddress? BoardAddress => 0 == address ? null : ToIp(0 != router ? router : server);

    public byte[] Mac => mac;

    public VirtualStation(byte[]? mac = null) => this.mac = mac ?? [0x02, 0x75, 0x42, 0x53, 0x00, 0x01];

    /// <summary>Opens a TCP connection to the board's <paramref name="port"/>. It connects once the station has an
    /// address.</summary>
    public VirtualTcp Connect(ushort port)
    {
        lock (gate)
        {
            if (65000 < nextPort) nextPort = 49152;
            var connection = new VirtualTcp(this, gate, ++nextPort, port, (uint)random.Next());
            connections.Add(connection);
            return connection;
        }
    }

    /// <summary>Runs the timers at board time <paramref name="now"/> (seconds).</summary>
    public void Poll(double now)
    {
        lock (gate)
        {
            if (0 == address && DhcpRetrySeconds <= now - dhcpSentAt)
            {
                dhcpSentAt = now;
                if (0 == offered || !requested) SendDhcp(1, 0, 0);
                else SendDhcp(3, offered, server);
            }
            if (0 == address) return;
            foreach (var connection in connections.ToArray())
            {
                connection.Poll(now);
                if (connection.Finished) connections.Remove(connection);
            }
        }
    }

    /// <summary>Takes a frame the board sent.</summary>
    public void Receive(ReadOnlySpan<byte> frame, double now)
    {
        lock (gate)
        {
            if (14 > frame.Length) return;
            var destination = frame[..6];
            if (!destination.SequenceEqual(mac) && 0xFF != destination[0]) return;
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(frame[12..]);
            if (0x0806 == type) ReceiveArp(frame[14..]);
            else if (0x0800 == type) ReceiveIp(frame[6..12], frame[14..], now);
        }
    }

    private void ReceiveArp(ReadOnlySpan<byte> packet)
    {
        if (28 > packet.Length) return;
        ushort operation = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        uint senderIp = BinaryPrimitives.ReadUInt32BigEndian(packet[14..]);
        uint targetIp = BinaryPrimitives.ReadUInt32BigEndian(packet[24..]);
        arp[senderIp] = packet[8..14].ToArray();
        if (1 == operation && 0 != address && targetIp == address)
        {
            var reply = new byte[28];
            BinaryPrimitives.WriteUInt16BigEndian(reply, 1);
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2), 0x0800);
            reply[4] = 6;
            reply[5] = 4;
            BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(6), 2);
            mac.CopyTo(reply, 8);
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(14), address);
            packet[8..14].CopyTo(reply.AsSpan(18));
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(24), senderIp);
            Send(packet[8..14].ToArray(), 0x0806, reply);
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
        arp.TryAdd(source, sourceMac.ToArray());
        var payload = packet[headerLength..total];
        if (17 == protocol && 8 <= payload.Length && 68 == BinaryPrimitives.ReadUInt16BigEndian(payload[2..]))
            ReceiveDhcp(payload[8..]);
        else if (6 == protocol && 0 != address && destination == address)
            ReceiveTcp(source, payload, now);
    }

    // ---- DHCP ----------------------------------------------------------------------------------------------

    private void SendDhcp(byte messageType, uint requested, uint serverId)
    {
        if (0 == transaction) transaction = (uint)random.Next();
        var message = new List<byte>();
        var fixedPart = new byte[236];
        fixedPart[0] = 1; // BOOTREQUEST
        fixedPart[1] = 1; // Ethernet
        fixedPart[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(4), transaction);
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(10), 0x8000); // broadcast replies
        mac.CopyTo(fixedPart, 28);
        message.AddRange(fixedPart);
        message.AddRange(new byte[] { 99, 130, 83, 99, 53, 1, messageType });
        message.AddRange(new byte[] { 61, 7, 1 });
        message.AddRange(mac);
        if (0 != requested)
        {
            message.AddRange(new byte[] { 50, 4 });
            message.AddRange(BigEndian(requested));
            message.AddRange(new byte[] { 54, 4 });
            message.AddRange(BigEndian(serverId));
        }
        message.AddRange(new byte[] { 55, 3, 1, 3, 6, 255 });
        while (300 > message.Count) message.Add(0);
        SendUdp([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], 0, 0xFFFF_FFFF, 68, 67, message.ToArray());
        if (3 == messageType) this.requested = true;
    }

    private void ReceiveDhcp(ReadOnlySpan<byte> message)
    {
        if (240 > message.Length || 2 != message[0] || transaction != BinaryPrimitives.ReadUInt32BigEndian(message[4..]))
            return;
        if (!message[28..34].SequenceEqual(mac)) return;
        uint yourAddress = BinaryPrimitives.ReadUInt32BigEndian(message[16..]);
        byte type = 0;
        uint serverId = 0, routerAddress = 0;
        for (int i = 240; message.Length > i && 255 != message[i];)
        {
            byte option = message[i];
            if (0 == option)
            {
                ++i;
                continue;
            }
            if (message.Length <= i + 1) break;
            int length = message[i + 1];
            var value = message.Slice(i + 2, Math.Min(length, message.Length - i - 2));
            if (53 == option && 1 <= value.Length) type = value[0];
            else if (54 == option && 4 <= value.Length) serverId = BinaryPrimitives.ReadUInt32BigEndian(value);
            else if (3 == option && 4 <= value.Length) routerAddress = BinaryPrimitives.ReadUInt32BigEndian(value);
            i += 2 + length;
        }
        if (2 == type && 0 == offered)
        {
            offered = yourAddress;
            server = serverId;
            requested = false;
            SendDhcp(3, offered, server);
        }
        else if (5 == type && 0 == address)
        {
            address = yourAddress;
            server = 0 != serverId ? serverId : server;
            router = routerAddress;
            Log?.Invoke($"The computer joined the board's access point as {ToIp(address)}; the board is {BoardAddress}.");
        }
    }

    // ---- TCP -----------------------------------------------------------------------------------------------

    private void ReceiveTcp(uint source, ReadOnlySpan<byte> segment, double now)
    {
        if (20 > segment.Length) return;
        ushort sourcePort = BinaryPrimitives.ReadUInt16BigEndian(segment);
        ushort destinationPort = BinaryPrimitives.ReadUInt16BigEndian(segment[2..]);
        foreach (var connection in connections)
        {
            if (connection.LocalPort == destinationPort && connection.RemotePort == sourcePort)
            {
                connection.Receive(segment, now);
                return;
            }
        }
        // A segment for no connection: reset it, unless it is a reset.
        if (0 == (segment[13] & 0x04))
        {
            uint ack = BinaryPrimitives.ReadUInt32BigEndian(segment[8..]);
            SendTcp(source, destinationPort, sourcePort, ack, 0, 0x04, 0, []);
        }
    }

    internal uint BoardIp => 0 != router ? router : server;

    internal void SendTcp(uint destination, ushort sourcePort, ushort destinationPort, uint sequence, uint acknowledgment,
        byte flags, ushort window, ReadOnlySpan<byte> data, bool mssOption = false)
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
        uint sum = PseudoHeaderSum(address, destination, 6, segment.Length);
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(16), Checksum(segment, sum));
        SendIp(destination, 6, segment);
    }

    // ---- IP, UDP, Ethernet ----------------------------------------------------------------------------------

    private void SendUdp(byte[] destinationMac, uint source, uint destination, ushort sourcePort, ushort destinationPort,
        byte[] data)
    {
        var datagram = new byte[8 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(datagram, sourcePort);
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(2), destinationPort);
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(4), (ushort)datagram.Length);
        data.CopyTo(datagram, 8);
        ushort checksum = Checksum(datagram, PseudoHeaderSum(source, destination, 17, datagram.Length));
        BinaryPrimitives.WriteUInt16BigEndian(datagram.AsSpan(6), 0 == checksum ? (ushort)0xFFFF : checksum);
        Send(destinationMac, 0x0800, IpPacket(source, destination, 17, datagram));
    }

    private void SendIp(uint destination, byte protocol, byte[] payload)
    {
        if (!arp.TryGetValue(destination, out var destinationMac))
        {
            // The board has always sent to the station before it is sent to (it answers the station's DHCP); ask anyway.
            SendArpRequest(destination);
            return;
        }
        Send(destinationMac, 0x0800, IpPacket(address, destination, protocol, payload));
    }

    private void SendArpRequest(uint target)
    {
        var request = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(request, 1);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), 0x0800);
        request[4] = 6;
        request[5] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6), 1);
        mac.CopyTo(request, 8);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(14), address);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(24), target);
        Send([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], 0x0806, request);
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

    private void Send(byte[] destinationMac, ushort type, byte[] payload)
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

    private static byte[] BigEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static IPAddress ToIp(uint value) => new(BigEndian(value));
}

/// <summary>
/// A TCP connection from the <see cref="VirtualStation"/> to the board: <see cref="Send"/> queues bytes, which go as
/// the board's window allows and are sent again if not acknowledged within a second of board time;
/// <see cref="Received"/> gets the board's bytes in order (out-of-order segments are dropped for the board to send
/// again). <see cref="Close"/> sends FIN once everything queued has gone.
/// </summary>
public sealed class VirtualTcp
{
    private const double RetransmitSeconds = 1;
    private const double ConnectGiveUpSeconds = 20;
    private const ushort ReceiveWindow = 32 * 1024;

    private enum State { Closed, SynSent, Established, Finished }

    private readonly VirtualStation station;
    private readonly object gate;
    private readonly List<byte> unacknowledged = [];
    private State state = State.Closed;
    private uint initialSequence, sendUnacknowledged, sendNext, sendMaximum, receiveNext;
    private int peerWindow = VirtualStation.Mss;
    private double lastSentAt, openedAt = double.NaN;
    private bool closing, finSent, peerClosed;

    internal ushort LocalPort { get; }

    public ushort RemotePort { get; }

    /// <summary>Called on the board's thread with each run of bytes from the board, in order.</summary>
    public event Action<byte[]>? Received;

    /// <summary>Called once when the connection ends: the board closed or reset it, or it never connected.</summary>
    public event Action? Closed;

    public bool Connected { get { lock (gate) return State.Established == state; } }

    internal bool Finished => State.Finished == state;

    internal VirtualTcp(VirtualStation station, object gate, ushort localPort, ushort remotePort, uint initialSequence)
    {
        this.station = station;
        this.gate = gate;
        LocalPort = localPort;
        RemotePort = remotePort;
        this.initialSequence = initialSequence;
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (!closing) unacknowledged.AddRange(data.ToArray());
        }
    }

    public void Close()
    {
        lock (gate) closing = true;
    }

    internal void Poll(double now)
    {
        if (State.Finished == state) return;
        if (State.Closed == state)
        {
            openedAt = now;
            state = State.SynSent;
            sendUnacknowledged = initialSequence;
            sendNext = initialSequence + 1;
            SendSyn(now);
            return;
        }
        if (State.SynSent == state)
        {
            if (ConnectGiveUpSeconds < now - openedAt)
            {
                Finish();
                return;
            }
            if (RetransmitSeconds < now - lastSentAt) SendSyn(now);
            return;
        }
        // Go back to the oldest unacknowledged byte after a second without an acknowledgment.
        uint inFlight = sendNext - sendUnacknowledged;
        if (0 != inFlight && RetransmitSeconds < now - lastSentAt)
        {
            sendNext = sendUnacknowledged;
            finSent = false;
        }
        SendData(now);
    }

    private void SendSyn(double now)
    {
        lastSentAt = now;
        station.SendTcp(station.BoardIp, LocalPort, RemotePort, initialSequence, 0, 0x02, ReceiveWindow, [], true);
    }

    private void SendData(double now)
    {
        int queued = unacknowledged.Count;
        int offset = (int)Math.Min(sendNext - sendUnacknowledged, (uint)queued);
        bool sent = false;
        while (offset < queued && offset < peerWindow)
        {
            int length = Math.Min(Math.Min(VirtualStation.Mss, queued - offset), peerWindow - offset);
            var chunk = unacknowledged.GetRange(offset, length).ToArray();
            station.SendTcp(station.BoardIp, LocalPort, RemotePort, sendUnacknowledged + (uint)offset, receiveNext,
                0x18, ReceiveWindow, chunk);
            offset += length;
            sendNext = sendUnacknowledged + (uint)offset;
            sent = true;
        }
        if (closing && !finSent && offset == queued)
        {
            station.SendTcp(station.BoardIp, LocalPort, RemotePort, sendUnacknowledged + (uint)queued, receiveNext, 0x11,
                ReceiveWindow, []);
            finSent = true;
            sendNext = sendUnacknowledged + (uint)queued + 1;
            sent = true;
        }
        if (sent) lastSentAt = now;
        if (0 < (int)(sendNext - sendMaximum)) sendMaximum = sendNext;
    }

    internal void Receive(ReadOnlySpan<byte> segment, double now)
    {
        uint sequence = BinaryPrimitives.ReadUInt32BigEndian(segment[4..]);
        uint acknowledgment = BinaryPrimitives.ReadUInt32BigEndian(segment[8..]);
        int headerLength = (segment[12] >> 4) * 4;
        byte flags = segment[13];
        int window = BinaryPrimitives.ReadUInt16BigEndian(segment[14..]);
        if (headerLength > segment.Length) return;
        var data = segment[headerLength..];
        if (0 != (flags & 0x04))
        {
            Finish();
            return;
        }
        if (State.SynSent == state)
        {
            if (0x12 != (flags & 0x12) || initialSequence + 1 != acknowledgment) return;
            state = State.Established;
            receiveNext = sequence + 1;
            sendUnacknowledged = acknowledgment;
            sendNext = acknowledgment;
            sendMaximum = acknowledgment;
            peerWindow = window;
            Acknowledge();
            SendData(now);
            return;
        }
        if (State.Established != state) return;
        if (0 != (flags & 0x10))
        {
            uint advanced = acknowledgment - sendUnacknowledged;
            uint outstanding = sendMaximum - sendUnacknowledged;
            if (0 < advanced && advanced <= outstanding)
            {
                int bytes = Math.Min((int)advanced, unacknowledged.Count);
                unacknowledged.RemoveRange(0, bytes);
                sendUnacknowledged = acknowledgment;
                if (0 < (int)(acknowledgment - sendNext)) sendNext = acknowledgment;
                if (advanced > (uint)bytes) finSent = true; // the FIN is acknowledged too
                lastSentAt = now;
                if (finSent && 0 == unacknowledged.Count && sendNext == sendUnacknowledged && peerClosed) Finish();
            }
            peerWindow = window;
        }
        bool fin = 0 != (flags & 0x01);
        if (sequence == receiveNext && (0 < data.Length || fin))
        {
            if (0 < data.Length)
            {
                receiveNext += (uint)data.Length;
                Received?.Invoke(data.ToArray());
            }
            if (fin)
            {
                ++receiveNext;
                peerClosed = true;
                closing = true;
            }
            Acknowledge();
        }
        else if (0 < data.Length || fin)
        {
            Acknowledge(); // a duplicate or a gap: say again what is expected
        }
        SendData(now);
        if (peerClosed && finSent && sendNext == sendUnacknowledged) Finish();
    }

    private void Acknowledge() =>
        station.SendTcp(station.BoardIp, LocalPort, RemotePort, sendNext, receiveNext, 0x10, ReceiveWindow, []);

    private void Finish()
    {
        if (State.Finished == state) return;
        state = State.Finished;
        Closed?.Invoke();
    }
}
