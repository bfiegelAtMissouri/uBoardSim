// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The I2C sensors of the Qwiic and STEMMA QT kits, driven through their registers the way their drivers do, with no
/// microcontroller: the LSM6DSOX, the BME280 (checked against the datasheet's compensation formulas), and the
/// VL53L1X.
/// </summary>
public class SensorPartsTests
{
    static void Write(II2cDevice device, params byte[] bytes)
    {
        Assert.True(device.Connect(false));
        foreach (byte b in bytes) Assert.True(device.Write(b));
        device.Stop();
    }

    static byte[] Read(II2cDevice device, byte[] address, int count)
    {
        Assert.True(device.Connect(false));
        foreach (byte b in address) device.Write(b);
        Assert.True(device.Connect(true));
        var data = new byte[count];
        for (int i = 0; count > i; ++i) data[i] = device.Read(count - 1 > i);
        device.Stop();
        return data;
    }

    [Fact(DisplayName = "LSM6DSOX: WHO_AM_I, reset, and acceleration, angular rate, and temperature at the selected full scales")]
    public void Lsm6dsoxReadings()
    {
        var imu = new Lsm6dsox { Acceleration = (1, -2, 9.80665), AngularRate = (100, -50, 25), Temperature = 30 };
        Assert.Equal(0x6A, imu.Address);
        Assert.Equal([0x6C], Read(imu, [0x0F], 1));
        // Powered down: the outputs read 0.
        Assert.Equal(new byte[14], Read(imu, [0x20], 14));
        Write(imu, 0x10, 0x48);     // CTRL1_XL: 104 Hz, ±4 g (0.122 mg/LSB)
        Write(imu, 0x11, 0x4C);     // CTRL2_G: 104 Hz, ±2000 dps (70 mdps/LSB)
        Assert.Equal([0x07], Read(imu, [0x1E], 1));
        var data = Read(imu, [0x20], 14);
        short Word(int i) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(i));
        Assert.Equal(5 * 256, Word(0));
        Assert.Equal((short)Math.Round(100 * 1000 / 70.0), Word(2));
        Assert.Equal((short)Math.Round(-50 * 1000 / 70.0), Word(4));
        Assert.Equal((short)Math.Round(1 / 9.80665 * 1000 / 0.122), Word(8));
        Assert.Equal((short)Math.Round(1000 / 0.122), Word(12));
        Write(imu, 0x12, 0x01);     // CTRL3_C: SW_RESET
        Assert.Equal([0x04], Read(imu, [0x12], 1));
        Assert.Equal([0x00], Read(imu, [0x10], 1));
    }

    [Fact(DisplayName = "BME280: a forced measurement compensates, with the calibration words read back, to the set values")]
    public void Bme280Readings()
    {
        var sensor = new Bme280 { Temperature = 23.4, Pressure = 987.6, Humidity = 55.5 };
        Assert.Equal([0x60], Read(sensor, [0xD0], 1));
        var c = Read(sensor, [0x88], 24);
        var h = Read(sensor, [0xE1], 7);
        byte h1 = Read(sensor, [0xA1], 1)[0];
        Write(sensor, 0xF2, 0x01, 0xF4, 0x25);   // humidity x1; temperature x1, pressure x1, forced
        Assert.Equal([0x24], Read(sensor, [0xF4], 1));   // back to sleep
        var raw = Read(sensor, [0xF7], 8);
        int adcP = raw[0] << 12 | raw[1] << 4 | raw[2] >> 4, adcT = raw[3] << 12 | raw[4] << 4 | raw[5] >> 4;
        int adcH = raw[6] << 8 | raw[7];

        // The datasheet's floating point compensation (section 8.1), from the calibration words the sensor gives.
        ushort U(int i) => BinaryPrimitives.ReadUInt16LittleEndian(c.AsSpan(i));
        short S(int i) => BinaryPrimitives.ReadInt16LittleEndian(c.AsSpan(i));
        double var1 = (adcT / 16384.0 - U(0) / 1024.0) * S(2);
        double var2 = Math.Pow(adcT / 131072.0 - U(0) / 8192.0, 2) * S(4);
        double tFine = var1 + var2;
        Assert.Equal(23.4, tFine / 5120.0, 0.01);
        var1 = tFine / 2.0 - 64000.0;
        var2 = var1 * var1 * S(16) / 32768.0 + var1 * S(14) * 2.0;
        var2 = var2 / 4.0 + S(12) * 65536.0;
        var1 = (S(10) * var1 * var1 / 524288.0 + S(8) * var1) / 524288.0;
        var1 = (1.0 + var1 / 32768.0) * U(6);
        double p = (1048576.0 - adcP - var2 / 4096.0) * 6250.0 / var1;
        p += (S(22) * p * p / 2147483648.0 + p * S(20) / 32768.0 + S(18)) / 16.0;
        Assert.Equal(987.6, p / 100, 0.02);
        short h2 = BinaryPrimitives.ReadInt16LittleEndian(h);
        int h4 = h[3] << 4 | (h[4] & 0x0F), h5 = h[5] << 4 | h[4] >> 4;
        double x = tFine - 76800.0;
        x = (adcH - (h4 * 64.0 + h5 / 16384.0 * x)) * (h2 / 65536.0 * (1.0 + (sbyte)h[6] / 67108864.0 * x * (1.0 + h[2] / 67108864.0 * x)));
        x *= 1.0 - h1 * x / 524288.0;
        Assert.Equal(55.5, x, 0.05);
    }

    [Fact(DisplayName = "VL53L1X: model ID, ranging with data ready and interrupt clear, and a target out of range")]
    public void Vl53l1xRanging()
    {
        var sensor = new Vl53l1x { Distance = 812 };
        Assert.Equal([0xEA, 0xCC, 0x10], Read(sensor, [0x01, 0x0F], 3));
        Assert.Equal(0, Read(sensor, [0x00, 0x31], 1)[0] & 1);
        Write(sensor, 0x00, 0x87, 0x40);           // start ranging
        Assert.Equal(1, Read(sensor, [0x00, 0x31], 1)[0] & 1);
        Assert.Equal([0x09], Read(sensor, [0x00, 0x89], 1));
        Assert.Equal(812, BinaryPrimitives.ReadUInt16BigEndian(Read(sensor, [0x00, 0x96], 2)));
        sensor.Distance = 5000;
        Write(sensor, 0x00, 0x86, 0x01);           // clear the interrupt: the next measurement
        Assert.Equal([0x04], Read(sensor, [0x00, 0x89], 1));
        Write(sensor, 0x00, 0x30, 0x11);           // active low interrupt
        Assert.Equal(0, Read(sensor, [0x00, 0x31], 1)[0] & 1);
        Write(sensor, 0x00, 0x87, 0x00);           // stop
        Assert.Equal(1, Read(sensor, [0x00, 0x31], 1)[0] & 1);
    }

    [Theory(DisplayName = "VL53L1X: the first result after the timing budget, and the others a period apart, or two when the budget is longer")]
    [InlineData(0x00AD, 46, 100)]       // 50 ms in long distance mode
    [InlineData(0x01CC, 92, 100)]       // 100 ms
    [InlineData(0x02D9, 184, 200)]      // 200 ms
    public void Vl53l1xTiming(int budget, double first, double between)
    {
        double now = 1;
        var sensor = new Vl53l1x(now: () => now);
        bool Ready() => 1 == (Read(sensor, [0x00, 0x31], 1)[0] & 1);
        Write(sensor, 0x00, 0x5E, (byte)(budget >> 8), (byte)budget);
        Write(sensor, 0x00, 0x6C, 0x00, 0x00, 0x0F, 0x89);      // ST's driver's register value for 100 ms
        Write(sensor, 0x00, 0x87, 0x40);
        double started = now;
        foreach (double at in new[] { first, first + between, first + 2 * between })
        {
            now = started + 0.001 * (at - 0.5);
            Assert.False(Ready());
            now = started + 0.001 * (at + 0.5);
            Assert.True(Ready());
            Write(sensor, 0x00, 0x86, 0x01);
        }
    }

    [Fact(DisplayName = "BME280: a forced measurement takes its typical time, with the status bit set until it ends")]
    public void Bme280Timing()
    {
        double now = 1;
        var sensor = new Bme280(now: () => now);
        Write(sensor, 0xF2, 0x01, 0xF4, 0x25);                  // each once: 1 + 2 + 2.5 + 2.5 ms
        now += 0.0079;
        Assert.Equal([0x08], Read(sensor, [0xF3], 1));
        Assert.Equal([0x25], Read(sensor, [0xF4], 1));
        now += 0.0002;
        Assert.Equal([0x00], Read(sensor, [0xF3], 1));
        Assert.Equal([0x24], Read(sensor, [0xF4], 1));
    }

    [Fact(DisplayName = "MAX17048: version, cell voltage, state of charge, charge rate, and the reset command's NACK")]
    public void Max17048Readings()
    {
        var gauge = new Max17048 { CellVoltage = 3.7, StateOfCharge = 42.5, ChargeRate = -10.4 };
        Assert.Equal(0x36, gauge.Address);
        Assert.Equal([0x00, 0x12], Read(gauge, [0x08], 2));
        Assert.Equal((int)Math.Round(3.7 / 78.125e-6), BinaryPrimitives.ReadUInt16BigEndian(Read(gauge, [0x02], 2)));
        Assert.Equal(42.5 * 256, BinaryPrimitives.ReadUInt16BigEndian(Read(gauge, [0x04], 2)));
        Assert.Equal(-50, BinaryPrimitives.ReadInt16BigEndian(Read(gauge, [0x16], 2)));
        Write(gauge, 0x0C, 0x97, 0x9C);                    // CONFIG: sleep
        Assert.Equal([0x97, 0x9C], Read(gauge, [0x0C], 2));
        Assert.True(gauge.Connect(false));
        Assert.True(gauge.Write(0xFE));
        Assert.True(gauge.Write(0x54));
        Assert.False(gauge.Write(0x00));                   // the chip resets and does not acknowledge
        Assert.Equal([0x97, 0x1C], Read(gauge, [0x0C], 2));
    }

    [Fact(DisplayName = "BME280: with the filter off, a reading has 16 to 20 bits by its oversampling; with it on, 20 bits that follow a change by the coefficient")]
    public void Bme280Filter()
    {
        var sensor = new Bme280 { Temperature = 21.37, Pressure = 1001.3 };
        (int Pressure, int Temperature) Measure(byte config, byte control)
        {
            Write(sensor, 0xF5, config);
            return Again(control);
        }
        (int Pressure, int Temperature) Again(byte control)
        {
            Write(sensor, 0xF4, control);
            var raw = Read(sensor, [0xF7], 6);
            return (raw[0] << 12 | raw[1] << 4 | raw[2] >> 4, raw[3] << 12 | raw[4] << 4 | raw[5] >> 4);
        }
        var fine = Measure(0x00, 0xB5);                     // both 16 times
        for (int oversampling = 1; 5 >= oversampling; ++oversampling)
        {
            int step = 1 << (5 - oversampling);
            var reading = Measure(0x00, (byte)(oversampling << 5 | oversampling << 2 | 1));
            Assert.Equal(0, reading.Pressure % step);
            Assert.Equal(0, reading.Temperature % step);
            Assert.InRange(reading.Pressure - fine.Pressure, -step / 2, step / 2);
        }
        foreach (var (code, coefficient) in new[] { (1, 2), (2, 4), (3, 8), (4, 16), (7, 16) })
        {
            sensor.Temperature = 21.37;
            var start = Measure((byte)(code << 2), 0x25);   // each once
            Assert.Equal(fine, start);
            sensor.Temperature = 40;
            int first = Again(0x25).Temperature, second = Again(0x25).Temperature;
            int end = Measure(0x00, 0xB5).Temperature;
            double share = 1.0 / coefficient, distance = end - start.Temperature;
            Assert.Equal(share * distance, first - start.Temperature, 1.0);
            Assert.Equal((1 - (1 - share) * (1 - share)) * distance, second - start.Temperature, 1.0);
        }
    }

    [Theory(DisplayName = "DS1307: SQW/OUT gives the square wave its rate bits select, and the level of OUT without one")]
    [InlineData(0x10, 1)]
    [InlineData(0x11, 4096)]
    [InlineData(0x12, 8192)]
    [InlineData(0x13, 32768)]
    public void Ds1307SquareWave(byte control, double hertz)
    {
        double now = 0;
        var clock = new Ds1307(() => now, new DateTime(2026, 1, 1));
        Assert.Equal([0x03], Read(clock, [0x07], 1));
        Assert.True(clock.OutputLow);
        Write(clock, 0x07, 0x80);
        Assert.False(clock.OutputLow);
        Assert.Equal(double.PositiveInfinity, clock.NextChange);
        now = 0.3;
        Write(clock, 0x00, 0x00);                           // the second starts again here
        Write(clock, 0x07, control);
        bool low = true;
        for (int change = 1; 9 > change; ++change)
        {
            Assert.Equal(low, clock.OutputLow);
            Assert.Equal(0.3 + change / (2 * hertz), clock.NextChange, 1e-9);
            now = clock.NextChange;
            clock.Update();
            low = !low;
        }
        if (1 == hertz)
        {
            Assert.Equal([0x04], Read(clock, [0x00], 1));   // the output fell as the seconds advanced
        }
    }

    [Fact(DisplayName = "SSD1306: with its supply off the glass is dark, and back on it needs setting up again")]
    public void OledSupply()
    {
        var oled = new Ssd1306();
        Commands(oled, 0xAF, 0xA5, 0xA1, 0xC8, 0x20, 0x00, 0x81, 0x10);
        Assert.True(oled.Pixel(0, 0));
        ((II2cDevice)oled).PowerOff();
        Assert.False(oled.Pixel(0, 0));
        ((II2cDevice)oled).PowerOn();
        Assert.False(oled.DisplayOn || oled.EntireOn || oled.SegmentRemap || oled.ComReversed);
        Assert.Equal(0x7F, oled.Contrast);
    }

    private static void Commands(Ssd1306 oled, params byte[] commands)
    {
        Assert.True(oled.Connect(false));
        foreach (byte value in (byte[])[0x00, .. commands]) Assert.True(oled.Write(value));
        oled.Stop();
    }

    [Fact(DisplayName = "SSD1306: scrolling moves the pages set by a column every 5 frames, and the scroll area's rows with the vertical commands")]
    public void Ssd1306Scrolling()
    {
        double now = 0;
        var oled = new Ssd1306(now: () => now);
        Commands(oled, 0xAF, 0xA1, 0xC8, 0x20, 0x00);
        Write(oled, 0x40, 0x01);                            // the top left pixel
        // As Adafruit's startscrollright(0, 15) sends it, but for page 0 alone.
        Commands(oled, 0x26, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0x2F);
        double step = 5 * 54 * 64 / 370_000.0;              // frames, clocks a row, rows, over the oscillator's rate
        Assert.Equal(step, oled.NextChange, 1e-9);
        for (int column = 1; 3 >= column; ++column)
        {
            now = oled.NextChange;
            oled.Update();
            Assert.True(oled.Pixel(column, 0));
            Assert.False(oled.Pixel(column - 1, 0));
        }
        Commands(oled, 0x2E);
        Assert.Equal(double.PositiveInfinity, oled.NextChange);
        // Left, every 2 frames, wrapping round the edge.
        Commands(oled, 0x27, 0x00, 0x00, 0x07, 0x07, 0x00, 0xFF, 0x2F);
        for (int i = 0; 4 > i; ++i)
        {
            now = oled.NextChange;
            oled.Update();
        }
        Assert.True(oled.Pixel(127, 0));
        Commands(oled, 0x2E);
        // Right and up one row a step, in all 64 rows: the top row comes round at the bottom.
        Commands(oled, 0xA3, 0, 64, 0x29, 0x00, 0x00, 0x00, 0x07, 0x01, 0x2F);
        now = oled.NextChange;
        oled.Update();
        Assert.True(oled.Pixel(0, 63));
        Commands(oled, 0x2E);
        Assert.True(oled.Pixel(0, 0));
    }

    [Fact(DisplayName = "SSD1306: display offset moves the picture by rows, and rows past the multiplex ratio stay dark")]
    public void Ssd1306Offset()
    {
        var oled = new Ssd1306();
        Commands(oled, 0xAF, 0xA1, 0xC8);
        Write(oled, 0x40, 0x01);
        int Lit() => Enumerable.Range(0, 64).Where(y => oled.Pixel(0, y)).DefaultIfEmpty(-1).Single();
        Assert.Equal(0, Lit());
        Commands(oled, 0xD3, 8);
        Assert.Equal(56, Lit());
        Commands(oled, 0xD3, 0, 0xA8, 31);                  // as for a 128x32 glass
        Assert.Equal(32, Lit());
        Commands(oled, 0xA5);                               // every scanned row lit
        Assert.False(oled.Pixel(0, 31));
        Assert.True(oled.Pixel(0, 32));
    }
}
