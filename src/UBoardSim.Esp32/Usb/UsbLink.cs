// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/usb_otg/link.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

namespace UBoardSim.Esp32.Usb;

public enum UsbSpeed { Full, High }

public enum UsbBusEvent { SofStart, SofStop, EarlySuspend, Suspend, Resume }

public enum UsbHandshake { Ack, Nak, Stall }

/// <summary>A device's answer to an IN token: data with its PID (DATA1 when true), NAK, or STALL.</summary>
public readonly record struct UsbInReply(UsbHandshake Handshake, byte[]? Data = null, bool Data1 = false)
{
    public static readonly UsbInReply Nak = new(UsbHandshake.Nak);
    public static readonly UsbInReply Stall = new(UsbHandshake.Stall);
}

/// <summary>Memory a USB controller reads and writes by DMA. False: the address is not DMA-capable memory.</summary>
public interface IUsbDmaMemory
{
    bool Read(uint address, Span<byte> data);
    bool Write(uint address, ReadOnlySpan<byte> data);
}

/// <summary>The device side of the cable, as the link drives it: one call per bus event and per token.</summary>
public interface IUsbFunction
{
    void Vbus(ulong now, bool on);
    bool Pullup { get; }
    UsbSpeed SpeedCapability { get; }
    void BusReset(ulong now);
    void Enumerated(ulong now, UsbSpeed speed);
    void BusEvent(ulong now, UsbBusEvent busEvent);
    void Setup(IUsbDmaMemory memory, byte[] packet);
    UsbInReply TokenIn(IUsbDmaMemory memory, byte endpoint, int max);
    UsbHandshake TokenOut(IUsbDmaMemory memory, byte endpoint, bool data1, ReadOnlySpan<byte> data);
}

public enum UsbRequestKind { Attach, Detach, Reset, Suspend, Resume, Control, BulkOut, BulkIn }

/// <summary>A host request: a port operation or a transfer.</summary>
public sealed record UsbRequest(UsbRequestKind Kind, byte[]? Setup = null, byte[]? Data = null, int MaxPacket = 64,
    byte Endpoint = 0, int Length = 0, bool ZeroLengthPacket = false)
{
    public static UsbRequest Control(byte[] setup, byte[]? data, int maxPacket) =>
        new(UsbRequestKind.Control, setup, data ?? [], maxPacket);

    public static UsbRequest BulkOut(byte endpoint, byte[] data, int maxPacket) =>
        new(UsbRequestKind.BulkOut, Data: data, MaxPacket: maxPacket, Endpoint: (byte)(endpoint & 15));

    public static UsbRequest BulkIn(byte endpoint, int length, int maxPacket) =>
        new(UsbRequestKind.BulkIn, MaxPacket: maxPacket, Endpoint: (byte)(endpoint & 15), Length: length);
}

public enum UsbOutcome { Done, Stall, Babble, Disconnected, NotRunning, Cancelled }

public sealed record UsbCompletion(UsbOutcome Outcome, byte[] Data, int Naks, int Packets);

/// <summary>
/// The cable between a host and one device: the host's port state (power, reset, running, suspend), and transfers
/// split into transactions that run one at a time on the bus in 1 ms frames (full speed) or 125 us microframes. A
/// transaction the device NAKs is retried in the next frame. Time is in ticks of the clock the device counts.
/// </summary>
public sealed class UsbLink
{
    enum PortState { Off, Idle, Reset, Running, Suspended, Resuming }
    enum Stage { Setup, In, Out, StatusIn, StatusOut }

    sealed class Transfer
    {
        public required UsbRequest Request;
        public Stage Stage;
        public byte Endpoint;
        public int MaxPacket, Wanted, Position, Naks, Packets;
        public List<byte> Data = [];
        public bool Toggle, ZeroLengthPacket;

