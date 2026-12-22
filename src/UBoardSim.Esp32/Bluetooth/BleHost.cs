// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Bluetooth Core Specification 5.4, volume 3, parts A (L2CAP), F (Attribute Protocol), G (Generic Attribute
// Profile), and H (Security Manager: sections 2.2.3 and 2.2.4, legacy pairing's c1 and s1, and 3.5, its commands).

using System.Buffers.Binary;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>What a device's advertisement and scan response say.</summary>
public sealed record BleDevice(BleAddress Address, bool Connectable, string? Name, IReadOnlyList<Guid> Services);

/// <summary>An attribute of a server refused what was asked, with the Attribute Protocol's error code.</summary>
public sealed class AttributeException(byte code) : Exception($"The Bluetooth device refused, with error 0x{code:x2}.")
{
    public byte Code { get; } = code;
}

/// <summary>
/// A Bluetooth LE host for this computer's side of a <see cref="BleAir"/>: it scans, connects to boards, and uses their
/// services as a phone's would. Everything runs on the thread that calls <see cref="Run"/>, the continuations of the tasks it
/// returns too.
/// </summary>
public sealed class BleHost
{
    private const ushort AttributeChannel = 4, SignalChannel = 5, SecurityChannel = 6;

    private readonly BleController controller;
    private readonly Dictionary<ushort, BleConnection> connections = [];
    private readonly Dictionary<BleAddress, (byte[] Data, byte[] Response, bool Connectable)> heard = [];
    private TaskCompletionSource<BleConnection>? connecting;

    /// <summary>This computer's address on the air.</summary>
    internal BleAddress Address => controller.PublicAddress;

    /// <summary>A device was heard, or says something new.</summary>
    public event Action<BleDevice>? Heard;

    /// <param name="address">This computer's address on the air, the least significant byte first.</param>
    public BleHost(BleAir air, byte[] address)
    {
        controller = new BleController(air, address);
        Command(0x0C03); // Reset
        Command(0x0C01, [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x3F]);
        Command(0x2001, [0x7F, 0, 0, 0, 0, 0, 0, 0]);
        Command(0x2024, [251, 0, 0x48, 0x08]); // LE Write Suggested Default Data Length: the longest
    }

    internal void Command(ushort command, params ReadOnlySpan<byte> parameters) =>
        controller.Send([1, (byte)command, (byte)(command >> 8), (byte)parameters.Length, .. parameters]);

    /// <summary>Scans all the time, or stops.</summary>
    public void Scan(bool on)
    {
        heard.Clear();
        Command(0x200B, [1, 0xA0, 0, 0xA0, 0, 0, 0]); // active, a window as long as the interval
        Command(0x200C, [on ? (byte)1 : (byte)0, 0]);
    }

    /// <summary>Connects to a device that advertises. One at a time.</summary>
    public Task<BleConnection> Connect(BleAddress address)
    {
        if (null != connecting)
        {
            throw new InvalidOperationException("Another connection is being made.");
        }
        connecting = new TaskCompletionSource<BleConnection>();
        var task = connecting.Task;
        // The interval a phone takes for quick answers (15 to 30 ms), and a supervision timeout of 4 s.
        Command(0x200D, [0x60, 0, 0x60, 0, 0, address.Type, .. address.Bytes, 0, 12, 0, 24, 0, 0, 0, 0x90, 1, 0, 0, 0, 0]);
        return task;
    }

    /// <summary>Gives up a connection that has not come about.</summary>
    public void CancelConnect() => Command(0x200E);

