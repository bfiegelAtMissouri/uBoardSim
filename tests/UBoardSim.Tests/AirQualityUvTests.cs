// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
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

    [Fact(DisplayName = "LTR-390UV: PART_ID 0xB2, a measurement after the conversion time in the selected mode, data ready cleared by reading the status")]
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
        // SW_RESET: the registers return to their reset values, and the status does not tell of a power-up.
        Assert.True(sensor.Connect(false));
        Assert.True(sensor.Write(0x00));
        Assert.True(sensor.Write(0x10));
        sensor.Stop();
        Assert.Equal(0x00, ReadRegisters(sensor, 0x07, 1)[0]);
        Assert.Equal(0x22, ReadRegisters(sensor, 0x04, 1)[0]);
        Assert.Equal(0x00, ReadRegisters(sensor, 0x00, 1)[0]);
    }

    [Fact(DisplayName = "LTR-390UV: a result past a threshold sets the interrupt status, enabled or not, until it is read; persistence, the source, and INT, as on Adafruit's breakout")]
    public void LtrInterrupt()
    {
        double now = 0;
        var sensor = new Ltr390(() => now) { Lux = 300 };                   // 500 counts at 18 bits, gain 1
        const byte Main = 0x00, Rate = 0x04, GainRegister = 0x05, Status = 0x07, Config = 0x19, Persist = 0x1A, Upper = 0x21, Lower = 0x24;
        byte Next()
        {
            now += 0.1;
            return ReadRegisters(sensor, Status, 1)[0];
        }
        ReadRegisters(sensor, Status, 1);
        WriteBytes(sensor, GainRegister, 0x00);
        WriteBytes(sensor, Main, 0x02);
        now = 0.001;
        Assert.Equal(0x08, Next());
        WriteBytes(sensor, Upper, 499 & 0xFF, 499 >> 8, 0);
        Assert.Equal(0x18, Next());
        Assert.False(sensor.InterruptLow);
        WriteBytes(sensor, Config, 0x14);
        now += 0.1;
        sensor.Update();
        Assert.True(sensor.InterruptLow);
        Assert.Equal(0x18, ReadRegisters(sensor, Status, 1)[0]);
        Assert.False(sensor.InterruptLow);
        WriteBytes(sensor, Persist, 0x30);                                  // the fourth in a row, then four more
        Assert.Equal(new byte[] { 0x08, 0x08, 0x08, 0x18, 0x08, 0x08, 0x08, 0x18 }, Enumerable.Range(0, 8).Select(_ => Next()).ToArray());
        WriteBytes(sensor, Persist, 0x00);
        WriteBytes(sensor, Upper, 500 & 0xFF, 500 >> 8, 0);                 // equal is inside
        WriteBytes(sensor, Lower, 500 & 0xFF, 500 >> 8, 0);
        Assert.Equal(0x08, Next());
        WriteBytes(sensor, Lower, 501 & 0xFF, 501 >> 8, 0);
        Assert.Equal(0x18, Next());
        WriteBytes(sensor, Lower, 0, 0, 0);
        WriteBytes(sensor, Upper, 1, 0, 0);
        WriteBytes(sensor, Config, 0x34);                                   // the ultraviolet result, still 0
        Assert.Equal(0x08, Next());
        // Writing the rate starts a conversion over; a register that is only read is not acknowledged, nor is one past the last.
        now += 0.05;
        WriteBytes(sensor, Rate, 0x22);
        now += 0.06;
        Assert.Equal(0x00, ReadRegisters(sensor, Status, 1)[0]);
        now += 0.05;
        Assert.Equal(0x08, ReadRegisters(sensor, Status, 1)[0]);
        sensor.Connect(false);
        Assert.True(sensor.Write(0x06));
        Assert.False(sensor.Write(0x00));
        sensor.Connect(false);
        Assert.False(sensor.Write(0x2F));
    }

    [Fact(DisplayName = "LTR-390UV in a design: INT is pulled up to 3.3 V, and goes low by itself when a result is outside the thresholds")]
    public void LtrInterruptPin()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "supply", Type = "dc-supply", X = 0, Y = 0, Params = new() { ["volts"] = Project.Value(5.0) } });
        project.Parts.Add(new PartInstance { Id = "uv", Type = "ltr390", X = 20, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "meter", Type = "resistor", X = 40, Y = 0, Legs = new() { ["1"] = new(40, 0), ["2"] = new(50, 0) }, Params = new() { ["ohms"] = Project.Value(1e7) } });
        foreach (var (from, to) in new[] { ("supply.+", "uv.VIN"), ("supply.-", "uv.GND"), ("uv.INT", "meter.1"), ("meter.2", "uv.GND") })
            project.Wires.Add(new Wire { From = from, To = to });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        simulation.PowerOn();
        simulation.RunMilliseconds(1);
        double Volts() => simulation.NodeOf(new PinRef("uv", "INT")).Volts;
        Assert.Equal(3.3, Volts(), 0.01);
        var sensor = (Ltr390)simulation.Part<SensorControls>("uv").Sensor;
        WriteBytes(sensor, 0x21, 1, 0, 0);
        WriteBytes(sensor, 0x19, 0x14);
        WriteBytes(sensor, 0x00, 0x02);
        simulation.RunMilliseconds(95);
        Assert.Equal(3.3, Volts(), 0.01);
        simulation.RunMilliseconds(10);
        Assert.InRange(Volts(), 0, 0.05);
        ReadRegisters(sensor, 0x07, 1);
        simulation.RunMilliseconds(1);
        Assert.Equal(3.3, Volts(), 0.01);
    }
}
