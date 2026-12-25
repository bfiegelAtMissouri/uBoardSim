// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.1 (USB); RP2350 Datasheet, section 12.7 (USB); USB 2.0 Specification,
// chapter 9; USB CDC PSTN Subclass 1.2, section 6.3.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The USB controller in device mode, as seen from its registers and its 4 KB of DPRAM (the setup packet, the
/// endpoint and buffer control words, and the data buffers). The other end of the cable is <see cref="UsbHost"/>,
/// which calls <see cref="Setup"/>, <see cref="In"/>, and <see cref="Out"/> one transaction at a time: a buffer that
/// software has made available (and, for IN, full) is taken, its buffer control word updated as the hardware would
/// (AVAILABLE and FULL, the length received), BUFF_STATUS raised (per buffer or per double buffer, as the endpoint
/// control word asks), and the buffer selector moved on for a double-buffered endpoint; otherwise the transaction is
/// NAKed, or STALLed when the buffer control word (and, for endpoint 0, EP_STALL_ARM) says so. The host also raises
/// the bus reset and SOF. Host mode, data toggle checking, and the bus's electrical states are not modeled.
/// </summary>
public sealed class UsbController : IRpAtomicDevice, IRpReadEffects
{
    /// <summary>Atomic writes: to the write-one-to-clear registers (SIE_STATUS, BUFF_STATUS, EP_ABORT_DONE) any alias
    /// clears the bits written, as a write of 1 does; the other registers take the set, clear, or XOR.</summary>
    public void WriteAtomic(uint offset, uint value, int alias)
    {
        if (0 == alias || 0x50 == offset || 0x58 == offset || 0x64 == offset)
        {
            Write(offset, value);
            return;
        }
        uint current = Read(offset);
        Write(offset, 1 == alias ? current ^ value : 2 == alias ? current | value : current & ~value);
    }

    const uint BufferFull = 0x8000, BufferLast = 0x4000, BufferSelect = 0x1000, BufferStall = 0x0800,
        BufferAvailable = 0x0400, LengthMask = 0x3FF;
    const int IntrBuffStatus = 4, IntrBusReset = 12, IntrDevConnDis = 13, IntrDevSuspend = 14, IntrDevResume = 15,
        IntrSetupReq = 16, IntrDevSof = 17, IntrAbortDone = 18, IntrVbusDetect = 11, IntrTransComplete = 3;
    readonly byte[] dpram;
    readonly bool rp2350;
    readonly Dictionary<uint, uint> other = [];
    uint addressEndpoint, mainControl, sieControl, sieStatus = 1, buffStatus, abort, abortDone, stallArm, muxing,
        power, intEnable, intForce, sofNumber;
    bool sofPending;
    readonly int[] nextBuffer = new int[32];

    public UsbController(byte[] dpram, bool rp2350)
    {
        this.dpram = dpram;
        this.rp2350 = rp2350;
    }

    public bool ReadHasEffects(uint offset) => 0x48 == offset;

    /// <summary>Whether the device has its pull-up on with the controller enabled: plugged in, as the host sees it.
    /// </summary>
    public bool Attached => 0 != (mainControl & 1) && 0 == (mainControl & 2) && 0 != (sieControl & (1u << 16));

    /// <summary>The device address software set.</summary>
    public int Address => (int)(addressEndpoint & 0x7F);

    uint RawInterrupts
    {
        get
        {
            uint value = 0;
            if (0 != buffStatus) value |= 1u << IntrBuffStatus;
            if (0 != (sieStatus & (1u << 19))) value |= 1u << IntrBusReset;
            if (0 != (sieStatus & (1u << 17))) value |= 1u << IntrSetupReq;
            if (0 != (sieStatus & (1u << 18))) value |= 1u << IntrTransComplete;
            if (0 != (sieStatus & (1u << 4))) value |= 1u << IntrDevSuspend;
            if (0 != (sieStatus & (1u << 11))) value |= 1u << IntrDevResume;
            if (0 != (sieStatus & 1)) value |= 1u << IntrVbusDetect;
            if (sofPending) value |= 1u << IntrDevSof;
            if (0 != abortDone) value |= 1u << IntrAbortDone;
            return value;
        }
    }