        public static Transfer From(UsbRequest request)
        {
            var transfer = new Transfer { Request = request, MaxPacket = Math.Max(1, request.MaxPacket) };
            switch (request.Kind)
            {
                case UsbRequestKind.Control:
                {
                    var setup = request.Setup!;
                    int length = setup[6] | setup[7] << 8;
                    transfer.Wanted = 0 != (setup[0] & 0x80) ? length : 0;
                    transfer.Stage = Stage.Setup;
                    if (0 == transfer.Wanted) transfer.Data.AddRange(request.Data ?? []);
                    break;
                }
                case UsbRequestKind.BulkOut:
                    transfer.Stage = Stage.Out;
                    transfer.Endpoint = request.Endpoint;
                    transfer.Data.AddRange(request.Data ?? []);
                    transfer.ZeroLengthPacket = request.ZeroLengthPacket;
                    break;
                default:
                    transfer.Stage = Stage.In;
                    transfer.Endpoint = request.Endpoint;
                    transfer.Wanted = request.Length;
                    break;
            }
            return transfer;
        }
    }

    const ulong ResetNs = 50_000_000, ResumeNs = 20_000_000;

    readonly ulong hz;
    ulong now;
    bool power, pullup;
    ulong changeAt;
    PortState port = PortState.Off;
    UsbSpeed speed;
    ulong portUntil, suspendedSince;
    int suspendStage;
    UsbRequest? portOperation, waiting;
    Transfer? transfer;
    UsbCompletion? done;
    ulong? nextTransaction, timer;
    bool poke;
    readonly bool[,] toggles = new bool[2, 16];

    public bool Log { get; set; }

    public UsbLink(ulong hz, ulong now)
    {
        this.hz = hz;
        this.now = now;
        changeAt = now;
    }

    public ulong NsToTicks(ulong ns) => (ulong)(((UInt128)ns * hz + 999_999_999) / 1_000_000_000);

    public ulong TicksToNs(ulong ticks) => (ulong)((UInt128)ticks * 1_000_000_000 / hz);

    public ulong Now => now;

    public bool Power => power;

    /// <summary>VBUS is on and the device pulls D+ up.</summary>
    public bool Connected => power && pullup;

    /// <summary>When the connection last changed, in ticks.</summary>
    public ulong ChangeAt => changeAt;

    public bool Running => PortState.Running == port;

    /// <summary>The earliest tick at which the link has work, or null.</summary>
    public ulong? WakeAt
    {
        get
        {
            ulong? best = null != transfer ? nextTransaction : null;
            if (timer is ulong t && (null == best || t < best)) best = t;
            if ((poke || null != portOperation) && (null == best || now < best)) best = now;
            return best;
        }
    }

    /// <summary>Advances the link's clock; true if work falls due.</summary>
    public bool TickTo(ulong time)
    {
        now = time;
        return WakeAt is ulong t && t <= time;
    }

    public bool Busy => null != portOperation || null != waiting || null != transfer;

    public void Submit(UsbRequest request)
    {
        if (Busy) throw new InvalidOperationException("the link is busy");
        if (null != done) throw new InvalidOperationException("a completion has not been collected");
        if (request.Kind is UsbRequestKind.Control or UsbRequestKind.BulkOut or UsbRequestKind.BulkIn)
        {
            transfer = Transfer.From(request);
            nextTransaction = now;
        }
        else portOperation = request;
    }

    public UsbCompletion? TakeCompletion()
    {
        var completion = done;
        done = null;
        return completion;
    }

    public void Cancel()
    {
        if (null == transfer && null == waiting && null == portOperation) return;
        var cancelled = transfer;
        transfer = null;
        waiting = null;
        portOperation = null;
        nextTransaction = null;
        Finish(UsbOutcome.Cancelled, [], cancelled);
    }

    public void ResetToggles() => Array.Clear(toggles);

    public void ResetToggle(byte endpointAddress) => toggles[endpointAddress >> 7, endpointAddress & 15] = false;

    public void DevicePullup(ulong time, bool on)
    {
        if (on == pullup) return;
        pullup = on;
        changeAt = time;
        poke = true;
    }

    /// <summary>Runs all work due by <paramref name="time"/>.</summary>
    public void Service(ulong time, IUsbFunction device, IUsbDmaMemory memory)
    {
        now = time;
        for (int guard = 0; WakeAt is ulong t && t <= time && 100_000 > guard; ++guard)
        {
            if (poke) { poke = false; Connection(t, device); continue; }
            if (timer is ulong x && x <= t) { timer = null; PortTimer(t, device); continue; }
            if (portOperation is { } operation) { portOperation = null; PortRequest(t, operation, device); continue; }
            nextTransaction = null;
            Transact(t, device, memory);
        }
    }

