// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>The PMSA003I particulate matter sensor and the LTR-390UV light sensor through their I2C transfers.</summary>
public class AirQualityUvTests
{
    static byte[] ReadBytes(II2cDevice device, int count)
    {
        Assert.True(device.Connect(true));
        var bytes = new byte[count];
        for (int i = 0; count > i; ++i) bytes[i] = device.Read(count - 1 > i);
        device.Stop();
        return bytes;
    }

    static void WriteBytes(II2cDevice device, params byte[] bytes)
    {
        Assert.True(device.Connect(false));
        foreach (byte b in bytes) device.Write(b);
        device.Stop();
    }

    static byte[] ReadRegisters(II2cDevice device, byte register, int count)
    {
        WriteBytes(device, register);
        return ReadBytes(device, count);
    }

    [Fact(DisplayName = "PMSA003I: each read returns the 32-byte frame from its start, with BM, length 28, the values big-endian, and the checksum of the first 30 bytes")]
    public void PmsaFrame()
    {
        var sensor = new Pmsa003i { Concentration = (3, 260, 300) };
        sensor.Counts[0] = 1234;
        byte[] frame = ReadBytes(sensor, 32);
        Assert.Equal(new byte[] { 0x42, 0x4D, 0, 28 }, frame[..4]);
        Assert.Equal(new byte[] { 0, 3, 1, 4, 1, 44, 0, 3, 1, 4, 1, 44 }, frame[4..16]);   // standard, then environment
        Assert.Equal(new byte[] { 0x04, 0xD2 }, frame[16..18]);                             // particles over 0.3 µm
        int sum = frame[..30].Sum(b => b);
        Assert.Equal(sum, frame[30] << 8 | frame[31]);
        Assert.Equal(frame, ReadBytes(sensor, 32));
    }

    [Fact(DisplayName = "PMSA003I: it first answers 0.95 s after power-up")]
    public void PmsaStart()
    {
        double now = 0.94;
        var sensor = new Pmsa003i(now: () => now);
        Assert.False(sensor.Connect(true));
        now = 0.96;
        Assert.True(sensor.Connect(true));
    }

    [Fact(DisplayName = "PMSA003I: every read is good unless failed messages are simulated; then about 1 in 28 is unanswered or cut short, its checksum wrong")]
    public void PmsaFailedMessages()
    {
        const int Reads = 20_000;
        static (int Unanswered, int Spoiled) Failures(Pmsa003i sensor)
        {
            int unanswered = 0, spoiled = 0;
            for (int read = 0; Reads > read; ++read)
            {
                if (!sensor.Connect(true))
                {
                    ++unanswered;
                    continue;
                }
                var frame = new byte[32];
                for (int i = 0; 32 > i; ++i) frame[i] = sensor.Read(31 > i);
                sensor.Stop();
                if (frame[..30].Sum(b => b) != (frame[30] << 8 | frame[31])) ++spoiled;
            }
            return (unanswered, spoiled);
        }
        Assert.Equal((0, 0), Failures(new Pmsa003i()));
        var (none, wrong) = Failures(new Pmsa003i { SpoilsReads = true });
        Assert.InRange(none, 0.002 * Reads, 0.006 * Reads);
        Assert.InRange(none + wrong, 0.030 * Reads, 0.042 * Reads);
    }

    [Fact(DisplayName = "LTR-390UV: PART_ID 0xB2, a measurement after the conversion time in the selected mode, data ready cleared by reading the status, and the soft reset not acknowledged")]
    public void LtrMeasures()
    {
        double now = 0;
        var sensor = new Ltr390(() => now) { Lux = 300, UvIndex = 1 };
        Assert.Equal(0xB2, ReadRegisters(sensor, 0x06, 1)[0]);
        Assert.Equal(0x20, ReadRegisters(sensor, 0x07, 1)[0]);              // power-on status, then clear
        Assert.Equal(0x00, ReadRegisters(sensor, 0x07, 1)[0]);
        WriteBytes(sensor, 0x04, 0x42);                                     // 16 bits, 100 ms
        WriteBytes(sensor, 0x05, 0x01);                                     // 3x gain
        WriteBytes(sensor, 0x00, 0x0A);                                     // enabled, UV mode
        now = 0.024;
        Assert.Equal(0x00, ReadRegisters(sensor, 0x07, 1)[0]);
        now = 0.026;
        Assert.Equal(0x08, ReadRegisters(sensor, 0x07, 1)[0]);
        Assert.Equal(new byte[] { 24, 0, 0 }, ReadRegisters(sensor, 0x10, 3));
        now = 0.150;                                                        // a UV result is ready, and not read
        WriteBytes(sensor, 0x00, 0x02);                                     // light mode
        Assert.Equal(0x08, ReadRegisters(sensor, 0x07, 1)[0]);
        Assert.Equal(new byte[] { 0, 0, 0 }, ReadRegisters(sensor, 0x0D, 3));
        now = 0.170;
        WriteBytes(sensor, 0x00, 0x02);                                     // starts the conversion over
        now = 0.194;
        Assert.Equal(0x00, ReadRegisters(sensor, 0x07, 1)[0]);
        now = 0.196;
        Assert.Equal(0x08, ReadRegisters(sensor, 0x07, 1)[0]);
        Assert.Equal(new byte[] { 375 & 0xFF, 375 >> 8, 0 }, ReadRegisters(sensor, 0x0D, 3));
        // SW_RESET: the data byte is not acknowledged, and the registers return to their reset values.
        Assert.True(sensor.Connect(false));
        Assert.True(sensor.Write(0x00));
        Assert.False(sensor.Write(0x10));
        sensor.Stop();
        Assert.Equal(0x22, ReadRegisters(sensor, 0x04, 1)[0]);
        Assert.Equal(0x00, ReadRegisters(sensor, 0x00, 1)[0]);
    }
}
