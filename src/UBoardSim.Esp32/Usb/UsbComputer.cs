// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Enumeration follows esp32sim (esp-soc/src/usb_host.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

using System.Buffers.Binary;
using System.Text;
using UBoardSim.Components.Storage;

namespace UBoardSim.Esp32.Usb;

/// <summary>
/// A computer the device is plugged into, with a terminal open on the device's USB serial port and its USB drive
/// mounted. It powers the cable, enumerates the device, and finds its CDC-ACM serial interface and its mass storage
/// interface (bulk-only transport, SCSI commands). On the serial port it raises DTR and RTS (which is how a terminal
/// program says it is connected), polls the bulk IN endpoint for output, and sends what is typed. The drive is read
/// and changed through <see cref="ReadDrive"/> and <see cref="EditDrive"/>: the computer reads the whole drive, and
/// after an edit writes back the blocks that changed, as an editor saving a file does. If the device disconnects (it
/// rebooted), the computer enumerates it again.
/// </summary>
public sealed class UsbComputer : UsbHostPort
{
    const byte GetDescriptor = 6, SetAddress = 5, SetConfiguration = 9;
    const byte DescriptorConfiguration = 2, DescriptorDevice = 1, DescriptorInterface = 4, DescriptorEndpoint = 5;
    const byte CdcSetLineCoding = 0x20, CdcSetControlLineState = 0x22;
    const byte ScsiTestUnitReady = 0x00, ScsiRequestSense = 0x03, ScsiInquiry = 0x12, ScsiReadCapacity = 0x25,
        ScsiRead10 = 0x28, ScsiWrite10 = 0x2A;
    const uint CommandSignature = 0x4342_5355, StatusSignature = 0x5342_5355;
    const ulong PollTimeoutNs = 2_000_000;
    const int BlocksPerCommand = 64;

    readonly Queue<byte> typed = new();
    readonly Queue<(Action<FatVolume> Use, bool Write, Action<bool>? Done)> driveRequests = new();
    uint tag;

    /// <summary>Called with each block of bytes the device sends on its serial port.</summary>
    public Action<byte[]>? Received { get; set; }

    /// <summary>The serial interface is configured and DTR is raised.</summary>
    public bool Open { get; private set; }

    /// <summary>The device has a mass storage interface that answered READ CAPACITY.</summary>
    public bool DriveMounted { get; private set; }

    /// <summary>A drive request is queued or in progress.</summary>
    public bool DriveBusy => 0 < driveRequests.Count;

    /// <summary>The device's interfaces from its configuration descriptor.</summary>
    public List<(int Number, int Class, int Subclass, int Protocol)> Interfaces { get; } = [];

    public void Type(string text)
    {
        foreach (byte b in Encoding.UTF8.GetBytes(text)) typed.Enqueue(b);
    }

