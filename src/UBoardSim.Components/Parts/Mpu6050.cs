// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: MPU-6000 and MPU-6050 Register Map and Descriptions, revision 4.2 (InvenSense RM-MPU-6000A-00).

namespace UBoardSim.Components;

/// <summary>
/// An MPU-6050 accelerometer and gyroscope (InvenSense) on I2C, address 0x68 (0x69 with AD0 high), as on the GY-521
/// module. Modeled: WHO_AM_I (0x68), PWR_MGMT_1 (sleep after power-up, device reset), the configuration registers as
/// memory, the full-scale ranges of GYRO_CONFIG and ACCEL_CONFIG, INT_STATUS with data ready always set, and the
/// measurement registers, which report <see cref="Acceleration"/>, <see cref="AngularRate"/>, and
/// <see cref="Temperature"/> at the ranges set while the chip is awake (zero while it sleeps). The register address
/// increments in a multi-byte read or write. The FIFO, the digital low-pass filter, self-test, and the auxiliary I2C
/// bus are not modeled.
/// </summary>
public sealed class Mpu6050 : II2cDevice
{
    const int GyroConfig = 0x1B, AccelConfig = 0x1C, IntStatus = 0x3A, AccelXoutH = 0x3B, PwrMgmt1 = 0x6B,
        WhoAmI = 0x75;

    readonly byte[] registers = new byte[128];
    int pointer;
    bool expectPointer;

    public Mpu6050() => Reset();

    /// <summary>The level of the AD0 pin, which sets the address's low bit.</summary>
    public bool Ad0High { get; set; }

    public byte Address => (byte)(Ad0High ? 0x69 : 0x68);

    /// <summary>Acceleration in g along x, y, and z (the chip's ranges reach ±16 g).</summary>
    public (double X, double Y, double Z) Acceleration { get; set; } = (0, 0, 1);

    /// <summary>Angular rate in degrees per second about x, y, and z (the ranges reach ±2000 °/s).</summary>
    public (double X, double Y, double Z) AngularRate { get; set; }

    /// <summary>Die temperature in °C (the chip's range is -40 to 85).</summary>
    public double Temperature { get; set; } = 25;

    /// <summary>True while the chip sleeps (PWR_MGMT_1 bit 6), as it does after power-up.</summary>
    public bool Sleeping => 0 != (registers[PwrMgmt1] & 0x40);

    void Reset()
    {
        Array.Clear(registers);
        registers[PwrMgmt1] = 0x40;
        registers[WhoAmI] = 0x68;
    }

    public bool Connect(bool read)
    {
        if (read)
        {
            Measure();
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
            pointer = value & 0x7F;
            return true;
        }
        switch (pointer)
        {
            case PwrMgmt1 when 0 != (value & 0x80):
                Reset();
                break;
            case WhoAmI or IntStatus:
            case >= AccelXoutH and <= 0x48:
                break;
            default:
                registers[pointer] = value;
                break;
        }
        pointer = (pointer + 1) & 0x7F;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = registers[pointer];
        pointer = (pointer + 1) & 0x7F;
        return value;
    }

    public void Stop()
    {
    }

    /// <summary>Puts the readings in the measurement registers at the ranges set: ±2, 4, 8, or 16 g at 16384, 8192,
    /// 4096, or 2048 counts a g; ±250, 500, 1000, or 2000 °/s at 131, 65.5, 32.8, or 16.4 counts a degree per second;
    /// and temperature as 340 counts a degree from 36.53 °C.</summary>
    void Measure()
    {
        registers[IntStatus] = 0x01;
        if (Sleeping)
        {
            Array.Clear(registers, AccelXoutH, 14);
            return;
        }
        double accelScale = 16384 >> (registers[AccelConfig] >> 3 & 3);
        double gyroScale = 131.0 / (1 << (registers[GyroConfig] >> 3 & 3));
        double[] values =
        [
            Acceleration.X * accelScale, Acceleration.Y * accelScale, Acceleration.Z * accelScale,
            (Temperature - 36.53) * 340,
            AngularRate.X * gyroScale, AngularRate.Y * gyroScale, AngularRate.Z * gyroScale,
        ];
        for (int i = 0; values.Length > i; ++i)
        {
            short count = (short)Math.Clamp(Math.Round(values[i]), short.MinValue, short.MaxValue);
            registers[AccelXoutH + 2 * i] = (byte)(count >> 8);
            registers[AccelXoutH + 2 * i + 1] = (byte)count;
        }
    }
}
