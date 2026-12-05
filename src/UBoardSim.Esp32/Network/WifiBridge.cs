// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Text;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// Puts a program running on an ESP32 or ESP32-S3 on a simulated Wi-Fi network, at the edge of Espressif's Wi-Fi
/// driver, whose radio is not simulated. The driver's own code runs as it would, up to starting the radio. From there,
/// the frames the program's network stack sends to the driver (<c>esp_wifi_internal_tx</c> or
/// <c>esp_wifi_internal_tx_by_ref</c>) go to a <see cref="NetworkHost"/> instead, and the host's frames go to the
/// program as the driver would hand them over: into memory from the program's <c>malloc</c>, to the receive function
/// the program registered (<c>esp_wifi_internal_reg_rxcb</c>), freed by <c>free</c> when the stack is done with them
/// (<c>esp_wifi_internal_free_rx_buffer</c>). Frames go in when a task next waits on a network-stack mailbox
/// (<c>sys_arch_mbox_fetch</c>), which the stack's own thread does at least every second.
/// <para>Two arrangements are supported. With a <see cref="VirtualStation"/>, the program runs an access point and the
/// station joins it. With a <see cref="VirtualAccessPoint"/>, the program is a station and joins the access point:
/// <c>esp_wifi_connect</c>, <c>esp_wifi_disconnect</c>, and <c>esp_wifi_stop</c> post the events the driver would
/// (<c>WIFI_EVENT_STA_CONNECTED</c> and <c>WIFI_EVENT_STA_DISCONNECTED</c>) through <c>esp_event_post</c>, and
/// <c>esp_wifi_sta_get_ap_info</c> describes the access point.</para>
/// This needs the program's symbol table (FluidNC's firmware.addrinfo, an ELF file, or the table kept for
/// CircuitPython) and the driver interface of ESP-IDF 4.4 to 6.
/// </summary>
public sealed class WifiBridge
{
    /// <summary>ESP-IDF's wifi_interface_t values.</summary>
    public const uint StationInterface = 0, AccessPointInterface = 1;

    // ESP-IDF's WIFI_EVENT identifiers, and the disconnect reasons the bridge gives.
    private const uint StationConnectedEvent = 4, StationDisconnectedEvent = 5;
    private const byte LeavingReason = 8, NoAccessPointReason = 201, AuthenticationFailedReason = 202;
    private const uint NotConnectedError = 0x300F; // ESP_ERR_WIFI_NOT_CONNECT

    private const int FramesPerVisit = 8;

    private readonly WifiChip chip;
    private readonly NetworkHost host;
    private readonly VirtualAccessPoint? accessPoint;
    private readonly uint networkInterface;
    private readonly FirmwareHooks hooks;
    private readonly ConcurrentQueue<byte[]> toBoard = new();
    private readonly HashSet<uint> buffers = [];
    private readonly uint malloc, free, post, wifiEventBase;
    private uint receive;
    private bool associated;

    /// <summary>The symbols the bridge needs, of which the program's table lacks one or more; empty if it has them
    /// all.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>Whether the program has registered the receive function of its interface on the network (its access
    /// point's, or its station's once connected), so frames can go in.</summary>
    public bool InterfaceUp => 0 != receive;

    /// <summary>The network name and password the program last asked to join, as a station.</summary>
    public string? RequestedSsid { get; private set; }

    public string? RequestedPassword { get; private set; }

    /// <summary>Whether the program is joined to the <see cref="VirtualAccessPoint"/>.</summary>
    public bool Associated => associated;

    /// <summary>Frames sent each way, for tests and the status line.</summary>
    public int FramesFromBoard { get; private set; }

    public int FramesToBoard { get; private set; }

    /// <summary>Joins <paramref name="station"/> to the access point of a program running on a classic ESP32.</summary>
    public WifiBridge(Classic.Esp32 chip, FirmwareSymbols symbols, VirtualStation station)
        : this(WifiChip.Of(chip), symbols, station, AccessPointInterface)
    {
    }

    /// <summary>Joins a program running on an ESP32-S3, as a station, to <paramref name="accessPoint"/>.</summary>
    public WifiBridge(Esp32S3 chip, FirmwareSymbols symbols, VirtualAccessPoint accessPoint)
        : this(WifiChip.Of(chip), symbols, accessPoint, StationInterface)
    {
    }

    public WifiBridge(WifiChip chip, FirmwareSymbols symbols, NetworkHost host, uint networkInterface)
    {
        this.chip = chip;
        this.host = host;
        this.networkInterface = networkInterface;
        accessPoint = host as VirtualAccessPoint;
        hooks = new FirmwareHooks(chip.Cores, chip.Read8);
        foreach (var (address, size) in symbols.Sized)
            if (8 <= size && 24 >= size && chip.InstructionRamLow <= address && chip.InstructionRamHigh > address)
                hooks.AddReturnCandidate(address, size);
        var missing = new List<string>();
        uint Need(string name)
        {
            if (symbols.TryGet(name, out uint address)) return address;
            missing.Add(name);
            return 0;
        }
        uint register = Need("esp_wifi_internal_reg_rxcb");
        uint transmit = Need("esp_wifi_internal_tx");
        // Builds with zero-copy transmission (as FluidNC's) send through this one instead.
        symbols.TryGet("esp_wifi_internal_tx_by_ref", out uint transmitByReference);
        uint release = Need("esp_wifi_internal_free_rx_buffer");
        uint fetch = Need("sys_arch_mbox_fetch");
        malloc = Need("malloc");
        free = Need("free");
        uint connect = 0, disconnect = 0, stop = 0, apInfo = 0, setConfig = 0, wifiEvent = 0;
        if (null != accessPoint)
        {
            connect = Need("esp_wifi_connect");
            disconnect = Need("esp_wifi_disconnect");
            stop = Need("esp_wifi_stop");
            apInfo = Need("esp_wifi_sta_get_ap_info");
            setConfig = Need("esp_wifi_set_config");
            post = Need("esp_event_post");
            wifiEvent = Need("WIFI_EVENT");
        }
        Missing = missing;
        if (0 < missing.Count) return;
        host.Transmit = toBoard.Enqueue;
        hooks.Hook(register, Register);
        hooks.Hook(transmit, Transmit);
        if (0 != transmitByReference) hooks.Hook(transmitByReference, Transmit);
        hooks.Hook(release, Release);
        hooks.Hook(fetch, Deliver);
        if (null != accessPoint)
        {
            // WIFI_EVENT is a variable holding the address of the string "WIFI_EVENT", the event base.
            wifiEventBase = wifiEvent;
            hooks.Hook(connect, Connect);
            hooks.Hook(disconnect, Disconnect);
            hooks.Hook(stop, Stop);
            hooks.Hook(apInfo, DescribeAccessPoint);
            hooks.Hook(setConfig, SetConfig);
        }
        chip.OnReboot(() =>
        {
            hooks.Clear();
            receive = 0;
            associated = false;
            buffers.Clear();
            toBoard.Clear();
            host.Reset();
        });
    }

