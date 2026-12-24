// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A BME280 temperature, pressure, and humidity sensor (Bosch Sensortec) on I2C, as on Adafruit's and SparkFun's
/// breakouts (address 0x77; 0x76 with SDO low). The registers a driver uses are modeled: the chip ID (0x60), soft
/// reset, the calibration words, ctrl_hum, status, ctrl_meas, config, and the measurement registers. A measurement
/// reports <see cref="Temperature"/>, <see cref="Pressure"/>, and <see cref="Humidity"/> as the raw readings that the
/// datasheet's compensation formulas, with this sensor's calibration words, turn back into those values. Forced mode
/// measures once when ctrl_meas is written and returns to sleep; normal mode goes on, with config's standby time between. A
/// measurement takes the datasheet's typical time for its oversampling (section 9.1), while status shows it and the registers
/// hold the one before. With config's filter off, a temperature or pressure reading has 16 bits and one more for each
/// doubling of its oversampling, to 20; with it on, 20 bits, and each new reading moves the filter's memory by its
/// coefficient's share of the difference (section 3.4.4). Writing config empties the filter. Noise is not modeled; an
/// oversampling setting of 0 skips the reading, as on the chip.
/// </summary>
public sealed class Bme280 : II2cDevice
{
    const byte ChipId = 0xD0, SoftReset = 0xE0, CtrlHum = 0xF2, Status = 0xF3, CtrlMeas = 0xF4, Configuration = 0xF5;

    // Calibration words: Bosch's example values for temperature and pressure (BME280 datasheet, appendix 8) and values
    // read from a production sensor for humidity.
    const ushort T1 = 27504;
    const short T2 = 26435, T3 = -1000;
    const ushort P1 = 36477;
    const short P2 = -10685, P3 = 3024, P4 = 2855, P5 = 140, P6 = -7, P7 = 15500, P8 = -14600, P9 = 6000;
    const byte H1 = 75, H3 = 0;
    const short H2 = 362, H4 = 313, H5 = 50;
    const sbyte H6 = 30;

    readonly byte[] registers = new byte[256];
    int pointer;
    bool expectPointer;
    byte humidityOversampling;
    readonly Func<double>? now;
    double? filteredTemperature, filteredPressure;
    double done = double.PositiveInfinity; // when the measurement under way ends

    public byte Address { get; }

    /// <summary>Temperature in °C (the chip's range is -40 to 85).</summary>
    public double Temperature { get; set; } = 22;

    /// <summary>Pressure in hPa (the chip's range is 300 to 1100).</summary>
    public double Pressure { get; set; } = 1013.25;

    /// <summary>Relative humidity in percent (0 to 100).</summary>
    public double Humidity { get; set; } = 45;

    /// <param name="now">The time in seconds; without it a measurement takes none.</param>
    public Bme280(byte address = 0x77, Func<double>? now = null)
    {
        Address = address;
        this.now = now;
        Reset();
    }

    /// <summary>The supply came on: every register starts at its reset value.</summary>
    public void PowerOn() => Reset();

    void Reset()
    {
        Array.Clear(registers);
        registers[ChipId] = 0x60;
        humidityOversampling = 0;
        filteredTemperature = filteredPressure = null;
        done = double.PositiveInfinity;
        WriteWord(0x88, T1);
        WriteWord(0x8A, T2);
        WriteWord(0x8C, T3);
        WriteWord(0x8E, P1);
        short[] p = [P2, P3, P4, P5, P6, P7, P8, P9];
        for (int i = 0; p.Length > i; ++i) WriteWord(0x90 + 2 * i, p[i]);
        registers[0xA1] = H1;
        WriteWord(0xE1, H2);
        registers[0xE3] = H3;
        registers[0xE4] = (byte)(H4 >> 4);
        registers[0xE5] = (byte)((H4 & 0x0F) | (H5 & 0x0F) << 4);
        registers[0xE6] = (byte)(H5 >> 4);
        registers[0xE7] = (byte)H6;
        // Skipped readings until the first measurement.
        registers[0xF7] = 0x80;
        registers[0xFA] = 0x80;
        registers[0xFD] = 0x80;
    }

    int Mode => registers[CtrlMeas] & 3;

    /// <summary>A measurement's typical time: 1 ms, 2 ms for each sample, and 0.5 ms for pressure and for humidity.</summary>
    double MeasurementSeconds
    {
        get
        {
            static int Samples(int setting) => 0 == setting ? 0 : 1 << Math.Min(setting - 1, 4);
            int temperature = Samples(registers[CtrlMeas] >> 5), pressure = Samples((registers[CtrlMeas] >> 2) & 7), humidity = Samples(humidityOversampling);
            return 0.001 * (1 + 2 * (temperature + pressure + humidity) + (0 < pressure ? 0.5 : 0) + (0 < humidity ? 0.5 : 0));
        }
    }

    // t_sb, config bits 5 to 7, in milliseconds.
    static readonly double[] Standby = [0.5, 62.5, 125, 250, 500, 1000, 10, 20];

    void Start() => done = null == now ? 0 : now() + MeasurementSeconds;

    /// <summary>Ends the measurements whose time has come.</summary>
    void Update()
    {
        double time = now?.Invoke() ?? 0;
        if (time < done)
        {
            return;
        }
        Measure();
        if (3 != Mode)
        {
            registers[CtrlMeas] &= 0xFC; // forced: back to sleep
            done = double.PositiveInfinity;
            return;
        }
        double cycle = MeasurementSeconds + 0.001 * Standby[registers[Configuration] >> 5];
        done = null == now ? 0 : done + cycle * (1 + Math.Floor((time - done) / cycle));
    }

