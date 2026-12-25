// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Network;

/// <summary>
/// ESP-NOW: messages from board to board without a network. The library's own code keeps the peers and refuses what it would
/// (<c>esp_now_add_peer</c> and the others run as they are); the bridge notes the peers and takes the place of <c>esp_now_send</c> once the
/// library would accept the message. The answers, the times, what an encrypted peer takes, and how many messages wait are those of an ESP32-C3 and
/// an ESP32-C6 (tools/measurements/esp_now). The callbacks run in the network stack's thread, not in the driver's.
/// </summary>
public sealed partial class WifiBridge
{
    // esp_now.h's errors, whose base is ESP_ERR_WIFI_BASE + 100, and its status of a sent message.
    private const uint NoMemoryError = 0x3067, ChannelError = 0x306D, SendGood = 0, SendFailed = 1;

    /// <summary>How many messages wait for the radio at most, and how long the longest is.</summary>
    private const int EspNowQueue = 32, EspNowLongest = 1470, EspNowPeers = 20;

    /// <summary>What a message takes, in seconds: from the call to the radio's start, then on the air without its bytes, for a byte, for
    /// each further 250 bytes, and for the receiver's acknowledgment, which one to everyone has not; and the radio's tries at a board that does not
    /// answer.</summary>
    private const double EspNowCall = 400e-6, EspNowAir = 920e-6, EspNowByte = 8e-6, EspNowPart = 56e-6, EspNowAnswer = 300e-6, EspNowTries = 23.7e-3;

    /// <summary>The stack's thread looks once a millisecond: half of that, so that a callback comes as often early as late.</summary>
    private const double EspNowRounding = 500e-6;

    private sealed record EspNowPeer(byte[] Mac, byte Channel, uint Interface, string Key)
    {
        public bool Encrypts => 0 < Key.Length;
    }

    private readonly List<EspNowPeer> espNowPeers = [];
    private bool espNowOn;
    private uint espNowSent, espNowHeard; // the program's callbacks
    private string espNowPrimaryKey = "";
    private double espNowFreeAt;          // when the radio has sent what waits
    private int espNowWaiting;
    private byte setChannel = 1;
    private uint tickCount;

    private static bool IsForAll(byte[] mac) => 0 != (mac[0] & 1);

    /// <summary>The channel the board's radio is on.</summary>
    private byte HomeChannel => associated ? JoinedBoard?.accessPointChannel ?? VirtualAccessPoint.Channel : AccessPointUp ? accessPointChannel : setChannel;

    private void HookEspNow(Func<string, uint> address)
    {
        uint send = address("esp_now_send"), start = address("esp_now_init");
        tickCount = address("xTickCount");
        void Note(string name, Action<HookContext> action)
        {
            uint function = address(name);
            if (0 != function) hooks.Hook(function, context => Noted(context, action));
        }
        uint channel = address("esp_wifi_get_channel");
        if (0 != channel) hooks.Hook(channel, GetChannel);
        Note("esp_wifi_set_channel", context => setChannel = (byte)context.Arguments[0]);
        if (0 == send || 0 == start) return;
        hooks.Hook(send, SendEspNow);
        hooks.Hook(start, context => Noted(context, _ => espNowOn = true));
        // Wi-Fi started anew has no ESP-NOW.
        Note("esp_wifi_init", _ => EndEspNow());
        Note("esp_now_deinit", _ => EndEspNow());
        Note("esp_now_register_send_cb", context => espNowSent = context.Arguments[0]);
        Note("esp_now_unregister_send_cb", _ => espNowSent = 0);
        Note("esp_now_register_recv_cb", context => espNowHeard = context.Arguments[0]);
        Note("esp_now_unregister_recv_cb", _ => espNowHeard = 0);
        Note("esp_now_set_pmk", context => espNowPrimaryKey = Convert.ToHexString(chip.Read(context.Arguments[0], 16)));
        Note("esp_now_add_peer", context => NotePeer(context.Arguments[0], false));
        Note("esp_now_mod_peer", context => NotePeer(context.Arguments[0], true));
        Note("esp_now_del_peer", context =>
        {
            if (0 != context.Arguments[0]) espNowPeers.Remove(PeerAt(chip.Read(context.Arguments[0], 6))!);
        });
    }