    public bool Interrupt => 0 != ((RawInterrupts | intForce) & intEnable);

    uint Word(int offset) => BitConverter.ToUInt32(dpram, offset);
    void SetWord(int offset, uint value) => BitConverter.TryWriteBytes(dpram.AsSpan(offset), value);

    /// <summary>The host's bus reset: the device sees BUS_RESET.</summary>
    public void BusReset()
    {
        sieStatus |= 1u << 19;
        Array.Clear(nextBuffer);
    }

    /// <summary>A start of frame, each millisecond while the bus is active.</summary>
    public void StartOfFrame()
    {
        sofNumber = (sofNumber + 1) & 0x7FF;
        sofPending = true;
    }

    /// <summary>A SETUP transaction to endpoint 0: the 8 bytes go to the start of DPRAM and SETUP_REC is set.
    /// </summary>
    public void Setup(ReadOnlySpan<byte> packet)
    {
        packet[..8].CopyTo(dpram);
        sieStatus |= 1u << 17;
        nextBuffer[0] = nextBuffer[1] = 0;
    }

    /// <summary>The outcome of a transaction.</summary>
    public enum Handshake
    {
        Ack,
        Nak,
        Stall,
    }

    int BufferControlOffset(int endpoint, bool fromHost) => 0x80 + 8 * endpoint + (fromHost ? 4 : 0);

    /// <summary>The DPRAM offset of an endpoint's data buffer and whether it is double-buffered, with its interrupt
    /// mode.</summary>
    (int Address, bool Double, bool PerDouble) Buffer(int endpoint, bool fromHost)
    {
        if (0 == endpoint) return (0x100, false, false);
        uint control = Word(8 * endpoint + (fromHost ? 4 : 0));
        return ((int)(control & 0xFFC0), 0 != (control & (1u << 30)), 0 != (control & (1u << 28)));
    }

    bool EndpointEnabled(int endpoint, bool fromHost) =>
        0 == endpoint || 0 != (Word(8 * endpoint + (fromHost ? 4 : 0)) & 0x8000_0000);

    /// <summary>Takes the buffer selector reset (SEL) software wrote, and returns the half of the buffer control
    /// word for the selected buffer.</summary>
    (int Slot, uint Half, uint Control) SelectedBuffer(int endpoint, bool fromHost)
    {
        int index = 2 * endpoint + (fromHost ? 1 : 0);
        int at = BufferControlOffset(endpoint, fromHost);
        uint control = Word(at);
        if (0 != (control & BufferSelect))
        {
            control &= ~BufferSelect;
            SetWord(at, control);
            nextBuffer[index] = 0;
        }
        int slot = nextBuffer[index];
        return (slot, 0 == slot ? control & 0xFFFF : control >> 16, control);
    }

    bool Stalled(int endpoint, bool fromHost, uint control)
    {
        if (0 == (control & BufferStall)) return false;
        if (0 != endpoint) return true;
        return 0 != (stallArm & (fromHost ? 2u : 1u));
    }

    void Complete(int endpoint, bool fromHost, int slot, uint half, uint control, bool doubleBuffered, bool perDouble)
    {
        int at = BufferControlOffset(endpoint, fromHost);
        control = 0 == slot ? (control & 0xFFFF_0000) | half : (control & 0xFFFF) | (half << 16);
        SetWord(at, control);
        int index = 2 * endpoint + (fromHost ? 1 : 0);
        bool interrupt = !doubleBuffered || !perDouble || 1 == slot || 0 != (half & BufferLast);
        if (doubleBuffered) nextBuffer[index] ^= 1;
        if (interrupt) buffStatus |= 1u << index;
    }

