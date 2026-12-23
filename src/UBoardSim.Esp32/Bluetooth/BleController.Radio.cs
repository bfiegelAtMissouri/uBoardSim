// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Bluetooth Core Specification 5.4, volume 4, part E, sections 7.7.65 (LE Meta events) and 7.8, and volume 6, part
// B, sections 4.4.2 (advertising) and 4.4.3 (scanning).

using System.Buffers.Binary;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>Advertising, scanning, connecting, and what goes on in a connection.</summary>
public sealed partial class BleController
{
    // LE Meta subevents.
    private const byte ConnectionComplete = 0x01, AdvertisingReport = 0x02, ConnectionUpdated = 0x03, RemoteFeatures = 0x04,
        KeyRequest = 0x05, ParameterRequest = 0x06, DataLengthChange = 0x07, EnhancedConnectionComplete = 0x0A, PhyUpdated = 0x0C,
        ExtendedReport = 0x0D, SetTerminated = 0x12, ScanRequested = 0x13, ChannelAlgorithm = 0x14;

    // Reports of extended advertisements carry at most this much data each.
    private const int ReportData = 229;

    // The legacy commands' advertising is kept as a set that no extended command can name.
    private const int LegacySet = -1;

    /// <summary>What a set advertises, and how.</summary>
    private sealed class AdvertisingSet(byte id)
    {
        public readonly byte Id = id;
        public ushort Properties;
        public double IntervalSeconds = 1.28;
        public bool OwnRandom;
        public BleAddress? Random, Target;
        public byte FilterPolicy;
        public bool ReportsScans;
        public byte[] Data = [], ScanResponse = [];
        public bool Enabled;
        public double Next, Ends = double.PositiveInfinity;
        public int EventsLeft, EventsSent;

        public bool Connectable => 0 != (Properties & 1);

        public bool Scannable => 0 != (Properties & 2);

        public bool Directed => 0 != (Properties & 4);

        public bool Legacy => 0 != (Properties & 0x10);
    }

    private readonly Dictionary<int, AdvertisingSet> sets = [];

    // Scanning.
    private bool scanEnabled, activeScan, filterDuplicates;
    private byte scanFilter;
    private double scanInterval = 0.01, scanWindow = 0.01, scanStarted, scanEnds;
    private readonly HashSet<(BleAddress, bool, byte)> reported = [];

    /// <summary>A connection the host asked for, until an advertisement of the peer's is heard.</summary>
    private sealed record Wanted(ushort Command, BleAddress? Peer, bool OwnRandom, ushort Interval, ushort Latency, ushort Timeout,
        double ScanInterval, double ScanWindow, double Since);

    private Wanted? wanted;

    private readonly SortedDictionary<ushort, BleLink> links = [];

    private const int MostLinks = 9;

    private bool Scanning => scanEnabled;

    /// <summary>The connections the controller has now.</summary>
    public int Connections => links.Count;

    public bool InEvent
    {
        get
        {
            foreach (var link in links.Values)
            {
                if (link.InEvent) return true;
            }
            return false;
        }
    }

    /// <summary>Whether it advertises now.</summary>
    public bool Advertising => sets.Values.Any(set => set.Enabled);

    public void Run(double seconds)
    {
        now = seconds;
        foreach (var set in sets.Values.Where(set => set.Enabled).ToList())
        {
            Advertise(set);
        }
        if (scanEnabled && now >= scanEnds)
        {
            scanEnabled = false;
            LeEvent(0x11); // LE Scan Timeout
        }
        foreach (var link in links.Values.ToList())
        {
            if (this == link.Central.Controller)
            {
                link.Run(now);
            }
            CheckSupervision(link);
        }
    }

    public void PowerOff()
    {
        foreach (var link in links.Values)
        {
            link.Of(this).Gone = true;
        }
        links.Clear();
        lostSince.Clear();
        sets.Clear();
        scanEnabled = false;
        wanted = null;
        toHost.Clear();
    }

    // Advertising.

    private AdvertisingSet Set(int id)
    {
        if (!sets.TryGetValue(id, out var set))
        {
            sets[id] = set = new AdvertisingSet((byte)Math.Max(0, id));
        }
        return set;
    }

