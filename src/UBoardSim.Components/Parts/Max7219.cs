// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: MAX7219/MAX7221 Serially Interfaced, 8-Digit LED Display Drivers data sheet (Maxim 19-4452, rev. 4).

namespace UBoardSim.Components;

/// <summary>
/// A chain of MAX7219 LED drivers, each with an 8x8 LED matrix, as on the common matrix modules. Each 16-bit word
/// (register address, then data, most significant bit first) shifts in at DIN on CLK's rising edge, through each
/// driver's shift register to the next; LOAD (CS) rising latches each driver's word. Driver 0 is the one at DIN, so
/// the last word shifted reaches it. Modeled: the digit registers (one matrix row each, bit 7 the leftmost column), the
/// shutdown register (shut down at power-up), scan limit, intensity, and display test. Decode mode is kept but does
/// not change a matrix.
/// </summary>
public sealed class Max7219Chain : ISpiDevice
{
    private readonly bool[] shift;
    private readonly byte[,] digits;
    private readonly byte[] intensity, scanLimit, decodeMode;
    private readonly bool[] shutdown, test;

    public Max7219Chain(int count, IDigitalPin load)
    {
        Count = count;
        shift = new bool[16 * count];
        digits = new byte[count, 8];
        intensity = new byte[count];
        scanLimit = new byte[count];
        decodeMode = new byte[count];
        shutdown = Enumerable.Repeat(true, count).ToArray();
        test = new bool[count];
        bool wasHigh = PinDrive.Low != load.Drive;
        load.DriveChanged += pin =>
        {
            bool high = PinDrive.Low != pin.Drive;
            if (high && !wasHigh)
            {
                Latch();
            }
            wasHigh = high;
        };
    }

    /// <summary>How many drivers (matrices) the chain has.</summary>
    public int Count { get; }

    /// <summary>Raised after LOAD latches the drivers' words.</summary>
    public event Action? Changed;

    /// <summary>A byte on DIN, as 8 rising edges of CLK; nothing comes back on MISO.</summary>
    public byte? Transfer(byte mosi)
    {
        for (int bit = 7; 0 <= bit; --bit)
        {
            Array.Copy(shift, 0, shift, 1, shift.Length - 1);
            shift[0] = 0 != (mosi >> bit & 1);
        }
        return null;
    }

    /// <summary>Each driver takes the 16 bits in its shift register: driver 0's are the last 16 shifted in.</summary>
    private void Latch()
    {
        for (int driver = 0; Count > driver; ++driver)
        {
            int word = 0;
            for (int bit = 0; 16 > bit; ++bit)
            {
                word |= (shift[16 * driver + bit] ? 1 : 0) << bit;
            }
            int address = word >> 8 & 0x0F;
            byte data = (byte)word;
            switch (address)
            {
                case >= 1 and <= 8:
                    digits[driver, address - 1] = data;
                    break;
                case 0x9:
                    decodeMode[driver] = data;
                    break;
                case 0xA:
                    intensity[driver] = (byte)(data & 0x0F);
                    break;
                case 0xB:
                    scanLimit[driver] = (byte)(data & 7);
                    break;
                case 0xC:
                    shutdown[driver] = 0 == (data & 1);
                    break;
                case 0xF:
                    test[driver] = 0 != (data & 1);
                    break;
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Whether the LED at <paramref name="row"/> (from the top) and <paramref name="column"/> (from the left)
    /// of driver <paramref name="driver"/>'s matrix is lit.</summary>
    public bool Lit(int driver, int row, int column)
    {
        if (test[driver])
        {
            return true;
        }
        if (shutdown[driver] || row > scanLimit[driver])
        {
            return false;
        }
        return 0 != (digits[driver, row] >> (7 - column) & 1);
    }

    /// <summary>A driver's brightness setting, 0 to 15.</summary>
    public int Intensity(int driver) => intensity[driver];
}
