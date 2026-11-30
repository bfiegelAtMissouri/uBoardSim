// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A VL53L1X time-of-flight distance sensor (STMicroelectronics) on I2C, as on Adafruit's and SparkFun's breakouts
/// (address 0x29). Registers have 16-bit addresses, sent most significant byte first, and the address increments in a
/// multi-byte access. Modeled: the identification registers (model 0xEA, module type 0xCC, mask revision 0x10), the
/// firmware-booted flag, the configuration registers as memory, and ranging. While ranging is started
/// (SYSTEM__MODE_START 0x40), a measurement of <see cref="Distance"/> is ready at once after the start and after each
/// interrupt clear: GPIO__TIO_HV_STATUS shows the interrupt at the polarity GPIO_HV_MUX__CTRL selects, the range
/// status is 9 (range valid), and the result is in millimeters. A target farther than <see cref="MaximumDistance"/>
/// (or none, when <see cref="Distance"/> is null) gives range status 4 (signal failure). Timing budgets and the
/// region of interest are kept but do not change the result.
/// </summary>
public sealed class Vl53l1x : II2cDevice
{
    const int GpioHvMuxCtrl = 0x0030, GpioTioHvStatus = 0x0031, PhasecalConfigTimeoutMacrop = 0x004B,
        SystemInterruptClear = 0x0086, SystemModeStart = 0x0087, RangeStatus = 0x0089, FinalRangeMm = 0x0096,
        FirmwareSystemStatus = 0x00E5, ModelId = 0x010F;

    readonly byte[] registers = new byte[0x10000];
    int pointer;
    int addressBytes;
    bool ranging, interrupt;

    public byte Address { get; }

    /// <summary>The distance to the target in millimeters, or null for no target in range.</summary>
    public double? Distance { get; set; } = 500;

    /// <summary>The farthest distance that gives a valid range: 1300 mm in short distance mode (PHASECAL timeout
    /// 0x14), 4000 mm in long.</summary>
    public double MaximumDistance => 0x14 == registers[PhasecalConfigTimeoutMacrop] ? 1300 : 4000;

    public Vl53l1x(byte address = 0x29)
    {
        Address = address;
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
                if (ranging) Measure();
                else interrupt = false;
                break;
            case SystemInterruptClear:
                if (0 != (value & 1))
                {
                    interrupt = false;
                    if (ranging) Measure();
                }
                break;
            case GpioTioHvStatus:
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