    /// <summary>An IN transaction: the device's next packet on <paramref name="endpoint"/>, or a NAK or STALL.
    /// </summary>
    public Handshake In(int endpoint, out byte[] data)
    {
        data = [];
        if (!EndpointEnabled(endpoint, false)) return Handshake.Nak;
        var (slot, half, control) = SelectedBuffer(endpoint, false);
        if (Stalled(endpoint, false, control)) return Handshake.Stall;
        if (0 == (half & BufferAvailable) || 0 == (half & BufferFull)) return Handshake.Nak;
        var (address, doubleBuffered, perDouble) = Buffer(endpoint, false);
        int length = (int)(half & LengthMask);
        int start = address + 64 * slot;
        data = dpram.AsSpan(start, Math.Min(length, dpram.Length - start)).ToArray();
        half &= ~(BufferAvailable | BufferFull);
        Complete(endpoint, false, slot, half, control, doubleBuffered, perDouble);
        return Handshake.Ack;
    }

    /// <summary>An OUT transaction carrying <paramref name="data"/> to <paramref name="endpoint"/>.</summary>
    public Handshake Out(int endpoint, ReadOnlySpan<byte> data)
    {
        if (!EndpointEnabled(endpoint, true)) return Handshake.Nak;
        var (slot, half, control) = SelectedBuffer(endpoint, true);
        if (Stalled(endpoint, true, control)) return Handshake.Stall;
        if (0 == (half & BufferAvailable) || 0 != (half & BufferFull)) return Handshake.Nak;
        var (address, doubleBuffered, perDouble) = Buffer(endpoint, true);
        int capacity = (int)(half & LengthMask);
        int length = Math.Min(data.Length, capacity);
        data[..length].CopyTo(dpram.AsSpan(address + 64 * slot));
        half = (half & ~(BufferAvailable | LengthMask)) | BufferFull | (uint)length;
        Complete(endpoint, true, slot, half, control, doubleBuffered, perDouble);
        return Handshake.Ack;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return addressEndpoint;
            case 0x40: return mainControl;
            case 0x48:
                sofPending = false;
                return sofNumber;
            case 0x4C: return sieControl;
            case 0x50: return sieStatus | (Attached ? 1u << 16 : 0) | (Attached ? 1u << 8 : 0);
            case 0x58: return buffStatus;
            case 0x5C: return 0;
            case 0x60: return abort;
            case 0x64: return abortDone;
            case 0x68: return stallArm;
            case 0x74: return muxing;
            case 0x78: return power;
            case 0x8C: return RawInterrupts;
            case 0x90: return intEnable;
            case 0x94: return intForce;
            case 0x98: return (RawInterrupts | intForce) & intEnable;
            default: return other.GetValueOrDefault(offset);
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00: addressEndpoint = value & 0xF_007F; break;
            case 0x40: mainControl = value; break;
            case 0x4C: sieControl = value; break;
            case 0x50:
                // VBUS_DETECTED, LINE_STATE, and SPEED are read-only; the event bits clear when 1 is written.
                sieStatus &= ~(value & 0xFF0F_0C10);
                break;
            case 0x58: buffStatus &= ~value; break;
            case 0x60:
                abort = value;
                abortDone |= value;
                break;
            case 0x64: abortDone &= ~value; break;
            case 0x68: stallArm = value & 3; break;
            case 0x74: muxing = value; break;
            case 0x78: power = value; break;
            case 0x90: intEnable = value; break;
            case 0x94: intForce = value; break;
            default: other[offset] = value; break;
        }
    }
}

