// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: PCD8544 48 x 84 pixels matrix LCD controller/driver data sheet (Philips, 1999 Apr 12).

namespace UBoardSim.Components;

/// <summary>
/// A PCD8544 LCD controller with its 84x48 glass, as on the Nokia 5110 modules, on a write-only SPI connection. Each
/// byte is a command or display data by D/C at its last bit; SCE (CE) must be low. Modeled: function set (power-down,
/// vertical addressing, the extended instruction set), display control (blank, normal, all on, inverse), the X and Y
/// address commands, and the extended set's commands as accepted (operating voltage, temperature, bias). RES low
/// resets it. A byte of data sets 8 pixels of a column, bit 0 the top.
/// </summary>
public sealed class Pcd8544 : ISpiDevice
{
    public const int Width = 84, Height = 48;

    private readonly IDigitalPin chipEnable, dataCommand;
    private readonly byte[,] ram = new byte[6, Width];
    private bool extended, vertical, powerDown;
    private int mode;
    private int x, y;

    public Pcd8544(IDigitalPin chipEnable, IDigitalPin dataCommand, DigitalSignal? reset = null)
    {
        this.chipEnable = chipEnable;
        this.dataCommand = dataCommand;
        if (null != reset)
        {
            reset.Changed += signal =>
            {
                if (!signal.Level)
                {
                    Reset();
                }
            };
        }
        Reset();
    }

    /// <summary>Raised after each command or byte of display data.</summary>
    public event Action? Changed;

    /// <summary>The power-on state: powered down, display blank, addresses 0.</summary>
    private void Reset()
    {
        extended = vertical = false;
        powerDown = true;
        mode = 0;
        x = y = 0;
        Changed?.Invoke();
    }

    public bool Selected => PinDrive.Low == chipEnable.Drive;

    /// <summary>Null: the display has no MISO.</summary>
    public byte? Outgoing => null;

    public void Receive(byte mosi)
    {
        if (PinDrive.Low != dataCommand.Drive)
        {
            ram[y, x] = mosi;
            if (vertical)
            {
                if (6 == ++y)
                {
                    y = 0;
                    x = (x + 1) % Width;
                }
            }
            else if (Width == ++x)
            {
                x = 0;
                y = (y + 1) % 6;
            }
        }
        else
        {
            Command(mosi);
        }
        Changed?.Invoke();
    }

    private void Command(byte value)
    {
        if (0x20 == (value & 0xF8))
        {
            powerDown = 0 != (value & 0x04);
            vertical = 0 != (value & 0x02);
            extended = 0 != (value & 0x01);
            return;
        }
        if (extended)
        {
            // Temperature control, bias, and the operating voltage (Vop): accepted.
            return;
        }
        if (0 != (value & 0x80))
        {
            x = Math.Min(Width - 1, value & 0x7F);
        }
        else if (0x40 == (value & 0xF8))
        {
            y = Math.Min(5, value & 0x07);
        }
        else if (0x08 == (value & 0xFA))
        {
            // D (bit 2) and E (bit 0): 00 blank, 10 normal, 01 all on, 11 inverse.
            mode = (value >> 1 & 2) | (value & 1);
        }
    }

    /// <summary>Whether the pixel at (<paramref name="column"/>, <paramref name="row"/>) is dark.</summary>
    public bool Pixel(int column, int row)
    {
        if (powerDown)
        {
            return false;
        }
        bool on = 0 != (ram[row / 8, column] >> (row % 8) & 1);
        return mode switch
        {
            0 => false,
            2 => on,
            1 => true,
            _ => !on,
        };
    }
}
