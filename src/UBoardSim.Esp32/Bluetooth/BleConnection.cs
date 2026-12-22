// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: as BleHost.cs.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>What a characteristic allows, as its declaration's properties have it.</summary>
[Flags]
public enum BleProperties : byte
{
    None = 0, Broadcast = 1, Read = 2, WriteWithoutResponse = 4, Write = 8, Notify = 0x10, Indicate = 0x20, SignedWrite = 0x40, Extended = 0x80,
}

/// <summary>A descriptor of a characteristic.</summary>
public sealed record BleDescriptor(Guid Uuid, ushort Handle);

/// <summary>A characteristic of a service, and the handle of its value.</summary>
public sealed record BleCharacteristic(Guid Uuid, ushort Handle, BleProperties Properties, IReadOnlyList<BleDescriptor> Descriptors);

/// <summary>A service of a server.</summary>
public sealed record BleService(Guid Uuid, IReadOnlyList<BleCharacteristic> Characteristics);

/// <summary>
/// A connection from this computer to a board, as a client of its services. Requests go one after another, as the Attribute
/// Protocol has them. A characteristic that needs encryption gets it: the connection pairs with the board by legacy Just
/// Works pairing, without bonding.
/// </summary>
public sealed class BleConnection
{
    // Attribute Protocol: the client's requests, and errors.
    private const byte ErrorResponse = 0x01, MtuRequest = 0x02, MtuResponse = 0x03, FindInformation = 0x04, ReadByType = 0x08, ReadRequest = 0x0A,
        ReadBlob = 0x0C, ReadByGroupType = 0x10, WriteRequest = 0x12, PrepareWrite = 0x16, ExecuteWrite = 0x18, Notification = 0x1B, Indication = 0x1D, Confirmation = 0x1E,
        WriteCommand = 0x52;
    private const byte RequestNotSupported = 0x06, NotFound = 0x0A, NotLong = 0x0B, NeedsAuthentication = 0x05, NeedsEncryption = 0x0F;
    private const ushort PreferredMtu = 247;
    private static readonly Guid PrimaryService = BleUuid.From(0x2800), Characteristic = BleUuid.From(0x2803), Configuration = BleUuid.From(0x2902);

    private readonly BleHost host;
    private readonly ushort handle;
    private readonly Queue<(byte[] Request, TaskCompletionSource<byte[]> Answer)> requests = new();
    private readonly List<byte> assembling = [];
    private bool waiting;
    private TaskCompletionSource? pairing;
    private byte[] pairingRequest = [], pairingResponse = [], ownRandom = [], peerConfirm = [];

    public BleAddress Peer { get; }

    /// <summary>The longest packet of the Attribute Protocol both ends take.</summary>
    public int Mtu { get; private set; } = 23;

    public bool Open { get; private set; } = true;

    public bool Encrypted { get; private set; }

    /// <summary>A notification or an indication: the handle of the value, and the value.</summary>
    public event Action<ushort, byte[]>? Notified;

    /// <summary>The connection ended.</summary>
    public event Action? Ended;

    internal BleConnection(BleHost host, ushort handle, BleAddress peer)
    {
        this.host = host;
        this.handle = handle;
        Peer = peer;
    }

    public void Disconnect() => host.Command(0x0406, [(byte)handle, (byte)(handle >> 8), 0x13]);

    internal void Closed(byte reason)
    {
        Open = false;
        var ended = new IOException($"The Bluetooth connection ended (reason 0x{reason:x2}).");
        foreach (var (_, answer) in requests)
        {
            answer.TrySetException(ended);
        }
        requests.Clear();
        pairing?.TrySetException(ended);
        Ended?.Invoke();
    }