    bool Measuring => null != now && double.PositiveInfinity != done && done - now() <= MeasurementSeconds;

    void WriteWord(int at, int value)
    {
        registers[at] = (byte)value;
        registers[at + 1] = (byte)(value >> 8);
    }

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
            pointer = value;
            Update();
            return true;
        }
        Update();
        // In a write, register addresses and data alternate; an address is taken after each data byte.
        switch (pointer)
        {
            case SoftReset:
                if (0xB6 == value) Reset();
                break;
            case CtrlHum:
                registers[CtrlHum] = (byte)(value & 7);
                break;
            case CtrlMeas:
                registers[CtrlMeas] = value;
                // ctrl_hum takes effect when ctrl_meas is written.
                humidityOversampling = (byte)(registers[CtrlHum] & 7);
                if (0 == (value & 3)) done = double.PositiveInfinity;
                else Start();
                Update();
                break;
            case Configuration:
                registers[Configuration] = value;
                filteredTemperature = filteredPressure = null;
                break;
        }
        expectPointer = true;
        return true;
    }

    public byte Read(bool ack)
    {
        byte value = Status == pointer ? (byte)(Measuring ? 8 : 0) : registers[pointer];
        pointer = (pointer + 1) & 0xFF;
        return value;
    }

    public void Stop()
    {
    }

    void Measure()
    {
        bool temperature = 0 != (registers[CtrlMeas] >> 5), pressure = 0 != ((registers[CtrlMeas] >> 2) & 7);
        int adcT = 0x80000, adcP = 0x80000, adcH = 0x8000;
        if (temperature)
        {
            // The raw pressure and humidity depend on the temperature itself, not on the reading reported for it.
            int rawT = FindAdc(0, (1 << 20) - 1, a => TemperatureFine(a) / 5120.0, Temperature);
            double tFine = TemperatureFine(rawT);
            if (pressure)
            {
                int rawP = FindAdc(0, (1 << 20) - 1, a => -CompensatePressure(a, tFine), -Pressure * 100);
                adcP = Reported(rawP, (registers[CtrlMeas] >> 2) & 7, ref filteredPressure);
            }
            adcT = Reported(rawT, registers[CtrlMeas] >> 5, ref filteredTemperature);
            if (0 != humidityOversampling) adcH = FindAdc(0, 0xFFFF, a => CompensateHumidity(a, tFine), Humidity);
        }
        registers[0xF7] = (byte)(adcP >> 12);
        registers[0xF8] = (byte)(adcP >> 4);
        registers[0xF9] = (byte)(adcP << 4);
        registers[0xFA] = (byte)(adcT >> 12);
        registers[0xFB] = (byte)(adcT >> 4);
        registers[0xFC] = (byte)(adcT << 4);
        registers[0xFD] = (byte)(adcH >> 8);
        registers[0xFE] = (byte)adcH;
    }

    /// <summary>A 20-bit reading as the output registers show it: through the filter, or with the resolution that the
    /// oversampling gives.</summary>
    int Reported(int raw, int oversampling, ref double? memory)
    {
        int filter = (registers[Configuration] >> 2) & 7;
        if (0 == filter)
        {
            int step = 1 << (4 - Math.Min(oversampling - 1, 4));
            return Math.Min((raw + step / 2) / step * step, (1 << 20) - step);
        }
        double share = 1.0 / (1 << Math.Min(filter, 4));
        memory = memory is { } before ? before + (raw - before) * share : raw;
        return (int)Math.Round(memory.Value);
    }

    /// <summary>The raw reading in [low, high] whose compensated value, which rises with the reading, is closest to
    /// <paramref name="target"/>.</summary>
    static int FindAdc(int low, int high, Func<int, double> compensated, double target)
    {
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (compensated(middle) < target) low = middle + 1;
            else high = middle;
        }
        if (0 < low && Math.Abs(compensated(low - 1) - target) < Math.Abs(compensated(low) - target)) --low;
        return low;
    }

    // The floating point compensation formulas of the BME280 datasheet (section 8.1).

    static double TemperatureFine(int adcT)
    {
        double var1 = (adcT / 16384.0 - T1 / 1024.0) * T2;
        double x = adcT / 131072.0 - T1 / 8192.0;
        return var1 + x * x * T3;
    }

    /// <summary>Pressure in Pa.</summary>
    static double CompensatePressure(int adcP, double tFine)
    {
        double var1 = tFine / 2.0 - 64000.0;
        double var2 = var1 * var1 * P6 / 32768.0;
        var2 += var1 * P5 * 2.0;
        var2 = var2 / 4.0 + P4 * 65536.0;
        var1 = (P3 * var1 * var1 / 524288.0 + P2 * var1) / 524288.0;
        var1 = (1.0 + var1 / 32768.0) * P1;
        if (0 == var1) return 0;
        double p = 1048576.0 - adcP;
        p = (p - var2 / 4096.0) * 6250.0 / var1;
        var1 = P9 * p * p / 2147483648.0;
        var2 = p * P8 / 32768.0;
        return p + (var1 + var2 + P7) / 16.0;
    }

    /// <summary>Relative humidity in percent, before the datasheet's clamp to 0 to 100.</summary>
    static double CompensateHumidity(int adcH, double tFine)
    {
        double h = tFine - 76800.0;
        h = (adcH - (H4 * 64.0 + H5 / 16384.0 * h))
            * (H2 / 65536.0 * (1.0 + H6 / 67108864.0 * h * (1.0 + H3 / 67108864.0 * h)));
        return h * (1.0 - H1 * h / 524288.0);
    }
}