    ulong FrameTicks => NsToTicks(UsbSpeed.High == speed ? 125_000u : 1_000_000u);

    ulong WireTicks(int payload)
    {
        (ulong bps, ulong overhead) = UsbSpeed.High == speed ? (480_000_000ul, 55ul) : (12_000_000ul, 13ul);
        return (ulong)((((UInt128)(ulong)payload + overhead) * 8 * hz + bps - 1) / bps);
    }

    void Connection(ulong t, IUsbFunction device)
    {
        if (pullup && power) return;
        if (PortState.Running == port) device.BusEvent(t, UsbBusEvent.SofStop);
        if (PortState.Off != port && PortState.Idle != port)
        {
            port = power ? PortState.Idle : PortState.Off;
            timer = null;
        }
        if (null != transfer || null != waiting)
        {
            var lost = transfer;
            transfer = null;
            waiting = null;
            Finish(UsbOutcome.Disconnected, [], lost);
        }
    }

    void PortRequest(ulong t, UsbRequest request, IUsbFunction device)
    {
        switch (request.Kind)
        {
            case UsbRequestKind.Attach:
                power = true;
                if (PortState.Off == port) port = PortState.Idle;
                device.Vbus(t, true);
                Finish(UsbOutcome.Done, [], null);
                break;
            case UsbRequestKind.Detach:
                if (PortState.Running == port) device.BusEvent(t, UsbBusEvent.SofStop);
                power = false;
                port = PortState.Off;
                timer = null;
                device.Vbus(t, false);
                Finish(UsbOutcome.Done, [], null);
                break;
            case UsbRequestKind.Reset:
                if (!(power && pullup)) { Finish(UsbOutcome.Disconnected, [], null); return; }
                if (PortState.Running == port) device.BusEvent(t, UsbBusEvent.SofStop);
                portUntil = t + NsToTicks(ResetNs);
                port = PortState.Reset;
                timer = portUntil;
                device.BusReset(t);
                waiting = request;
                break;
            case UsbRequestKind.Suspend:
                if (PortState.Running != port) { Finish(UsbOutcome.NotRunning, [], null); return; }
                device.BusEvent(t, UsbBusEvent.SofStop);
                port = PortState.Suspended;
                suspendedSince = t;
                suspendStage = 0;
                timer = t + NsToTicks(3_000_000);
                Finish(UsbOutcome.Done, [], null);
                break;
            case UsbRequestKind.Resume:
                if (PortState.Suspended != port) { Finish(UsbOutcome.NotRunning, [], null); return; }
                portUntil = t + NsToTicks(ResumeNs);
                port = PortState.Resuming;
                timer = portUntil;
                device.BusEvent(t, UsbBusEvent.Resume);
                waiting = request;
                break;
        }
    }

    void PortTimer(ulong t, IUsbFunction device)
    {
        switch (port)
        {
            case PortState.Reset when t >= portUntil:
                speed = device.SpeedCapability;
                device.Enumerated(t, speed);
                port = PortState.Running;
                ResetToggles();
                device.BusEvent(t, UsbBusEvent.SofStart);
                waiting = null;
                Finish(UsbOutcome.Done, [(byte)speed], null);
                break;
            case PortState.Resuming when t >= portUntil:
                port = PortState.Running;
                device.BusEvent(t, UsbBusEvent.SofStart);
                waiting = null;
                Finish(UsbOutcome.Done, [], null);
                break;
            case PortState.Suspended:
                if (0 == suspendStage)
                {
                    device.BusEvent(t, UsbBusEvent.EarlySuspend);
                    timer = suspendedSince + NsToTicks(3_125_000);
                }
                else if (1 == suspendStage) device.BusEvent(t, UsbBusEvent.Suspend);
                ++suspendStage;
                break;
        }
    }

    void Finish(UsbOutcome outcome, byte[] data, Transfer? finished) =>
        done = new UsbCompletion(outcome, data, finished?.Naks ?? 0, finished?.Packets ?? 0);

