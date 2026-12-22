// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Network;

/// <summary>
/// The room the boards' radios share: the router (a <see cref="VirtualAccessPoint"/>, this computer's network), if
/// there is one, and every board's <see cref="WifiBridge"/>. A board that asks to join a name joins another board's
/// access point of that name if one is up, else the router if it takes the name. Boards that joined the router under
/// one name reach one another through it, broadcasts included; boards under different names do not, as on different
/// networks (the router stands for both). Boards on a board's access point reach it, one another, and the computer
/// that joins every board's access point (<see cref="VirtualStation"/>).
/// </summary>
public sealed class WirelessNetwork
{
    private readonly object gate = new();
    private WifiBridge[] members = [];

    /// <summary>The router; null for none.</summary>
    public VirtualAccessPoint? Router { get; }

    public WirelessNetwork(VirtualAccessPoint? router)
    {
        Router = router;
        if (null == router) return;
        router.Transmit = frame => Spread(frame, member => member.OnRouter);
        router.Leased += (mac, text) => Array.Find(members, member => mac.AsSpan().SequenceEqual(member.StationMac))?.Tell(text);
    }

    /// <summary>The boards.</summary>
    public IReadOnlyList<WifiBridge> Members => members;

    internal void Add(WifiBridge member)
    {
        lock (gate) members = [.. members, member];
    }

    /// <summary>The board whose access point is up under <paramref name="ssid"/>, other than
    /// <paramref name="asking"/>; null if none is.</summary>
    internal WifiBridge? AccessPointNamed(string ssid, WifiBridge asking) =>
        Array.Find(members, member => asking != member && member.AccessPointUp && ssid == member.AccessPointSsid);

    /// <summary>The other boards' access points that are up.</summary>
    internal IEnumerable<WifiBridge> OtherAccessPoints(WifiBridge asking) =>
        members.Where(member => asking != member && member.AccessPointUp && null != member.AccessPointSsid);

    /// <summary>A frame from a board that joined the router.</summary>
    internal void ToRouter(WifiBridge from, ReadOnlySpan<byte> frame, double now)
    {
        if (14 > frame.Length || Router is not { } router) return;
        bool delivered = Spread(frame.ToArray(), member => from != member && member.OnRouter && from.JoinedSsid == member.JoinedSsid);
        if (0 != (frame[0] & 1) || !delivered) router.Receive(frame, now);
    }

    /// <summary>A frame from a board that joined <paramref name="host"/>'s access point.</summary>
    internal void ToAccessPoint(WifiBridge host, WifiBridge from, ReadOnlySpan<byte> frame, double now)
    {
        if (14 > frame.Length) return;
        var bytes = frame.ToArray();
        bool toAll = 0 != (frame[0] & 1), toComputer = host.IsStationHost(frame[..6]);
        if (Spread(bytes, member => from != member && host == member.JoinedBoard)) return;
        if (!toComputer) host.DeliverToAccessPoint(bytes);
        if (toAll || toComputer) host.DeliverToStationHost(bytes, now);
    }

    /// <summary>A frame from a board's access point, or from the computer that joined it, for the boards that joined it.
    /// Returns whether one of them has the address it goes to.</summary>
    internal bool FromAccessPoint(WifiBridge host, byte[] frame) =>
        Spread(frame, member => host == member.JoinedBoard);

    /// <summary>Gives a frame to the boards <paramref name="reached"/> takes: all of them for a broadcast or multicast,
    /// else the one with its address. Returns whether that one was found.</summary>
    private bool Spread(byte[] frame, Func<WifiBridge, bool> reached)
    {
        if (14 > frame.Length) return false;
        bool toAll = 0 != (frame[0] & 1), found = false;
        foreach (var member in members)
        {
            if (!reached(member) || !(toAll || frame.AsSpan(0, 6).SequenceEqual(member.StationMac))) continue;
            member.DeliverToStation(frame);
            found = !toAll;
        }
        return found;
    }

    /// <summary>A board's access point came up: a board that joined the router under its name, for want of it, looks
    /// again (only where the router takes any name).</summary>
    internal void AccessPointStarted(WifiBridge host)
    {
        if (null != Router?.Ssid) return;
        foreach (var member in members)
            if (host != member && member.OnRouter && host.AccessPointSsid == member.JoinedSsid) member.LoseAccessPoint(0);
    }
}
