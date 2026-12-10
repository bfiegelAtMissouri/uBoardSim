// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/uart.rs, usb_serial_jtag.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and
// Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A UART: transmitted bytes go to the host at once (the transmitter reads as idle: its FIFO count is 0 and
/// TXFIFO_EMPTY and TX_DONE stay raised), and host bytes enter the 128-byte receive FIFO. RXFIFO_FULL is a level that
/// follows the FIFO count against the threshold, and RXFIFO_TOUT is raised while the FIFO holds bytes (with no idle
/// delay). The register map is the ESP32-S3's; the ESP32-S2 reaches it through an offset map, and its autobaud enable
/// is elsewhere (<see cref="AutobaudControl"/>).
/// </summary>
public sealed class Uart : IEspDevice
{
    /// <summary>The register and bit that enable baud rate detection: the ESP32-S3's CONF0 AUTOBAUD_EN (bit 27) by
    /// default; the ESP32-S2's is AUTOBAUD_EN (bit 0) of its AUTOBAUD register.</summary>
    public (uint Offset, uint Mask) AutobaudControl { get; init; } = (0x20, 1u << 27);

    /// <summary>The field of CONF1 that holds RXFIFO_FULL_THRHD: the ESP32-S3's bits 0 to 9 by default; the
    /// ESP32-S2's are bits 0 to 8, with TXFIFO_EMPTY_THRHD from bit 9.</summary>
    public uint ReceiveThresholdMask { get; init; } = 0x3FF;

    const int ReceiveFifoSize = 128;
    const uint RxFifoFull = 1u << 0;
    const uint TxFifoEmpty = 1u << 1;
    const uint RxFifoOverflow = 1u << 4;
    const uint BreakDetected = 1u << 7;
    const uint RxFifoTimeout = 1u << 8;
    const uint TxDone = 1u << 14;
    const uint AlwaysRaised = TxFifoEmpty | TxDone;
    const uint RxFifoReset = 1u << 17;
    const uint AutobaudRegisters = 0x28;

    readonly RegRam ram = new();
    readonly Queue<byte> receive = new();
    uint edges;

    /// <summary>The bytes the program has sent, in order.</summary>
    public readonly List<byte> Transmitted = [];

    public uint InterruptRaw = AlwaysRaised;
    public uint InterruptEnable;

    /// <summary>Called with each byte the program sends.</summary>
    public Action<byte>? Transmit;

    /// <summary>Called after the host has sent bytes or a break (true), for a bridge that takes the received bytes.
    /// </summary>
    public Action<bool>? Received;

    /// <summary>Sends a byte, as a write to the FIFO register does.</summary>
    public void Send(byte value)
    {
        Transmitted.Add(value);
        Transmit?.Invoke(value);
    }

    /// <summary>Takes all the bytes in the receive FIFO.</summary>
    public byte[] TakeReceived()
    {
        byte[] bytes = receive.ToArray();
        receive.Clear();
        InterruptRaw &= ~(RxFifoFull | RxFifoTimeout);
        return bytes;
    }

    /// <summary>The host holds the line low for longer than a frame: BRK_DET.</summary>
    public void HostBreak()
    {
        InterruptRaw |= BreakDetected;
        Received?.Invoke(true);
    }

    /// <summary>Bytes from the host into the receive FIFO; what does not fit is dropped and flagged RXFIFO_OVF.</summary>
    public void HostInput(ReadOnlySpan<byte> data)
    {
        if (AutobaudOn) edges = Math.Min(0x3FF, edges + 9 * (uint)data.Length);
        foreach (byte b in data)
        {
            if (ReceiveFifoSize <= receive.Count)
            {
                InterruptRaw |= RxFifoOverflow;
                break;
            }
            receive.Enqueue(b);
        }
        RefreshReceive();
        Received?.Invoke(false);
    }

    bool AutobaudOn => 0 != (ram.Read(AutobaudControl.Offset) & AutobaudControl.Mask);

    int Threshold => Math.Max(1, (int)(ram.Read(0x24) & ReceiveThresholdMask));

    void RefreshReceive()
    {
        if (receive.Count >= Threshold) InterruptRaw |= RxFifoFull;
        if (0 != receive.Count) InterruptRaw |= RxFifoTimeout;
    }

    /// <summary>One bit time at 115200 baud in UART core-clock cycles, less one, for the ROM's baud rate detection.
    /// </summary>
    uint AutobaudPulse
    {
        get
        {
            uint clock = ram.Read(0x78);
            uint source = ((clock >> 20) & 3) switch { 2 => 17_500_000u, 3 => 40_000_000u, _ => 80_000_000u };
            uint core = source / (((clock >> 12) & 255) + 1);
            return Math.Min(0xFFF, Math.Max(1, core / 115_200) - 1);
        }
    }