    private void SetLegacyAdvertising(ushort command, ReadOnlySpan<byte> p)
    {
        ushort least = Word(p, 0), most = Word(p, 2);
        byte type = p[4], channels = p[13];
        var set = Set(LegacySet);
        if (set.Enabled)
        {
            Complete(command, Disallowed);
            return;
        }
        if (least > most || 4 < type || 0 == (channels & 7) || 3 < p[5])
        {
            Complete(command, InvalidParameters);
            return;
        }
        // ADV_IND, ADV_DIRECT_IND (high duty), ADV_SCAN_IND, ADV_NONCONN_IND, ADV_DIRECT_IND (low duty).
        set.Properties = type switch { 0 => 0x13, 1 => 0x1D, 2 => 0x12, 3 => 0x10, _ => 0x15 };
        // High duty directed advertising sends at least every 3.75 ms, and for 1.28 s.
        set.IntervalSeconds = 1 == type ? 0.00375 : most * 0.000625;
        set.OwnRandom = 0 != (p[5] & 1);
        set.Target = set.Directed ? BleAddress.From(p[7..], 0 != (p[6] & 1)) : null;
        set.FilterPolicy = p[14];
        Complete(command, Success);
    }

    private void SetLegacyData(ushort command, ReadOnlySpan<byte> p)
    {
        if (31 < p[0] || p.Length < 1 + p[0])
        {
            Complete(command, InvalidParameters);
            return;
        }
        var data = p.Slice(1, p[0]).ToArray();
        if (0x2008 == command)
        {
            Set(LegacySet).Data = data;
        }
        else
        {
            Set(LegacySet).ScanResponse = data;
        }
        Complete(command, Success);
    }

    private void EnableLegacyAdvertising(ushort command, bool enable)
    {
        var set = Set(LegacySet);
        if (0 == set.Properties)
        {
            set.Properties = 0x13;
        }
        if (!enable)
        {
            set.Enabled = false;
            Complete(command, Success);
            return;
        }
        if (set.Enabled)
        {
            Complete(command, Disallowed);
            return;
        }
        if (set.OwnRandom && null == randomAddress)
        {
            Complete(command, InvalidParameters);
            return;
        }
        Begin(set, 0x1D == set.Properties ? 1.28 : 0, 0);
        Complete(command, Success);
    }

    private void Begin(AdvertisingSet set, double seconds, int events)
    {
        set.Enabled = true;
        set.Next = now + 0.001;
        set.Ends = 0 < seconds ? now + seconds : double.PositiveInfinity;
        set.EventsLeft = events;
        set.EventsSent = 0;
    }

    private void SetSetAddress(ushort command, ReadOnlySpan<byte> p)
    {
        if (!sets.TryGetValue(p[0], out var set))
        {
            Complete(command, UnknownAdvertisingSet);
            return;
        }
        if (set.Enabled && set.Connectable)
        {
            Complete(command, Disallowed);
            return;
        }
        set.Random = BleAddress.From(p[1..], true);
        Complete(command, Success);
    }

    private void SetExtendedAdvertising(ushort command, ReadOnlySpan<byte> p)
    {
        byte id = p[0];
        if (!sets.ContainsKey(id) && AdvertisingSets <= sets.Count)
        {
            Complete(command, 0x07, 0);
            return;
        }
        ushort properties = Word(p, 1);
        int least = p[3] | p[4] << 8 | p[5] << 16, most = p[6] | p[7] << 8 | p[8] << 16;
        // A legacy set is one of the five kinds of legacy advertisement; an extended one is not both connectable and scannable.
        bool legacyKind = (properties & 0x1F) is 0x10 or 0x12 or 0x13 or 0x15 or 0x1D;
        if (least > most || 0x20 > least || 0 == (p[9] & 7) || (0 != (properties & 0x10) ? !legacyKind : 3 == (properties & 3)))
        {
            Complete(command, InvalidParameters, 0);
            return;
        }
        var set = Set(id);
        if (set.Enabled)
        {
            Complete(command, Disallowed, 0);
            return;
        }
        set.Properties = properties;
        set.IntervalSeconds = 0x1D == (properties & 0x1F) ? 0.00375 : most * 0.000625;
        set.OwnRandom = 0 != (p[10] & 1);
        set.Target = set.Directed ? BleAddress.From(p[12..], 0 != (p[11] & 1)) : null;
        set.FilterPolicy = p[18];
        set.ReportsScans = 24 < p.Length && 0 != p[24];
        sbyte wantedPower = (sbyte)p[19];
        Complete(command, Success, unchecked((byte)Math.Clamp(wantedPower, LowestPowerDbm, AdvertisingPowerDbm)));
    }