    /// <summary>Runs the radio up to <paramref name="seconds"/> and handles what came.</summary>
    public void Run(double seconds)
    {
        controller.Run(seconds);
        while (controller.TryReceive(out var packet))
        {
            if (4 == packet[0])
            {
                Event(packet[1], packet.AsSpan(3));
            }
            else if (connections.TryGetValue((ushort)(BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(1)) & 0xFFF), out var connection))
            {
                connection.Receive(packet.AsSpan(5), 1 != (packet[2] >> 4 & 3));
            }
        }
    }

    internal void SendData(ushort handle, ushort channel, ReadOnlySpan<byte> data) =>
        controller.Send([2, (byte)handle, (byte)(handle >> 8), (byte)(data.Length + 4), (byte)(data.Length + 4 >> 8), (byte)data.Length, (byte)(data.Length >> 8),
            (byte)channel, (byte)(channel >> 8), .. data]);

    private void Event(byte code, ReadOnlySpan<byte> p)
    {
        switch (code)
        {
            case 0x05 when connections.Remove(Handle(p, 1), out var gone): gone.Closed(p[3]); break;
            case 0x08 when connections.TryGetValue(Handle(p, 1), out var link): link.EncryptionChanged(0 == p[0] && 0 != p[3]); break;
            case 0x3E when 0x01 == p[0]: Connected(p); break;
            case 0x3E when 0x02 == p[0]: Report(p); break;
            case 0x3E when 0x06 == p[0]: // a peripheral asks for other connection parameters: as it likes
                Command(0x2020, [p[1], p[2], .. p.Slice(3, 8), 0, 0, 0, 0]);
                break;
        }
    }

    private static ushort Handle(ReadOnlySpan<byte> p, int at) => BinaryPrimitives.ReadUInt16LittleEndian(p[at..]);

    private void Connected(ReadOnlySpan<byte> p)
    {
        if (connecting is not { } wanted)
        {
            return;
        }
        connecting = null;
        if (0 != p[1])
        {
            wanted.SetException(new IOException("The Bluetooth device did not answer."));
            return;
        }
        ushort handle = Handle(p, 2);
        var connection = new BleConnection(this, handle, BleAddress.From(p[6..], 0 != (p[5] & 1)));
        connections[handle] = connection;
        wanted.SetResult(connection);
    }

    // LE Advertising Report: one report, its kind (0 connectable, 1 directed, 2 scannable, 3 neither, 4 scan response), address,
    // and data.
    private void Report(ReadOnlySpan<byte> p)
    {
        byte kind = p[2];
        var address = BleAddress.From(p[4..], 0 != (p[3] & 1));
        byte[] data = p.Slice(11, p[10]).ToArray();
        heard.TryGetValue(address, out var before);
        var now = 4 == kind ? (before.Data ?? [], data, before.Connectable) : (data, before.Response ?? [], kind is 0 or 1);
        if (null != before.Data && before.Data.AsSpan().SequenceEqual(now.Item1) && before.Response.AsSpan().SequenceEqual(now.Item2) && before.Connectable == now.Item3)
        {
            return;
        }
        heard[address] = now;
        var services = new List<Guid>();
        string? name = null;
        foreach (var part in new[] { now.Item1, now.Item2 })
        {
            for (int at = 0; part.Length > at + 1 && 0 != part[at]; at += 1 + part[at])
            {
                var field = part.AsSpan(at + 2, Math.Min(part[at] - 1, part.Length - at - 2));
                int size = part[at + 1] switch { 2 or 3 => 2, 4 or 5 => 4, 6 or 7 => 16, _ => 0 };
                for (int i = 0; 0 < size && field.Length >= i + size; i += size)
                {
                    services.Add(BleUuid.From(field.Slice(i, size)));
                }
                if (part[at + 1] is 8 or 9)
                {
                    name = System.Text.Encoding.UTF8.GetString(field);
                }
            }
        }
        Heard?.Invoke(new BleDevice(address, now.Item3, name, services));
    }

    internal static bool IsAttributes(ushort channel) => AttributeChannel == channel;

    internal static bool IsSignals(ushort channel) => SignalChannel == channel;

    internal static bool IsSecurity(ushort channel) => SecurityChannel == channel;
}

/// <summary>The short forms of Bluetooth's UUIDs.</summary>
public static class BleUuid
{
    /// <summary>A UUID of 2, 4, or 16 bytes, the least significant first.</summary>
    public static Guid From(ReadOnlySpan<byte> bytes)
    {
        if (16 == bytes.Length)
        {
            var reversed = bytes.ToArray();
            Array.Reverse(reversed);
            return new Guid(reversed, true);
        }
        return From(2 == bytes.Length ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes));
    }

    /// <summary>The whole UUID of a 16-bit or 32-bit one.</summary>
    public static Guid From(uint value) => new(value, 0, 0x1000, 0x80, 0, 0, 0x80, 0x5F, 0x9B, 0x34, 0xFB);
}
