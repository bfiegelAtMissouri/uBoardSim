// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A Lite-On LTR-390UV ambient light and ultraviolet sensor on I2C (address 0x53), as on Adafruit's LTR390 breakout.
/// Registers: MAIN_CTRL (0x00: LS_EN bit 1, UVS_MODE bit 3, SW_RESET bit 4), MEAS_RATE (0x04: resolution in bits 4 to
/// 6, rate in bits 0 to 2), GAIN (0x05: 1, 3, 6, 9, or 18 times), PART_ID (0x06, 0xB2), MAIN_STATUS (0x07: data ready
/// bit 3, interrupt bit 4, power-on bit 5, all cleared by reading it), ALS_DATA (0x0D to 0x0F) and UVS_DATA (0x10 to 0x12), 20-bit
/// values least significant byte first, INT_CFG (0x19: enable bit 2, source in bits 4 and 5: 1 light, 3 ultraviolet), INT_PST
/// (0x1A: how many further results in a row must be outside, in bits 4 to 7), and the thresholds (0x21 to 0x23 upper, 0x24 to
/// 0x26 lower); the address increments in a multi-byte access. While enabled, a measurement in the selected mode finishes after the resolution's conversion
/// time (400 ms at 20 bits, halving down to 25 ms at 16 bits, and 12.5 ms at 13 bits) and then at the measurement rate
/// (25 to 2000 ms) or the conversion time, whichever is longer. The counts are those Adafruit's drivers turn back into
/// the set <see cref="Lux"/> and <see cref="UvIndex"/>: ALS = lux × gain × integration factor / 0.6 (the factor is 4
/// at 20 bits, halving with each bit, and 1/32 at 13 bits), and UVS = UVI × 2300 × gain / 18 × 2^bits / 2^20, limited to
/// the resolution's full scale. A result of the interrupt's source above the upper or below the lower threshold sets the status's
/// interrupt bit, whether or not INT_CFG enables the pin, which is low while both are set. A software reset restores the reset
/// values. Writing the rate or the gain starts a conversion over; writing a register the chip only reads, or one past 0x2E, is not
/// acknowledged. All as measured on Adafruit's breakout (tools/measurements/feather_i2c_boards). Noise and the window factor are not
/// modeled.
/// </summary>
public sealed class Ltr390 : II2cDevice, ISelfTimedPart
{
    const int MainCtrl = 0x00, MeasRate = 0x04, Gain = 0x05, PartId = 0x06, MainStatus = 0x07, AlsData = 0x0D,
        UvsData = 0x10, IntCfg = 0x19, IntPst = 0x1A, UpperThreshold = 0x21, LowerThreshold = 0x24, LastRegister = 0x2E;

    // What the registers read at reset, but for those that read 0. The data sheet does not describe those with no name here.
    static readonly (int Register, byte Value)[] ResetValues =
    [
        (0x01, 0x36), (0x02, 0x08), (0x03, 0x45), (MeasRate, 0x22), (Gain, 0x01), (PartId, 0xB2), (IntCfg, 0x10), (0x1B, 0xFF), (0x1C, 0x07),
        (UpperThreshold, 0xFF), (UpperThreshold + 1, 0xFF), (UpperThreshold + 2, 0x0F), (0x2B, 0x02), (0x2C, 0x04),
    ];

    static readonly double[] GainFactors = [1, 3, 6, 9, 18, 18, 18, 18];
    static readonly int[] ResolutionBits = [20, 19, 18, 17, 16, 13, 13, 13];
    static readonly double[] RatesMs = [25, 50, 100, 200, 500, 1000, 2000, 2000];

    readonly Func<double> now;
    readonly byte[] registers = new byte[0x40];
    int pointer;
    bool pointerSet, dataReady, powerOn = true, interrupt;
    int outside; // results in a row outside the thresholds
    double nextMeasurement = double.PositiveInfinity;

    public byte Address { get; }

    /// <summary>The illuminance in lux.</summary>
    public double Lux { get; set; } = 300;

    /// <summary>The ultraviolet index.</summary>
    public double UvIndex { get; set; } = 1;

