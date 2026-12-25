// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Net;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// A computer that has joined the board's Wi-Fi access point: it answers ARP, gets its address from the board's DHCP
/// server, and opens TCP connections to the board.
/// </summary>
public sealed class VirtualStation : NetworkHost
{
    private const double DhcpRetrySeconds = 2;

    private uint server, router, offered;
    private uint transaction;
    private double dhcpSentAt = double.NegativeInfinity;
    private bool requested;

    /// <summary>The station's IPv4 address once the board's DHCP server has leased one; null before.</summary>
    public IPAddress? Address => 0 == address ? null : ToIp(address);

    /// <summary>The board's address: the DHCP server's (the access point's own); null before the lease.</summary>
    public IPAddress? BoardAddress => 0 == address ? null : ToIp(BoardIp);

    public VirtualStation(byte[]? mac = null) : base(mac ?? [0x02, 0x75, 0x42, 0x53, 0x00, 0x01])
    {
    }

    /// <summary>Whether the computer joins only once <see cref="Connect"/> is called, so that a board's access point
    /// has no guest that no one brought.</summary>
    public bool JoinsWhenAsked { get; init; }

    private bool asked;

    /// <summary>Whether the computer is on the board's access point when there is one.</summary>
    internal bool Joins => asked || !JoinsWhenAsked;

    private uint BoardIp => 0 != router ? router : server;

    /// <summary>Opens a TCP connection to the board's <paramref name="port"/>. It connects once the station has an
    /// address.</summary>
    public VirtualTcp Connect(ushort port)
    {
        asked = true;
        return Open(() => BoardIp, port);
    }

    private protected override void PollHost(double now)
    {
        if (Joins && 0 == address && DhcpRetrySeconds <= now - dhcpSentAt)
        {
            dhcpSentAt = now;
            if (0 == offered || !requested) SendDhcp(1, 0, 0);
            else SendDhcp(3, offered, server);
        }
    }

    /// <summary>The board reset: its access point, if it starts one again, leases anew.</summary>
    private protected override void ResetHost()
    {
        address = 0;
        offered = 0;
        server = 0;
        router = 0;
        requested = false;
        transaction = 0;
        dhcpSentAt = double.NegativeInfinity;
    }

    private protected override void ReceiveUdp(ReadOnlySpan<byte> sourceMac, uint source, ushort sourcePort,
        uint destination, ushort destinationPort, ReadOnlySpan<byte> data, double now)
    {
        if (68 == destinationPort) ReceiveDhcp(data);
    }

    private void SendDhcp(byte messageType, uint requestedAddress, uint serverId)
    {
        if (0 == transaction) transaction = (uint)random.Next();
        var message = new List<byte>();
        var fixedPart = new byte[236];
        fixedPart[0] = 1; // BOOTREQUEST
        fixedPart[1] = 1; // Ethernet
        fixedPart[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(4), transaction);
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(10), 0x8000); // broadcast replies
        Mac.CopyTo(fixedPart, 28);
        message.AddRange(fixedPart);
        message.AddRange(new byte[] { 99, 130, 83, 99, 53, 1, messageType });
        message.AddRange(new byte[] { 61, 7, 1 });
        message.AddRange(Mac);
        if (0 != requestedAddress)
        {
            message.AddRange(new byte[] { 50, 4 });
            message.AddRange(BigEndian(requestedAddress));
            message.AddRange(new byte[] { 54, 4 });
            message.AddRange(BigEndian(serverId));
        }
        message.AddRange(new byte[] { 55, 3, 1, 3, 6, 255 });
        while (300 > message.Count) message.Add(0);
        SendUdp([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], 0, 0xFFFF_FFFF, 68, 67, message.ToArray());
        if (3 == messageType) requested = true;
    }

    private void ReceiveDhcp(ReadOnlySpan<byte> message)
    {
        if (240 > message.Length || 2 != message[0] || transaction != BinaryPrimitives.ReadUInt32BigEndian(message[4..]))
            return;
        if (!message[28..34].SequenceEqual(Mac)) return;
        uint yourAddress = BinaryPrimitives.ReadUInt32BigEndian(message[16..]);
        var options = Dhcp.Options(message);
        byte type = options.TryGetValue(53, out var t) && 1 <= t.Length ? t[0] : (byte)0;
        uint serverId = options.TryGetValue(54, out var s) && 4 <= s.Length ? BinaryPrimitives.ReadUInt32BigEndian(s) : 0;
        uint routerAddress = options.TryGetValue(3, out var r) && 4 <= r.Length ? BinaryPrimitives.ReadUInt32BigEndian(r) : 0;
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
            Report($"The computer joined the board's access point as {ToIp(address)}; the board is {BoardAddress}.");
        }
    }
}

internal static class Dhcp
{
    /// <summary>The options of a DHCP message (after the 240-byte fixed part and magic cookie), by code.</summary>
    public static Dictionary<byte, byte[]> Options(ReadOnlySpan<byte> message)
    {
        var options = new Dictionary<byte, byte[]>();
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
            options[option] = message.Slice(i + 2, Math.Min(length, message.Length - i - 2)).ToArray();
            i += 2 + length;
        }
        return options;
    }
}
