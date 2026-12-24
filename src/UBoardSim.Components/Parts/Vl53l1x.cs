// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A VL53L1X time-of-flight distance sensor (STMicroelectronics) on I2C, as on Adafruit's and SparkFun's breakouts
/// (address 0x29). Registers have 16-bit addresses, sent most significant byte first, and the address increments in a
/// multi-byte access. Modeled: the identification registers (model 0xEA, module type 0xCC, mask revision 0x10), the
/// firmware-booted flag, the configuration registers as memory, and ranging. While ranging is started
/// (SYSTEM__MODE_START 0x40), a measurement of <see cref="Distance"/> is ready after the timing budget, and then one every
/// SYSTEM__INTERMEASUREMENT_PERIOD, once the interrupt before has been cleared: GPIO__TIO_HV_STATUS shows the interrupt at the polarity GPIO_HV_MUX__CTRL selects, the range
/// status is 9 (range valid), and the result is in millimeters. A target farther than <see cref="MaximumDistance"/>
/// (or none, when <see cref="Distance"/> is null) gives range status 4 (signal failure). The timing budget
/// and the region of interest do not change the result.
/// </summary>
public sealed class Vl53l1x : II2cDevice
{
    const int GpioHvMuxCtrl = 0x0030, GpioTioHvStatus = 0x0031, PhasecalConfigTimeoutMacrop = 0x004B,
        TimeoutMacropA = 0x005E, IntermeasurementPeriod = 0x006C, SystemInterruptClear = 0x0086,
        SystemModeStart = 0x0087, RangeStatus = 0x0089, FinalRangeMm = 0x0096, OscillatorCalibration = 0x00DE,
        FirmwareSystemStatus = 0x00E5, ModelId = 0x010F;

    readonly byte[] registers = new byte[0x10000];
    int pointer;
    int addressBytes;
    bool ranging, interrupt;
    readonly Func<double>? now;
    double next = double.PositiveInfinity; // when the measurement under way ends

    // The timing budgets of ST's driver (VL53L1X_SetTimingBudgetInMs) by RANGE_CONFIG__TIMEOUT_MACROP_A, in milliseconds.
    static readonly Dictionary<int, int> Budgets = new()
    {
        [0x001D] = 15, [0x0051] = 20, [0x001E] = 20, [0x00D6] = 33, [0x0060] = 33, [0x01AE] = 50, [0x00AD] = 50, [0x02E1] = 100,
        [0x01CC] = 100, [0x03E1] = 200, [0x02D9] = 200, [0x0591] = 500, [0x048F] = 500,
    };

    int Word(int at) => registers[at] << 8 | registers[at + 1];

    // A real sensor's first result comes after 0.92 to 0.94 of the budget its driver was given.
    double BudgetSeconds => 0.92 * 0.001 * Budgets.GetValueOrDefault(Word(TimeoutMacropA), 50);

    /// <summary>The period between measurements: the register over the oscillator's calibration and 1.075, in milliseconds
    /// (ST's VL53L1X_SetInterMeasurementInMs). A timing budget longer than the period takes as many periods as it
    /// needs.</summary>
    double PeriodSeconds
    {
        get
        {
            double period = 0.001 * ((long)Word(IntermeasurementPeriod) << 16 | (long)Word(IntermeasurementPeriod + 2))
                / (Math.Max(1, Word(OscillatorCalibration) & 0x3FF) * 1.075);
            return 0 >= period ? BudgetSeconds : period * Math.Max(1, Math.Ceiling(BudgetSeconds / period));
        }
    }

    void Update()
    {
        double time = now?.Invoke() ?? 0;
        if (!ranging || interrupt || time < next)
        {
            return;
        }
        Measure();
        next = null == now ? 0 : next + PeriodSeconds;
    }

    public byte Address { get; }

    /// <summary>The distance to the target in millimeters, or null for no target in range.</summary>
    public double? Distance { get; set; } = 500;

    /// <summary>The farthest distance that gives a valid range: 1300 mm in short distance mode (PHASECAL timeout
    /// 0x14), 4000 mm in long.</summary>
    public double MaximumDistance => 0x14 == registers[PhasecalConfigTimeoutMacrop] ? 1300 : 4000;

    /// <param name="now">The time in seconds; without it a measurement takes none.</param>
    public Vl53l1x(byte address = 0x29, Func<double>? now = null)
    {
        Address = address;
        this.now = now;
        PowerOn();
    }

    /// <summary>The supply came on: every register starts at its reset value.</summary>
    public void PowerOn()
    {
        Array.Clear(registers);
        ranging = interrupt = false;
        next = double.PositiveInfinity;
        registers[OscillatorCalibration + 1] = 0x25;
        registers[ModelId] = 0xEA;
        registers[ModelId + 1] = 0xCC;
        registers[ModelId + 2] = 0x10;
        registers[FirmwareSystemStatus] = 0x03;
        registers[GpioHvMuxCtrl] = 0x01;
        registers[PhasecalConfigTimeoutMacrop] = 0x0A;
    }

    public bool Connect(bool read)
    {
        if (!read) addressBytes = 0;
        return true;
    }

    public bool Write(byte value)
    {
        if (2 > addressBytes)
        {
            pointer = ((pointer << 8) | value) & 0xFFFF;
            ++addressBytes;
            return true;
        }
        switch (pointer)
        {
            case SystemModeStart:
                registers[pointer] = value;
                ranging = 0x40 == (value & 0x40);
                interrupt = false;
                next = (now?.Invoke() ?? 0) + (null == now ? 0 : BudgetSeconds);
                Update();
                break;
            case SystemInterruptClear:
                if (0 != (value & 1))
                {
                    interrupt = false;
                    // One that ended while the interrupt stood was not kept: the next is the one under way.
                    if (null != now && next < now()) next += PeriodSeconds * Math.Ceiling((now() - next) / PeriodSeconds);
                    Update();
                }
                break;
            case GpioTioHvStatus:
            case OscillatorCalibration or OscillatorCalibration + 1:
            case FirmwareSystemStatus:
            case >= ModelId and <= ModelId + 2:
                break;
            default:
                registers[pointer] = value;
                break;
        }
        pointer = (pointer + 1) & 0xFFFF;
        return true;
    }

    public byte Read(bool ack)
    {
        Update();
        byte value = registers[pointer];
        if (GpioTioHvStatus == pointer)
        {
            // GPIO_HV_MUX__CTRL bit 4 set: the interrupt is active low.
            bool activeLow = 0 != (registers[GpioHvMuxCtrl] & 0x10);
            value = (byte)((registers[pointer] & 0xFE) | (interrupt != activeLow ? 1 : 0));
        }
        pointer = (pointer + 1) & 0xFFFF;
        return value;
    }

    public void Stop()
    {
    }

    void Measure()
    {
        bool valid = Distance is double d && 0 <= d && MaximumDistance >= d;
        int millimeters = valid ? (int)Math.Round(Distance!.Value) : 0;
        registers[RangeStatus] = valid ? (byte)0x09 : (byte)0x04;
        registers[FinalRangeMm] = (byte)(millimeters >> 8);
        registers[FinalRangeMm + 1] = (byte)millimeters;
        interrupt = true;
    }
}
