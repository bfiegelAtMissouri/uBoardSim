// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.2 (UART, an Arm PrimeCell PL011).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A PL011 UART. A byte written to UARTDR goes out at once (<see cref="Transmit"/>), so the transmit FIFO always
/// reads empty and never busy. The TX pin still shows each character bit by bit at the baud rate (IBRD and FBRD of
/// clk_peri), with the start bit, the data bits (WLEN), parity, and stop bits of UARTLCR_H, one character after
/// another, so another peripheral or a pin-level device can read it; characters written faster than the line can
/// carry them wait their turn on the pin. Received bytes (<see cref="Receive"/>) wait in a
/// 32-byte FIFO. The receive interrupt (RXRIS and RTRIS) is raised by each received byte, and the transmit interrupt
/// (TXRIS) by each transmitted one; UARTICR clears them.
/// </summary>
public sealed class Uart : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x00 == offset;

    static readonly uint[] Identification = [0x11, 0x10, 0x34, 0x00, 0x0D, 0xF0, 0x05, 0xB1];
    readonly Queue<byte> receive = new();
    readonly Queue<(ulong Start, ulong BitTime, int Bits, uint Pattern)> frames = new();
    ulong clock, lineFree;

    /// <summary>The level of the TX pin.</summary>
    public bool TxLine { get; private set; } = true;

    /// <summary>Whether characters are still being shifted out on the TX pin.</summary>
    public bool Shifting => 0 != frames.Count;
    readonly RegisterMemory registers = new((0x30, 0x300), (0x34, 0x12));
    uint raw;

    /// <summary>Called with each byte sent.</summary>
    public Action<byte>? Transmit { get; set; }

    /// <summary>Every byte sent.</summary>
    public List<byte> Transmitted { get; } = [];

    bool Enabled => 0 != (registers[0x30] & 1);

    /// <summary>The interrupt line: raw interrupts that UARTIMSC lets through.</summary>
    public bool Interrupt => 0 != (raw & registers[0x38]);

    /// <summary>The transmit DREQ: TXDMAE in UARTDMACR (the transmit FIFO always has room).</summary>
    public bool TransmitDreqReady => 0 != (registers[0x48] & 2);

    /// <summary>The receive DREQ: RXDMAE in UARTDMACR with data in the receive FIFO.</summary>
    public bool ReceiveDreqReady => 0 != (registers[0x48] & 1) && 0 != receive.Count;

    /// <summary>The bytes waiting in the receive FIFO.</summary>
    public int ReceiveCount => receive.Count;

    /// <summary>A byte arriving on RX; dropped (overrun) when the FIFO is full.</summary>
    public void Receive(byte value)
    {
        if (32 <= receive.Count) return;
        receive.Enqueue(value);
        raw |= 0x50;
    }

    /// <summary>Queues a character's bits for the TX pin, in sixty-fourths of a clk_peri cycle.</summary>
    void Schedule(byte value)
    {
        ulong divisor = 64UL * registers[0x24] + (registers[0x28] & 0x3F);
        if (0 == divisor || 4096 <= frames.Count) return;
        ulong bitTime = 16 * divisor;
        uint lineControl = registers[0x2C];
        int dataBits = 5 + (int)((lineControl >> 5) & 3);
        uint pattern = (uint)(value & ((1 << dataBits) - 1)) << 1;
        int bits = 1 + dataBits;
        if (0 != (lineControl & 2))
        {
            // EPS selects even parity, SPS a stuck parity bit (the inverse of EPS).
            bool even = 0 != (lineControl & 4);
            bool odd = 0 != (System.Numerics.BitOperations.PopCount((uint)value & ((1u << dataBits) - 1)) & 1);
            bool parity = 0 != (lineControl & 0x80) ? !even : even ? odd : !odd;
            if (parity) pattern |= 1u << bits;
            ++bits;
        }
        int stopBits = 0 != (lineControl & 8) ? 2 : 1;
        for (int i = 0; stopBits > i; ++i) pattern |= 1u << (bits + i);
        bits += stopBits;
        ulong start = Math.Max(clock, lineFree);
        frames.Enqueue((start, bitTime, bits, pattern));
        lineFree = start + (ulong)bits * bitTime;
    }

    /// <summary>Advances the TX pin's waveform by <paramref name="peripheralCycles"/> cycles of clk_peri. Returns
    /// whether its level changed.</summary>
    public bool Tick(ulong peripheralCycles)
    {
        clock += 64 * peripheralCycles;
        bool level = true;
        while (0 != frames.Count)
        {
            var frame = frames.Peek();
            if (clock < frame.Start) break;
            ulong bit = (clock - frame.Start) / frame.BitTime;
            if ((ulong)frame.Bits <= bit)
            {
                frames.Dequeue();
                continue;
            }
            level = 0 != (frame.Pattern & (1u << (int)bit));
            break;
        }
        if (level == TxLine) return false;
        TxLine = level;
        return true;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00:
                if (0 == receive.Count) return 0;
                byte value = receive.Dequeue();
                if (0 == receive.Count) raw &= ~0x50u;
                return value;
            // UARTFR: TXFE, RXFE when empty, RXFF when full.
            case 0x18: return 0x80 | (0 == receive.Count ? 0x10u : 0) | (32 <= receive.Count ? 0x40u : 0);
            case 0x3C: return raw;
            case 0x40: return raw & registers[0x38];
            case >= 0xFE0 and <= 0xFFC: return Identification[(offset - 0xFE0) / 4];
            default: return registers[offset];
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                if (!Enabled) return;
                Transmitted.Add((byte)value);
                Transmit?.Invoke((byte)value);
                Schedule((byte)value);
                raw |= 0x20;
                return;
            case 0x44:
                raw &= ~value;
                return;
            default:
                registers[offset] = value;
                return;
        }
    }
}