    void Transact(ulong t, IUsbFunction device, IUsbDmaMemory memory)
    {
        if (transfer is not { } x) return;
        transfer = null;
        if (PortState.Running != port)
        {
            Finish(power && pullup ? UsbOutcome.NotRunning : UsbOutcome.Disconnected, [], x);
            return;
        }
        ulong frame = FrameTicks;
        ulong nextFrame = (t / frame + 1) * frame;
        int payload = x.Stage switch
        {
            Stage.Setup => 8,
            Stage.Out => Math.Min(x.Data.Count - x.Position, x.MaxPacket),
            Stage.StatusOut => 0,
            _ => x.MaxPacket,
        };
        ulong duration = WireTicks(payload);
        if (t + duration > nextFrame)
        {
            nextTransaction = nextFrame;
            transfer = x;
            return;
        }
        ulong end = t + duration;
        bool control = UsbRequestKind.Control == x.Request.Kind;
        UsbOutcome? outcome = null;
        switch (x.Stage)
        {
            case Stage.Setup:
                device.Setup(memory, x.Request.Setup!);
                ++x.Packets;
                x.Toggle = true;
                x.Stage = 0 < x.Wanted ? Stage.In : 0 < x.Data.Count ? Stage.Out : Stage.StatusIn;
                break;
            case Stage.In:
            case Stage.StatusIn:
            {
                bool expect = Stage.StatusIn == x.Stage || (control ? x.Toggle : toggles[1, x.Endpoint & 15]);
                var reply = device.TokenIn(memory, x.Endpoint, x.MaxPacket);
                if (UsbHandshake.Nak == reply.Handshake)
                {
                    ++x.Naks;
                    nextTransaction = nextFrame;
                    transfer = x;
                    return;
                }
                if (UsbHandshake.Stall == reply.Handshake) { outcome = UsbOutcome.Stall; break; }
                byte[] data = reply.Data!;
                ++x.Packets;
                if (data.Length > x.MaxPacket) outcome = UsbOutcome.Babble;
                else if (reply.Data1 != expect) { }
                else if (Stage.StatusIn == x.Stage) outcome = 0 == data.Length ? UsbOutcome.Done : UsbOutcome.Babble;
                else
                {
                    if (control) x.Toggle = !x.Toggle;
                    else toggles[1, x.Endpoint & 15] ^= true;
                    bool shortPacket = data.Length < x.MaxPacket;
                    x.Data.AddRange(data);
                    if (x.Data.Count > x.Wanted) outcome = UsbOutcome.Babble;
                    else if (shortPacket || x.Data.Count == x.Wanted)
                    {
                        if (control) x.Stage = Stage.StatusOut;
                        else outcome = UsbOutcome.Done;
                    }
                }
                break;
            }
            default:
            {
                bool pid = Stage.StatusOut == x.Stage || (control ? x.Toggle : toggles[0, x.Endpoint & 15]);
                byte[] chunk = Stage.StatusOut == x.Stage ? [] : x.Data.GetRange(x.Position, payload).ToArray();
                var handshake = device.TokenOut(memory, x.Endpoint, pid, chunk);
                if (UsbHandshake.Nak == handshake)
                {
                    ++x.Naks;
                    nextTransaction = nextFrame;
                    transfer = x;
                    return;
                }
                if (UsbHandshake.Stall == handshake) { outcome = UsbOutcome.Stall; x.Data.Clear(); break; }
                ++x.Packets;
                if (Stage.StatusOut == x.Stage) { outcome = UsbOutcome.Done; break; }
                if (control) x.Toggle = !x.Toggle;
                else toggles[0, x.Endpoint & 15] ^= true;
                x.Position += payload;
                bool zeroLengthDue = x.ZeroLengthPacket && payload == x.MaxPacket;
                if (x.Position < x.Data.Count || (zeroLengthDue && 0 < payload)) { }
                else if (control) x.Stage = Stage.StatusIn;
                else { outcome = UsbOutcome.Done; x.Data.Clear(); }
                break;
            }
        }
        if (outcome is { } o) Finish(o, x.Data.ToArray(), x);
        else
        {
            nextTransaction = end;
            transfer = x;
        }
    }
}
