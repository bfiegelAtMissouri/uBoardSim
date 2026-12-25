// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: BMP180 Digital pressure sensor data sheet, revision 2.5 (Bosch Sensortec BST-BMP180-DS000-09), section
// 3.5, "Calculating pressure and temperature", whose example calibration values this sensor uses. Its divisions by
// powers of 2 are done as arithmetic right shifts, which reproduce the section's example results.

namespace UBoardSim.Components;

/// <summary>
/// A BMP180 pressure and temperature sensor (Bosch Sensortec) on I2C, address 0x77. Modeled: the chip ID (0x55), soft
/// reset, the calibration EEPROM (the datasheet's example values), and measurements: writing 0x2E to ctrl_meas (0xF4)
/// measures temperature, and 0x34 + 64 × oss pressure at oversampling oss (0 to 3). The result registers then hold the
/// raw values UT and UP that the datasheet's calculation, with these calibration values, turns back into
/// <see cref="Temperature"/> (to 0.1 °C) and <see cref="Pressure"/> (to 1 Pa). A measurement takes no time.
/// </summary>
public sealed class Bmp180 : II2cDevice
{
    const int ChipId = 0xD0, SoftReset = 0xE0, CtrlMeas = 0xF4, OutMsb = 0xF6;

    const short Ac1 = 408, Ac2 = -72, Ac3 = -14383, B1 = 6190, B2 = 4, Mb = -32768, Mc = -8711, Md = 2868;
    const ushort Ac4 = 32741, Ac5 = 32757, Ac6 = 23153;

    readonly byte[] registers = new byte[256];
    int pointer;
    bool expectPointer;

    public Bmp180() => PowerOn();

    /// <summary>The reset at power-on: the calibration and the chip ID, and no measurement yet.</summary>
    public void PowerOn()
    {
        Array.Clear(registers);
        pointer = 0;
        expectPointer = false;
        int[] calibration = [Ac1, Ac2, Ac3, Ac4, Ac5, Ac6, B1, B2, Mb, Mc, Md];
        for (int i = 0; calibration.Length > i; ++i)
        {
            registers[0xAA + 2 * i] = (byte)(calibration[i] >> 8);
            registers[0xAB + 2 * i] = (byte)calibration[i];
        }
        registers[ChipId] = 0x55;
    }

    public byte Address => 0x77;

    /// <summary>Temperature in °C (the chip's range is -40 to 85).</summary>
    public double Temperature { get; set; } = 22;

    /// <summary>Pressure in hPa (the chip's range is 300 to 1100).</summary>
    public double Pressure { get; set; } = 1013.25;

    public bool Connect(bool read)
    {
        if (!read)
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
        if (CtrlMeas == pointer)
        {
            Measure(value);
        }
        else if (SoftReset == pointer && 0xB6 == value)
        {
            registers[CtrlMeas] = 0;
        }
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

    void Measure(byte command)
    {
        // The conversion is done at once, so the start-of-conversion bit (5) reads 0.
        registers[CtrlMeas] = (byte)(command & ~0x20);
        if (0x2E == command)
        {
            int ut = Search(0, 0xFFFF, candidate => TrueTemperature(candidate), (int)Math.Round(Temperature * 10));
            registers[OutMsb] = (byte)(ut >> 8);
            registers[OutMsb + 1] = (byte)ut;
            return;
        }
        if (0x34 != (command & 0x3F))
        {
            return;
        }
        int oss = command >> 6;
        int b5 = B5(Search(0, 0xFFFF, candidate => TrueTemperature(candidate), (int)Math.Round(Temperature * 10)));
        int up = Search(0, (0x10000 << oss) - 1, candidate => (int)Math.Max(int.MinValue, TruePressure(candidate, oss, b5)),
            (int)Math.Round(Pressure * 100));
        int raw = up << (8 - oss);
        registers[OutMsb] = (byte)(raw >> 16);
        registers[OutMsb + 1] = (byte)(raw >> 8);
        registers[OutMsb + 2] = (byte)raw;
    }

    /// <summary>The smallest raw value from <paramref name="low"/> to <paramref name="high"/> whose result (which
    /// rises with it) reaches <paramref name="target"/>.</summary>
    static int Search(int low, int high, Func<int, int> result, int target)
    {
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (result(middle) < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }

    /// <summary>The datasheet's B5 from UT, a step of the temperature calculation that the pressure calculation also
    /// uses.</summary>
    public static int B5(int ut)
    {
        int x1 = (ut - Ac6) * Ac5 >> 15;
        int x2 = (Mc << 11) / (x1 + Md);
        return x1 + x2;
    }

    /// <summary>The datasheet's true temperature, in 0.1 °C, from UT.</summary>
    public static int TrueTemperature(int ut) => B5(ut) + 8 >> 4;

    /// <summary>The datasheet's true pressure, in Pa, from UP at oversampling <paramref name="oss"/>, with B5 from the
    /// temperature calculation.</summary>
    public static long TruePressure(int up, int oss, int b5)
    {
        long b6 = b5 - 4000;
        long x1 = B2 * (b6 * b6 >> 12) >> 11;
        long x2 = Ac2 * b6 >> 11;
        long x3 = x1 + x2;
        long b3 = ((Ac1 * 4 + x3 << oss) + 2) >> 2;
        if (up < b3)
        {
            // Below the chip's range; the result would wrap.
            return long.MinValue;
        }
        x1 = Ac3 * b6 >> 13;
        x2 = B1 * (b6 * b6 >> 12) >> 16;
        x3 = x1 + x2 + 2 >> 2;
        ulong b4 = Ac4 * (ulong)(x3 + 32768) >> 15;
        ulong b7 = (ulong)(up - b3) * (ulong)(50000 >> oss);
        long p = b7 < 0x80000000 ? (long)(b7 * 2 / b4) : (long)(b7 / b4 * 2);
        x1 = (p >> 8) * (p >> 8);
        x1 = x1 * 3038 >> 16;
        x2 = -7357 * p >> 16;
        return p + (x1 + x2 + 3791 >> 4);
    }
}
