// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Text;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// Puts a program running on an ESP32 or ESP32-S3 on a simulated Wi-Fi network, at the edge of Espressif's Wi-Fi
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
/// This needs the program's symbol table (FluidNC's firmware.addrinfo, an ELF file, or the table kept for
/// CircuitPython) and the driver interface of ESP-IDF 4.4 to 6.
/// </summary>
public sealed class WifiBridge
{
    /// <summary>ESP-IDF's wifi_interface_t values.</summary>
    public const uint StationInterface = 0, AccessPointInterface = 1;

    // ESP-IDF's WIFI_EVENT identifiers, and the disconnect reasons the bridge gives.
    private const uint ScanDoneEvent = 1, StationConnectedEvent = 4, StationDisconnectedEvent = 5;
    private const byte LeavingReason = 8, NoAccessPointReason = 201, AuthenticationFailedReason = 202;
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

    private readonly WifiChip chip;
    private readonly VirtualAccessPoint? accessPoint;
    private readonly Link? stationLink, accessPointLink;
    private readonly FirmwareHooks hooks;
    private readonly HashSet<uint> buffers = [];
    private readonly uint malloc, free, post;
    private uint wifiEventBase, wifiEventVariable;
    private bool associated;
    private int scanResults;

    /// <summary>The symbols the bridge needs, of which the program's table lacks one or more; empty if it has them
    /// all.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>Whether the program's access point is up (the driver has started it and the program registered its
    /// receive function), so the <see cref="VirtualStation"/> can join it.</summary>
    public bool AccessPointUp => null != accessPointLink && 0 != accessPointLink.Receive;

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
        VirtualAccessPoint? accessPoint = null) : this(WifiChip.Of(chip), symbols, accessPoint, station)
    {
    }

    /// <summary>Joins a program running on an ESP32-S3, as a station, to <paramref name="accessPoint"/>, and, if given,
    /// <paramref name="station"/> to the program's access point.</summary>
    public WifiBridge(Esp32S3 chip, FirmwareSymbols symbols, VirtualAccessPoint accessPoint,
        VirtualStation? station = null) : this(WifiChip.Of(chip), symbols, accessPoint, station)
    {
    }

    public WifiBridge(WifiChip chip, FirmwareSymbols symbols, VirtualAccessPoint? accessPoint, VirtualStation? station)
    {
        this.chip = chip;
        this.accessPoint = accessPoint;
        if (null != accessPoint) stationLink = new Link(accessPoint);
        if (null != station) accessPointLink = new Link(station);
        hooks = new FirmwareHooks(chip.Cores, chip.Read8);
        // A small function's closing RETW.N returns for a hook: one in internal RAM if there is one (it can run while
        // the flash cache is off), else one in flash.
        foreach (bool internalRam in new[] { true, false })
            foreach (var (address, size) in symbols.Sized)
                if (8 <= size && 24 >= size &&
                    internalRam == (chip.InstructionRamLow <= address && chip.InstructionRamHigh > address))
                    hooks.AddReturnCandidate(address, size);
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
        // A host's frames wait for the interface to be up; before that, they are lost, as on the air.
        foreach (var link in new[] { stationLink, accessPointLink })
            if (null != link) link.Host.Transmit = frame =>
            {
                if (0 != link.Receive) link.ToBoard.Enqueue(frame);
            };
        hooks.Hook(register, Register);
        hooks.Hook(transmit, Transmit);
        if (0 != transmitByReference) hooks.Hook(transmitByReference, Transmit);
        hooks.Hook(release, Release);
        hooks.Hook(fetch, Deliver);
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
            associated = false;
            scanResults = 0;
            buffers.Clear();
            foreach (var link in new[] { stationLink, accessPointLink })
            {
                if (null == link) continue;
                link.Receive = 0;
                link.ToBoard.Clear();
                link.Host.Reset();
            }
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
            link.Host.Receive(frame, Now);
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

    // sys_arch_mbox_fetch(...): before the task waits, the hosts' frames go in.
    private IEnumerable<FirmwareRequest> Deliver(HookContext context)
    {
        Poll();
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

    // esp_wifi_connect(void): joins the access point if the name and password suit it, and posts the event.
    private IEnumerable<FirmwareRequest> Connect(HookContext context)
    {
        var ap = accessPoint!;
        if (associated)
        {
            yield return HookContext.Return(0);
            yield break;
        }
        byte reason = ap.Refuses(RequestedSsid ?? "", RequestedPassword ?? "") switch
        {
            VirtualAccessPoint.Refusal.UnknownNetwork => NoAccessPointReason,
            VirtualAccessPoint.Refusal.WrongPassword => AuthenticationFailedReason,
            _ => 0,
        };
        var ssid = RequestedSsidBytes();
        if (0 != reason)
        {
            ap.Report($"The access point refused the board's request to join \"{RequestedSsid}\": " +
                (NoAccessPointReason == reason ? "it has another network name." : "the password is wrong."));
            foreach (var request in PostDisconnected(context, ssid, reason)) yield return request;
            yield return HookContext.Return(0);
            yield break;
        }
        // wifi_event_sta_connected_t: ssid[32], ssid_len, bssid[6], channel, authmode (int, at 40), aid (at 44, since
        // ESP-IDF 5).
        var data = new byte[48];
        ssid.CopyTo(data, 0);
        data[32] = (byte)ssid.Length;
        ap.Mac.CopyTo(data, 33);
        data[39] = VirtualAccessPoint.Channel;
        data[40] = ap.AuthenticationMode(RequestedPassword ?? "");
        data[44] = 1;
        associated = true;
        ap.Report($"The board joined the network \"{RequestedSsid}\".");
        foreach (var request in Post(context, StationConnectedEvent, data)) yield return request;
        yield return HookContext.Return(0);
    }

    // esp_wifi_disconnect(void): leaves the access point, and posts the event.
    private IEnumerable<FirmwareRequest> Disconnect(HookContext context)
    {
        foreach (var request in Leave(context)) yield return request;
        yield return HookContext.Return(0);
    }

    // esp_wifi_stop(void): leaves the access point first, as the driver does; then the driver's own runs.
    private IEnumerable<FirmwareRequest> Stop(HookContext context) => Leave(context);

    private IEnumerable<FirmwareRequest> Leave(HookContext context)
    {
        if (!associated) yield break;
        associated = false;
        stationLink!.Receive = 0;
        foreach (var request in PostDisconnected(context, RequestedSsidBytes(), LeavingReason)) yield return request;
    }

    // wifi_event_sta_disconnected_t: ssid[32], ssid_len, bssid[6], reason (at 39), rssi (at 40, since ESP-IDF 5).
    private IEnumerable<FirmwareRequest> PostDisconnected(HookContext context, byte[] ssid, byte reason)
    {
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
    // pointer, at 0; 0 for any) and the channel (at 8; 0 for all). The access point is found if it matches; the scan
    // is over at once, and posts WIFI_EVENT_SCAN_DONE (wifi_event_sta_scan_done_t: status, number, scan_id).
    private IEnumerable<FirmwareRequest> StartScan(HookContext context)
    {
        uint config = context.Arguments[0];
        bool found = true;
        if (0 != config)
        {
            uint name = chip.Read32(config);
            byte channel = chip.Read8(config + 8);
            if (0 != channel && VirtualAccessPoint.Channel != channel) found = false;
            if (0 != name && CString(chip.Read(name, 33)) != ScannedSsid) found = false;
        }
        scanResults = found ? 1 : 0;
        var data = new byte[8];
        data[4] = (byte)scanResults;
        foreach (var request in Post(context, ScanDoneEvent, data)) yield return request;
        yield return HookContext.Return(0);
    }

    // esp_wifi_scan_stop(void): the scan is over already.
    private IEnumerable<FirmwareRequest> StopScan(HookContext context)
    {
        yield return HookContext.Return(0);
    }

    // esp_wifi_scan_get_ap_num(uint16_t *number)
    private IEnumerable<FirmwareRequest> CountScanned(HookContext context)
    {
        chip.Write(context.Arguments[0], [(byte)scanResults, 0]);
        yield return HookContext.Return(0);
    }

    // esp_wifi_scan_get_ap_records(uint16_t *number, wifi_ap_record_t *records): the records found, at most *number;
    // the driver's list is then empty. With one record at most, its length in each ESP-IDF version does not matter.
    private IEnumerable<FirmwareRequest> ListScanned(HookContext context)
    {
        uint number = context.Arguments[0];
        int wanted = chip.Read8(number) | chip.Read8(number + 1) << 8;
        int given = Math.Min(wanted, scanResults);
        if (0 < given) WriteRecord(context.Arguments[1], ScannedSsid);
        chip.Write(number, [(byte)given, 0]);
        scanResults = 0;
        yield return HookContext.Return(0);
    }

    // esp_wifi_sta_get_ap_info(wifi_ap_record_t *ap_info): the access point, as a scan would report it.
    private IEnumerable<FirmwareRequest> DescribeAccessPoint(HookContext context)
    {
        if (!associated)
        {
            yield return HookContext.Return(NotConnectedError);
            yield break;
        }
        WriteRecord(context.Arguments[0], RequestedSsid ?? "");
        yield return HookContext.Return(0);
    }

    /// <summary>Writes the access point's wifi_ap_record_t as far as ESP-IDF 4.4 to 6 agree on it (80 bytes): bssid[6],
    /// ssid[33] (at 6), primary (39), second (40), rssi (44), authmode (48), pairwise_cipher (52), group_cipher (56),
    /// ant (60), the phy_11b, 11g, 11n bits (64), country (68: cc[3], schan, nchan, max_tx_power, policy). ESP-IDF 5
    /// and 6 records go on (bandwidth and more); those bytes are left as the program had them.</summary>
    private void WriteRecord(uint address, string ssid)
    {
        var record = new byte[ApRecordShared];
        var ap = accessPoint!;
        ap.Mac.CopyTo(record, 0);
        var name = Encoding.UTF8.GetBytes(ssid);
        Array.Copy(name, 0, record, 6, Math.Min(32, name.Length));
        record[39] = VirtualAccessPoint.Channel;
        record[44] = unchecked((byte)VirtualAccessPoint.Rssi);
        record[48] = ap.AuthenticationMode(RequestedPassword ?? "");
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
        bridge.Associated && null != accessPoint.BoardAddress ? accessPoint.ConnectToBoard(port) : station.Connect(port);

    /// <summary>Runs the hosts' timers; the board calls this between runs, as well as the bridge on its own.</summary>
    public void Poll()
    {
        stationLink?.Host.Poll(Now);
        accessPointLink?.Host.Poll(Now);
    }
}
