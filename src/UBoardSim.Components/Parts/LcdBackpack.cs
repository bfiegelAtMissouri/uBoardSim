// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// The I2C backpack of an LCD module: a PCF8574 8-bit port (address 0x27 by default; 0x20 to 0x27 by its address
/// jumpers) wired to an <see cref="Hd44780"/> as the common backpacks and the LiquidCrystal_I2C library expect: P0 RS,
/// P1 R/W, P2 E, P3 the backlight, P4 to P7 D4 to D7. Each byte written sets the port; the LCD takes the data lines on
/// E's falling edge. A read returns the port's latch.
/// </summary>
public sealed class LcdBackpack(Hd44780 lcd, byte address = 0x27) : II2cDevice
{
    private byte port = 0xFF;

    public byte Address { get; } = address;

    public Hd44780 Lcd { get; } = lcd;

    /// <summary>True while P3 turns the backlight on.</summary>
    public bool Backlight => 0 != (port & 0x08);

    public bool Connect(bool read) => true;

    public bool Write(byte value)
    {
        bool enableFell = 0 != (port & 0x04) && 0 == (value & 0x04);
        bool backlightChanged = 0 != ((port ^ value) & 0x08);
        port = value;
        if (enableFell)
        {
            Lcd.Write(0 != (value & 0x01), 0 != (value & 0x02), value & 0xF0);
        }
        if (backlightChanged)
        {
            BacklightChanged?.Invoke();
        }
        return true;
    }

    /// <summary>Raised when P3 turns the backlight on or off.</summary>
    public event Action? BacklightChanged;

    public byte Read(bool ack) => port;

    public void Stop()
    {
    }
}
