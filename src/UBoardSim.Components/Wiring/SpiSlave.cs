// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// An SPI device's shift register on its wires. The device takes the bit on MOSI at each rising edge of SCK and changes MISO
/// at each falling edge, most significant bit first: SPI modes 0 and 3, which every device here uses. A master in mode 1 or 2
/// changes MOSI as SCK rises, and the device takes the level from just before: in mode 1 every bit is one late, and in mode 2
/// it is the right one, where a real device's hold time is not met. It counts bits only while the device is selected.
/// </summary>
public sealed class SpiSlave
{
    private readonly ISpiDevice device;
    private readonly Func<bool> mosi;
    private readonly Action<bool?> drive;
    private int bits, shift;
    private byte? outgoing;
    private bool? driven;

    /// <param name="mosi">The level on MOSI.</param>
    /// <param name="drive">Drives MISO to a level, or releases it (null).</param>
    public SpiSlave(ISpiDevice device, Func<bool> mosi, Action<bool?> drive)
    {
        this.device = device;
        this.mosi = mosi;
        this.drive = drive;
    }

    /// <summary>Call when the device's chip select changes: a byte starts with it, and a partly received one is lost.</summary>
    public void SelectChanged()
    {
        bits = 0;
        shift = 0;
        Present();
    }

    /// <summary>Call when something but SCK and the chip select changes whether the device answers: a data/command pin on a data line
    /// used both ways.</summary>
    public void AnswerChanged()
    {
        if (0 == bits)
        {
            Present();
        }
    }

    /// <summary>Call at each edge of SCK.</summary>
    public void ClockChanged(bool high)
    {
        if (!device.Selected)
        {
            if (0 != bits || null != driven)
            {
                SelectChanged();
            }
            return;
        }
        if (!high)
        {
            Present();
            return;
        }
        if (0 == bits && null == driven)
        {
            Present(); // nothing told of the chip select: the first bit is there before the master samples it
        }
        shift = shift << 1 | (mosi() ? 1 : 0);
        if (8 == ++bits)
        {
            byte received = (byte)shift;
            bits = 0;
            shift = 0;
            device.Receive(received);
        }
    }

    /// <summary>Puts the next bit on MISO, or releases it.</summary>
    private void Present()
    {
        if (0 == bits)
        {
            outgoing = device.Selected ? device.Outgoing : null;
        }
        bool? level = null == outgoing ? null : 0 != (outgoing.Value >> (7 - bits) & 1);
        if (level != driven)
        {
            driven = level;
            drive(level);
        }
    }
}