    private double Now => chip.Seconds();

    // esp_wifi_internal_reg_rxcb(wifi_interface_t ifx, wifi_rxcb_t fn): noted. For an access point, the driver's own
    // then runs; for a station, the driver's would refuse, as its radio has not associated, so it is skipped.
    private IEnumerable<FirmwareRequest> Register(HookContext context)
    {
        if (networkInterface != context.Arguments[0]) yield break;
        receive = context.Arguments[1];
        if (StationInterface == networkInterface) yield return HookContext.Return(0);
    }

    // esp_wifi_internal_tx(wifi_interface_t ifx, void *buffer, uint16_t len), and esp_wifi_internal_tx_by_ref (the same
    // and the network stack's buffer, which the driver would reference and free again, so it is left alone): the
    // frame goes to the host.
    private IEnumerable<FirmwareRequest> Transmit(HookContext context)
    {
        if (networkInterface == context.Arguments[0] && (null == accessPoint || associated))
        {
            var frame = chip.Read(context.Arguments[1], (int)(context.Arguments[2] & 0xFFFF));
            ++FramesFromBoard;
            host.Receive(frame, Now);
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

    // sys_arch_mbox_fetch(...): before the task waits, the host's frames go in.
    private IEnumerable<FirmwareRequest> Deliver(HookContext context)
    {
        host.Poll(Now);
        if (0 == receive) yield break;
        for (int i = 0; FramesPerVisit > i && toBoard.TryPeek(out var frame); ++i)
        {
            yield return HookContext.Call(malloc, (uint)frame.Length);
            uint buffer = context.Result;
            if (0 == buffer) yield break; // the heap is full: try again later
            toBoard.TryDequeue(out _);
            chip.Write(buffer, frame);
            buffers.Add(buffer);
            ++FramesToBoard;
            yield return HookContext.Call(receive, buffer, (uint)frame.Length, buffer);
        }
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
        var ssid = Encoding.UTF8.GetBytes(RequestedSsid ?? "");
        if (32 < ssid.Length) Array.Resize(ref ssid, 32);
        if (0 != reason)
        {
            foreach (var request in PostDisconnected(context, ssid, reason)) yield return request;
            yield return HookContext.Return(0);
            yield break;
        }
        // wifi_event_sta_connected_t: ssid[32], ssid_len, bssid[6], channel, authmode (int, at 40), aid (at 44).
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
        receive = 0;
        var ssid = Encoding.UTF8.GetBytes(RequestedSsid ?? "");
        if (32 < ssid.Length) Array.Resize(ref ssid, 32);
        foreach (var request in PostDisconnected(context, ssid, LeavingReason)) yield return request;
    }

    // wifi_event_sta_disconnected_t: ssid[32], ssid_len, bssid[6], reason (at 39), rssi (at 40).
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
        yield return HookContext.Call(malloc, (uint)data.Length);
        uint buffer = context.Result;
        if (0 == buffer) yield break;
        chip.Write(buffer, data);
        yield return HookContext.Call(post, chip.Read32(wifiEventBase), id, buffer, (uint)data.Length, 100);
        yield return HookContext.Call(free, buffer);
    }

    // esp_wifi_sta_get_ap_info(wifi_ap_record_t *ap_info): the access point, as a scan would report it.
    private IEnumerable<FirmwareRequest> DescribeAccessPoint(HookContext context)
    {
        if (!associated)
        {
            yield return HookContext.Return(NotConnectedError);
            yield break;
        }
        // wifi_ap_record_t (92 bytes): bssid[6], ssid[33] (at 6), primary (39), second (40), rssi (44), authmode (48),
        // pairwise_cipher (52), group_cipher (56), ant (60), the phy_11b, 11g, 11n bits (64), country (68: cc[3],
        // schan, nchan, max_tx_power), bandwidth (84).
        var record = new byte[92];
        var ap = accessPoint!;
        ap.Mac.CopyTo(record, 0);
        var ssid = Encoding.UTF8.GetBytes(RequestedSsid ?? "");
        Array.Copy(ssid, 0, record, 6, Math.Min(32, ssid.Length));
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
        record[84] = 1; // HT20
        chip.Write(context.Arguments[0], record);
        yield return HookContext.Return(0);
    }

    /// <summary>Runs the host's timers; the board calls this between runs, as well as the bridge on its own.</summary>
    public void Poll() => host.Poll(Now);
}