    /// <summary>Whether the chip pulls its open-drain INT pin low.</summary>
    public bool InterruptLow => interrupt && 0 != (registers[IntCfg] & 0x04);

    /// <summary>When the next result is due, in seconds; infinite while the chip is in standby.</summary>
    public double NextChange => nextMeasurement;

    /// <summary><see cref="InterruptLow"/> or <see cref="NextChange"/> may have changed.</summary>
    public event Action? Changed;

    /// <param name="now">The simulation time in seconds.</param>
    public Ltr390(Func<double> now, byte address = 0x53)
    {
        this.now = now;
        Address = address;
        Reset();
    }

    /// <summary>The supply came on: every register starts at its reset value, and MAIN_STATUS shows the power-on.</summary>
    public void PowerOn()
    {
        Reset();
        powerOn = true;
        Changed?.Invoke();
    }

    void Reset()
    {
        Array.Clear(registers);
        foreach (var (register, value) in ResetValues) registers[register] = value;
        dataReady = false;
        interrupt = false;
        outside = 0;
        nextMeasurement = double.PositiveInfinity;
    }

    bool Enabled => 0 != (registers[MainCtrl] & 0x02);
    int Bits => ResolutionBits[(registers[MeasRate] >> 4) & 7];
    double ConversionSeconds => 0.4 / Math.Pow(2, 20 - Math.Max(Bits, 16)) / (13 == Bits ? 2 : 1);
    double PeriodSeconds => Math.Max(RatesMs[registers[MeasRate] & 7] / 1000, ConversionSeconds);

    /// <summary>Brings the measurements up to the present.</summary>
    public void Update()
    {
        if (!Enabled) return;
        double t = now();
        if (t < nextMeasurement) return;
        while (t >= nextMeasurement) nextMeasurement += PeriodSeconds;
        Measure();
        Changed?.Invoke();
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
        Compare();
    }

    int Value(int at) => registers[at] | registers[at + 1] << 8 | registers[at + 2] << 16;

    void Compare()
    {
        int? source = ((registers[IntCfg] >> 4) & 3) switch
        {
            1 => Value(AlsData),
            3 => Value(UvsData),
            _ => null,
        };
        outside = Value(UpperThreshold) < source || Value(LowerThreshold) > source ? outside + 1 : 0;
        if (registers[IntPst] >> 4 >= outside) return;
        interrupt = true;
        outside = 0;
    }

    void StartOver() => nextMeasurement = Enabled ? now() + ConversionSeconds : double.PositiveInfinity;

    public bool Connect(bool read)
    {
        if (!read) pointerSet = false;
        return true;
    }

    public bool Write(byte value)
    {
        if (!pointerSet)
        {
            if (LastRegister < value) return false;
            pointer = value;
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
                    powerOn = false;
                    Changed?.Invoke();
                    return true;
                }
                // Any write starts the conversion over, and a result not yet read stays ready, whatever the mode.
                registers[MainCtrl] = (byte)(value & 0x0A);
                StartOver();
                break;
            case MeasRate:
                registers[pointer] = (byte)(value & 0x77);
                StartOver();
                break;
            case Gain:
                registers[pointer] = (byte)(value & 0x07);
                StartOver();
                break;
            case IntCfg:
                registers[pointer] = (byte)(value & 0x3F);
                break;
            case UpperThreshold + 2 or LowerThreshold + 2:
                registers[pointer] = (byte)(value & 0x0F);
                break;
            case >= PartId and < IntCfg or > LastRegister:
                return false;
            case IntPst or >= UpperThreshold and <= LowerThreshold + 1:
                registers[pointer] = value;
                break;
        }
        pointer = (pointer + 1) & 0x3F;
        Changed?.Invoke();
        return true;
    }

    public byte Read(bool ack)
    {
        Update();
        byte value = registers[pointer];
        if (MainStatus == pointer)
        {
            value = (byte)((dataReady ? 0x08 : 0) | (interrupt ? 0x10 : 0) | (powerOn ? 0x20 : 0));
            dataReady = false;
            interrupt = false;
            powerOn = false;
            Changed?.Invoke();
        }
        pointer = (pointer + 1) & 0x3F;
        return value;
    }

    public void Stop()
    {
    }
}
