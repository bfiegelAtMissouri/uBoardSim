// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Text;
using UBoardSim.Esp32.Firmware;
using UBoardSim.RiscV;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// Puts a program running on an ESP32, ESP32-S3, ESP32-C3, or ESP32-C6 on a simulated Wi-Fi network, at the edge of Espressif's Wi-Fi
/// driver, whose radio is not simulated. The driver's own code runs as it would, up to the radio. From there, the
/// frames the program's network stack sends to the driver (<c>esp_wifi_internal_tx</c> or
/// <c>esp_wifi_internal_tx_by_ref</c>) go to a <see cref="NetworkHost"/> instead, and the host's frames go to the
/// program as the driver would hand them over: into memory from the program's <c>malloc</c>, to the receive function
/// the program registered for the interface (<c>esp_wifi_internal_reg_rxcb</c>), freed by <c>free</c> when the stack
/// is done with them (<c>esp_wifi_internal_free_rx_buffer</c>). Frames go in when a task next waits on a
/// network-stack mailbox (<c>sys_arch_mbox_fetch</c>), which the stack's own thread does at least every second.
/// <para>Each of the program's two interfaces can have a host. A <see cref="VirtualStation"/> joins the access point
/// the program runs, once the driver has started it. The program's station joins a <see cref="VirtualAccessPoint"/>:
/// <c>esp_wifi_connect</c>, <c>esp_wifi_disconnect</c>, and <c>esp_wifi_stop</c> post the events the driver would
/// (<c>WIFI_EVENT_STA_CONNECTED</c> and <c>WIFI_EVENT_STA_DISCONNECTED</c>) through <c>esp_event_post</c>;
/// <c>esp_wifi_sta_get_ap_info</c> describes the access point; and a scan (<c>esp_wifi_scan_start</c>) finds it on
/// its channel, reported through <c>esp_wifi_scan_get_ap_num</c> and <c>esp_wifi_scan_get_ap_records</c>.</para>
/// <para>Boards that share a <see cref="WirelessNetwork"/> also reach one another, through the router or on an access
/// point one of them runs, whose program gets the events for the boards and the computer that join and leave it, and finds them in
/// <c>esp_wifi_ap_get_sta_list</c>. What the radio takes
/// time for takes it here too, as three boards measured (tools/measurements/wifi_boards): joining
/// (<see cref="JoinSeconds"/>), not finding a name (<see cref="NotFoundSeconds"/>), being refused a password
/// (<see cref="RefusedSeconds"/>), scanning a channel (<see cref="ScanChannelSeconds"/>), and noticing that the access
/// point is gone (<see cref="LostSeconds"/>).</para>
/// This needs the program's symbol table (FluidNC's firmware.addrinfo, an ELF file, or the table kept for
/// CircuitPython) and the driver interface of ESP-IDF 4.4 to 6.
/// </summary>
public sealed partial class WifiBridge
{
    /// <summary>ESP-IDF's wifi_interface_t values.</summary>
    public const uint StationInterface = 0, AccessPointInterface = 1;

    // ESP-IDF's WIFI_EVENT identifiers, and the disconnect reasons the bridge gives.
    private const uint ScanDoneEvent = 1, StationConnectedEvent = 4, StationDisconnectedEvent = 5;
    private const uint AccessPointStationJoined = 14, AccessPointStationLeft = 15;

    // wifi_err_reason_t: ASSOC_LEAVE, 4WAY_HANDSHAKE_TIMEOUT (what a wrong WPA2 password ends in), STA_LEAVING (leaving
    // while not joined), BEACON_TIMEOUT, NO_AP_FOUND.
    private const byte LeavingReason = 8, WrongPasswordReason = 15, NotJoinedReason = 36, LostReason = 200,
        NoAccessPointReason = 201;

    /// <summary>What the driver takes, in seconds: medians of tools/measurements/wifi_boards.</summary>
    public const double JoinSeconds = 0.1, NotFoundSeconds = 2.41, RefusedSeconds = 3.05, ScanChannelSeconds = 0.2,
        LostSeconds = 8.45;
    private const uint NotConnectedError = 0x300F; // ESP_ERR_WIFI_NOT_CONNECT

    // The part of wifi_ap_record_t that ESP-IDF 4.4 to 6 share: up to the end of the country.
    private const int ApRecordShared = 80;

    private const int FramesPerVisit = 8;

    /// <summary>One of the program's interfaces and the host on the other end.</summary>
    private sealed class Link(NetworkHost host)
    {
        public readonly NetworkHost Host = host;
        public readonly ConcurrentQueue<byte[]> ToBoard = new();
        public uint Receive;
    }

    private readonly RadioChip chip;
    private readonly VirtualAccessPoint? accessPoint;
    private readonly Link? stationLink, accessPointLink;
    private readonly FirmwareHooks hooks;
    private readonly HashSet<uint> buffers = [];
    private readonly uint malloc, free, post;
    private uint wifiEventBase, wifiEventVariable;
    private bool associated;
    private readonly List<ScannedNetwork> scanResults = [];
    private readonly WirelessNetwork network;
    private readonly uint setMode;