/// <summary>
/// The computer at the other end of the USB cable. When the device attaches it resets the bus and enumerates it the
/// way an operating system does (the device descriptor, SET_ADDRESS, the configuration descriptor, the product and
/// manufacturer strings, SET_CONFIGURATION), then sends start-of-frame each millisecond. For each CDC ACM function in
/// the configuration (a USB serial port, such as pico-sdk's stdio over USB) it sets the line coding (115200 baud,
/// 8N1) and raises DTR and RTS, as a terminal opening the port does, then reads the function's bulk IN endpoint
/// (<see cref="SerialReceived"/>) and sends what <see cref="SendSerial"/> queues to its bulk OUT endpoint. Other
/// interfaces are configured and left alone, except that the IN endpoints of HID interfaces are read and their reports
/// passed to <see cref="HidReport"/>. It polls every 20 µs of emulated time while it has work and once a frame
/// otherwise; transfers are not timed by the bus's bit rate.
/// </summary>
public sealed class UsbHost
{
    const double PollMicroseconds = 20, FrameMicroseconds = 1000;
    UsbController? device;
    IEnumerator<bool>? script;
    double now, nextPoll, nextFrame;
    bool framing;
    readonly Queue<byte> serialOut = new();

    /// <summary>Whether a cable joins the host to the device. A program on a chip without one sees no host.</summary>
    public bool Cable { get; set; } = true;

    /// <summary>Called with the bytes each CDC ACM bulk IN packet carries.</summary>
    public Action<byte[]>? SerialReceived { get; set; }

    /// <summary>Called with each HID report: the interface number and the report's bytes.</summary>
    public Action<int, byte[]>? HidReport { get; set; }

    /// <summary>Called when the device has been configured, with its product string.</summary>
    public Action<string>? Configured { get; set; }

    /// <summary>The device descriptor of the attached device, once read.</summary>
    public byte[]? DeviceDescriptor { get; private set; }

    /// <summary>The configuration descriptor (with its interfaces and endpoints), once read.</summary>
    public byte[]? ConfigurationDescriptor { get; private set; }

    /// <summary>The device's product and manufacturer strings, once read.</summary>
    public string Product { get; private set; } = "";
    public string Manufacturer { get; private set; } = "";

    /// <summary>Whether the device is configured and its serial port open.</summary>
    public bool SerialOpen { get; private set; }

    /// <summary>Whether a device is attached and configured.</summary>
    public bool IsConfigured { get; private set; }

    /// <summary>Queues bytes for the device's CDC ACM bulk OUT endpoint.</summary>
    public void SendSerial(ReadOnlySpan<byte> data)
    {
        foreach (byte value in data) serialOut.Enqueue(value);
    }

    /// <summary>Whether the host has transfers under way, so the chip should not sleep long.</summary>
    public bool Busy => Cable && null != device && device.Attached && (!IsConfigured || 0 != serialOut.Count);

    /// <summary>Connects the host to the controller of a chip (or, after the chip rebuilt it, to the new one).
    /// </summary>
    public void Attach(UsbController controller)
    {
        device = controller;
        script = null;
        IsConfigured = SerialOpen = false;
        framing = false;
    }

    /// <summary>Advances the host by <paramref name="microseconds"/>.</summary>
    public void Tick(double microseconds)
    {
        if (null == device || !Cable) return;
        now += microseconds;
        if (!device.Attached)
        {
            if (null != script)
            {
                script = null;
                IsConfigured = SerialOpen = false;
                framing = false;
            }
            return;
        }
        script ??= Run(device).GetEnumerator();
        while (framing && now >= nextFrame)
        {
            device.StartOfFrame();
            nextFrame += FrameMicroseconds;
        }
        int polls = 0;
        while (now >= nextPoll && 64 > polls)
        {
            ++polls;
            double interval = IsConfigured && 0 == serialOut.Count ? FrameMicroseconds / 4 : PollMicroseconds;
            nextPoll = Math.Max(nextPoll + interval, now - 10 * interval);
            if (!script.MoveNext())
            {
                script = null;
                break;
            }
        }
    }

    double waitUntil;

    /// <summary>Waits <paramref name="microseconds"/> of emulated time.</summary>
    IEnumerable<bool> Wait(double microseconds)
    {
        waitUntil = now + microseconds;
        while (now < waitUntil) yield return true;
    }

    sealed class Transfer
    {
        public byte[] Data = [];
        public bool Stalled;
    }