    internal void Receive(ReadOnlySpan<byte> data, bool start)
    {
        if (start)
        {
            assembling.Clear();
        }
        assembling.AddRange(data);
        if (4 > assembling.Count || 4 + (assembling[0] | assembling[1] << 8) > assembling.Count)
        {
            return;
        }
        byte[] packet = [.. assembling];
        assembling.Clear();
        ushort channel = (ushort)(packet[2] | packet[3] << 8);
        var payload = packet.AsSpan(4);
        if (0 == payload.Length)
        {
            return;
        }
        if (BleHost.IsAttributes(channel))
        {
            Attribute(payload.ToArray());
        }
        else if (BleHost.IsSignals(channel) && 0x12 == payload[0] && 12 <= payload.Length)
        {
            // Connection Parameter Update Request: accepted, and done.
            host.SendData(handle, channel, [0x13, payload[1], 2, 0, 0, 0]);
            host.Command(0x2013, [(byte)handle, (byte)(handle >> 8), .. payload.Slice(4, 8), 0, 0, 0, 0]);
        }
        else if (BleHost.IsSecurity(channel))
        {
            Security(payload.ToArray());
        }
    }

    // Attributes.

    private void Attribute(byte[] packet)
    {
        switch (packet[0])
        {
            case Notification or Indication when 3 <= packet.Length:
                if (Indication == packet[0])
                {
                    host.SendData(handle, 4, [Confirmation]);
                }
                Notified?.Invoke(BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(1)), packet[3..]);
                return;
            case MtuRequest when 3 <= packet.Length:
                Mtu = Math.Max(23, Math.Min(PreferredMtu, packet[1] | packet[2] << 8));
                host.SendData(handle, 4, [MtuResponse, (byte)PreferredMtu, 0]);
                return;
        }
        // The board as a client of this computer: it has no services to offer.
        bool isRequest = 0 == (packet[0] & 0x40) && 0 == (packet[0] & 1) && Confirmation != packet[0];
        if (isRequest)
        {
            bool looksFor = packet[0] is FindInformation or 0x06 or ReadByType or ReadByGroupType;
            byte first = 1 < packet.Length ? packet[1] : (byte)0, second = 2 < packet.Length ? packet[2] : (byte)0;
            host.SendData(handle, 4, [ErrorResponse, packet[0], first, second, looksFor ? NotFound : RequestNotSupported]);
            return;
        }
        if (!waiting || !requests.TryDequeue(out var asked))
        {
            return;
        }
        waiting = false;
        SendNext();
        if (ErrorResponse == packet[0] && 5 <= packet.Length)
        {
            asked.Answer.SetException(new AttributeException(packet[4]));
        }
        else
        {
            asked.Answer.SetResult(packet);
        }
    }

    private void SendNext()
    {
        if (!waiting && requests.TryPeek(out var next))
        {
            waiting = true;
            host.SendData(handle, 4, next.Request);
        }
    }

    private Task<byte[]> Ask(params byte[] request)
    {
        if (!Open)
        {
            return Task.FromException<byte[]>(new IOException("The Bluetooth connection has ended."));
        }
        var answer = new TaskCompletionSource<byte[]>();
        requests.Enqueue((request, answer));
        SendNext();
        return answer.Task;
    }

    private async Task<byte[]> AskSecurely(params byte[] request)
    {
        try
        {
            return await Ask(request).ConfigureAwait(false);
        }
        catch (AttributeException refused) when (!Encrypted && refused.Code is NeedsAuthentication or NeedsEncryption)
        {
            await Pair().ConfigureAwait(false);
            return await Ask(request).ConfigureAwait(false);
        }
    }

    /// <summary>Agrees on longer packets.</summary>
    public async Task ExchangeMtu()
    {
        byte[] answer = await Ask(MtuRequest, (byte)PreferredMtu, 0).ConfigureAwait(false);
        Mtu = Math.Max(23, Math.Min(PreferredMtu, answer[1] | answer[2] << 8));
    }

    /// <summary>The entries of an answer that lists some from <paramref name="first"/> on, asked again until there are no
    /// more. An entry starts with its handle.</summary>
    private async Task<List<byte[]>> List(byte request, ushort first, ushort last, ushort? type)
    {
        var entries = new List<byte[]>();
        for (int at = first; last >= at;)
        {
            byte[] answer;
            try
            {
                byte[] ask = [request, (byte)at, (byte)(at >> 8), (byte)last, (byte)(last >> 8)];
                answer = await Ask(type is { } wanted ? [.. ask, (byte)wanted, (byte)(wanted >> 8)] : ask).ConfigureAwait(false);
            }
            catch (AttributeException none) when (NotFound == none.Code)
            {
                break;
            }
            // Find Information gives a format (1: 16-bit UUIDs, 2: 128-bit ones), the others an entry's length.
            int length = FindInformation == request ? (1 == answer[1] ? 4 : 18) : answer[1];
            int before = entries.Count;
            for (int i = 2; answer.Length >= i + length && 0 < length; i += length)
            {
                entries.Add(answer[i..(i + length)]);
            }
            if (before == entries.Count)
            {
                break;
            }
            // The next is after the last one's handle, or for a service after its last handle.
            at = 1 + Word(entries[^1], ReadByGroupType == request ? 2 : 0);
        }
        return entries;
    }

    private static ushort Word(byte[] entry, int at) => (ushort)(entry[at] | entry[at + 1] << 8);

    /// <summary>The server's services, with their characteristics and descriptors.</summary>
    public async Task<IReadOnlyList<BleService>> Discover()
    {
        var services = new List<BleService>();
        foreach (byte[] service in await List(ReadByGroupType, 1, 0xFFFF, 0x2800).ConfigureAwait(false))
        {
            ushort first = Word(service, 0), last = Word(service, 2);
            var declarations = await List(ReadByType, first, last, 0x2803).ConfigureAwait(false);
            var characteristics = new List<BleCharacteristic>();
            for (int i = 0; declarations.Count > i; ++i)
            {
                // A declaration: its handle, the properties, the value's handle, the UUID.
                byte[] declaration = declarations[i];
                ushort value = Word(declaration, 3);
                int end = declarations.Count > i + 1 ? Word(declarations[i + 1], 0) - 1 : last;
                var descriptors = new List<BleDescriptor>();
                if (end > value)
                {
                    foreach (byte[] descriptor in await List(FindInformation, (ushort)(value + 1), (ushort)end, null).ConfigureAwait(false))
                    {
                        descriptors.Add(new BleDescriptor(BleUuid.From(descriptor.AsSpan(2)), Word(descriptor, 0)));
                    }
                }
                characteristics.Add(new BleCharacteristic(BleUuid.From(declaration.AsSpan(5)), value, (BleProperties)declaration[2], descriptors));
            }
            services.Add(new BleService(BleUuid.From(service.AsSpan(4)), characteristics));
        }
        return services;
    }

    /// <summary>Reads an attribute, however long.</summary>
    public async Task<byte[]> Read(ushort attribute)
    {
        byte[] answer = await AskSecurely(ReadRequest, (byte)attribute, (byte)(attribute >> 8)).ConfigureAwait(false);
        var value = new List<byte>(answer[1..]);
        while (Mtu == answer.Length)
        {
            try
            {
                answer = await Ask(ReadBlob, (byte)attribute, (byte)(attribute >> 8), (byte)value.Count, (byte)(value.Count >> 8)).ConfigureAwait(false);
            }
            catch (AttributeException whole) when (whole.Code is NotLong or 0x07) // or an offset at the end
            {
                break;
            }
            value.AddRange(answer[1..]);
        }
        return [.. value];
    }

    /// <summary>Writes an attribute and waits for the server's answer.</summary>
    public async Task Write(ushort attribute, byte[] value)
    {
        if (Mtu - 3 >= value.Length)
        {
            await AskSecurely([WriteRequest, (byte)attribute, (byte)(attribute >> 8), .. value]).ConfigureAwait(false);
            return;
        }
        for (int at = 0; value.Length > at; at += Mtu - 5)
        {
            byte[] part = value[at..Math.Min(value.Length, at + Mtu - 5)];
            await AskSecurely([PrepareWrite, (byte)attribute, (byte)(attribute >> 8), (byte)at, (byte)(at >> 8), .. part]).ConfigureAwait(false);
        }
        await Ask(ExecuteWrite, 1).ConfigureAwait(false);
    }

    /// <summary>Writes an attribute without an answer.</summary>
    public void WriteWithoutResponse(ushort attribute, byte[] value)
    {
        if (Open)
        {
            host.SendData(handle, 4, [WriteCommand, (byte)attribute, (byte)(attribute >> 8), .. value.AsSpan(0, Math.Min(value.Length, Mtu - 3))]);
        }
    }

    /// <summary>Asks for a characteristic's notifications (or indications, if it has only those), or no more of them.</summary>
    public Task Subscribe(BleCharacteristic characteristic, bool on)
    {
        var configuration = characteristic.Descriptors.FirstOrDefault(descriptor => Configuration == descriptor.Uuid);
        byte wanted = !on ? (byte)0 : 0 != (characteristic.Properties & BleProperties.Notify) ? (byte)1 : (byte)2;
        return null == configuration ? Task.CompletedTask : Write(configuration.Handle, [wanted, 0]);
    }

    // Security: legacy Just Works pairing, as the one that begins it.

    /// <summary>Encrypts the connection.</summary>
    public Task Pair()
    {
        if (null == pairing)
        {
            pairing = new TaskCompletionSource();
            // Pairing Request: no input or output, no out-of-band data, no bonding, keys of 16 bytes, no keys to give.
            pairingRequest = [0x01, 0x03, 0x00, 0x00, 0x10, 0x00, 0x00];
            host.SendData(handle, 6, pairingRequest);
        }
        return pairing.Task;
    }

    private void Security(byte[] packet)
    {
        if (null == pairing)
        {
            if (0x0B == packet[0]) // Security Request: the board wants encryption
            {
                _ = Pair().ContinueWith(_ => { }, TaskScheduler.Default);
            }
            return;
        }
        switch (packet[0])
        {
            case 0x02 when 7 == packet.Length:
                pairingResponse = packet;
                ownRandom = RandomNumberGenerator.GetBytes(16);
                host.SendData(handle, 6, [0x03, .. Confirm(ownRandom)]);
                break;
            case 0x03 when 17 == packet.Length:
                peerConfirm = packet[1..];
                host.SendData(handle, 6, [0x04, .. ownRandom]);
                break;
            case 0x04 when 17 == packet.Length:
                byte[] peerRandom = packet[1..];
                if (!Confirm(peerRandom).AsSpan().SequenceEqual(peerConfirm))
                {
                    host.SendData(handle, 6, [0x05, 0x04]);
                    Fail("the confirm value does not match");
                    break;
                }
                // s1: the lower halves of both random numbers, encrypted with the temporary key, which is 0 for Just Works.
                byte[] key = BleController.Encrypt(new byte[16], [.. ownRandom[..8], .. peerRandom[..8]]);
                host.Command(0x2019, [(byte)handle, (byte)(handle >> 8), .. new byte[10], .. key]);
                break;
            case 0x05: Fail($"it refused, with reason 0x{packet[1]:x2}"); break;
        }
    }

    // c1: the random number, exclusive or the two pairing commands and the address types, encrypted; that exclusive or the two
    // addresses, encrypted again.
    private byte[] Confirm(byte[] random)
    {
        byte[] first = [0 == host.Address.Type ? (byte)0 : (byte)1, Peer.Type, .. pairingRequest, .. pairingResponse];
        byte[] second = [.. Peer.Bytes, .. host.Address.Bytes, 0, 0, 0, 0];
        byte[] once = BleController.Encrypt(new byte[16], [.. random.Zip(first, (a, b) => (byte)(a ^ b))]);
        return BleController.Encrypt(new byte[16], [.. once.Zip(second, (a, b) => (byte)(a ^ b))]);
    }

    private void Fail(string why)
    {
        var failed = pairing;
        pairing = null;
        failed?.TrySetException(new IOException($"Pairing with the Bluetooth device failed: {why}."));
    }

    internal void EncryptionChanged(bool on)
    {
        Encrypted = on;
        if (on)
        {
            pairing?.TrySetResult();
        }
        else
        {
            Fail("the connection was not encrypted");
        }
    }
}