    // What the driver has yet to tell the program, by the board's time.
    private readonly List<(double At, bool OfStation, Func<HookContext, IEnumerable<FirmwareRequest>> Tell)> pending = [];

    /// <summary>What the station is doing about joining: a disconnect answers differently while it looks for a name
    /// (STA_LEAVING, also after it found none), while it joins (ASSOC_LEAVE), and when it has given up (nothing).</summary>
    private enum Search { None, Looking, Joining }

    private Search search;

    private sealed record ScannedNetwork(string Ssid, byte[] Mac, byte Channel, byte Authentication);

    /// <summary>The symbols the bridge needs, of which the program's table lacks one or more; empty if it has them
    /// all.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>Whether the program's access point is up (the driver has started it and the program registered its
    /// receive function), so the <see cref="VirtualStation"/> can join it.</summary>
    public bool AccessPointUp => null != accessPointLink && 0 != accessPointLink.Receive;

    /// <summary>The name and password of the program's access point, once the program has set them.</summary>
    public string? AccessPointSsid { get; private set; }

    private string accessPointPassword = "";
    private byte accessPointChannel = 1;

    /// <summary>The station's MAC address, and the access point's, the next one.</summary>
    public byte[] StationMac { get; }

    public byte[] AccessPointMac { get; }

    /// <summary>The board whose access point this one's station has joined; null for the router or none.</summary>
    internal WifiBridge? JoinedBoard { get; private set; }

    internal bool OnRouter => associated && null == JoinedBoard;

    /// <summary>The name of the network the station has joined.</summary>
    internal string? JoinedSsid { get; private set; }

    /// <summary>Called with a sentence about what this board's Wi-Fi did.</summary>
    public event Action<string>? Log;

    internal void Tell(string text) => Log?.Invoke(text);

    /// <summary>Whether the program's station has joined the <see cref="VirtualAccessPoint"/>.</summary>
    public bool Associated => associated;

    /// <summary>The network name and password the program last asked to join, as a station.</summary>
    public string? RequestedSsid { get; private set; }

    public string? RequestedPassword { get; private set; }

    /// <summary>Frames sent each way, for tests and the status line.</summary>
    public int FramesFromBoard { get; private set; }

    public int FramesToBoard { get; private set; }

    /// <summary>Joins <paramref name="station"/> to the access point of a program running on a classic ESP32, and, if
    /// given, the program's station to <paramref name="accessPoint"/>.</summary>
    public WifiBridge(Classic.Esp32 chip, FirmwareSymbols symbols, VirtualStation station,
        VirtualAccessPoint? accessPoint = null) : this(RadioChip.Of(chip), symbols, accessPoint, station)
    {
    }

    /// <summary>Joins a program running on an ESP32-S3, as a station, to <paramref name="accessPoint"/>, and, if given,
    /// <paramref name="station"/> to the program's access point.</summary>
    public WifiBridge(Esp32S3 chip, FirmwareSymbols symbols, VirtualAccessPoint accessPoint,
        VirtualStation? station = null) : this(RadioChip.Of(chip), symbols, accessPoint, station)
    {
    }

    public WifiBridge(RadioChip chip, FirmwareSymbols symbols, VirtualAccessPoint? accessPoint, VirtualStation? station)
        : this(chip, symbols, new WirelessNetwork(accessPoint), station)
    {
    }