    public void Type(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) typed.Enqueue(b);
    }

    /// <summary>Reads the whole drive and calls <paramref name="use"/> with its file system, then
    /// <paramref name="done"/> with whether it worked. Changes <paramref name="use"/> makes are not written.</summary>
    public void ReadDrive(Action<FatVolume> use, Action<bool>? done = null) => driveRequests.Enqueue((use, false, done));

    /// <summary>Reads the whole drive, calls <paramref name="edit"/> to change its file system, and writes the blocks
    /// that changed; then calls <paramref name="done"/> with whether it worked.</summary>
    public void EditDrive(Action<FatVolume> edit, Action<bool>? done = null) => driveRequests.Enqueue((edit, true, done));

    sealed record Endpoints(byte In, byte Out, int MaxPacket);

    sealed class Device
    {
        public int Mps0, SerialControlInterface = -1, StorageInterface = -1;
        public Endpoints? Serial, Storage;
        public uint BlockCount;
        public int BlockSize;
    }

    /// <summary>The serial port and the drive are gone, and with them what was typed but not sent; requests for the drive wait for the next
    /// cable.</summary>
    public override void Unplugged()
    {
        base.Unplugged();
        Open = false;
        DriveMounted = false;
        typed.Clear();
    }

    protected override IEnumerable<Wait> Routine()
    {
        yield return Submit(new UsbRequest(UsbRequestKind.Attach));
        while (true)
        {
            Open = false;
            DriveMounted = false;
            while (!Link!.Connected) yield return Sleep(1_000_000);
            Say("device connected");
            ulong settle = Link.ChangeAt + Ticks(100_000_000);
            if (settle > Link.Now) yield return new Wait(settle, false);
            var device = new Device();
            bool configured = false;
            foreach (var step in Enumerate(device, () => configured = true)) yield return step;
            if (!configured)
            {
                // Enumeration failed: wait for the device to disconnect, or try again in a second.
                for (int i = 0; 1000 > i && Link.Connected; ++i) yield return Sleep(1_000_000);
                continue;
            }
            if (null != device.Serial)
            {
                Open = true;
                Say("serial port open");
            }
            while (Link.Connected)
            {
                if (0 < driveRequests.Count)
                {
                    var (use, write, done) = driveRequests.Peek();
                    bool worked = false;
                    foreach (var step in DriveRequest(device, use, write, ok => worked = ok)) yield return step;
                    driveRequests.Dequeue();
                    done?.Invoke(worked);
                    if (!Link.Connected) break;
                }
                if (device.Serial is not { } serial)
                {
                    yield return Sleep(1_000_000);
                    continue;
                }
                if (0 < typed.Count)
                {
                    var chunk = new byte[Math.Min(typed.Count, serial.MaxPacket)];
                    for (int i = 0; chunk.Length > i; ++i) chunk[i] = typed.Dequeue();
                    yield return Submit(UsbRequest.BulkOut(serial.Out, chunk, serial.MaxPacket), 100_000_000);
                    if (UsbOutcome.Done != Last!.Outcome && UsbOutcome.Cancelled != Last.Outcome) break;
                }
                yield return Submit(UsbRequest.BulkIn(serial.In, serial.MaxPacket, serial.MaxPacket), PollTimeoutNs);
                if (UsbOutcome.Done == Last!.Outcome)
                {
                    if (0 < Last.Data.Length) Received?.Invoke(Last.Data);
                }
                else if (UsbOutcome.Cancelled != Last.Outcome) break;
            }
            Say("device disconnected");
        }
    }

    Wait Control(byte[] setup, byte[]? data, int maxPacket) =>
        Submit(UsbRequest.Control(setup, data, maxPacket), 5_000_000_000);

    IEnumerable<Wait> Enumerate(Device device, Action configured)
    {
        yield return Submit(new UsbRequest(UsbRequestKind.Reset));
        if (UsbOutcome.Done != Last!.Outcome) { Say($"reset failed: {Last.Outcome}"); yield break; }
        yield return Sleep(10_000_000);
        yield return Control(SetupPacket(0x80, GetDescriptor, DescriptorDevice << 8, 0, 64), null, 64);
        if (UsbOutcome.Done != Last.Outcome || 8 > Last.Data.Length) { Say($"device descriptor failed: {Last.Outcome}"); yield break; }
        int mps0 = device.Mps0 = Last.Data[7];
        yield return Control(SetupPacket(0x00, SetAddress, 1, 0, 0), null, mps0);
        if (UsbOutcome.Done != Last.Outcome) { Say($"set address failed: {Last.Outcome}"); yield break; }
        yield return Sleep(2_000_000);
        yield return Control(SetupPacket(0x80, GetDescriptor, DescriptorDevice << 8, 0, 18), null, mps0);
        if (UsbOutcome.Done != Last.Outcome || 18 > Last.Data.Length) { Say($"device descriptor failed: {Last.Outcome}"); yield break; }
        var descriptor = Last.Data;
        Say($"device {descriptor[8] | descriptor[9] << 8:x4}:{descriptor[10] | descriptor[11] << 8:x4}, EP0 {mps0} bytes");
        yield return Control(SetupPacket(0x80, GetDescriptor, DescriptorConfiguration << 8, 0, 9), null, mps0);
        if (UsbOutcome.Done != Last.Outcome || 9 > Last.Data.Length) { Say($"configuration failed: {Last.Outcome}"); yield break; }
        int total = Last.Data[2] | Last.Data[3] << 8;
        yield return Control(SetupPacket(0x80, GetDescriptor, DescriptorConfiguration << 8, 0, total), null, mps0);
        if (UsbOutcome.Done != Last.Outcome || total > Last.Data.Length) { Say($"configuration failed: {Last.Outcome}"); yield break; }
        var config = Last.Data;
        ParseConfiguration(config, device);
        Say("interfaces " + string.Join(" ", Interfaces.Select(f => $"{f.Number}:{f.Class:x2}/{f.Subclass:x2}/{f.Protocol:x2}")));
        yield return Control(SetupPacket(0x00, SetConfiguration, config[5], 0, 0), null, mps0);
        if (UsbOutcome.Done != Last.Outcome) { Say($"set configuration failed: {Last.Outcome}"); yield break; }
        Link!.ResetToggles();
        if (0 <= device.SerialControlInterface && null != device.Serial)
        {
            // 115200 baud, 1 stop bit, no parity, 8 data bits; then DTR and RTS.
            byte[] lineCoding = [0x00, 0xC2, 0x01, 0x00, 0, 0, 8];
            yield return Control(SetupPacket(0x21, CdcSetLineCoding, 0, device.SerialControlInterface, 7), lineCoding, mps0);
            yield return Control(SetupPacket(0x21, CdcSetControlLineState, 3, device.SerialControlInterface, 0), null, mps0);
        }
        else device.Serial = null;
        configured();
    }

    void ParseConfiguration(byte[] config, Device device)
    {
        Interfaces.Clear();
        int currentClass = -1, currentNumber = -1;
        for (int i = config[0]; i + 2 <= config.Length && 2 <= config[i]; i += config[i])
        {
            if (DescriptorInterface == config[i + 1] && 9 <= config[i])
            {
                currentNumber = config[i + 2];
                currentClass = config[i + 5];
                Interfaces.Add((currentNumber, config[i + 5], config[i + 6], config[i + 7]));
                if (0x02 == currentClass && 0x02 == config[i + 6] && 0 > device.SerialControlInterface)
                    device.SerialControlInterface = currentNumber;
                // Mass storage, SCSI transparent command set, bulk-only transport.
                if (0x08 == currentClass && 0x06 == config[i + 6] && 0x50 == config[i + 7] && 0 > device.StorageInterface)
                    device.StorageInterface = currentNumber;
            }
            else if (DescriptorEndpoint == config[i + 1] && 7 <= config[i] && 2 == (config[i + 3] & 3))
            {
                byte address = config[i + 2];
                int maxPacket = (config[i + 4] | config[i + 5] << 8) & 0x7FF;
                if (0x0A == currentClass) device.Serial = Add(device.Serial, address, maxPacket);
                else if (0x08 == currentClass && currentNumber == device.StorageInterface)
                    device.Storage = Add(device.Storage, address, maxPacket);
            }
        }
    }

    static Endpoints Add(Endpoints? endpoints, byte address, int maxPacket)
    {
        var e = endpoints ?? new Endpoints(0, 0, Math.Max(8, maxPacket));
        if (0 != (address & 0x80)) return 0 == e.In ? e with { In = address } : e;
        return 0 == e.Out ? e with { Out = address } : e;
    }

    // Mass storage: one SCSI command in bulk-only transport is a command block wrapper on bulk OUT, the data, and a
    // command status wrapper on bulk IN.

    IEnumerable<Wait> Scsi(Endpoints storage, byte[] command, int dataLength, bool dataIn, byte[]? dataOut,
        Action<bool, byte[]> result)
    {
        var wrapper = new byte[31];
        BinaryPrimitives.WriteUInt32LittleEndian(wrapper, CommandSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(wrapper.AsSpan(4), ++tag);
        BinaryPrimitives.WriteUInt32LittleEndian(wrapper.AsSpan(8), (uint)dataLength);
        wrapper[12] = dataIn ? (byte)0x80 : (byte)0;
        wrapper[14] = (byte)command.Length;
        command.CopyTo(wrapper, 15);
        yield return Submit(UsbRequest.BulkOut(storage.Out, wrapper, storage.MaxPacket), 1_000_000_000);
        if (UsbOutcome.Done != Last!.Outcome) { result(false, []); yield break; }
        byte[] data = [];
        if (0 < dataLength && dataIn)
        {
            yield return Submit(UsbRequest.BulkIn(storage.In, dataLength, storage.MaxPacket), 5_000_000_000);
            if (UsbOutcome.Done != Last.Outcome && UsbOutcome.Stall != Last.Outcome) { result(false, []); yield break; }
            data = Last.Data;
        }
        else if (0 < dataLength && null != dataOut)
        {
            yield return Submit(UsbRequest.BulkOut(storage.Out, dataOut, storage.MaxPacket), 5_000_000_000);
            if (UsbOutcome.Done != Last.Outcome && UsbOutcome.Stall != Last.Outcome) { result(false, []); yield break; }
        }
        yield return Submit(UsbRequest.BulkIn(storage.In, 13, storage.MaxPacket), 5_000_000_000);
        if (UsbOutcome.Done != Last.Outcome || 13 != Last.Data.Length
            || StatusSignature != BinaryPrimitives.ReadUInt32LittleEndian(Last.Data))
        {
            result(false, []);
            yield break;
        }
        result(0 == Last.Data[12], data);
    }

    static byte[] Command10(byte operation, uint block, int count) =>
        [operation, 0, (byte)(block >> 24), (byte)(block >> 16), (byte)(block >> 8), (byte)block, 0, (byte)(count >> 8), (byte)count, 0];

    IEnumerable<Wait> Mount(Device device)
    {
        if (device.Storage is not { } storage) yield break;
        bool ok = false;
        byte[] data = [];
        void Result(bool success, byte[] bytes) => (ok, data) = (success, bytes);
        foreach (var w in Scsi(storage, [ScsiInquiry, 0, 0, 0, 36, 0], 36, true, null, Result)) yield return w;
        for (int attempt = 0; 50 > attempt; ++attempt)
        {
            foreach (var w in Scsi(storage, [ScsiTestUnitReady, 0, 0, 0, 0, 0], 0, false, null, Result)) yield return w;
            if (ok) break;
            // A failed command leaves sense data that the device keeps until it is read.
            foreach (var w in Scsi(storage, [ScsiRequestSense, 0, 0, 0, 18, 0], 18, true, null, Result)) yield return w;
            yield return Sleep(100_000_000);
            ok = false;
        }
        if (!ok) { Say("the drive is not ready"); yield break; }
        foreach (var w in Scsi(storage, [ScsiReadCapacity, 0, 0, 0, 0, 0, 0, 0, 0, 0], 8, true, null, Result)) yield return w;
        if (!ok || 8 > data.Length) { Say("READ CAPACITY failed"); yield break; }
        device.BlockCount = BinaryPrimitives.ReadUInt32BigEndian(data) + 1;
        device.BlockSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));
        DriveMounted = true;
        Say($"drive mounted: {device.BlockCount} blocks of {device.BlockSize} bytes");
    }

    IEnumerable<Wait> DriveRequest(Device device, Action<FatVolume> use, bool write, Action<bool> finished)
    {
        if (!DriveMounted)
            foreach (var w in Mount(device)) yield return w;
        if (!DriveMounted || device.Storage is not { } storage) { finished(false); yield break; }
        int blockSize = device.BlockSize;
        var image = new byte[(long)device.BlockCount * blockSize];
        bool ok = false;
        byte[] data = [];
        void Result(bool success, byte[] bytes) => (ok, data) = (success, bytes);
        for (uint block = 0; device.BlockCount > block; block += BlocksPerCommand)
        {
            int count = (int)Math.Min(BlocksPerCommand, device.BlockCount - block);
            foreach (var w in Scsi(storage, Command10(ScsiRead10, block, count), count * blockSize, true, null, Result))
                yield return w;
            if (!ok || count * blockSize != data.Length) { Say($"READ(10) at block {block} failed"); finished(false); yield break; }
            data.CopyTo(image, (long)block * blockSize);
        }
        var original = write ? (byte[])image.Clone() : image;
        bool used;
        try
        {
            use(FatVolume.OnDisk(image));
            used = true;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // The drive is full, or a path names a file where a folder must be: the drive is left as it was.
            Say("drive request failed: " + exception.Message);
            used = false;
        }
        if (!used) { finished(false); yield break; }
        if (!write) { finished(true); yield break; }
        int written = 0;
        for (uint block = 0; device.BlockCount > block;)
        {
            if (Same(original, image, block, blockSize)) { ++block; continue; }
            uint first = block;
            while (device.BlockCount > block && BlocksPerCommand > block - first && !Same(original, image, block, blockSize)) ++block;
            int count = (int)(block - first);
            var payload = image.AsSpan((int)(first * blockSize), count * blockSize).ToArray();
            foreach (var w in Scsi(storage, Command10(ScsiWrite10, first, count), payload.Length, false, payload, Result))
                yield return w;
            if (!ok) { Say($"WRITE(10) at block {first} failed"); finished(false); yield break; }
            written += count;
        }
        Say($"wrote {written} blocks");
        finished(true);
    }

    static bool Same(byte[] a, byte[] b, uint block, int blockSize) =>
        a.AsSpan((int)(block * blockSize), blockSize).SequenceEqual(b.AsSpan((int)(block * blockSize), blockSize));
}
