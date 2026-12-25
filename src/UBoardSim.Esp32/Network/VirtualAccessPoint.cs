// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;
using System.Text;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// A Wi-Fi access point for the board to join, which is this computer's way to the internet: a router at
/// <see cref="Gateway"/> (192.168.50.1) that leases the board an address by DHCP, answers name lookups (DNS) with
/// this computer's, and passes the board's TCP connections, UDP datagrams (NTP, for one), and pings on to the
/// internet through this computer's own connections, as a home router does with address translation. The router's own
/// address stands for this computer itself, so a server running here is reachable from the board at 192.168.50.1.
/// <see cref="ConnectToBoard"/> opens connections the other way, as <see cref="PortForwarder"/> does for a web
/// browser. Without <see cref="Ssid"/> the access point takes any network name the program asks for but an empty
/// one; without <see cref="Password"/>, any password.
/// </summary>
public sealed class VirtualAccessPoint : NetworkHost, IDisposable
{
    public const byte Channel = 6;

    /// <summary>The network name a scan finds when neither the access point nor the program names one.</summary>
    public const string DefaultSsid = "uBoardSim";

    public const sbyte Rssi = -45;
    private const uint Mask = 0xFFFF_FF00;
    private const int MaximumQueued = 64 * 1024;
    private const int MaximumUdpRelays = 32;
    private static readonly byte[] BroadcastMac = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];

    public enum Refusal { None, UnknownNetwork, WrongPassword }

    private readonly Dictionary<string, uint> leases = [];
    private readonly ConcurrentDictionary<(uint, ushort, uint, ushort), UdpRelay> udpRelays = new();
    private readonly CancellationTokenSource stopping = new();
    private uint boardAddress;
    private readonly Dictionary<string, uint> leased = [];

    /// <summary>The only network name the access point answers to; null for any.</summary>
    public string? Ssid { get; init; }

    /// <summary>The only password it takes; null for any.</summary>
    public string? Password { get; init; }

    public IPAddress Gateway => ToIp(address);

    /// <summary>Names the router answers itself, before asking this computer's name service (case does not matter);
    /// an address of this computer's own (127.0.0.1) stands for <see cref="Gateway"/>.</summary>
    public IDictionary<string, IPAddress> Names { get; } = new ConcurrentDictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Called with a board's MAC address and a sentence about the address leased to it.</summary>
    internal event Action<byte[], string>? Leased;

    /// <summary>The address leased to the board with this MAC address; null before.</summary>
    public IPAddress? AddressOf(byte[] boardMac)
    {
        lock (gate) return leased.TryGetValue(Convert.ToHexString(boardMac), out uint lease) ? ToIp(lease) : null;
    }

    /// <summary>Opens a TCP connection from the router to the <paramref name="port"/> of the board with this MAC
    /// address. It connects once the board has an address.</summary>
    public VirtualTcp ConnectToBoard(byte[] boardMac, ushort port)
    {
        string key = Convert.ToHexString(boardMac);
        return Open(() => leased.GetValueOrDefault(key), port);
    }

    /// <summary>Ends the connections of the board with this MAC address, as after it resets.</summary>
    internal void Reset(byte[] boardMac)
    {
        lock (gate)
        {
            if (!leased.TryGetValue(Convert.ToHexString(boardMac), out uint lease)) return;
            DropConnections(lease);
            foreach (var key in udpRelays.Keys.Where(key => lease == key.Item1).ToArray())
                if (udpRelays.TryRemove(key, out var relay)) relay.Dispose();
        }
    }

    /// <summary>The address last leased to a board; null before.</summary>
    public IPAddress? BoardAddress { get { lock (gate) return 0 == boardAddress ? null : ToIp(boardAddress); } }

    /// <summary>Whether connections and datagrams may leave for the internet; when false, only this computer (at the
    /// gateway's address) is reachable.</summary>
    public bool InternetAccess { get; init; } = true;

    public VirtualAccessPoint(byte[]? mac = null) : base(mac ?? [0x02, 0x75, 0x42, 0x41, 0x50, 0x01]) =>
        address = 0xC0A8_3201; // 192.168.50.1

    public Refusal Refuses(string ssid, string password)
    {
        if (0 == ssid.Length || (null != Ssid && Ssid != ssid)) return Refusal.UnknownNetwork;
        if (null != Password && Password != password) return Refusal.WrongPassword;
        return Refusal.None;
    }

    /// <summary>ESP-IDF's wifi_auth_mode_t for the network as joined: open without a password, WPA2-PSK with
    /// one.</summary>
    public byte AuthenticationMode(string password) => 0 == (Password ?? password).Length ? (byte)0 : (byte)3;

    /// <summary>Opens a TCP connection from the router to the board's <paramref name="port"/>. It connects once the
    /// board has an address.</summary>
    public VirtualTcp ConnectToBoard(ushort port) => Open(() => boardAddress, port);

    private protected override void ResetHost()
    {
        foreach (var relay in udpRelays.Values) relay.Dispose();
        udpRelays.Clear();
    }

    /// <summary>Where a connection to <paramref name="destination"/> goes on the real network: this computer for the
    /// router's address, the destination itself otherwise; null if it may not leave.</summary>
    private IPAddress? Outside(uint destination)
    {
        if (address == destination) return IPAddress.Loopback;
        if (!InternetAccess) return null;
        if ((address & Mask) == (destination & Mask) || 0xE000_0000 <= destination || 0 == destination >> 24) return null;
        return ToIp(destination);
    }

    // ---- DHCP and UDP ------------------------------------------------------------------------------------------

    private protected override void ReceiveUdp(ReadOnlySpan<byte> sourceMac, uint source, ushort sourcePort,
        uint destination, ushort destinationPort, ReadOnlySpan<byte> data, double now)
    {
        if (67 == destinationPort)
        {
            ReceiveDhcp(sourceMac, data);
            return;
        }
        if (0 == source) return;
        if (address == destination && 53 == destinationPort)
        {
            ReceiveDnsQuery(source, sourcePort, data.ToArray());
            return;
        }
        if (Outside(destination) is not { } outside) return;
        var key = (source, sourcePort, destination, destinationPort);
        if (!udpRelays.TryGetValue(key, out var relay))
        {
            if (MaximumUdpRelays <= udpRelays.Count)
            {
                var oldest = udpRelays.MinBy(entry => entry.Value.LastUsed);
                if (udpRelays.TryRemove(oldest.Key, out var removed)) removed.Dispose();
            }
            try
            {
                relay = new UdpRelay(this, source, sourcePort, destination, destinationPort, outside);
            }
            catch (SocketException)
            {
                return;
            }
            udpRelays[key] = relay;
        }
        relay.Send(data.ToArray());
    }

    private void ReceiveDhcp(ReadOnlySpan<byte> sourceMac, ReadOnlySpan<byte> message)
    {
        if (240 > message.Length || 1 != message[0]) return;
        var options = Dhcp.Options(message);
        byte type = options.TryGetValue(53, out var t) && 1 <= t.Length ? t[0] : (byte)0;
        var clientMac = message[28..34].ToArray();
        string key = Convert.ToHexString(clientMac);
        if (!leases.TryGetValue(key, out uint lease))
        {
            lease = (address & Mask) + 2 + (uint)leases.Count;
            leases[key] = lease;
        }
        uint requested = options.TryGetValue(50, out var r) && 4 <= r.Length
            ? BinaryPrimitives.ReadUInt32BigEndian(r)
            : BinaryPrimitives.ReadUInt32BigEndian(message[12..]);
        byte reply;
        if (1 == type) reply = 2; // DISCOVER: OFFER
        else if (3 == type) reply = 0 == requested || lease == requested ? (byte)5 : (byte)6; // REQUEST: ACK or NAK
        else if (8 == type) reply = 5; // INFORM: ACK
        else return;
        var answer = new List<byte>();
        var fixedPart = new byte[236];
        fixedPart[0] = 2; // BOOTREPLY
        fixedPart[1] = 1;
        fixedPart[2] = 6;
        message[4..8].CopyTo(fixedPart.AsSpan(4));
        message[10..12].CopyTo(fixedPart.AsSpan(10));
        if (8 == type) message[12..16].CopyTo(fixedPart.AsSpan(12));
        else if (6 != reply) BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(16), lease);
        BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(20), address);
        clientMac.CopyTo(fixedPart, 28);
        answer.AddRange(fixedPart);
        answer.AddRange(new byte[] { 99, 130, 83, 99, 53, 1, reply, 54, 4 });
        answer.AddRange(BigEndian(address));
        if (6 != reply)
        {
            if (8 != type)
            {
                answer.AddRange(new byte[] { 51, 4 });
                answer.AddRange(BigEndian(86400));
            }
            answer.AddRange(new byte[] { 1, 4 });
            answer.AddRange(BigEndian(Mask));
            answer.AddRange(new byte[] { 3, 4 });
            answer.AddRange(BigEndian(address));
            answer.AddRange(new byte[] { 6, 4 });
            answer.AddRange(BigEndian(address));
        }
        answer.Add(255);
        while (300 > answer.Count) answer.Add(0);
        SendUdp(BroadcastMac, address, 0xFFFF_FFFF, 67, 68, answer.ToArray());
        if (3 == type && 5 == reply && lease != leased.GetValueOrDefault(key))
        {
            leased[key] = boardAddress = lease;
            string text = $"The board's address on the network is {ToIp(lease)}; the router is {Gateway}.";
            Report(text);
            Leased?.Invoke(clientMac, text);
        }
    }

    private void ReceiveDnsQuery(uint client, ushort clientPort, byte[] query)
    {
        if (12 > query.Length || 0 != (query[2] & 0x80) || 1 != BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(4)))
            return;
        // The question: a name in labels, then its type and class.
        var labels = new List<string>();
        int at = 12;
        while (query.Length > at && 0 != query[at])
        {
            int length = query[at];
            if (63 < length || query.Length < at + 1 + length) return;
            labels.Add(Encoding.ASCII.GetString(query, at + 1, length));
            at += 1 + length;
        }
        if (query.Length < at + 5) return;
        ushort type = BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(at + 1));
        var question = query.AsSpan(12, at + 5 - 12).ToArray();
        string name = string.Join('.', labels);
        _ = Task.Run(async () =>
        {
            IPAddress[] found = [];
            bool known = true;
            try
            {
                if (Names.TryGetValue(name, out var named)) found = [named];
                else if (InternetAccess)
                    found = await Dns.GetHostAddressesAsync(name, AddressFamily.InterNetwork, stopping.Token);
                else known = false;
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException or OperationCanceledException)
            {
                known = false;
            }
            var answers = 1 == type ? found.Where(ip => AddressFamily.InterNetwork == ip.AddressFamily).Take(8).ToArray() : [];
            var reply = new List<byte>(query.AsSpan(0, 2).ToArray());
            reply.AddRange(new byte[] { 0x81, (byte)(known ? 0x80 : 0x83), 0, 1, 0, (byte)answers.Length, 0, 0, 0, 0 });
            reply.AddRange(question);
            foreach (var ip in answers)
            {
                var mapped = IPAddress.IsLoopback(ip) ? Gateway : ip;
                reply.AddRange(new byte[] { 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4 });
                reply.AddRange(mapped.GetAddressBytes());
            }
            lock (gate) SendUdp(null, address, client, 53, clientPort, reply.ToArray());
        });
    }

    /// <summary>One conversation of the board's over UDP with a host outside, through a socket of this
    /// computer's.</summary>
    private sealed class UdpRelay : IDisposable
    {
        private readonly VirtualAccessPoint router;
        private readonly UdpClient client;
        private readonly IPEndPoint outside;

        public DateTime LastUsed { get; private set; } = DateTime.UtcNow;

        public UdpRelay(VirtualAccessPoint router, uint board, ushort boardPort, uint destination, ushort destinationPort,
            IPAddress outside)
        {
            this.router = router;
            this.outside = new IPEndPoint(outside, destinationPort);
            client = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            _ = Task.Run(async () =>
            {
                while (!router.stopping.IsCancellationRequested)
                {
                    UdpReceiveResult received;
                    try
                    {
                        received = await client.ReceiveAsync(router.stopping.Token);
                    }
                    catch (Exception exception) when (exception is SocketException or ObjectDisposedException
                        or OperationCanceledException)
                    {
                        return;
                    }
                    LastUsed = DateTime.UtcNow;
                    lock (router.gate)
                        router.SendUdp(null, destination, board, destinationPort, boardPort, received.Buffer);
                }
            });
        }

        public void Send(byte[] data)
        {
            LastUsed = DateTime.UtcNow;
            try
            {
                client.Send(data, data.Length, outside);
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => client.Dispose();
    }

    // ---- ICMP --------------------------------------------------------------------------------------------------

    private protected override void ReceiveIcmp(uint source, uint destination, ReadOnlySpan<byte> message)
    {
        if (8 != message[0]) return; // only echo requests
        if (address == destination)
        {
            SendEchoReply(destination, source, message);
            return;
        }
        if (Outside(destination) is not { } outside) return;
        var request = message.ToArray();
        _ = Task.Run(async () =>
        {
            try
            {
                using var ping = new Ping();
                var result = await ping.SendPingAsync(outside, TimeSpan.FromSeconds(2), request[8..],
                    null, stopping.Token);
                if (IPStatus.Success != result.Status) return;
            }
            catch (Exception exception) when (exception is PingException or InvalidOperationException
                or OperationCanceledException or PlatformNotSupportedException or NotSupportedException)
            {
                return;
            }
            lock (gate) SendEchoReply(destination, source, request);
        });
    }

    // ---- TCP ---------------------------------------------------------------------------------------------------

    private protected override bool Accepts(uint destination, ushort port) =>
        0 != boardAddress && destination != boardAddress && null != Outside(destination);

    /// <summary>A connection from the board: it goes on to its destination through a socket of this computer's. If
    /// that connection fails, the board's is reset.</summary>
    private protected override void Accepted(VirtualTcp connection)
    {
        var target = new IPEndPoint(Outside(connection.LocalAddress)!, connection.LocalPort);
        var fromBoard = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        connection.Received += bytes => fromBoard.Writer.TryWrite(bytes);
        connection.Closed += () => fromBoard.Writer.TryComplete();
        _ = Task.Run(() => Relay(connection, target, fromBoard.Reader));
    }

    /// <summary>Carries a connection's bytes both ways until the board's side has ended, or this access point is disposed of.</summary>
    private async Task Relay(VirtualTcp connection, IPEndPoint target, ChannelReader<byte[]> fromBoard)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(target, limit.Token);
        }
        catch (Exception)
        {
            connection.Abort();
            return;
        }
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        var toBoard = RelayToBoard(connection, socket, ended.Token);
        try
        {
            await foreach (byte[] chunk in fromBoard.ReadAllAsync(ended.Token))
            {
                for (int sent = 0; chunk.Length > sent;) sent += await socket.SendAsync(chunk.AsMemory(sent), ended.Token);
            }
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            connection.Abort();
        }
        ended.Cancel();
        await toBoard;
    }

    private static async Task RelayToBoard(VirtualTcp connection, Socket socket, CancellationToken ended)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                while (MaximumQueued < connection.Queued) await Task.Delay(10, ended);
                int count = await socket.ReceiveAsync(buffer, ended);
                if (0 == count) break;
                connection.Send(buffer.AsSpan(0, count));
            }
            connection.Close();
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            connection.Abort();
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        foreach (var relay in udpRelays.Values) relay.Dispose();
    }
}