    // LE Set Extended Advertising Data and Scan Response Data: set, operation (0 middle, 1 first, 2 last, 3 all, 4 unchanged),
    // fragment preference, length, data.
    private void SetExtendedData(ushort command, ReadOnlySpan<byte> p)
    {
        if (!sets.TryGetValue(p[0], out var set))
        {
            Complete(command, UnknownAdvertisingSet);
            return;
        }
        byte operation = p[1];
        int length = p[3];
        if (4 < operation || p.Length < 4 + length || (set.Legacy && (31 < length || 3 != operation)))
        {
            Complete(command, InvalidParameters);
            return;
        }
        if (set.Enabled && 3 != operation && 4 != operation)
        {
            Complete(command, Disallowed);
            return;
        }
        if (4 != operation)
        {
            byte[] before = operation is 1 or 3 ? [] : 0x2037 == command ? set.Data : set.ScanResponse;
            byte[] data = [.. before, .. p.Slice(4, length)];
            if (LongestAdvertisement < data.Length)
            {
                Complete(command, 0x07);
                return;
            }
            if (0x2037 == command)
            {
                set.Data = data;
            }
            else
            {
                set.ScanResponse = data;
            }
        }
        Complete(command, Success);
    }

    private void EnableExtendedAdvertising(ushort command, ReadOnlySpan<byte> p)
    {
        bool enable = 0 != p[0];
        int count = p[1];
        if (p.Length < 2 + 4 * count || (enable && 0 == count))
        {
            Complete(command, InvalidParameters);
            return;
        }
        if (0 == count)
        {
            foreach (var set in sets.Values)
            {
                set.Enabled = false;
            }
            Complete(command, Success);
            return;
        }
        for (int i = 0; count > i; ++i)
        {
            if (!sets.TryGetValue(p[2 + 4 * i], out var set))
            {
                Complete(command, UnknownAdvertisingSet);
                return;
            }
            if (enable && set.OwnRandom && null == set.Random)
            {
                Complete(command, InvalidParameters);
                return;
            }
        }
        for (int i = 0; count > i; ++i)
        {
            var set = sets[p[2 + 4 * i]];
            if (enable)
            {
                Begin(set, Word(p, 3 + 4 * i) * 0.01, p[5 + 4 * i]);
            }
            else
            {
                set.Enabled = false;
            }
        }
        Complete(command, Success);
    }

    private byte RemoveSet(byte id)
    {
        if (!sets.TryGetValue(id, out var set))
        {
            return UnknownAdvertisingSet;
        }
        if (set.Enabled)
        {
            return Disallowed;
        }
        sets.Remove(id);
        return Success;
    }

    private byte ClearSets()
    {
        if (Advertising)
        {
            return Disallowed;
        }
        sets.Clear();
        return Success;
    }

    private BleAddress AddressOf(AdvertisingSet set) =>
        !set.OwnRandom ? publicAddress : (sets.TryGetValue(LegacySet, out var legacy) && legacy == set ? randomAddress : set.Random) ?? publicAddress;

    private void Advertise(AdvertisingSet set)
    {
        while (set.Enabled && set.Next <= now)
        {
            if (set.Next >= set.Ends)
            {
                End(set, AdvertisingTimeout);
                return;
            }
            ++set.EventsSent;
            // The interval, and a random delay of up to 10 ms so that two advertisers do not keep colliding.
            set.Next += set.IntervalSeconds + (0x1D == (set.Properties & 0x1F) ? 0 : random.NextDouble() * 0.010);
            air.Send(new BleAdvertisement(this, AddressOf(set), set.Connectable, set.Scannable, set.Legacy, set.Data, set.ScanResponse,
                set.Target, set.Id, null));
            if (set.Enabled && 0 < set.EventsLeft && 0 == --set.EventsLeft)
            {
                End(set, 0x43); // limit reached
            }
        }
    }

