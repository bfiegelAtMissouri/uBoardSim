// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>The MPU-6050's FIFO, power modes, filters, self-test, and detectors, set up through its registers at times the tests
/// choose.</summary>
public class Mpu6050Tests
{
    sealed class Bench
    {
        public Bench() => Mpu = new Mpu6050(() => Time);

        public double Time { get; set; }

        public Mpu6050 Mpu { get; }

        public void Write(byte register, params byte[] values)
        {
            Mpu.Connect(false);
            Mpu.Write(register);
            foreach (byte value in values) Mpu.Write(value);
            Mpu.Stop();
        }

        public byte[] Read(byte register, int count)
        {
            Mpu.Connect(false);
            Mpu.Write(register);
            Mpu.Connect(true);
            var data = new byte[count];
            for (int i = 0; count > i; ++i) data[i] = Mpu.Read(count - 1 > i);
            Mpu.Stop();
            return data;
        }

        public byte Read(byte register) => Read(register, 1)[0];

        public short[] Words(byte register, int count)
        {
            var data = Read(register, 2 * count);
            return Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(2 * i))).ToArray();
        }

        public void Wait(double seconds)
        {
            Time += seconds;
            Mpu.Update();
        }
    }

    [Fact(DisplayName = "MPU-6050: the FIFO takes the selected readings in register order, and gives its last byte again when empty")]
    public void Fifo()
    {
        var bench = new Bench();
        bench.Mpu.Acceleration = (0.5, 0, 1);
        bench.Mpu.AngularRate = (0, 0, 100);
        bench.Write(0x1A, 0x01);
        bench.Write(0x19, 0x09);        // 100 Hz
        bench.Write(0x23, 0x18);        // FIFO_EN: Z rate and acceleration
        bench.Write(0x6A, 0x40);        // USER_CTRL: FIFO_EN
        bench.Write(0x6B, 0x00);
        bench.Wait(0.0205);
        Assert.Equal(16, bench.Words(0x72, 1)[0]);
        Assert.Equal([0x20, 0x00, 0x00, 0x00, 0x40, 0x00, 0x33, 0x2C], bench.Read(0x74, 8));     // 13100 counts
        Assert.Equal(8, bench.Words(0x72, 1)[0]);
        bench.Read(0x74, 8);
        Assert.Equal([0x2C, 0x2C], bench.Read(0x74, 2));
        bench.Write(0x74, 0xA5);
        Assert.Equal(0xA5, bench.Read(0x74));

        bench.Wait(0.010);
        bench.Write(0x6A, 0x04);        // disabled, and reset
        Assert.Equal(0, bench.Words(0x72, 1)[0]);
        Assert.Equal(0x00, bench.Read(0x6A));
    }

    [Fact(DisplayName = "MPU-6050: a full FIFO loses its oldest bytes and signals the overflow on INT")]
    public void FifoOverflow()
    {
        var bench = new Bench();
        bench.Write(0x1A, 0x01);        // 1 kHz
        bench.Write(0x23, 0x80);        // the temperature: 2 bytes a sample
        bench.Write(0x37, 0x20);        // latched
        bench.Write(0x38, 0x10);        // FIFO_OFLOW_EN
        bench.Write(0x6A, 0x40);
        bench.Write(0x6B, 0x00);
        bench.Wait(0.5125);
        Assert.Equal(1024, bench.Words(0x72, 1)[0]);
        Assert.False(bench.Mpu.InterruptPinHigh);
        bench.Mpu.Temperature = 36.53;
        bench.Wait(0.001);
        Assert.True(bench.Mpu.InterruptPinHigh);
        Assert.Equal(0x10, bench.Read(0x3A) & 0x10);
        Assert.False(bench.Mpu.InterruptPinHigh);
        Assert.Equal(1024, bench.Words(0x72, 1)[0]);
        Assert.Equal([0, 0], bench.Read(0x74, 1024)[^2..]);
    }

    [Fact(DisplayName = "MPU-6050: cycle mode takes one sample of the accelerometer at each wake-up, and standby stops an axis")]
    public void CycleAndStandby()
    {
        var bench = new Bench();
        bench.Mpu.AngularRate = (100, 0, 0);
        bench.Write(0x6C, 0x57);        // 5 Hz, the Y accelerometer and all gyroscopes in standby
        bench.Write(0x6B, 0x28);        // CYCLE, TEMP_DIS
        bench.Mpu.Acceleration = (1, 1, 0);
        bench.Wait(0.19);
        Assert.Equal(0, bench.Read(0x3A));
        bench.Wait(0.011);
        Assert.Equal(1, bench.Read(0x3A));
        Assert.Equal([16384, 0, 0, 0, 0, 0, 0], bench.Words(0x3B, 7));
        bench.Wait(0.19);
        Assert.Equal(0, bench.Read(0x3A));
        bench.Write(0x6B, 0x07);        // no clock, no samples
        bench.Wait(1);
        Assert.Equal(0, bench.Read(0x3A));
        Assert.Equal(16384, bench.Words(0x3B, 1)[0]);
    }

    [Fact(DisplayName = "MPU-6050: the low-pass filter smooths a step over its bandwidth's time")]
    public void LowPassFilter()
    {
        var bench = new Bench();
        bench.Write(0x1A, 0x06);        // 5 Hz: a time constant of 32 ms
        bench.Write(0x6B, 0x00);
        bench.Wait(0.1);
        bench.Mpu.Acceleration = (1, 0, 1);
        bench.Wait(1 / (2 * Math.PI * 5));
        Assert.InRange(bench.Words(0x3B, 1)[0] / 16384.0, 0.60, 0.64);
        bench.Wait(0.5);
        Assert.Equal(16384, bench.Words(0x3B, 1)[0]);
        bench.Write(0x1A, 0x00);        // off: 260 Hz
        bench.Mpu.Acceleration = (0, 0, 1);
        bench.Wait(0.01);
        Assert.Equal(0, bench.Words(0x3B, 1)[0]);
    }

    [Fact(DisplayName = "MPU-6050: the self-tests' responses match the factory trim that the trim registers give")]
    public void SelfTest()
    {
        var bench = new Bench();
        bench.Write(0x6B, 0x00);
        bench.Write(0x1C, 0x10);        // ±8 g
        bench.Wait(0.01);
        var before = bench.Words(0x3B, 7);
        bench.Write(0x1B, 0xE0);
        bench.Write(0x1C, 0xF0);
        bench.Wait(0.01);
        var after = bench.Words(0x3B, 7);
        var trim = bench.Read(0x0D, 4);
        for (int axis = 0; 3 > axis; ++axis)
        {
            int accelerometer = trim[axis] >> 5 << 2 | trim[3] >> 4 - 2 * axis & 3, gyroscope = trim[axis] & 0x1F;
            // The register map's formulas for registers 13 to 16.
            double accelerometerTrim = 4096 * 0.34 * Math.Pow(0.92 / 0.34, (accelerometer - 1) / 30.0);
            double gyroscopeTrim = 25 * 131 * Math.Pow(1.046, gyroscope - 1) * (1 == axis ? -1 : 1);
            Assert.InRange((after[axis] - before[axis]) / accelerometerTrim, 0.99, 1.01);
            Assert.InRange((after[axis + 4] - before[axis + 4]) / gyroscopeTrim, 0.99, 1.01);
        }
    }

    [Fact(DisplayName = "MPU-6050: motion over the threshold for its duration pulses INT and names the axis, as Adafruit's example sets it")]
    public void Motion()
    {
        var bench = new Bench();
        bench.Write(0x6B, 0x00);
        bench.Write(0x1C, 0x04);        // the high-pass filter at 0.63 Hz
        bench.Write(0x1F, 1);           // 32 mg
        bench.Write(0x20, 20);          // 20 ms
        bench.Write(0x37, 0x20);        // latched
        bench.Write(0x38, 0x40);        // MOT_EN
        bench.Wait(1);
        Assert.Equal(0, bench.Read(0x3A) & 0x40);
        bench.Mpu.Acceleration = (0, -0.5, 1);
        bench.Wait(0.019);
        Assert.False(bench.Mpu.InterruptPinHigh);
        bench.Wait(0.003);
        Assert.True(bench.Mpu.InterruptPinHigh);
        Assert.Equal(0x20, bench.Read(0x61));       // MOT_YNEG
        Assert.Equal(0, bench.Read(0x61));
        Assert.Equal(0x40, bench.Read(0x3A) & 0x40);
        // The high-pass filter forgets the new position, and then there is nothing more.
        bench.Wait(3);
        bench.Read(0x3A);
        bench.Wait(1);
        Assert.Equal(0, bench.Read(0x3A) & 0x40);
    }

    [Fact(DisplayName = "MPU-6050: free fall interrupts after its duration, and zero motion at its start and its end")]
    public void FreeFallAndZeroMotion()
    {
        var bench = new Bench();
        bench.Write(0x6B, 0x00);
        bench.Write(0x1D, 10);          // 320 mg
        bench.Write(0x1E, 50);          // 50 ms
        bench.Wait(0.1);
        bench.Mpu.Acceleration = (0, 0, 0.1);
        bench.Wait(0.045);
        Assert.Equal(0, bench.Read(0x3A) & 0x80);
        bench.Wait(0.010);
        Assert.Equal(0x80, bench.Read(0x3A) & 0x80);
        bench.Wait(0.1);
        Assert.Equal(0, bench.Read(0x3A) & 0x80);

        bench.Write(0x1C, 0x01);        // the high-pass filter at 5 Hz
        bench.Write(0x21, 2);           // 64 mg
        bench.Write(0x22, 2);           // 128 ms
        bench.Wait(0.1);
        Assert.Equal(0, bench.Read(0x61) & 1);
        bench.Wait(0.05);
        Assert.Equal(0x20, bench.Read(0x3A) & 0x20);
        Assert.Equal(1, bench.Read(0x61) & 1);
        Assert.Equal(1, bench.Read(0x61) & 1);      // the state stays
        bench.Mpu.Acceleration = (1, 0, 0);
        bench.Wait(0.005);
        Assert.Equal(0x20, bench.Read(0x3A) & 0x20);
        Assert.Equal(0, bench.Read(0x61) & 1);
    }
}
