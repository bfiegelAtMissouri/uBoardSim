// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// The I2C backpack of an LCD module: a PCF8574 8-bit port (address 0x27 by default; 0x20 to 0x27 by its address
/// jumpers) wired to an <see cref="Hd44780"/> as the common backpacks and the LiquidCrystal_I2C library expect: P0 RS,
/// P1 R/W, P2 E, P3 the backlight, P4 to P7 D4 to D7. Each byte written sets the port; the LCD takes the data lines on
/// E's falling edge. A read returns the pins: a pin written high is only pulled up, so with R/W and E high the LCD's half
/// shows on P4 to P7 where the program wrote ones.
/// </summary>
public sealed class LcdBackpack(Hd44780 lcd, byte address = 0x27) : II2cDevice
{
    private byte port = 0xFF;
    private int lcdLines = 0xFF;

    /// <summary>The port's reset at power-on: every pin high.</summary>
    public void Reset()
    {
        port = 0xFF;
        lcdLines = 0xFF;
        BacklightChanged?.Invoke();
    }

    public byte Address { get; } = address;

    public Hd44780 Lcd { get; } = lcd;

    /// <summary>True while P3 turns the backlight on.</summary>
    public bool Backlight => 0 != (port & 0x08);

    public bool Connect(bool read) => true;

    public bool Write(byte value)
    {
        bool enableRose = 0 == (port & 0x04) && 0 != (value & 0x04);
        bool enableFell = 0 != (port & 0x04) && 0 == (value & 0x04);
        bool backlightChanged = 0 != ((port ^ value) & 0x08);
        port = value;
        if (enableRose && 0 != (value & 0x02))
        {
            lcdLines = Lcd.Read(0 != (value & 0x01)) | 0x0F;
        }
        if (enableFell)
        {
            lcdLines = 0xFF;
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

    public byte Read(bool ack) => (byte)(port & lcdLines);

    public void Stop()
    {
    }
}
