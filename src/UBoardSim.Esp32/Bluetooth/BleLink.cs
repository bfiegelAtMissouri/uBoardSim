// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Bluetooth Core Specification 5.4, volume 6 (Low Energy Controller), part B, sections 2.4 (data PDUs), 4.5
// (connection events, supervision timeout), and 5.1 (link layer control procedures).

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// A connection between two controllers. Data moves in connection events, one every interval by the central's clock: the
/// central sends a packet and the peripheral one, in turn, each taking its time on the air, until neither has more or the
/// next event is due. As an ESP32-S3 was measured to do (tools/measurements/ble_hci, measured_features_at_once.txt), the first
/// event comes at any time up to an interval after the connection, a controller answers another's question in the next
/// event, and a controller's own packets go before its host's data.
/// </summary>
internal sealed class BleLink
{
    /// <summary>One controller's end.</summary>
    internal sealed class End(BleController controller, ushort handle, BleAddress address)
    {
        public readonly BleController Controller = controller;
        public readonly ushort Handle = handle;
        public readonly BleAddress Address = address;

        /// <summary>What it has to send: the host's data, cut to the link's packet length.</summary>
        public readonly Queue<Packet> Data = new();

        /// <summary>The controller's own packets: each is a step that runs at the other end when it arrives, and the number of
        /// the event from which it can go.</summary>
        public readonly Queue<(Action Arrive, int Event)> Control = new();

        public bool HasPackets => 0 < Data.Count + Control.Count;

        /// <summary>The longest data its host allows and its controller can send, in bytes and microseconds.</summary>
        public ushort MaximumOctets = 27, MaximumMicroseconds = 328;

        /// <summary>The key its host gave for an encryption that the central began.</summary>
        public byte[]? Key;

        public bool Gone;
    }

    /// <summary>A data packet; the last part of one of the host's completes it.</summary>
    internal sealed record Packet(byte[] Data, bool Start, bool CompletesHostPacket);

    // The gap between packets, and a packet's length on the air beyond its data at 1 Mbit/s: preamble, access address, header,
    // and CRC; and a message integrity code when encrypted.
    private const double GapSeconds = 150e-6;
    private const int OverheadBytes = 10, IntegrityBytes = 4, ControlBytes = 12;

    // The transmit window opens 1.25 ms after the request to connect, and is as long again.
    private const double WindowSeconds = 0.0025;

    public readonly End Central, Peripheral;

    private double nextEvent, at;
    private bool inEvent;
    private int eventCount;

    /// <summary>Whether the two are exchanging packets, with more to come.</summary>
    public bool InEvent => inEvent;

    public ushort Interval { get; set; } // 1.25 ms units

    public ushort Latency { get; set; }

    public ushort Timeout { get; set; } // 10 ms units

    /// <summary>The PHY, as HCI numbers them: 1 is 1M, 2 is 2M, 3 is coded.</summary>
    public byte Phy { get; set; } = 1;

    public bool Encrypted { get; set; }

    public bool Closed { get; private set; }

    public BleLink(End central, End peripheral, ushort interval, ushort latency, ushort timeout, double now, Random random)
    {
        Central = central;
        Peripheral = peripheral;
        Interval = interval;
        Latency = latency;
        Timeout = timeout;
        nextEvent = now + WindowSeconds + random.NextDouble() * IntervalSeconds;
    }

    public double IntervalSeconds => Interval * 0.00125;

    public double TimeoutSeconds => Timeout * 0.01;

    public End Of(BleController controller) => controller == Central.Controller ? Central : Peripheral;

    public End Other(End end) => end == Central ? Peripheral : Central;

    /// <summary>The longest data in one packet from <paramref name="sender"/>: what both ends allow.</summary>
    public int Octets(End sender) => Math.Min((int)sender.MaximumOctets, Other(sender).MaximumOctets);

    /// <summary>Queues a packet of the host's, cut into the link's packets.</summary>
    public void Send(End from, ReadOnlySpan<byte> data, bool start)
    {
        int octets = Octets(from);
        do
        {
            int length = Math.Min(octets, data.Length);
            from.Data.Enqueue(new Packet(data[..length].ToArray(), start, length == data.Length));
            data = data[length..];
            start = false;
        }
        while (0 < data.Length);
    }

    /// <summary>Queues a control procedure's step, which runs when it reaches the other end.</summary>
    public void Control(End from, Action arrive) => from.Control.Enqueue((arrive, inEvent ? eventCount + 1 : eventCount));

    public void Close() => Closed = true;

    private double AirSeconds(int bytes) => (OverheadBytes + bytes + (Encrypted && 0 < bytes ? IntegrityBytes : 0)) * 8e-6 / (2 == Phy ? 2 : 1)
        * (3 == Phy ? 8 : 1);

    /// <summary>Runs the connection events that are due by the central's clock.</summary>
    public void Run(double now)
    {
        while (!Closed && !Central.Gone && !Peripheral.Gone)
        {
            if (!inEvent)
            {
                if (now < nextEvent)
                {
                    return;
                }
                at = nextEvent;
                nextEvent += IntervalSeconds;
                bool listens = 0 == Latency || 0 == eventCount % (Latency + 1) || Peripheral.HasPackets;
                ++eventCount;
                if (!listens)
                {
                    continue;
                }
                inEvent = true;
            }
            if (now < at)
            {
                return;
            }
            double length = Exchange();
            at += length;
            inEvent = !Closed && (CanSend(Central) || CanSend(Peripheral)) && nextEvent > at + length;
        }
    }

    private bool CanSend(End end) => 0 < end.Data.Count || (end.Control.TryPeek(out var control) && eventCount >= control.Event);

    /// <summary>One packet each way; returns how long it took.</summary>
    private double Exchange()
    {
        double seconds = 2 * GapSeconds;
        foreach (var from in new[] { Central, Peripheral })
        {
            if (!Closed && from.Control.TryPeek(out var control) && eventCount >= control.Event)
            {
                from.Control.Dequeue();
                seconds += AirSeconds(ControlBytes);
                control.Arrive();
                continue;
            }
            var to = Other(from);
            // Without room at the other end's host, the packet is sent again later.
            if (Closed || !from.Data.TryPeek(out var packet) || !to.Controller.TakesData)
            {
                seconds += AirSeconds(0);
                continue;
            }
            from.Data.Dequeue();
            seconds += AirSeconds(packet.Data.Length);
            to.Controller.Deliver(to.Handle, packet.Data, packet.Start);
            if (packet.CompletesHostPacket)
            {
                from.Controller.Completed(from.Handle);
            }
        }
        return seconds;
    }
}
