// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Enumeration follows esp32sim (esp-soc/src/usb_host.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

using System.Text;

namespace UBoardSim.Esp32.Usb;

/// <summary>
/// A computer with a terminal open on the device's USB serial port: it powers the cable, enumerates the device, finds
/// its CDC-ACM interfaces, raises DTR and RTS (which is how a terminal program says it is connected), and then polls
/// the bulk IN endpoint for output and sends what is typed on the bulk OUT endpoint. If the device disconnects (it
/// rebooted), the host enumerates it again.
/// </summary>
public sealed class UsbSerialHost : UsbHostPort
{
    const byte GetDescriptor = 6, SetAddress = 5, SetConfiguration = 9;
    const byte DescriptorDevice = 1, DescriptorConfiguration = 2, DescriptorInterface = 4, DescriptorEndpoint = 5;
    const byte CdcSetLineCoding = 0x20, CdcSetControlLineState = 0x22;
    const ulong PollTimeoutNs = 2_000_000;

    readonly Queue<byte> typed = new();

    /// <summary>Called with each block of bytes the device sends on its serial port.</summary>
    public Action<byte[]>? Received { get; set; }

    /// <summary>The serial interface is configured and DTR is raised.</summary>
    public bool Open { get; private set; }

    /// <summary>The device's interfaces from its configuration descriptor, as class/subclass/protocol triples.
    /// </summary>
    public List<(int Number, int Class, int Subclass, int Protocol)> Interfaces { get; } = [];

    public void Type(string text)
    {
        foreach (byte b in Encoding.UTF8.GetBytes(text)) typed.Enqueue(b);
    }