    /// <summary>Notes what the program asks of a function, which then runs.</summary>
    private static IEnumerable<FirmwareRequest> Noted(HookContext context, Action<HookContext> action)
    {
        action(context);
        yield break;
    }

    private void EndEspNow()
    {
        espNowOn = false;
        espNowSent = espNowHeard = 0;
        espNowPrimaryKey = "";
        espNowPeers.Clear();
        espNowWaiting = 0;
        espNowFreeAt = 0;
        setChannel = 1;
        // Messages under way are lost with it.
        ++espNowRun;
    }

    private int espNowRun;

    private EspNowPeer? PeerAt(byte[] mac) => espNowPeers.Find(peer => mac.AsSpan().SequenceEqual(peer.Mac));

    // esp_now_peer_info_t: peer_addr[6], lmk[16], channel (at 22), ifidx (at 24), encrypt (at 28).
    private void NotePeer(uint info, bool changes)
    {
        if (0 == info || !espNowOn) return;
        byte[] peer = chip.Read(info, 29);
        int known = espNowPeers.FindIndex(other => peer.AsSpan(0, 6).SequenceEqual(other.Mac));
        if ((0 <= known) != changes || !changes && EspNowPeers <= espNowPeers.Count) return;
        var noted = new EspNowPeer(peer[..6], peer[22], peer[24], 0 != peer[28] ? Convert.ToHexString(peer, 6, 16) : "");
        if (changes) espNowPeers[known] = noted;
        else espNowPeers.Add(noted);
    }

    // esp_now_send(const uint8_t *peer_addr, const uint8_t *data, size_t len): to one peer, or, without an address, to each that is a board.
    private IEnumerable<FirmwareRequest> SendEspNow(HookContext context)
    {
        uint address = context.Arguments[0], length = context.Arguments[2];
        EspNowPeer[] to = 0 == address ? [.. espNowPeers.Where(peer => !IsForAll(peer.Mac))] : PeerAt(chip.Read(address, 6)) is { } one ? [one] : [];
        // The library's own code refuses these, and says why.
        if (!espNowOn || 0 == to.Length || 0 == context.Arguments[1] || 0 == length || EspNowLongest < length) yield break;
        if (Array.Exists(to, peer => 0 != peer.Channel && HomeChannel != peer.Channel))
        {
            if (associated || AccessPointUp) yield return HookContext.Return(ChannelError);
            yield break;
        }
        if (EspNowQueue < espNowWaiting + to.Length)
        {
            yield return HookContext.Return(NoMemoryError);
            yield break;
        }
        byte[] data = chip.Read(context.Arguments[1], (int)length);
        foreach (var peer in to) SendEspNow(peer, data);
        yield return HookContext.Return(0);
    }

    private void SendEspNow(EspNowPeer peer, byte[] data)
    {
        bool forAll = IsForAll(peer.Mac);
        byte[] from = AccessPointInterface == peer.Interface ? AccessPointMac : StationMac;
        var reached = network.Members.Where(member => this != member && member.espNowOn && HomeChannel == member.HomeChannel
            && (forAll || peer.Mac.AsSpan().SequenceEqual(member.StationMac) || member.AccessPointUp && peer.Mac.AsSpan().SequenceEqual(member.AccessPointMac))).ToArray();
        double air = EspNowAir + EspNowByte * data.Length + EspNowPart * ((data.Length - 1) / 250) - (forAll ? EspNowAnswer : 0);
        bool good = forAll || 0 < reached.Length;
        double start = Math.Max(Now + EspNowCall, espNowFreeAt);
        espNowFreeAt = start + (good ? air : EspNowTries);
        double until = espNowFreeAt - Now - EspNowRounding;
        foreach (var member in reached)
        {
            // A board that has the sender as an encrypted peer takes only what has its keys, and one that has not takes only what is plain.
            string expected = member.PeerAt(from) is { Encrypts: true } known ? member.espNowPrimaryKey + known.Key : "";
            if (expected != (peer.Encrypts ? espNowPrimaryKey + peer.Key : "")) continue;
            int run = member.espNowRun;
            byte channel = HomeChannel;
            member.TellLater(until, false, next => run == member.espNowRun ? member.HearEspNow(next, from, peer.Mac, channel, data) : []);
        }
        ++espNowWaiting;
        int sending = espNowRun;
        TellLater(until, false, next => sending == espNowRun ? TellSent(next, from, peer, data, good) : []);
    }