    private void End(AdvertisingSet set, byte reason)
    {
        set.Enabled = false;
        if (CommandKind.Extended == kind)
        {
            LeEvent(SetTerminated, reason, set.Id, 0, 0, (byte)set.EventsSent);
        }
        else if (0x1D == set.Properties)
        {
            // High duty directed advertising that no one answered ends as a connection that failed.
            ReportConnection(AdvertisingTimeout, 0, 1, set.Target ?? default, 0, 0, 0);
        }
    }

    // Scanning.

    private void SetLegacyScan(ushort command, ReadOnlySpan<byte> p)
    {
        ushort interval = Word(p, 1), window = Word(p, 3);
        if (scanEnabled)
        {
            Complete(command, Disallowed);
            return;
        }
        if (window > interval || 4 > window || 1 < p[0])
        {
            Complete(command, InvalidParameters);
            return;
        }
        activeScan = 1 == p[0];
        scanInterval = interval * 0.000625;
        scanWindow = window * 0.000625;
        scanFilter = p[6];
        Complete(command, Success);
    }

    // LE Set Extended Scan Parameters: own address type, filter policy, PHYs, then for each PHY type, interval, and window. The
    // 1M PHY's are first, and serve for both.
    private void SetExtendedScan(ushort command, ReadOnlySpan<byte> p)
    {
        if (scanEnabled)
        {
            Complete(command, Disallowed);
            return;
        }
        if (8 > p.Length || 0 == (p[2] & 5) || Word(p, 6) > Word(p, 4) || 4 > Word(p, 6))
        {
            Complete(command, InvalidParameters);
            return;
        }
        scanFilter = p[1];
        activeScan = 1 == p[3];
        scanInterval = Word(p, 4) * 0.000625;
        scanWindow = Word(p, 6) * 0.000625;
        Complete(command, Success);
    }

    private byte EnableScan(bool enable, bool withoutDuplicates, ushort duration, ushort period)
    {
        scanEnabled = enable;
        if (enable)
        {
            filterDuplicates = withoutDuplicates;
            reported.Clear();
            scanStarted = now;
            scanEnds = 0 < duration && 0 == period ? now + duration * 0.01 : double.PositiveInfinity;
        }
        return Success;
    }

    private static bool Listening(double now, double since, double interval, double window) => (now - since) % interval < window;

    /// <summary>An advertisement from another controller. Returns whether it began a connection.</summary>
    internal bool Hear(BleAdvertisement heard)
    {
        if (wanted is { } want && heard.Connectable && Listening(now, want.Since, want.ScanInterval, want.ScanWindow)
            && (null == want.Peer ? acceptList.Contains(heard.Address) : want.Peer == heard.Address)
            && (null == heard.Target || (want.OwnRandom ? randomAddress : publicAddress) == heard.Target)
            && (heard.Legacy || CommandKind.Extended == kind))
        {
            Connect(want, heard);
            return true;
        }
        if (scanEnabled && Listening(now, scanStarted, scanInterval, scanWindow) && (heard.Legacy || CommandKind.Extended == kind)
            && (0 == (scanFilter & 1) || acceptList.Contains(heard.Address))
            && (null == heard.Target || publicAddress == heard.Target || randomAddress == heard.Target))
        {
            Report(heard, false);
            if (activeScan && heard.Scannable)
            {
                heard.Sender.Scanned(heard.SetId, publicAddress);
                Report(heard, true);
            }
        }
        return false;
    }

    private void Scanned(byte id, BleAddress by)
    {
        if (CommandKind.Extended == kind && sets.TryGetValue(id, out var set) && set.ReportsScans)
        {
            LeEvent(ScanRequested, [id, by.Type, .. by.Bytes]);
        }
    }

