// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: FocalTech FT6x06 application note and register map (FT6206), as Adafruit_FT6206 reads it.

namespace UBoardSim.Components;

/// <summary>
/// An FT6206 capacitive touch controller on I2C, address 0x38, as on Adafruit's 2.8" capacitive touch TFT. Modeled:
/// the vendor ID (0xA8, 0x11), chip ID (0xA3, 0x06), the threshold register as memory, and one touch point:
/// TD_STATUS (0x02) counts the touches, and P1_XH to P1_YL (0x03 to 0x06) give the point, with the event flag
/// "contact" and touch ID 0. The register address increments in a read. The point is in the controller's own
/// coordinates, which run from the opposite corner to the display's at Adafruit_ILI9341 rotation 0: Adafruit's
/// examples map them back with x = 240 - x and y = 320 - y.
/// </summary>
public sealed class Ft6206 : II2cDevice
{
    private readonly byte[] registers = new byte[256];
    private int pointer;
    private bool expectPointer;

    public Ft6206() => PowerOn();

    /// <summary>The reset at power-on.</summary>
    public void PowerOn()
    {
        Array.Clear(registers);
        pointer = 0;
        expectPointer = false;
        registers[0xA8] = 0x11;
        registers[0xA3] = 0x06;
        registers[0x80] = 128;
    }

    public byte Address => 0x38;

    /// <summary>The touch, in the controller's coordinates (0 to 239, 0 to 319), or null for none.</summary>
    public (int X, int Y)? Touch { get; set; }

    public bool Connect(bool read)
    {
        if (read)
        {
            Snapshot();
        }
        else
        {
            expectPointer = true;
        }
        return true;
    }

    public bool Write(byte value)
    {
        if (expectPointer)
        {
            expectPointer = false;
            pointer = value;
            return true;
        }
        registers[pointer] = value;
        pointer = (pointer + 1) & 0xFF;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = registers[pointer];
        pointer = (pointer + 1) & 0xFF;
        return value;
    }

    public void Stop()
    {
    }

    private void Snapshot()
    {
        if (Touch is { } point)
        {
            registers[0x02] = 1;
            // Event flag 10 (contact) in bits 7 and 6.
            registers[0x03] = (byte)(0x80 | (point.X >> 8 & 0x0F));
            registers[0x04] = (byte)point.X;
            registers[0x05] = (byte)(point.Y >> 8 & 0x0F);
            registers[0x06] = (byte)point.Y;
        }
        else
        {
            registers[0x02] = 0;
        }
    }
}
