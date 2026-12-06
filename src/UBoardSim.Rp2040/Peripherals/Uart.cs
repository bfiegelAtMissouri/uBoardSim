// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 4.2 (UART, an Arm PrimeCell PL011).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A PL011 UART. A byte written to UARTDR goes out at once (<see cref="Transmit"/>), so the transmit FIFO always
/// reads empty and never busy; character timing is not modeled. Received bytes (<see cref="Receive"/>) wait in a
/// 32-byte FIFO. The receive interrupt (RXRIS and RTRIS) is raised by each received byte, and the transmit interrupt
/// (TXRIS) by each transmitted one; UARTICR clears them.
/// </summary>
public sealed class Uart : IRpDevice
{
    static readonly uint[] Identification = [0x11, 0x10, 0x34, 0x00, 0x0D, 0xF0, 0x05, 0xB1];
    readonly Queue<byte> receive = new();
    readonly RegisterMemory registers = new((0x30, 0x300), (0x34, 0x12));
    uint raw;

    /// <summary>Called with each byte sent.</summary>
    public Action<byte>? Transmit { get; set; }

    /// <summary>Every byte sent.</summary>
    public List<byte> Transmitted { get; } = [];

    bool Enabled => 0 != (registers[0x30] & 1);

    /// <summary>The interrupt line: raw interrupts that UARTIMSC lets through.</summary>
    public bool Interrupt => 0 != (raw & registers[0x38]);

    /// <summary>A byte arriving on RX; dropped (overrun) when the FIFO is full.</summary>
    public void Receive(byte value)
    {
        if (32 <= receive.Count) return;
        receive.Enqueue(value);
        raw |= 0x50;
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