    private void Report(BleAdvertisement heard, bool response)
    {
        byte[] data = response ? heard.ScanResponse : heard.Data;
        if (filterDuplicates && !reported.Add((heard.Address, response, 0)))
        {
            return;
        }
        byte rssi = unchecked((byte)air.Rssi);
        if (CommandKind.Extended != kind)
        {
            byte type = response ? (byte)4 : heard.Connectable ? (null == heard.Target ? (byte)0 : (byte)1) : heard.Scannable ? (byte)2 : (byte)3;
            LeEvent(AdvertisingReport, [1, type, heard.Address.Type, .. heard.Address.Bytes, (byte)data.Length, .. data, rssi]);
            return;
        }
        int kindBits = (heard.Connectable ? 1 : 0) | (heard.Scannable ? 2 : 0) | (null == heard.Target ? 0 : 4) | (response ? 8 : 0)
            | (heard.Legacy ? 0x10 : 0);
        int at = 0;
        do
        {
            int length = Math.Min(ReportData, data.Length - at);
            bool more = at + length < data.Length;
            var target = heard.Target;
            LeEvent(ExtendedReport, [1, (byte)(kindBits | (more ? 0x20 : 0)), 0, heard.Address.Type, .. heard.Address.Bytes,
                1, heard.Legacy ? (byte)0 : (byte)1, heard.Legacy ? (byte)0xFF : heard.SetId, 0x7F, rssi, 0, 0,
                target?.Type ?? 0, .. target?.Bytes ?? new byte[6], (byte)length, .. data.AsSpan(at, length)]);
            at += length;
        }
        while (data.Length > at);
    }

    // Connecting.

    // LE Create Connection: scan interval and window, filter policy, peer's address, own address type, connection interval
    // (least and most), latency, supervision timeout, and the length of the connection events.
    private void ConnectLegacy(ushort command, ReadOnlySpan<byte> p) =>
        Want(command, p[4], BleAddress.From(p[6..], 0 != (p[5] & 1)), 0 != (p[12] & 1), Word(p, 0), Word(p, 2), p[13..]);

    // LE Extended Create Connection: filter policy, own address type, peer's address, PHYs, and for each the rest.
    private void ConnectExtended(ushort command, ReadOnlySpan<byte> p)
    {
        if (26 > p.Length)
        {
            Status(command, InvalidParameters);
            return;
        }
        Want(command, p[0], BleAddress.From(p[3..], 0 != (p[2] & 1)), 0 != (p[1] & 1), Word(p, 10), Word(p, 12), p[14..]);
    }

    private void Want(ushort command, byte filterPolicy, BleAddress peer, bool ownRandom, ushort interval, ushort window, ReadOnlySpan<byte> p)
    {
        ushort least = Word(p, 0), most = Word(p, 2), latency = Word(p, 4), timeout = Word(p, 6);
        if (null != wanted)
        {
            Status(command, Disallowed);
            return;
        }
        if (MostLinks <= links.Count)
        {
            Status(command, LimitReached);
            return;
        }
        if (window > interval || 4 > window || !Acceptable(least, most, latency, timeout) || (ownRandom && null == randomAddress))
        {
            Status(command, InvalidParameters);
            return;
        }
        wanted = new Wanted(command, 0 == filterPolicy ? peer : null, ownRandom, most, latency, timeout, interval * 0.000625, window * 0.000625, now);
        Status(command, Success);
    }

    // The interval is 7.5 ms to 4 s, and the supervision timeout longer than two of the peripheral's intervals.
    private static bool Acceptable(ushort least, ushort most, ushort latency, ushort timeout) =>
        least <= most && 6 <= least && 3200 >= most && 499 >= latency && 10 <= timeout && 3200 >= timeout
        && timeout * 10.0 > (1 + latency) * most * 1.25 * 2;

    private void CancelConnect(ushort command)
    {
        Complete(command, Success);
        if (wanted is { } want)
        {
            wanted = null;
            ReportConnection(UnknownConnection, 0, 0, want.Peer ?? default, 0, 0, 0);
        }
    }

    private ushort FreeHandle()
    {
        ushort handle = 1;
        while (links.ContainsKey(handle))
        {
            ++handle;
        }
        return handle;
    }