    /// <summary>
    /// The time one 10-bit character takes at the programmed baud rate: the clock CLK_CONF selects (SCLK_SEL 1 the
    /// 80 MHz APB clock, 2 the 17.5 MHz RC clock, 3 the 40 MHz crystal) divided by SCLK_DIV_NUM + 1, then by CLKDIV
    /// plus CLKDIV_FRAG / 16. Before the program sets CLKDIV, 115200 baud.
    /// </summary>
    public double CharacterSeconds
    {
        get
        {
            uint clock = ram.Read(0x78), divider = ram.Read(0x14);
            double source = ((clock >> 20) & 3) switch { 2 => 17_500_000, 3 => 40_000_000, _ => 80_000_000 };
            double core = source / (((clock >> 12) & 255) + 1);
            double divisor = (divider & 0xFFF) + ((divider >> 20) & 0xF) / 16.0;
            return 10 * (0 < divisor ? divisor / core : 1.0 / 115_200);
        }
    }

    public uint Read(uint offset)
    {
        if (AutobaudRegisters <= offset && AutobaudRegisters + 8 >= offset)
        {
            if (AutobaudRegisters + 8 == offset) return edges;
            return AutobaudOn || 0 < edges ? AutobaudPulse : ram.Read(offset);
        }
        switch (offset)
        {
            case 0x0:
            {
                uint b = receive.TryDequeue(out byte value) ? value : 0u;
                if (receive.Count < Threshold) InterruptRaw &= ~RxFifoFull;
                return b;
            }
            case 0x4: return InterruptRaw;
            case 0x8: return InterruptRaw & InterruptEnable;
            case 0xC: return InterruptEnable;
            case 0x1C: return 0xE000_C000 | ((uint)receive.Count & 0x3FF);
            default: return ram.Read(offset);
        }
    }

    public WriteEffect Write(uint offset, uint value)
    {
        if (AutobaudControl.Offset == offset && 0 != (value & AutobaudControl.Mask) && !AutobaudOn) edges = 0;
        switch (offset)
        {
            case 0x0:
                Send((byte)value);
                break;
            case 0xC: InterruptEnable = value; break;
            case 0x10:
                InterruptRaw &= ~value | AlwaysRaised;
                RefreshReceive();
                break;
            case 0x20:
                if (0 != (value & RxFifoReset)) receive.Clear();
                ram.Set(offset, value);
                break;
            case 0x24:
                ram.Set(offset, value);
                RefreshReceive();
                break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public ulong InterruptSources => 0 != (InterruptRaw & InterruptEnable) ? 1ul : 0ul;
}

/// <summary>
/// The USB Serial/JTAG controller with a host connected: a start-of-frame interrupt every 1/4000 s of CPU time, the
/// transmit FIFO flushed to the host at 64 bytes or WR_DONE, and host bytes delivered as 64-byte packets, one
/// SERIAL_OUT_RECV_PKT interrupt per packet.
/// </summary>
public sealed class UsbSerialJtag : IEspDevice
{
    const int PacketSize = 64;
    readonly RegRam ram = new();
    readonly ulong sofPeriod;
    ulong sofCycles;
    readonly List<byte> transmitFifo = [];
    readonly Queue<byte> receive = new();
    readonly Queue<byte[]> receivePackets = new();
    uint interruptRaw;
    uint interruptEnable;
    uint conf0;

    public bool Connected = true;

    /// <summary>The bytes the program has sent to the host, in order.</summary>
    public readonly List<byte> Transmitted = [];

    /// <summary>Called with each packet of bytes the program sends.</summary>
    public Action<byte[]>? Transmit;

    public UsbSerialJtag(ulong cpuHz) => sofPeriod = cpuHz / 4000;

    public ClockDomain? Clock => ClockDomain.Cpu;

    public void Tick(ulong cycles)
    {
        if (!Connected) return;
        sofCycles += cycles;
        if (sofCycles >= sofPeriod)
        {
            sofCycles -= sofPeriod;
            interruptRaw |= 1u << 1;
        }
    }

    public void HostInput(ReadOnlySpan<byte> data)
    {
        for (int i = 0; data.Length > i; i += PacketSize)
            receivePackets.Enqueue(data.Slice(i, Math.Min(PacketSize, data.Length - i)).ToArray());
        PresentPacket();
    }

    void PresentPacket()
    {
        if (0 != receive.Count || !receivePackets.TryDequeue(out byte[]? packet)) return;
        foreach (byte b in packet) receive.Enqueue(b);
        interruptRaw |= 1u << 2;
    }

    void Flush()
    {
        byte[] packet = transmitFifo.ToArray();
        Transmitted.AddRange(packet);
        transmitFifo.Clear();
        interruptRaw |= 1u << 3;
        Transmit?.Invoke(packet);
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x0:
            {
                uint b = receive.TryDequeue(out byte value) ? value : 0u;
                PresentPacket();
                return b;
            }
            case 0x4: return (1u << 1) | (0 == receive.Count ? 0 : 1u << 2);
            case 0x8: return interruptRaw;
            case 0xC: return interruptRaw & interruptEnable;
            case 0x10: return interruptEnable;
            case 0x18: return conf0;
            default: return ram.Read(offset);
        }
    }

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0:
                transmitFifo.Add((byte)value);
                if (PacketSize <= transmitFifo.Count) Flush();
                break;
            case 0x4:
                if (0 != (value & 1)) Flush();
                break;
            case 0x10: interruptEnable = value; break;
            case 0x14: interruptRaw &= ~value; break;
            case 0x18: conf0 = value; break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;
}