    /// <summary>A control transfer on endpoint 0: SETUP, the data stage, and the status stage.</summary>
    IEnumerable<bool> Control(UsbController usb, byte requestType, byte request, ushort value, ushort index,
        byte[]? outData, int inLength, Transfer result)
    {
        ushort length = (ushort)(null != outData ? outData.Length : inLength);
        byte[] setup = [requestType, request, (byte)value, (byte)(value >> 8), (byte)index, (byte)(index >> 8),
            (byte)length, (byte)(length >> 8)];
        usb.Setup(setup);
        yield return true;
        var received = new List<byte>();
        if (0 != (requestType & 0x80))
        {
            while (received.Count < inLength)
            {
                var handshake = usb.In(0, out byte[] packet);
                if (UsbController.Handshake.Stall == handshake)
                {
                    result.Stalled = true;
                    yield break;
                }
                if (UsbController.Handshake.Ack == handshake)
                {
                    received.AddRange(packet);
                    if (64 > packet.Length) break;
                }
                yield return true;
            }
            // Status: a zero-length OUT.
            while (true)
            {
                var handshake = usb.Out(0, []);
                if (UsbController.Handshake.Nak != handshake) break;
                yield return true;
            }
        }
        else
        {
            for (int sent = 0; null != outData && sent < outData.Length;)
            {
                int chunk = Math.Min(64, outData.Length - sent);
                var handshake = usb.Out(0, outData.AsSpan(sent, chunk));
                if (UsbController.Handshake.Stall == handshake)
                {
                    result.Stalled = true;
                    yield break;
                }
                if (UsbController.Handshake.Ack == handshake) sent += chunk;
                yield return true;
            }
            // Status: a zero-length IN.
            while (true)
            {
                var handshake = usb.In(0, out _);
                if (UsbController.Handshake.Stall == handshake)
                {
                    result.Stalled = true;
                    yield break;
                }
                if (UsbController.Handshake.Ack == handshake) break;
                yield return true;
            }
        }
        result.Data = received.ToArray();
    }