    private void Connect(Wanted want, BleAdvertisement heard)
    {
        var peer = heard.Sender;
        if (MostLinks <= peer.links.Count)
        {
            return;
        }
        wanted = null;
        var own = want.OwnRandom ? randomAddress!.Value : publicAddress;
        var central = new BleLink.End(this, FreeHandle(), own)
        {
            MaximumOctets = suggestedOctets, MaximumMicroseconds = suggestedMicroseconds,
        };
        var peripheral = new BleLink.End(peer, peer.FreeHandle(), heard.Address)
        {
            MaximumOctets = peer.suggestedOctets, MaximumMicroseconds = peer.suggestedMicroseconds,
        };
        var link = new BleLink(central, peripheral, want.Interval, want.Latency, want.Timeout, now, random);
        links[central.Handle] = link;
        peer.links[peripheral.Handle] = link;
        ReportConnection(Success, central.Handle, 0, heard.Address, link.Interval, link.Latency, link.Timeout);
        LeEvent(ChannelAlgorithm, Low(central.Handle), High(central.Handle), 1);
        peer.Accept(link, own, heard.SetId);
        // The controllers agree on longer packets by themselves when a host has suggested them.
        if (27 < link.Octets(central))
        {
            link.Control(central, () => ReportDataLength(link));
        }
    }

    private void Accept(BleLink link, BleAddress central, byte setId)
    {
        var end = link.Peripheral;
        var set = CommandKind.Extended == kind ? sets[setId] : sets[LegacySet];
        set.Enabled = false;
        ReportConnection(Success, end.Handle, 1, central, link.Interval, link.Latency, link.Timeout);
        if (CommandKind.Extended == kind)
        {
            LeEvent(SetTerminated, Success, setId, Low(end.Handle), High(end.Handle), (byte)set.EventsSent);
        }
        LeEvent(ChannelAlgorithm, Low(end.Handle), High(end.Handle), 1);
    }

    private void ReportConnection(byte status, ushort handle, byte role, BleAddress peer, ushort interval, ushort latency, ushort timeout)
    {
        byte[] first = [status, Low(handle), High(handle), role, peer.Type, .. peer.Bytes];
        byte[] last = [Low(interval), High(interval), Low(latency), High(latency), Low(timeout), High(timeout), 0];
        if (WantsLe(EnhancedConnectionComplete))
        {
            LeEvent(EnhancedConnectionComplete, [.. first, .. new byte[12], .. last]);
        }
        else
        {
            LeEvent(ConnectionComplete, [.. first, .. last]);
        }
    }

    private static void ReportDataLength(BleLink link)
    {
        foreach (var end in new[] { link.Central, link.Peripheral })
        {
            var other = link.Other(end);
            int octets = link.Octets(end), sends = end.MaximumMicroseconds, receives = other.MaximumMicroseconds;
            end.Controller.LeEvent(DataLengthChange, Low(end.Handle), High(end.Handle), Low(octets), High(octets), Low(sends), High(sends),
                Low(octets), High(octets), Low(receives), High(receives));
        }
    }

    // In a connection.

    /// <summary>A packet of data arrived for the host.</summary>
    internal void Deliver(ushort handle, byte[] data, bool start)
    {
        int header = handle | (start ? 2 : 1) << 12;
        toHost.Enqueue([DataPacket, Low(header), High(header), Low(data.Length), High(data.Length), .. data]);
        ++hostHolds;
    }

    /// <summary>One of the host's packets has gone to the other end.</summary>
    internal void Completed(ushort handle) => Event(CompletedPackets, 1, Low(handle), High(handle), 1, 0);

    /// <summary>The link a command names, or null once the command has been refused.</summary>
    private BleLink? LinkOf(ushort command, ushort handle, bool withStatus)
    {
        if (links.TryGetValue(handle, out var link))
        {
            return link;
        }
        if (withStatus)
        {
            Status(command, UnknownConnection);
        }
        else
        {
            Complete(command, UnknownConnection, Low(handle), High(handle));
        }
        return null;
    }

    private void Disconnect(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        byte reason = p[2];
        Status(command, Success);
        if (!links.TryGetValue(handle, out var link))
        {
            Event(DisconnectionComplete, Success, Low(handle), High(handle), reason); // measured: no refusal
            return;
        }
        var end = link.Of(this);
        var other = link.Other(end);
        link.Control(end, () =>
        {
            link.Close();
            other.Controller.Drop(other.Handle, reason);
            Drop(handle, EndedByLocalHost);
        });
    }

    private void Drop(ushort handle, byte reason)
    {
        if (links.Remove(handle))
        {
            lostSince.Remove(handle);
            Event(DisconnectionComplete, Success, Low(handle), High(handle), reason);
        }
    }