    public void Type(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) typed.Enqueue(b);
    }

    sealed record Endpoints(int ControlInterface, byte In, byte Out, int MaxPacket);

    protected override IEnumerable<Wait> Routine()
    {
        yield return Submit(new UsbRequest(UsbRequestKind.Attach));
        while (true)
        {
            Open = false;
            while (!Link!.Connected) yield return Sleep(1_000_000);
            Say("device connected");
            ulong settle = Link.ChangeAt + Ticks(100_000_000);
            if (settle > Link.Now) yield return new Wait(settle, false);
            Endpoints? found = null;
            foreach (var step in Enumerate(e => found = e)) yield return step;
            if (null == found)
            {
                // Enumeration failed: wait for the device to disconnect, or try again in a second.
                for (int i = 0; 1000 > i && Link.Connected; ++i) yield return Sleep(1_000_000);
                continue;
            }
            Open = true;
            Say("serial port open");
            while (Link.Connected)
            {
                if (0 < typed.Count)
                {
                    var chunk = new byte[Math.Min(typed.Count, found.MaxPacket)];
                    for (int i = 0; chunk.Length > i; ++i) chunk[i] = typed.Dequeue();
                    yield return Submit(UsbRequest.BulkOut(found.Out, chunk, found.MaxPacket), 100_000_000);
                    if (UsbOutcome.Done != Last!.Outcome && UsbOutcome.Cancelled != Last.Outcome) break;
                }
                yield return Submit(UsbRequest.BulkIn(found.In, found.MaxPacket, found.MaxPacket), PollTimeoutNs);
                if (UsbOutcome.Done == Last!.Outcome)
                {
                    if (0 < Last.Data.Length) Received?.Invoke(Last.Data);
                }
                else if (UsbOutcome.Cancelled != Last.Outcome) break;
            }
            Say("device disconnected");
        }
    }

    IEnumerable<Wait> Control(byte[] setup, byte[]? data, int maxPacket) =>
        [Submit(UsbRequest.Control(setup, data, maxPacket), 5_000_000_000)];

    IEnumerable<Wait> Enumerate(Action<Endpoints> found)
    {
        yield return Submit(new UsbRequest(UsbRequestKind.Reset));
        if (UsbOutcome.Done != Last!.Outcome) { Say($"reset failed: {Last.Outcome}"); yield break; }
        yield return Sleep(10_000_000);
        foreach (var w in Control(SetupPacket(0x80, GetDescriptor, DescriptorDevice << 8, 0, 64), null, 64)) yield return w;
        if (UsbOutcome.Done != Last.Outcome || 8 > Last.Data.Length) { Say($"device descriptor failed: {Last.Outcome}"); yield break; }
        int mps0 = Last.Data[7];
        foreach (var w in Control(SetupPacket(0x00, SetAddress, 1, 0, 0), null, mps0)) yield return w;
        if (UsbOutcome.Done != Last.Outcome) { Say($"set address failed: {Last.Outcome}"); yield break; }
        yield return Sleep(2_000_000);
        foreach (var w in Control(SetupPacket(0x80, GetDescriptor, DescriptorDevice << 8, 0, 18), null, mps0)) yield return w;
        if (UsbOutcome.Done != Last.Outcome || 18 > Last.Data.Length) { Say($"device descriptor failed: {Last.Outcome}"); yield break; }
        var device = Last.Data;
        Say($"device {device[8] | device[9] << 8:x4}:{device[10] | device[11] << 8:x4}, EP0 {mps0} bytes");
        foreach (var w in Control(SetupPacket(0x80, GetDescriptor, DescriptorConfiguration << 8, 0, 9), null, mps0)) yield return w;
        if (UsbOutcome.Done != Last.Outcome || 9 > Last.Data.Length) { Say($"configuration failed: {Last.Outcome}"); yield break; }
        int total = Last.Data[2] | Last.Data[3] << 8;
        foreach (var w in Control(SetupPacket(0x80, GetDescriptor, DescriptorConfiguration << 8, 0, total), null, mps0)) yield return w;
        if (UsbOutcome.Done != Last.Outcome || total > Last.Data.Length) { Say($"configuration failed: {Last.Outcome}"); yield break; }
        var config = Last.Data;

        Interfaces.Clear();
        int controlInterface = -1, currentClass = -1;
        byte bulkIn = 0, bulkOut = 0;
        int bulkMax = 64;
        for (int i = config[0]; i + 2 <= config.Length && 2 <= config[i]; i += config[i])
        {
            if (DescriptorInterface == config[i + 1] && 9 <= config[i])
            {
                currentClass = config[i + 5];
                Interfaces.Add((config[i + 2], config[i + 5], config[i + 6], config[i + 7]));
                if (0x02 == currentClass && 0x02 == config[i + 6] && 0 > controlInterface) controlInterface = config[i + 2];
            }
            else if (DescriptorEndpoint == config[i + 1] && 7 <= config[i] && 0x0A == currentClass && 2 == (config[i + 3] & 3))
            {
                byte address = config[i + 2];
                if (0 != (address & 0x80)) { if (0 == bulkIn) bulkIn = address; }
                else if (0 == bulkOut) bulkOut = address;
                bulkMax = (config[i + 4] | config[i + 5] << 8) & 0x7FF;
            }
        }
        Say("interfaces " + string.Join(" ", Interfaces.Select(f => $"{f.Number}:{f.Class:x2}/{f.Subclass:x2}/{f.Protocol:x2}")));
        foreach (var w in Control(SetupPacket(0x00, SetConfiguration, config[5], 0, 0), null, mps0)) yield return w;
        if (UsbOutcome.Done != Last.Outcome) { Say($"set configuration failed: {Last.Outcome}"); yield break; }
        Link!.ResetToggles();
        if (0 > controlInterface || 0 == bulkIn || 0 == bulkOut) { Say("no CDC-ACM serial interface"); yield break; }
        // 115200 baud, 1 stop bit, no parity, 8 data bits.
        byte[] lineCoding = [0x00, 0xC2, 0x01, 0x00, 0, 0, 8];
        foreach (var w in Control(SetupPacket(0x21, CdcSetLineCoding, 0, controlInterface, 7), lineCoding, mps0)) yield return w;
        foreach (var w in Control(SetupPacket(0x21, CdcSetControlLineState, 3, controlInterface, 0), null, mps0)) yield return w;
        found(new Endpoints(controlInterface, bulkIn, bulkOut, Math.Max(8, bulkMax)));
    }
}