    /// <summary>Puts a program on <paramref name="network"/>, which other boards may share, and, if given,
    /// <paramref name="station"/> on the program's access point.</summary>
    public WifiBridge(RadioChip chip, FirmwareSymbols symbols, WirelessNetwork network, VirtualStation? station)
    {
        this.chip = chip;
        this.network = network;
        var accessPoint = network.Router;
        this.accessPoint = accessPoint;
        StationMac = chip.Mac();
        AccessPointMac = [.. StationMac];
        ++AccessPointMac[5];
        if (null != accessPoint) stationLink = new Link(accessPoint);
        if (null != station) accessPointLink = new Link(station);
        hooks = new FirmwareHooks(chip.Cores, chip.Read8);
        hooks.AddReturnCandidates(symbols, chip);
        var missing = new List<string>();
        uint Need(string name)
        {
            if (symbols.TryGet(name, out uint address)) return address;
            missing.Add(name);
            return 0;
        }
        uint Optional(string name) => symbols.TryGet(name, out uint address) ? address : 0;
        uint register = Need("esp_wifi_internal_reg_rxcb");
        uint transmit = Need("esp_wifi_internal_tx");
        // Builds with zero-copy transmission (as FluidNC's) send through this one instead.
        uint transmitByReference = Optional("esp_wifi_internal_tx_by_ref");
        uint release = Need("esp_wifi_internal_free_rx_buffer");
        uint fetch = Need("sys_arch_mbox_fetch");
        malloc = Need("malloc");
        free = Need("free");
        uint connect = 0, disconnect = 0, stop = 0, apInfo = 0, setConfig = 0;
        uint scanStart = 0, scanCount = 0, scanRecords = 0, scanStop = 0;
        if (null != accessPoint)
        {
            connect = Need("esp_wifi_connect");
            post = Need("esp_event_post");
            // A program's build leaves out what it does not call.
            disconnect = Optional("esp_wifi_disconnect");
            stop = Optional("esp_wifi_stop");
            apInfo = Optional("esp_wifi_sta_get_ap_info");
            setConfig = Optional("esp_wifi_set_config");
            scanStart = Optional("esp_wifi_scan_start");
            scanCount = Optional("esp_wifi_scan_get_ap_num");
            scanRecords = Optional("esp_wifi_scan_get_ap_records");
            scanStop = Optional("esp_wifi_scan_stop");
        }
        Missing = missing;
        if (0 < missing.Count) return;
        network.Add(this);
        if (null != accessPointLink) accessPointLink.Host.Transmit = frame =>
        {
            if (!network.FromAccessPoint(this, frame)) DeliverToAccessPoint(frame);
        };
        if (null != station) station.Log += Tell;
        uint stationList = Optional("esp_wifi_ap_get_sta_list");
        if (0 != stationList && null != station) hooks.Hook(stationList, ListStations);
        setMode = Optional("esp_wifi_set_mode");
        if (0 != setMode && null != accessPointLink) hooks.Hook(setMode, SetMode);
        HookEspNow(Optional);
        hooks.Hook(register, Register);
        hooks.Hook(transmit, Transmit);
        if (0 != transmitByReference) hooks.Hook(transmitByReference, Transmit);
        hooks.Hook(release, Release);
        hooks.Hook(fetch, Deliver);
        // ppTxqEmpty(void): before it stops, the driver waits until the radio has sent what is queued (an access point's
        // beacons among it). Nothing takes frames from the queue here: they count as sent.
        uint transmitQueueEmpty = Optional("ppTxqEmpty");
        if (0 != transmitQueueEmpty) hooks.Hook(transmitQueueEmpty, _ => [HookContext.Return(1)]);
        // ieee80211_hostap_send_beacon_process(...) queues an access point's beacon and marks it as on its way until the
        // radio reports it sent; an access point started again waits for that. No beacon is queued here.
        uint sendBeacon = Optional("ieee80211_hostap_send_beacon_process");
        if (0 != sendBeacon) hooks.Hook(sendBeacon, _ => [HookContext.Return(0)]);
        if (null != accessPoint)
        {
            // WIFI_EVENT, the event base, is a variable holding the address of the string "WIFI_EVENT". Without the
            // variable's symbol, the base is learned when the program registers a handler for it.
            // The variable is read when it is needed: before the program starts, its flash may not be mapped yet.
            if (symbols.TryGet("WIFI_EVENT", out uint wifiEvent)) wifiEventVariable = wifiEvent;
            foreach (var (name, argument) in new[]
            {
                ("esp_event_handler_register", 0), ("esp_event_handler_instance_register", 0),
                ("esp_event_handler_register_with", 1), ("esp_event_handler_instance_register_with", 1),
            })
            {
                uint function = Optional(name);
                if (0 != function) hooks.Hook(function, context => LearnEventBase(context, argument));
            }
            hooks.Hook(connect, Connect);
            if (0 != disconnect) hooks.Hook(disconnect, Disconnect);
            if (0 != stop) hooks.Hook(stop, Stop);
            if (0 != apInfo) hooks.Hook(apInfo, DescribeAccessPoint);
            if (0 != setConfig) hooks.Hook(setConfig, SetConfig);
            else
            {
                // The program's own name and password are unknown: it is taken to ask for the access point's.
                RequestedSsid = accessPoint.Ssid ?? VirtualAccessPoint.DefaultSsid;
                RequestedPassword = accessPoint.Password;
            }
            if (0 != scanStart && 0 != scanCount && 0 != scanRecords)
            {
                hooks.Hook(scanStart, StartScan);
                hooks.Hook(scanCount, CountScanned);
                hooks.Hook(scanRecords, ListScanned);
                if (0 != scanStop) hooks.Hook(scanStop, StopScan);
            }
        }
        chip.OnReboot(() =>
        {
            hooks.Clear();
            EndEspNow();
            LeaveNetwork();
            LoseStations();
            pending.Clear();
            search = Search.None;
            idfVersion = null;
            stackMailbox = 0;
            AccessPointSsid = null;
            scanResults.Clear();
            buffers.Clear();
            foreach (var link in new[] { stationLink, accessPointLink })
            {
                if (null == link) continue;
                link.Receive = 0;
                link.ToBoard.Clear();
            }
            network.Router?.Reset(StationMac);
            accessPointLink?.Host.Reset();
        });
    }

    private double Now => chip.Seconds();

    private Link? LinkOf(uint networkInterface) => networkInterface switch
    {
        StationInterface => stationLink,
        AccessPointInterface => accessPointLink,
        _ => null,
    };