    // When this end noticed that the other sends nothing more.
    private readonly Dictionary<ushort, double> lostSince = [];

    private void CheckSupervision(BleLink link)
    {
        var end = link.Of(this);
        if (link.Closed || !link.Other(end).Gone)
        {
            return;
        }
        if (!lostSince.TryGetValue(end.Handle, out double since))
        {
            lostSince[end.Handle] = now;
        }
        else if (now >= since + link.TimeoutSeconds)
        {
            link.Close();
            Drop(end.Handle, ConnectionTimeout);
        }
    }

    private void ReadRemoteVersion(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        if (LinkOf(command, handle, true) is not { } link)
        {
            return;
        }
        Status(command, Success);
        Ask(link, () => Event(ReadRemoteVersionComplete, [Success, Low(handle), High(handle), Version[3], Version[4], Version[5], Version[6], Version[7]]));
    }

    private void ReadRemoteFeatures(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        if (LinkOf(command, handle, true) is not { } link)
        {
            return;
        }
        Status(command, Success);
        Ask(link, () => LeEvent(RemoteFeatures, [Success, Low(handle), High(handle), .. LeFeatures]));
    }

    /// <summary>A question to the other controller and its answer: one packet each way.</summary>
    private void Ask(BleLink link, Action answered)
    {
        var end = link.Of(this);
        link.Control(end, () => link.Control(link.Other(end), answered));
    }