    /// <summary>Whether the program was built with ESP-IDF <paramref name="major"/>.<paramref name="minor"/> or a later one.</summary>
    private bool BuiltWith(int major, int minor)
    {
        string[] parts = IdfVersion.TrimStart('v').Split('.', '-');
        return 2 > parts.Length || !int.TryParse(parts[0], out int first) || !int.TryParse(parts[1], out int second)
            || major < first || major == first && minor <= second;
    }

    // The send callback takes (const wifi_tx_info_t *info, status) since ESP-IDF 5.5, and (const uint8_t *address, status) before.
    // wifi_tx_info_t: des_addr, src_addr, ifidx, data, data_len (8 bits), rate, tx_status.
    private IEnumerable<FirmwareRequest> TellSent(HookContext context, byte[] from, EspNowPeer peer, byte[] data, bool good)
    {
        --espNowWaiting;
        if (0 == espNowSent) yield break;
        const int Info = 12, Data = 40;
        yield return HookContext.Call(malloc, (uint)(Data + data.Length));
        uint block = context.Result, status = good ? SendGood : SendFailed;
        if (0 == block) yield break;
        chip.Write(block, [.. peer.Mac, .. from, .. Words(block, block + 6, peer.Interface, block + Data, (byte)data.Length, 0, status), .. data]);
        yield return HookContext.Call(espNowSent, BuiltWith(5, 5) ? block + Info : block, status);
        yield return HookContext.Call(free, block);
    }

    // The receive callback takes (const esp_now_recv_info_t *info, data, length) since ESP-IDF 5, and (const uint8_t *address, data, length)
    // before. esp_now_recv_info_t: src_addr, des_addr, rx_ctrl. wifi_pkt_rx_ctrl_t begins with the signal's strength and has the time in its fourth
    // word; the channel is in its third (bits 16 to 19), or on an ESP32-C6 in its sixth (bits 8 to 11).
    private IEnumerable<FirmwareRequest> HearEspNow(HookContext context, byte[] from, byte[] to, byte channel, byte[] data)
    {
        if (0 == espNowHeard) yield break;
        const int Info = 12, Control = 24, Data = 88;
        yield return HookContext.Call(malloc, (uint)(Data + data.Length));
        uint block = context.Result;
        if (0 == block) yield break;
        var control = new uint[(Data - Control) / 4];
        control[0] = unchecked((byte)VirtualAccessPoint.Rssi);
        control[3] = (uint)(ulong)(1e6 * Now);
        if (chip.HasWifi6) control[5] = (uint)channel << 8;
        else control[2] = (uint)channel << 16;
        chip.Write(block, [.. from, .. to, .. Words(block, block + 6, block + Control), .. Words(control), .. data]);
        yield return HookContext.Call(espNowHeard, BuiltWith(5, 0) ? block + Info : block, block + Data, (uint)data.Length);
        yield return HookContext.Call(free, block);
    }

    private static byte[] Words(params uint[] words) => [.. words.SelectMany(BitConverter.GetBytes)];

    // esp_wifi_get_channel(uint8_t *primary, wifi_second_chan_t *second): the network's while the board is on one, which the driver does not know.
    private IEnumerable<FirmwareRequest> GetChannel(HookContext context)
    {
        if (!associated || 0 == context.Arguments[0] || 0 == context.Arguments[1]) yield break;
        chip.Write(context.Arguments[0], [HomeChannel]);
        chip.Write(context.Arguments[1], new byte[4]);
        yield return HookContext.Return(0);
    }

    /// <summary>How long the network stack's thread waits for a message, in milliseconds: a tick of the system, so that ESP-NOW's messages come
    /// near their time. A program whose ticks last longer than a millisecond, or are not known, keeps the longest wait, since a shorter one would be none.</summary>
    private uint StackWaitMilliseconds => espNowOn && 0 != tickCount && 150 * Now < chip.Read32(tickCount) ? 1 : LongestWaitMilliseconds;
}
