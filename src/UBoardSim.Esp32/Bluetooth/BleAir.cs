// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>A Bluetooth LE device address: 6 bytes, the least significant first as the Host Controller Interface has them,
/// and whether it is random rather than public.</summary>
public readonly record struct BleAddress(ulong Value, bool IsRandom)
{
    public static BleAddress From(ReadOnlySpan<byte> bytes, bool isRandom)
    {
        ulong value = 0;
        for (int i = 5; 0 <= i; --i)
        {
            value = value << 8 | bytes[i];
        }
        return new(value, isRandom);
    }

    public byte Type => IsRandom ? (byte)1 : (byte)0;

    public byte[] Bytes
    {
        get
        {
            var bytes = new byte[6];
            for (int i = 0; 6 > i; ++i)
            {
                bytes[i] = (byte)(Value >> 8 * i);
            }
            return bytes;
        }
    }

    public override string ToString() => string.Join(':', Bytes.Reverse().Select(part => part.ToString("x2")));
}

/// <summary>An advertisement as it goes over the air.</summary>
/// <param name="Legacy">Sent in the PDUs that every Bluetooth LE radio hears, rather than Bluetooth 5's extended ones.</param>
/// <param name="Target">Whom a directed advertisement is for.</param>
internal sealed record BleAdvertisement(BleController Sender, BleAddress Address, bool Connectable, bool Scannable, bool Legacy,
    byte[] Data, byte[] ScanResponse, BleAddress? Target, byte SetId, sbyte? PowerDbm);

/// <summary>The radio channel the boards share: a <see cref="BleController"/>'s advertisements reach every other one that scans
/// or wants to connect. All on one air run on one thread.</summary>
public sealed class BleAir
{
    private readonly List<BleController> members = [];

    /// <summary>The strength at which the boards hear one another, in dBm: they are on one desk.</summary>
    public sbyte Rssi { get; set; } = -50;

    public IReadOnlyList<BleController> Members => members;

    internal void Add(BleController member) => members.Add(member);

    internal void Send(BleAdvertisement advertisement)
    {
        // A connection ends the advertising set that began it, so only the first that wants it gets it.
        foreach (var member in members.ToArray())
        {
            if (advertisement.Sender != member && member.Hear(advertisement))
            {
                return;
            }
        }
    }
}