    // esp_wifi_internal_reg_rxcb(wifi_interface_t ifx, wifi_rxcb_t fn): noted. For an access point, the driver's own
    // then runs; for a station, the driver's would refuse, as its radio has not associated, so it is skipped.
    private IEnumerable<FirmwareRequest> Register(HookContext context)
    {
        uint networkInterface = context.Arguments[0];
        if (LinkOf(networkInterface) is not { } link) yield break;
        link.Receive = context.Arguments[1];
        if (AccessPointInterface == networkInterface && AccessPointUp) network.AccessPointStarted(this);
        if (StationInterface == networkInterface) yield return HookContext.Return(0);
    }

    // esp_wifi_internal_tx(wifi_interface_t ifx, void *buffer, uint16_t len), and esp_wifi_internal_tx_by_ref (the same
    // and the network stack's buffer, which the driver would reference and free again, so it is left alone): the
    // frame goes to the interface's host.
    private IEnumerable<FirmwareRequest> Transmit(HookContext context)
    {
        uint networkInterface = context.Arguments[0];
        if (LinkOf(networkInterface) is { } link && (StationInterface != networkInterface || associated))
        {
            var frame = chip.Read(context.Arguments[1], (int)(context.Arguments[2] & 0xFFFF));
            ++FramesFromBoard;
            if (AccessPointInterface == networkInterface)
            {
                bool toBoard = network.FromAccessPoint(this, frame);
                if (!toBoard) link.Host.Receive(frame, Now);
            }
            else if (JoinedBoard is { } host) network.ToAccessPoint(host, this, frame, Now);
            else network.ToRouter(this, frame, Now);
        }
        yield return HookContext.Return(0);
    }

    // esp_wifi_internal_free_rx_buffer(void *buffer): a buffer the bridge allocated goes back to the heap.
    private IEnumerable<FirmwareRequest> Release(HookContext context)
    {
        uint buffer = context.Arguments[0];
        if (!buffers.Remove(buffer)) yield break;
        yield return HookContext.Call(free, buffer);
        yield return HookContext.Return(0);
    }

    // The network stack's own mailbox, which its thread waits on: the first one fetched, before any socket exists.
    private uint stackMailbox;

    // The stack's thread waits this long at most (a whole tick at 100 Hz) before it looks for frames again.
    private const uint LongestWaitMilliseconds = 10;

    // sys_arch_mbox_fetch(sys_mbox_t *mbox, void **msg, u32_t timeout): before the task waits, the hosts' frames go in.
    // The stack's thread waits until its next timer is due, and only then would it see a frame that comes meanwhile; a
    // radio's frames wake it, so here its wait is cut short, which it takes as a timer to look at.
    private IEnumerable<FirmwareRequest> Deliver(HookContext context)
    {
        if (0 == stackMailbox) stackMailbox = context.Arguments[0];
        Poll();
        foreach (var request in TellPending(context)) yield return request;
        int delivered = 0;
        foreach (var link in new[] { stationLink, accessPointLink })
        {
            if (null == link) continue;
            while (FramesPerVisit > delivered && 0 != link.Receive && link.ToBoard.TryPeek(out var frame))
            {
                yield return HookContext.Call(malloc, (uint)frame.Length);
                uint buffer = context.Result;
                if (0 == buffer) yield break; // the heap is full: try again later
                link.ToBoard.TryDequeue(out _);
                chip.Write(buffer, frame);
                buffers.Add(buffer);
                ++FramesToBoard;
                ++delivered;
                yield return HookContext.Call(link.Receive, buffer, (uint)frame.Length, buffer);
            }
        }
        // A timeout of 0 waits for ever, and its caller does not expect to be woken without a message.
        if (stackMailbox == context.Arguments[0] && StackWaitMilliseconds < context.Arguments[2])
            context.Arguments[2] = StackWaitMilliseconds;
    }

    // esp_event_handler_register(base, ...) and the others: the address of the string "WIFI_EVENT" is the base.
    private IEnumerable<FirmwareRequest> LearnEventBase(HookContext context, int argument)
    {
        if (0 == wifiEventBase)
        {
            uint candidate = context.Arguments[argument];
            if ("WIFI_EVENT\0"u8.SequenceEqual(chip.Read(candidate, 11))) wifiEventBase = candidate;
        }
        yield break;
    }