    // LE Connection Update: a central's changes the connection; a peripheral's asks the central's host.
    private void UpdateConnection(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0), least = Word(p, 2), most = Word(p, 4), latency = Word(p, 6), timeout = Word(p, 8);
        if (LinkOf(command, handle, true) is not { } link)
        {
            return;
        }
        if (!Acceptable(least, most, latency, timeout))
        {
            Status(command, InvalidParameters);
            return;
        }
        Status(command, Success);
        if (this == link.Central.Controller)
        {
            Update(link, most, latency, timeout);
            return;
        }
        var central = link.Central;
        link.Control(link.Peripheral, () =>
        {
            if (central.Controller.WantsLe(ParameterRequest))
            {
                central.Controller.LeEvent(ParameterRequest, Low(central.Handle), High(central.Handle), Low(least), High(least), Low(most),
                    High(most), Low(latency), High(latency), Low(timeout), High(timeout));
            }
            else
            {
                link.Control(central, () => ReportUpdate(link.Peripheral, 0x1A, link)); // the remote feature is not supported
            }
        });
    }

    // A connection takes its new parameters six events after the central asks for them; each exchange here is one.
    private static void Update(BleLink link, ushort interval, ushort latency, ushort timeout) => After(link, 6, () =>
    {
        link.Interval = interval;
        link.Latency = latency;
        link.Timeout = timeout;
        ReportUpdate(link.Central, Success, link);
        ReportUpdate(link.Peripheral, Success, link);
    });

    /// <summary>Runs a step after some packets between the ends, each in an event of its own.</summary>
    private static void After(BleLink link, int exchanges, Action step)
    {
        if (0 == exchanges)
        {
            step();
        }
        else
        {
            link.Control(0 == exchanges % 2 ? link.Central : link.Peripheral, () => After(link, exchanges - 1, step));
        }
    }

    private static void ReportUpdate(BleLink.End end, byte status, BleLink link) => end.Controller.LeEvent(ConnectionUpdated, status,
        Low(end.Handle), High(end.Handle), Low(link.Interval), High(link.Interval), Low(link.Latency), High(link.Latency), Low(link.Timeout), High(link.Timeout));

    private void AcceptParameters(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        if (LinkOf(command, handle, false) is not { } link)
        {
            return;
        }
        Complete(command, Success, p[0], p[1]);
        Update(link, Word(p, 4), Word(p, 6), Word(p, 8));
    }

    private void RefuseParameters(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        byte reason = p[2];
        if (LinkOf(command, handle, false) is not { } link)
        {
            return;
        }
        Complete(command, Success, p[0], p[1]);
        link.Control(link.Of(this), () => ReportUpdate(link.Peripheral, reason, link));
    }

    private void SetDataLength(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0), octets = Word(p, 2);
        if (LinkOf(command, handle, false) is not { } link)
        {
            return;
        }
        var end = link.Of(this);
        Complete(command, Success, p[0], p[1]);
        int before = link.Octets(end);
        end.MaximumOctets = Math.Clamp(octets, (ushort)27, DataLength);
        end.MaximumMicroseconds = Math.Clamp(Word(p, 4), (ushort)328, MostMicroseconds);
        // The other controller answers with the most it can take, whatever its host suggested.
        link.Other(end).MaximumOctets = Math.Max(link.Other(end).MaximumOctets, end.MaximumOctets);
        link.Other(end).MaximumMicroseconds = Math.Max(link.Other(end).MaximumMicroseconds, end.MaximumMicroseconds);
        if (before != link.Octets(end))
        {
            link.Control(end, () => ReportDataLength(link));
        }
    }

    private void ReadPhy(ushort command, ReadOnlySpan<byte> p)
    {
        bool known = links.TryGetValue(Word(p, 0), out var link);
        byte phy = known ? link!.Phy : (byte)0;
        Complete(command, known ? Success : UnknownConnection, p[0], p[1], phy, phy);
    }

    // LE Set PHY: which PHYs the host would have each way; the controllers take the fastest that both allow.
    private void SetPhy(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        if (LinkOf(command, handle, true) is not { } link)
        {
            return;
        }
        byte allowed = (byte)((0 != (p[2] & 1) ? 7 : p[3]) & link.Other(link.Of(this)).Controller.defaultPhys | 1);
        byte phy = 0 != (allowed & 2) ? (byte)2 : 0 != (p[3] & 1) ? (byte)1 : 0 != (allowed & 4) ? (byte)3 : (byte)1;
        Status(command, Success);
        Ask(link, () =>
        {
            bool changed = phy != link.Phy;
            link.Phy = phy;
            LeEvent(PhyUpdated, Success, Low(handle), High(handle), phy, phy);
            var other = link.Other(link.Of(this));
            if (changed)
            {
                other.Controller.LeEvent(PhyUpdated, Success, Low(other.Handle), High(other.Handle), phy, phy);
            }
        });
    }

    // Encryption: the central's host gives its key; the peripheral's is asked for the same one, by the number and diversifier.

    private void BeginEncryption(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        if (LinkOf(command, handle, true) is not { } link)
        {
            return;
        }
        if (this != link.Central.Controller)
        {
            Status(command, Disallowed);
            return;
        }
        byte[] number = p.Slice(2, 10).ToArray();
        link.Central.Key = p.Slice(12, 16).ToArray();
        Status(command, Success);
        var peripheral = link.Peripheral;
        link.Control(link.Central, () => peripheral.Controller.LeEvent(KeyRequest, [Low(peripheral.Handle), High(peripheral.Handle), .. number]));
    }

    private void GiveKey(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        byte[] key = p.Slice(2, 16).ToArray();
        if (LinkOf(command, handle, false) is not { } link)
        {
            return;
        }
        Complete(command, Success, p[0], p[1]);
        Ask(link, () =>
        {
            bool same = null != link.Central.Key && link.Central.Key.AsSpan().SequenceEqual(key), refreshed = link.Encrypted;
            foreach (var end in new[] { link.Central, link.Peripheral })
            {
                if (!same)
                {
                    link.Close();
                    end.Controller.Drop(end.Handle, IntegrityFailure); // the first encrypted packet cannot be read
                }
                else if (refreshed)
                {
                    end.Controller.Event(EncryptionKeyRefreshed, Success, Low(end.Handle), High(end.Handle));
                }
                else
                {
                    end.Controller.Event(EncryptionChange, Success, Low(end.Handle), High(end.Handle), 1);
                }
            }
            link.Encrypted = same;
        });
    }

    private void RefuseKey(ushort command, ReadOnlySpan<byte> p)
    {
        ushort handle = Word(p, 0);
        if (LinkOf(command, handle, false) is not { } link)
        {
            return;
        }
        Complete(command, Success, p[0], p[1]);
        var central = link.Central;
        link.Control(link.Peripheral, () => central.Controller.Event(EncryptionChange, MissingKey, Low(central.Handle), High(central.Handle), 0));
    }
}