    IEnumerable<bool> Run(UsbController usb)
    {
        // Debounce, then a 10 ms bus reset.
        foreach (bool step in Wait(10_000)) yield return step;
        usb.BusReset();
        foreach (bool step in Wait(10_000)) yield return step;
        framing = true;
        nextFrame = now;
        var device = new Transfer();
        foreach (bool step in Control(usb, 0x80, 6, 0x0100, 0, null, 64, device)) yield return step;
        foreach (bool step in Control(usb, 0x00, 5, 1, 0, null, 0, new Transfer())) yield return step;
        foreach (bool step in Wait(2_000)) yield return step;
        foreach (bool step in Control(usb, 0x80, 6, 0x0100, 0, null, 18, device)) yield return step;
        DeviceDescriptor = device.Data;
        var header = new Transfer();
        foreach (bool step in Control(usb, 0x80, 6, 0x0200, 0, null, 9, header)) yield return step;
        if (4 > header.Data.Length) yield break;
        int total = header.Data[2] | header.Data[3] << 8;
        var configuration = new Transfer();
        foreach (bool step in Control(usb, 0x80, 6, 0x0200, 0, null, total, configuration)) yield return step;
        ConfigurationDescriptor = configuration.Data;
        if (18 <= device.Data.Length)
        {
            var languages = new Transfer();
            foreach (bool step in Control(usb, 0x80, 6, 0x0300, 0, null, 255, languages)) yield return step;
            ushort language = 4 <= languages.Data.Length ? (ushort)(languages.Data[2] | languages.Data[3] << 8) : (ushort)0x409;
            foreach (var (index, product) in new[] { (device.Data[15], true), (device.Data[14], false) })
            {
                if (0 == index) continue;
                var text = new Transfer();
                foreach (bool step in Control(usb, 0x80, 6, (ushort)(0x0300 | index), language, null, 255, text)) yield return step;
                string value = 2 <= text.Data.Length ? System.Text.Encoding.Unicode.GetString(text.Data, 2, text.Data.Length - 2 & ~1) : "";
                if (product) Product = value;
                else Manufacturer = value;
            }
        }
        byte configurationValue = 5 < configuration.Data.Length ? configuration.Data[5] : (byte)1;
        foreach (bool step in Control(usb, 0x00, 9, configurationValue, 0, null, 0, new Transfer())) yield return step;
        var functions = Parse(configuration.Data);
        foreach (var function in functions.Where(f => f.Serial))
        {
            // SET_LINE_CODING: 115200 baud, 1 stop bit, no parity, 8 data bits; SET_CONTROL_LINE_STATE: DTR and RTS.
            byte[] coding = [0x00, 0xC2, 0x01, 0x00, 0, 0, 8];
            foreach (bool step in Control(usb, 0x21, 0x20, 0, (ushort)function.Interface, coding, 0, new Transfer())) yield return step;
            foreach (bool step in Control(usb, 0x21, 0x22, 3, (ushort)function.Interface, null, 0, new Transfer())) yield return step;
        }
        IsConfigured = true;
        SerialOpen = functions.Any(f => f.Serial);
        Configured?.Invoke(Product);
        while (true)
        {
            foreach (var function in functions)
            {
                if (0 != function.InEndpoint)
                {
                    var handshake = usb.In(function.InEndpoint, out byte[] packet);
                    if (UsbController.Handshake.Ack == handshake && 0 != packet.Length)
                    {
                        if (function.Serial) SerialReceived?.Invoke(packet);
                        else HidReport?.Invoke(function.Interface, packet);
                    }
                }
                if (function.Serial && 0 != function.OutEndpoint && 0 != serialOut.Count)
                {
                    byte[] chunk = serialOut.Take(Math.Min(64, serialOut.Count)).ToArray();
                    if (UsbController.Handshake.Ack == usb.Out(function.OutEndpoint, chunk))
                        for (int i = 0; chunk.Length > i; ++i) serialOut.Dequeue();
                }
            }
            yield return true;
        }
    }

    sealed record Function(int Interface, bool Serial, int InEndpoint, int OutEndpoint);

    /// <summary>The CDC ACM functions (their communication interface and the data interface's bulk endpoints) and
    /// the HID interfaces (their interrupt IN endpoint) of a configuration descriptor.</summary>
    static List<Function> Parse(byte[] descriptor)
    {
        var functions = new List<Function>();
        int communication = -1, currentClass = -1, currentInterface = -1, inEndpoint = 0, outEndpoint = 0;
        void Finish()
        {
            if (0x0A == currentClass && 0 <= communication)
            {
                functions.Add(new Function(communication, true, inEndpoint, outEndpoint));
                communication = -1;
            }
            else if (0x03 == currentClass && 0 != inEndpoint)
                functions.Add(new Function(currentInterface, false, inEndpoint, 0));
            inEndpoint = outEndpoint = 0;
        }
        for (int at = 0; descriptor.Length > at + 1 && 0 != descriptor[at];)
        {
            int length = descriptor[at], type = descriptor[at + 1];
            if (4 == type && at + 6 < descriptor.Length)
            {
                Finish();
                currentInterface = descriptor[at + 2];
                currentClass = descriptor[at + 5];
                if (0x02 == currentClass && 0x02 == descriptor[at + 6]) communication = currentInterface;
            }
            else if (5 == type && at + 3 < descriptor.Length)
            {
                int address = descriptor[at + 2], attributes = descriptor[at + 3] & 3;
                bool bulk = 2 == attributes, interrupt = 3 == attributes;
                if (0x0A == currentClass && bulk)
                {
                    if (0 != (address & 0x80)) inEndpoint = address & 0xF;
                    else outEndpoint = address & 0xF;
                }
                else if (0x03 == currentClass && interrupt && 0 != (address & 0x80)) inEndpoint = address & 0xF;
            }
            at += length;
        }
        Finish();
        return functions;
    }
}