    // esp_wifi_set_config(wifi_interface_t ifx, wifi_config_t *conf): the station's network name (32 bytes) and
    // password (64 bytes) are noted; then the driver's own runs.
    private IEnumerable<FirmwareRequest> SetConfig(HookContext context)
    {
        if (StationInterface == context.Arguments[0])
        {
            RequestedSsid = CString(chip.Read(context.Arguments[1], 32));
            RequestedPassword = CString(chip.Read(context.Arguments[1] + 32, 64));
        }
        else if (AccessPointInterface == context.Arguments[0])
        {
            // wifi_ap_config_t: ssid[32], password[64], ssid_len (0: the name ends in a 0), channel (0: any).
            uint config = context.Arguments[1];
            byte length = chip.Read8(config + 96), channel = chip.Read8(config + 97);
            byte[] name = chip.Read(config, 32);
            AccessPointSsid = 0 < length && 32 >= length ? Encoding.UTF8.GetString(name, 0, length) : CString(name);
            accessPointPassword = CString(chip.Read(config + 32, 64));
            accessPointChannel = 0 == channel ? (byte)1 : channel;
            if (AccessPointUp) network.AccessPointStarted(this);
        }
        yield break;
    }

    private static string CString(byte[] bytes)
    {
        int end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, 0 > end ? bytes.Length : end);
    }

    private byte[] RequestedSsidBytes()
    {
        var ssid = Encoding.UTF8.GetBytes(RequestedSsid ?? "");
        if (32 < ssid.Length) Array.Resize(ref ssid, 32);
        return ssid;
    }

    // esp_wifi_connect(void): looks for the network, joins it if the password suits it, and posts the event.
    private IEnumerable<FirmwareRequest> Connect(HookContext context)
    {
        if (!associated)
        {
            pending.RemoveAll(entry => entry.OfStation);
            string ssid = RequestedSsid ?? "", password = RequestedPassword ?? "";
            var host = network.AccessPointNamed(ssid, this);
            byte reason = null != host
                ? 0 < host.accessPointPassword.Length && host.accessPointPassword != password ? WrongPasswordReason : (byte)0
                : accessPoint!.Refuses(ssid, password) switch
                {
                    VirtualAccessPoint.Refusal.UnknownNetwork => NoAccessPointReason,
                    VirtualAccessPoint.Refusal.WrongPassword => WrongPasswordReason,
                    _ => (byte)0,
                };
            search = NoAccessPointReason == reason ? Search.Looking : Search.Joining;
            if (0 == reason) TellLater(JoinSeconds, true, next => Join(next, host));
            else
                TellLater(NoAccessPointReason == reason ? NotFoundSeconds : RefusedSeconds, true, next =>
                {
                    Say($"The access point refused the board's request to join \"{ssid}\": " +
                        (NoAccessPointReason == reason ? "there is no network of that name." : "the password is wrong."));
                    if (WrongPasswordReason == reason) search = Search.None;
                    return PostDisconnected(next, reason);
                });
        }
        yield return HookContext.Return(0);
    }

    private void Say(string text)
    {
        accessPoint?.Report(text);
        Tell(text);
    }

    private IEnumerable<FirmwareRequest> Join(HookContext context, WifiBridge? host)
    {
        // The board's access point may have stopped meanwhile.
        if (associated || (null != host && !host.AccessPointUp)) return associated ? [] : PostDisconnected(context, NoAccessPointReason);
        // wifi_event_sta_connected_t: ssid[32], ssid_len, bssid[6], channel, authmode (int, at 40), aid (at 44, since
        // ESP-IDF 5).
        var ssid = RequestedSsidBytes();
        var data = new byte[48];
        ssid.CopyTo(data, 0);
        data[32] = (byte)ssid.Length;
        (host?.AccessPointMac ?? accessPoint!.Mac).CopyTo(data, 33);
        data[39] = host?.accessPointChannel ?? VirtualAccessPoint.Channel;
        data[40] = JoinedAuthentication(host);
        associated = true;
        search = Search.None;
        JoinedBoard = host;
        JoinedSsid = RequestedSsid;
        data[44] = null == host ? (byte)1 : host.Admit(this);
        Say($"The board joined the network \"{RequestedSsid}\"{(null == host ? "" : " of another board")}.");
        return Post(context, StationConnectedEvent, data);
    }

    // wifi_auth_mode_t: open without a password, WPA2-PSK with one.
    private byte JoinedAuthentication(WifiBridge? host) =>
        null == host ? accessPoint!.AuthenticationMode(RequestedPassword ?? "") : host.OwnAuthentication;

    private byte OwnAuthentication => 0 == accessPointPassword.Length ? (byte)0 : (byte)3;

    // The boards on this one's access point, by association number (from 1); null is the VirtualStation.
    private readonly SortedDictionary<byte, WifiBridge?> stations = [];

    private const int StationRecordSize = 12;

    // wifi_event_ap_staconnected_t: mac[6], aid, is_mesh_child.
    private byte Admit(WifiBridge? station)
    {
        byte number = 1;
        while (stations.ContainsKey(number)) ++number;
        stations[number] = station;
        // Without a network for the program's station, the bridge does not know how to post events.
        if (0 != post) TellLater(0, false, next => Post(next, AccessPointStationJoined, [.. MacOf(station), number, 0]));
        return number;
    }

    private byte[] MacOf(WifiBridge? station) => station?.StationMac ?? accessPointLink!.Host.Mac;

    // esp_wifi_ap_get_sta_list(wifi_sta_list_t *list): for each of ESP_WIFI_MAX_CONN_NUM stations (15; 10 on an ESP32-C3 before ESP-IDF 5) mac[6], rssi, and at 8 the
    // phy_11b, 11g, and 11n bits; then their number. While the access point is down, the driver's own runs, and refuses.
    private IEnumerable<FirmwareRequest> ListStations(HookContext context)
    {
        if (!AccessPointUp || 0 == context.Arguments[0]) yield break;
        int room = chip.Cores[0] is RiscVHookedCore && IdfVersion.TrimStart('v').StartsWith('4') ? 10 : 15;
        var list = new byte[room * StationRecordSize + 4];
        int count = 0;
        foreach (var station in stations.Values.Take(room))
        {
            int at = StationRecordSize * count++;
            MacOf(station).CopyTo(list, at);
            list[at + 6] = unchecked((byte)VirtualAccessPoint.Rssi);
            list[at + 8] = 0x07;
        }
        list[^4] = (byte)count;
        chip.Write(context.Arguments[0], list);
        yield return HookContext.Return(0);
    }

    // wifi_event_ap_stadisconnected_t: as when joined, and since ESP-IDF 5 the reason (16 bits, at 8).
    private void Dismiss(WifiBridge station)
    {
        foreach (var (number, joined) in stations)
        {
            if (station != joined) continue;
            stations.Remove(number);
            TellLater(0, false, next => Post(next, AccessPointStationLeft, [.. station.StationMac, number, 0, LeavingReason, 0, 0, 0]));
            return;
        }
    }

    private void LeaveNetwork()
    {
        JoinedBoard?.Dismiss(this);
        JoinedBoard = null;
        JoinedSsid = null;
        associated = false;
    }

    /// <summary>The access point is gone: nothing more passes, and the station notices after
    /// <paramref name="seconds"/>.</summary>
    internal void LoseAccessPoint(double seconds)
    {
        LeaveNetwork();
        if (null != stationLink) stationLink.ToBoard.Clear();
        TellLater(seconds, true, next =>
        {
            stationLink!.Receive = 0;
            return PostDisconnected(next, LostReason);
        });
    }

    /// <summary>This board's access point stops.</summary>
    private void LoseStations()
    {
        foreach (var station in stations.Values.ToArray()) station?.LoseAccessPoint(LostSeconds);
        stations.Clear();
        if (null == accessPointLink) return;
        accessPointLink.Receive = 0;
        accessPointLink.Host.Reset();
    }

    // esp_wifi_set_mode(wifi_mode_t mode): bit 1 is the access point. Without it, the access point stops; then the
    // driver's own runs.
    private IEnumerable<FirmwareRequest> SetMode(HookContext context)
    {
        if (0 == (context.Arguments[0] & 2) && AccessPointUp) LoseStations();
        yield break;
    }

    private void TellLater(double seconds, bool ofStation, Func<HookContext, IEnumerable<FirmwareRequest>> tell) =>
        pending.Add((Now + seconds, ofStation, tell));

    private IEnumerable<FirmwareRequest> TellPending(HookContext context)
    {
        while (0 < pending.Count)
        {
            var next = pending.MinBy(entry => entry.At);
            if (next.At > Now) yield break;
            var tell = next.Tell;
            pending.Remove(next);
            foreach (var request in tell(context)) yield return request;
        }
    }

    internal void DeliverToStation(byte[] frame)
    {
        // Frames wait for the interface to be up; before that, they are lost, as on the air.
        if (stationLink is { Receive: not 0 } link && associated) link.ToBoard.Enqueue(frame);
    }

    internal void DeliverToAccessPoint(byte[] frame)
    {
        if (accessPointLink is { Receive: not 0 } link) link.ToBoard.Enqueue(frame);
    }

    internal bool IsStationHost(ReadOnlySpan<byte> mac) => accessPointLink is { } link && mac.SequenceEqual(link.Host.Mac);

    internal void DeliverToStationHost(ReadOnlySpan<byte> frame, double now) => accessPointLink?.Host.Receive(frame, now);

    // esp_wifi_disconnect(void): leaves the access point, and posts the event.
    private IEnumerable<FirmwareRequest> Disconnect(HookContext context)
    {
        pending.RemoveAll(entry => entry.OfStation);
        if (!associated && Search.None != search)
            foreach (var request in PostDisconnected(context, Search.Looking == search ? NotJoinedReason : LeavingReason))
                yield return request;
        search = Search.None;
        foreach (var request in Leave(context)) yield return request;
        yield return HookContext.Return(0);
    }

    // esp_wifi_stop(void): leaves the access point and stops its own first, as the driver does; then the driver's own
    // runs.
    private IEnumerable<FirmwareRequest> Stop(HookContext context)
    {
        LoseStations();
        pending.RemoveAll(entry => entry.OfStation);
        search = Search.None;
        return Leave(context);
    }

    private IEnumerable<FirmwareRequest> Leave(HookContext context)
    {
        if (!associated) yield break;
        LeaveNetwork();
        stationLink!.Receive = 0;
        foreach (var request in PostDisconnected(context, LeavingReason)) yield return request;
    }

    // wifi_event_sta_disconnected_t: ssid[32], ssid_len, bssid[6], reason (at 39), rssi (at 40, since ESP-IDF 5).
    private IEnumerable<FirmwareRequest> PostDisconnected(HookContext context, byte reason)
    {
        var ssid = RequestedSsidBytes();
        var data = new byte[44];
        ssid.CopyTo(data, 0);
        data[32] = (byte)ssid.Length;
        accessPoint!.Mac.CopyTo(data, 33);
        data[39] = reason;
        data[40] = unchecked((byte)VirtualAccessPoint.Rssi);
        return Post(context, StationDisconnectedEvent, data);
    }

    // esp_event_post(WIFI_EVENT, id, data, size, ticks): the event loop copies the data, so it is freed after.
    private IEnumerable<FirmwareRequest> Post(HookContext context, uint id, byte[] data)
    {
        if (0 == wifiEventBase && 0 != wifiEventVariable) wifiEventBase = chip.Read32(wifiEventVariable);
        if (0 == wifiEventBase)
        {
            accessPoint!.Report("The Wi-Fi bridge cannot post Wi-Fi events: the program has not registered for them.");
            yield break;
        }
        yield return HookContext.Call(malloc, (uint)data.Length);
        uint buffer = context.Result;
        if (0 == buffer) yield break;
        chip.Write(buffer, data);
        yield return HookContext.Call(post, wifiEventBase, id, buffer, (uint)data.Length, 100);
        yield return HookContext.Call(free, buffer);
    }

    /// <summary>The network name a scan finds: the access point's own, or else the one the program last asked for, or
    /// else <see cref="VirtualAccessPoint.DefaultSsid"/>.</summary>
    private string ScannedSsid => accessPoint!.Ssid ?? RequestedSsid ?? VirtualAccessPoint.DefaultSsid;

    // esp_wifi_scan_start(const wifi_scan_config_t *config, bool block): config holds the network name to look for (a
    // pointer, at 0; 0 for any) and the channel (at 8; 0 for all). The router and the other boards' access points that
    // match are found, and WIFI_EVENT_SCAN_DONE follows (wifi_event_sta_scan_done_t: status, number, scan_id) when the
    // channels have been listened to. A program that has the call wait gets the results at once.
    private IEnumerable<FirmwareRequest> StartScan(HookContext context)
    {
        uint config = context.Arguments[0];
        string? wanted = null;
        byte channel = 0;
        if (0 != config)
        {
            uint name = chip.Read32(config);
            if (0 != name) wanted = CString(chip.Read(name, 33));
            channel = chip.Read8(config + 8);
        }
        scanResults.Clear();
        scanResults.Add(new(ScannedSsid, accessPoint!.Mac, VirtualAccessPoint.Channel, accessPoint.AuthenticationMode(RequestedPassword ?? "")));
        foreach (var host in network.OtherAccessPoints(this))
        {
            // The router takes any name: it is not listed again under a name that is a board's.
            if (null == accessPoint.Ssid && scanResults[0].Ssid == host.AccessPointSsid) scanResults[0] = scanResults[0] with { Ssid = VirtualAccessPoint.DefaultSsid };
            scanResults.Add(new(host.AccessPointSsid!, host.AccessPointMac, host.accessPointChannel, host.OwnAuthentication));
        }
        scanResults.RemoveAll(found => (null != wanted && 0 < wanted.Length && wanted != found.Ssid) || (0 != channel && channel != found.Channel));
        if (1 < scanResults.Count && 0 == RecordSize) scanResults.RemoveRange(1, scanResults.Count - 1);
        var data = new byte[8];
        data[4] = (byte)scanResults.Count;
        double seconds = 0 != context.Arguments[1] ? 0 : ScanChannelSeconds * (0 == channel ? 14 : 1);
        TellLater(seconds, false, next => Post(next, ScanDoneEvent, data));
        yield return HookContext.Return(0);
    }

    // esp_wifi_scan_stop(void)
    private IEnumerable<FirmwareRequest> StopScan(HookContext context)
    {
        yield return HookContext.Return(0);
    }

    // esp_wifi_scan_get_ap_num(uint16_t *number)
    private IEnumerable<FirmwareRequest> CountScanned(HookContext context)
    {
        chip.Write(context.Arguments[0], [(byte)scanResults.Count, 0]);
        yield return HookContext.Return(0);
    }

    // esp_wifi_scan_get_ap_records(uint16_t *number, wifi_ap_record_t *records): the records found, at most *number;
    // the driver's list is then empty.
    private IEnumerable<FirmwareRequest> ListScanned(HookContext context)
    {
        uint number = context.Arguments[0];
        int wanted = chip.Read8(number) | chip.Read8(number + 1) << 8;
        int given = Math.Min(wanted, scanResults.Count);
        for (int i = 0; given > i; ++i) WriteRecord(context.Arguments[1] + (uint)(i * RecordSize), scanResults[i]);
        chip.Write(number, [(byte)given, 0]);
        scanResults.Clear();
        yield return HookContext.Return(0);
    }

    // esp_app_desc_t: its magic number, and the ESP-IDF version the program was built with (idf_ver, 32 bytes at 112).
    // It starts the application's read-only data, 0x20 bytes into one of the 64 KB pages mapped from flash.
    private const uint DescriptionOffset = 0x20, FlashPage = 0x1_0000, ApplicationMagic = 0xABCD_5432;
    private const int ReadOnlyPages = 256;

    private string? idfVersion;

    /// <summary>The ESP-IDF version the program was built with ("v5.5.1"); empty if it does not say.</summary>
    private string IdfVersion
    {
        get
        {
            for (uint page = 0; null == idfVersion && ReadOnlyPages > page; ++page)
            {
                uint at = chip.FlashData + DescriptionOffset + page * FlashPage;
                try
                {
                    if (ApplicationMagic == chip.Read32(at)) idfVersion = CString(chip.Read(at + 112, 32));
                }
                catch (Exception fault) when (fault is XtensaBusException or RiscVBusException)
                {
                    // Not mapped.
                }
            }
            return idfVersion ??= "";
        }
    }

    /// <summary>The size of the program's wifi_ap_record_t: 80 bytes in ESP-IDF 4.4 and 92 from 5.3 to 5.5, when it had
    /// gained the HE information and the bandwidth; 0 for a version whose size is not known here, which is given one
    /// record at most.</summary>
    private int RecordSize
    {
        get
        {
            string version = IdfVersion.TrimStart('v');
            return version.StartsWith("4.4", StringComparison.Ordinal) ? ApRecordShared
                : version.StartsWith("5.3", StringComparison.Ordinal) || version.StartsWith("5.4", StringComparison.Ordinal)
                    || version.StartsWith("5.5", StringComparison.Ordinal) ? 92 : 0;
        }
    }

    // esp_wifi_sta_get_ap_info(wifi_ap_record_t *ap_info): the access point, as a scan would report it.
    private IEnumerable<FirmwareRequest> DescribeAccessPoint(HookContext context)
    {
        if (!associated)
        {
            yield return HookContext.Return(NotConnectedError);
            yield break;
        }
        WriteRecord(context.Arguments[0], new(RequestedSsid ?? "", JoinedBoard?.AccessPointMac ?? accessPoint!.Mac,
            JoinedBoard?.accessPointChannel ?? VirtualAccessPoint.Channel, JoinedAuthentication(JoinedBoard)));
        yield return HookContext.Return(0);
    }

    /// <summary>Writes the access point's wifi_ap_record_t as far as ESP-IDF 4.4 to 6 agree on it (80 bytes): bssid[6],
    /// ssid[33] (at 6), primary (39), second (40), rssi (44), authmode (48), pairwise_cipher (52), group_cipher (56),
    /// ant (60), the phy_11b, 11g, 11n bits (64), country (68: cc[3], schan, nchan, max_tx_power, policy). ESP-IDF 5
    /// and 6 records go on (bandwidth and more); those bytes are left as the program had them.</summary>
    private void WriteRecord(uint address, ScannedNetwork found)
    {
        var record = new byte[ApRecordShared];
        found.Mac.CopyTo(record, 0);
        var name = Encoding.UTF8.GetBytes(found.Ssid);
        Array.Copy(name, 0, record, 6, Math.Min(32, name.Length));
        record[39] = found.Channel;
        record[44] = unchecked((byte)VirtualAccessPoint.Rssi);
        record[48] = found.Authentication;
        bool secured = 0 != record[48];
        record[52] = secured ? (byte)4 : (byte)0; // CCMP, or none
        record[56] = secured ? (byte)4 : (byte)0;
        record[64] = 0x07;
        record[68] = (byte)'U';
        record[69] = (byte)'S';
        record[71] = 1;
        record[72] = 11;
        record[73] = 20;
        chip.Write(address, record);
    }

    /// <summary>Opens a TCP connection to a board's <paramref name="port"/>: from <paramref name="accessPoint"/> if
    /// the board has joined it, else from <paramref name="station"/> on the board's own access point.</summary>
    public static VirtualTcp ConnectToBoard(WifiBridge bridge, VirtualAccessPoint accessPoint, VirtualStation station,
        ushort port) =>
        bridge.OnRouter && null != accessPoint.AddressOf(bridge.StationMac)
            ? accessPoint.ConnectToBoard(bridge.StationMac, port) : station.Connect(port);

    /// <summary>Runs the hosts' timers; the board calls this between runs, as well as the bridge on its own.</summary>
    public void Poll()
    {
        stationLink?.Host.Poll(Now);
        if (accessPointLink?.Host is VirtualStation { Joins: true } && AccessPointUp && !stations.ContainsValue(null)) Admit(null);
        accessPointLink?.Host.Poll(Now);
    }
}
