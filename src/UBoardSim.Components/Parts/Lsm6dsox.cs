// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// An LSM6DSOX accelerometer and gyroscope (STMicroelectronics) on I2C, as on Adafruit's LSM6DSOX breakout (address
/// 0x6A; 0x6B with SA0 high). The registers a driver uses are modeled: WHO_AM_I (0x6C), the control registers with
/// software reset and address auto-increment, STATUS_REG, and the temperature, angular rate, and acceleration outputs,
/// which report <see cref="Acceleration"/>, <see cref="AngularRate"/>, and <see cref="Temperature"/> at the full-scale
/// range the program set, while the sensor's output data rate is not zero. A new sample is ready at every read;
/// filtering, the FIFO, and the embedded functions (pedometer, tap, machine learning core) are not modeled.
/// </summary>
public sealed class Lsm6dsox : II2cDevice
{
    const byte FuncCfgAccess = 0x01, WhoAmI = 0x0F, Ctrl1Xl = 0x10, Ctrl2G = 0x11, Ctrl3C = 0x12, StatusReg = 0x1E,
        OutTempL = 0x20, OutxLA = 0x28;
    const double StandardGravity = 9.80665;

    readonly byte[] user = new byte[128];
    readonly byte[] embedded = new byte[128];
    int pointer;
    bool expectPointer;

    public byte Address { get; }

    /// <summary>Acceleration along the sensor's X, Y, and Z axes in m/s², gravity included: lying flat, Z reads
    /// +9.81.</summary>
    public (double X, double Y, double Z) Acceleration { get; set; } = (0, 0, StandardGravity);

    /// <summary>Angular rate about the X, Y, and Z axes in degrees per second.</summary>
    public (double X, double Y, double Z) AngularRate { get; set; }

    /// <summary>The die temperature in °C.</summary>
    public double Temperature { get; set; } = 25;

    public Lsm6dsox(byte address = 0x6A)
    {
        Address = address;
        Reset();
    }

    void Reset()
    {
        Array.Clear(user);
        Array.Clear(embedded);
        user[WhoAmI] = 0x6C;
        user[Ctrl3C] = 0x04;    // IF_INC: the address increments in a multi-byte access.
    }

    // FUNC_CFG_ACCESS bit 7 switches to the embedded functions registers (register 0x01 stays in reach).
    byte[] Bank(int register) => 0 != (user[FuncCfgAccess] & 0x80) && FuncCfgAccess != register ? embedded : user;

    public bool Connect(bool read)
    {
        if (!read) expectPointer = true;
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
        if (Ctrl3C == pointer && user == Bank(pointer) && 0 != (value & 0x81))
        {
            // SW_RESET (bit 0) and BOOT (bit 7) restore the reset values and clear themselves.
            Reset();
        }
        else if (WhoAmI != pointer || user != Bank(pointer)) Bank(pointer)[pointer] = value;
        Advance();
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = user == Bank(pointer) ? Output(pointer) : embedded[pointer];
        Advance();
        return value;
    }

    public void Stop()
    {
    }

    void Advance()
    {
        if (0 != (user[Ctrl3C] & 0x04)) pointer = (pointer + 1) & 0x7F;
    }

    bool AccelerometerOn => 0 != (user[Ctrl1Xl] >> 4);
    bool GyroscopeOn => 0 != (user[Ctrl2G] >> 4);

    byte Output(int register)
    {
        if (StatusReg == register)
            return (byte)((AccelerometerOn ? 1 : 0) | (GyroscopeOn ? 2 : 0) | (AccelerometerOn || GyroscopeOn ? 4 : 0));
        if (OutTempL > register || OutxLA + 6 <= register) return user[register];
        int index = (register - OutTempL) / 2;
        int raw = 0;
        if (0 == index)
        {
            // 256 LSB/°C, 0 at 25 °C.
            if (AccelerometerOn || GyroscopeOn) raw = Clamp((Temperature - 25) * 256);
        }
        else if (4 > index)
        {
            if (GyroscopeOn)
            {
                double rate = 1 == index ? AngularRate.X : 2 == index ? AngularRate.Y : AngularRate.Z;
                raw = Clamp(rate * 1000 / GyroscopeSensitivity);
            }
        }
        else if (AccelerometerOn)
        {
            double a = 4 == index ? Acceleration.X : 5 == index ? Acceleration.Y : Acceleration.Z;
            raw = Clamp(a / StandardGravity * 1000 / AccelerometerSensitivity);
        }
        return 0 == (register & 1) ? (byte)raw : (byte)(raw >> 8);
    }

    /// <summary>mg per LSB for the full scale in CTRL1_XL bits 3 and 2 (±2, ±16, ±4, ±8 g).</summary>
    double AccelerometerSensitivity => ((user[Ctrl1Xl] >> 2) & 3) switch { 0 => 0.061, 1 => 0.488, 2 => 0.122, _ => 0.244 };

    /// <summary>mdps per LSB for the full scale in CTRL2_G: FS_125 (bit 1), else bits 3 and 2 (±250 to ±2000 dps).
    /// </summary>
    double GyroscopeSensitivity => 0 != (user[Ctrl2G] & 0x02) ? 4.375
        : ((user[Ctrl2G] >> 2) & 3) switch { 0 => 8.75, 1 => 17.5, 2 => 35, _ => 70 };

    static int Clamp(double value) => (int)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
}
