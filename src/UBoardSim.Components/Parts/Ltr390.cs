// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A Lite-On LTR-390UV ambient light and ultraviolet sensor on I2C (address 0x53), as on Adafruit's LTR390 breakout.
/// Registers: MAIN_CTRL (0x00: LS_EN bit 1, UVS_MODE bit 3, SW_RESET bit 4), MEAS_RATE (0x04: resolution in bits 4 to
/// 6, rate in bits 0 to 2), GAIN (0x05: 1, 3, 6, 9, or 18 times), PART_ID (0x06, 0xB2), MAIN_STATUS (0x07: data ready
/// bit 3, power-on bit 5, both cleared by reading it), ALS_DATA (0x0D to 0x0F) and UVS_DATA (0x10 to 0x12), 20-bit
/// values least significant byte first, and the interrupt registers as memory; the address increments in a
/// multi-byte access. While enabled, a measurement in the selected mode finishes after the resolution's conversion
/// time (400 ms at 20 bits, halving down to 25 ms at 16 bits, and 12.5 ms at 13 bits) and then at the measurement rate
/// (25 to 2000 ms) or the conversion time, whichever is longer. The counts are those Adafruit's drivers turn back into
/// the set <see cref="Lux"/> and <see cref="UvIndex"/>: ALS = lux × gain × integration factor / 0.6 (the factor is 4
/// at 20 bits, halving with each bit, and 1/32 at 13 bits), and UVS = UVI × 2300 × gain / 18 × 2^bits / 2^20, limited to
/// the resolution's full scale. A software reset restores the reset values, and the chip does not acknowledge the byte
/// that asks for it, as Adafruit's Arduino driver notes. Noise, the window factor, and the interrupt pin are not
/// modeled.
/// </summary>
public sealed class Ltr390 : II2cDevice
{
    const int MainCtrl = 0x00, MeasRate = 0x04, Gain = 0x05, PartId = 0x06, MainStatus = 0x07, AlsData = 0x0D,
        UvsData = 0x10;

    static readonly double[] GainFactors = [1, 3, 6, 9, 18, 18, 18, 18];
    static readonly int[] ResolutionBits = [20, 19, 18, 17, 16, 13, 13, 13];
    static readonly double[] RatesMs = [25, 50, 100, 200, 500, 1000, 2000, 2000];

    readonly Func<double> now;
    readonly byte[] registers = new byte[0x40];
    int pointer;
    bool pointerSet, dataReady, powerOn;
    double nextMeasurement = double.PositiveInfinity;

    public byte Address { get; }

    /// <summary>The illuminance in lux.</summary>
    public double Lux { get; set; } = 300;

    /// <summary>The ultraviolet index.</summary>
    public double UvIndex { get; set; } = 1;

    /// <param name="now">The simulation time in seconds.</param>
    public Ltr390(Func<double> now, byte address = 0x53)
    {
        this.now = now;
        Address = address;
        Reset();
    }

    void Reset()
    {
        Array.Clear(registers);
        registers[MeasRate] = 0x22;
        registers[Gain] = 0x01;
        registers[PartId] = 0xB2;
        registers[0x19] = 0x10;
        registers[0x21] = 0xFF;
        registers[0x22] = 0xFF;
        registers[0x23] = 0x0F;
        powerOn = true;
        dataReady = false;
        nextMeasurement = double.PositiveInfinity;
    }

    bool Enabled => 0 != (registers[MainCtrl] & 0x02);
    int Bits => ResolutionBits[(registers[MeasRate] >> 4) & 7];
    double ConversionSeconds => 0.4 / Math.Pow(2, 20 - Math.Max(Bits, 16)) / (13 == Bits ? 2 : 1);
    double PeriodSeconds => Math.Max(RatesMs[registers[MeasRate] & 7] / 1000, ConversionSeconds);

    /// <summary>Brings the measurements up to the present.</summary>
    void Update()
    {
        if (!Enabled) return;
        double t = now();
        if (t < nextMeasurement) return;
        while (t >= nextMeasurement) nextMeasurement += PeriodSeconds;
        Measure();
    }

    void Measure()
    {
        double gain = GainFactors[registers[Gain] & 7];
        int bits = Bits;
        double full = Math.Pow(2, bits) - 1;
        double integration = 4 / Math.Pow(2, 20 - bits);
        double counts = 0 != (registers[MainCtrl] & 0x08)
            ? UvIndex * 2300 * gain / 18 * Math.Pow(2, bits) / Math.Pow(2, 20)
            : Lux * gain * integration / 0.6;
        uint value = (uint)Math.Clamp(Math.Round(counts), 0, full);
        int at = 0 != (registers[MainCtrl] & 0x08) ? UvsData : AlsData;
        registers[at] = (byte)value;
        registers[at + 1] = (byte)(value >> 8);
        registers[at + 2] = (byte)((value >> 16) & 0x0F);
        dataReady = true;
    }

    public bool Connect(bool read)
    {
        if (!read) pointerSet = false;
        return true;
    }

    public bool Write(byte value)
    {
        if (!pointerSet)
        {
            pointer = value & 0x3F;
            pointerSet = true;
            return true;
        }
        Update();
        switch (pointer)
        {
            case MainCtrl:
                if (0 != (value & 0x10))
                {
                    Reset();
                    return false;
                }
                // Any write starts the conversion over, and a result not yet read stays ready, whatever the mode.
                registers[MainCtrl] = (byte)(value & 0x0A);
                nextMeasurement = Enabled ? now() + ConversionSeconds : double.PositiveInfinity;
                break;
            case PartId:
            case MainStatus:
            case >= AlsData and <= UvsData + 2:
                break;
            default:
                registers[pointer] = value;
                break;
        }
        pointer = (pointer + 1) & 0x3F;
        return true;
    }

    public byte Read(bool ack)
    {
        Update();
        byte value = registers[pointer];
        if (MainStatus == pointer)
        {
            value = (byte)((dataReady ? 0x08 : 0) | (powerOn ? 0x20 : 0));
            dataReady = false;
            powerOn = false;
        }
        pointer = (pointer + 1) & 0x3F;
        return value;
    }

    public void Stop()
    {
    }
}
