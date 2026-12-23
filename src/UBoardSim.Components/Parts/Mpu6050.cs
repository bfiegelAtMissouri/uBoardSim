// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: MPU-6000 and MPU-6050 Register Map and Descriptions, revision 4.2 (InvenSense RM-MPU-6000A-00).

namespace UBoardSim.Components;

/// <summary>
/// An MPU-6050 accelerometer and gyroscope (InvenSense) on I2C, address 0x68 (0x69 with AD0 high), as on the GY-521
/// module. Modeled: WHO_AM_I (0x68), PWR_MGMT_1 (sleep after power-up, device reset), the configuration registers as
/// memory, the full-scale ranges of GYRO_CONFIG and ACCEL_CONFIG, the sample rate of SMPLRT_DIV and CONFIG, the data ready
/// interrupt with INT_STATUS, INT_ENABLE, and INT_PIN_CFG, and the measurement registers, which at each sample take <see cref="Acceleration"/>, <see cref="AngularRate"/>, and
/// <see cref="Temperature"/> at the ranges set and keep them while the chip sleeps. Without a clock, every read is a new sample. The register address
/// increments in a multi-byte read or write. The FIFO, the digital low-pass filter, self-test, and the auxiliary I2C
/// bus are not modeled.
/// </summary>
public sealed class Mpu6050 : II2cDevice, IInterruptingSensor
{
    const int SampleRateDivider = 0x19, Config = 0x1A, InterruptPinConfig = 0x37, InterruptEnable = 0x38;
    const int GyroConfig = 0x1B, AccelConfig = 0x1C, IntStatus = 0x3A, AccelXoutH = 0x3B,
        ExternalSensorEnd = 0x60, PwrMgmt1 = 0x6B,
        WhoAmI = 0x75;

    readonly byte[] registers = new byte[128];
    int pointer;
    bool expectPointer;

    /// <summary>INT's pulse when it is not latched.</summary>
    const double PulseSeconds = 50e-6;

    readonly Func<double>? now;
    double samplingSince;
    long samples;
    bool pulsing;

    /// <param name="now">The time in seconds; without it, there is always a new sample and no interrupt.</param>
    public Mpu6050(Func<double>? now = null)
    {
        this.now = now;
        Reset();
    }

    public event Action? Changed;

    public double NextChange { get; private set; } = double.PositiveInfinity;

    /// <summary>The time between samples: the gyroscope's 8 kHz (1 kHz with the low-pass filter on) divided by
    /// SMPLRT_DIV + 1.</summary>
    double SamplePeriod => (1 + registers[SampleRateDivider]) / ((registers[Config] & 7) is 0 or 7 ? 8000.0 : 1000.0);

    bool Latched => 0 != (registers[InterruptPinConfig] & 0x20);

    /// <summary>INT's level: a pulse at each sample or, latched, active until the status is cleared; active high, or
    /// low with INT_LEVEL set.</summary>
    public bool InterruptPinHigh
    {
        get
        {
            bool active = 0 != (registers[InterruptEnable] & 1) && (Latched ? 0 != registers[IntStatus] : pulsing);
            return active != (0 != (registers[InterruptPinConfig] & 0x80));
        }
    }

    /// <summary>True when INT is an open drain (INT_OPEN) instead of push-pull.</summary>
    public bool InterruptOpenDrain => 0 != (registers[InterruptPinConfig] & 0x40);

    /// <summary>Takes the samples due by now.</summary>
    public void Update()
    {
        TakeSamples();
        Changed?.Invoke();
    }

    void TakeSamples()
    {
        if (null == now)
        {
            if (!Sleeping) Measure();
            return;
        }
        if (Sleeping)
        {
            pulsing = false;
            NextChange = double.PositiveInfinity;
            return;
        }
        // A thousandth of a microsecond covers the rounding of a time computed from the sample count.
        const double Rounding = 1e-9;
        double period = SamplePeriod, elapsed = now() - samplingSince + Rounding;
        long due = (long)(elapsed / period);
        if (samples < due)
        {
            samples = due;
            Measure();
        }
        pulsing = 0 < samples && PulseSeconds > elapsed - samples * period;
        NextChange = 0 == (registers[InterruptEnable] & 1) ? double.PositiveInfinity
            : samplingSince + (pulsing && !Latched ? samples * period + PulseSeconds : (samples + 1) * period);
    }

    void RestartSampling()
    {
        samplingSince = now?.Invoke() ?? 0;
        samples = 0;
    }

    void ClearStatus() => registers[IntStatus] = 0;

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
        RestartSampling();
    }

    public bool Connect(bool read)
    {
        if (read)
        {
            Update();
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
        TakeSamples();
        bool slept = Sleeping;
        double period = SamplePeriod;
        switch (pointer)
        {
            case PwrMgmt1 when 0 != (value & 0x80):
                Reset();
                break;
            case WhoAmI or IntStatus:
            case >= AccelXoutH and <= ExternalSensorEnd:
                break;
            default:
                registers[pointer] = value;
                break;
        }
        pointer = (pointer + 1) & 0x7F;
        if (slept != Sleeping || period != SamplePeriod)
        {
            RestartSampling();
        }
        Update();
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = registers[pointer];
        // Reading INT_STATUS clears it; with INT_RD_CLEAR, so does reading any register.
        if (IntStatus == pointer || 0 != (registers[InterruptPinConfig] & 0x10))
        {
            ClearStatus();
            Changed?.Invoke();
        }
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
