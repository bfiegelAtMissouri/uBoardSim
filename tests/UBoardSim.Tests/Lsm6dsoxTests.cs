// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Numerics;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;

namespace UBoardSim.Tests;

/// <summary>
/// The LSM6DSOX's timing, FIFO, events, and embedded functions, set up through its registers as ST's application note AN5272
/// does, at times the tests choose; and its pins on a breadboard.
/// </summary>
public class Lsm6dsoxTests
{
    /// <summary>A period at 6667 Hz, of which every sample's time is a multiple.</summary>
    const double Period = 1 / 6667.0;

    /// <summary>An LSM6DSOX and its time.</summary>
    sealed class Bench
    {
        public Bench() => Imu = new Lsm6dsox(now: () => Time);

        public double Time { get; private set; }

        public Lsm6dsox Imu { get; }

        public void Write(byte register, params int[] values)
        {
            Assert.True(Imu.Connect(false));
            Imu.Write(register);
            foreach (int value in values) Imu.Write((byte)value);
            Imu.Stop();
        }

        public byte[] Read(byte register, int count)
        {
            Imu.Connect(false);
            Imu.Write(register);
            Imu.Connect(true);
            var data = new byte[count];
            for (int i = 0; count > i; ++i) data[i] = Imu.Read(count - 1 > i);
            Imu.Stop();
            return data;
        }

        public byte Read(byte register) => Read(register, 1)[0];

        public short[] Words(byte register, int count)
        {
            var data = Read(register, 2 * count);
            return Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(2 * i))).ToArray();
        }

        public void Wait(double seconds)
        {
            Time += seconds;
            Imu.Update();
        }

        /// <summary>The words waiting in the FIFO, each read as ST's driver does: the tag, then the six bytes.</summary>
        public List<(int Tag, int Slot, byte[] Data)> Fifo()
        {
            var words = new List<(int, int, byte[])>();
            for (int count = Unread; 0 < count; --count)
            {
                byte tag = Read(0x78);
                Assert.Equal(0, BitOperations.PopCount(tag) & 1);
                words.Add((tag >> 3, tag >> 1 & 3, Read(0x79, 6)));
            }
            return words;
        }

        public int Unread => BinaryPrimitives.ReadUInt16LittleEndian(Read(0x3A, 2)) & 0x3FF;

        /// <summary>Accelerations in g.</summary>
        public void Accelerate(double x, double y, double z) => Imu.Acceleration = (x * 9.80665, y * 9.80665, z * 9.80665);
    }

    [Fact(DisplayName = "LSM6DSOX: data ready comes at the output data rate, on INT1 as a level that reading ends or as a 75 us pulse")]
    public void DataReady()
    {
        var bench = new Bench();
        Assert.Equal(Lsm6dsoxPin.PulledDown, bench.Imu.Interrupt1);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt2);
        bench.Write(0x0D, 0x01);        // INT1_CTRL: accelerometer data ready
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Write(0x10, 0x40);        // CTRL1_XL: 104 Hz, 64 periods
        Assert.Equal(64 * Period, bench.Imu.NextChange, 1e-9);
        bench.Wait(63 * Period);
        Assert.Equal(0, bench.Read(0x1E) & 1);
        bench.Wait(Period);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(1, bench.Read(0x1E) & 1);
        bench.Read(0x2C);               // OUTZ_L_A leaves it
        Assert.Equal(1, bench.Read(0x1E) & 1);
        bench.Read(0x2D);               // OUTZ_H_A ends it
        Assert.Equal(0, bench.Read(0x1E) & 1);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);

        bench.Write(0x0B, 0x80);        // COUNTER_BDR_REG1: dataready_pulsed
        bench.Wait(64 * Period);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        bench.Wait(76e-6);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);

        bench.Write(0x12, 0x34);        // CTRL3_C: active low, open drain
        Assert.Equal(Lsm6dsoxPin.Open, bench.Imu.Interrupt1);
    }

    [Fact(DisplayName = "LSM6DSOX: the gyroscope's first sample waits for its 35 ms of turn-on, and in sleep mode it has none")]
    public void GyroscopeTurnOn()
    {
        var bench = new Bench();
        bench.Imu.AngularRate = (100, 0, 0);
        bench.Write(0x11, 0x60);        // CTRL2_G: 416 Hz
        bench.Wait(0.034);
        Assert.Equal(0, bench.Read(0x1E) & 2);
        bench.Wait(0.005);
        Assert.Equal(2, bench.Read(0x1E) & 2);
        Assert.Equal(Math.Round(100 / 8.75e-3), bench.Words(0x22, 1)[0]);
        bench.Write(0x13, 0x40);        // CTRL4_C: SLEEP_G
        bench.Read(0x22, 6);
        bench.Wait(0.1);
        Assert.Equal(0, bench.Read(0x1E) & 2);
    }

    [Fact(DisplayName = "LSM6DSOX: full scales, user offsets, and both self-tests change the readings, and a software reset ends them")]
    public void ReadingsAndReset()
    {
        var bench = new Bench();
        bench.Write(0x10, 0x64);        // 416 Hz, ±16 g
        bench.Write(0x11, 0x62);        // 416 Hz, ±125 dps
        bench.Wait(0.05);
        Assert.Equal(Math.Round(1 / 0.488e-3), bench.Words(0x28, 3)[2]);
        bench.Write(0x17, 0x02);        // XL_FS_MODE: that code is ±2 g
        bench.Wait(0.01);
        Assert.Equal(Math.Round(1 / 0.061e-3), bench.Words(0x28, 3)[2]);

        bench.Write(0x14, 0x05);        // CTRL5_C: positive self-tests
        bench.Wait(0.01);
        Assert.InRange(bench.Words(0x28, 1)[0] * 0.061e-3, 0.050, 1.700);       // table 2's limits
        bench.Write(0x14, 0x0E);        // negative
        bench.Wait(0.01);
        Assert.InRange(bench.Words(0x28, 1)[0] * 0.061e-3, -1.700, -0.050);
        Assert.InRange(bench.Words(0x22, 1)[0] * 4.375e-3, -80, -20);
        bench.Write(0x14, 0x00);

        bench.Write(0x73, 0x40);        // X_OFS_USR: 64 LSB of 2^-10 g
        bench.Write(0x16, 0x02);        // USR_OFF_ON_OUT
        bench.Wait(0.01);
        Assert.Equal(-Math.Round(64 / 1024.0 / 0.061e-3), bench.Words(0x28, 1)[0]);

        bench.Write(0x12, 0x01);        // SW_RESET, which takes 50 us
        Assert.Equal(0x05, bench.Read(0x12));
        bench.Wait(51e-6);
        Assert.Equal(0x04, bench.Read(0x12));
        Assert.Equal([0x3F, 0x00, 0x00, 0x00, 0x04, 0xE0],
            new byte[] { 0x02, 0x10, 0x11, 0x73, 0x12, 0x18 }.Select(register => bench.Read(register)));
    }

    [Fact(DisplayName = "LSM6DSOX: LPF2 settles over samples, and the high-pass filter takes gravity away")]
    public void Filters()
    {
        var bench = new Bench();
        bench.Write(0x17, 0x40);        // CTRL8_XL: ODR/20
        bench.Write(0x10, 0x42);        // 104 Hz, LPF2_XL_EN
        bench.Wait(64 * Period);
        Assert.InRange(bench.Words(0x28, 3)[2] * 0.061e-3, 0.1, 0.5);
        bench.Wait(0.5);
        Assert.InRange(bench.Words(0x28, 3)[2] * 0.061e-3, 0.99, 1.01);
        bench.Write(0x17, 0x44);        // HP_SLOPE_XL_EN
        bench.Wait(0.5);
        Assert.InRange(bench.Words(0x28, 3)[2] * 0.061e-3, -0.01, 0.01);
    }

    [Fact(DisplayName = "LSM6DSOX: with BDU a word is held until both its bytes are read")]
    public void BlockDataUpdate()
    {
        var bench = new Bench();
        bench.Write(0x12, 0x44);
        bench.Write(0x10, 0x40);
        bench.Wait(64 * Period);
        byte low = bench.Read(0x2C);
        bench.Accelerate(0, 0, -1);
        bench.Wait(64 * Period);
        Assert.Equal(16393, (short)(bench.Read(0x2D) << 8 | low));
        Assert.Equal(-16393, bench.Words(0x2C, 1)[0]);
    }

    [Fact(DisplayName = "LSM6DSOX: the FIFO batches both sensors with their tags and time slots, and INT1 shows its watermark")]
    public void FifoContinuous()
    {
        var bench = new Bench();
        bench.Imu.AngularRate = (10, 20, 30);
        bench.Write(0x07, 8);           // FIFO_CTRL1: a watermark of 8 words
        bench.Write(0x09, 0x44);        // FIFO_CTRL3: both at 104 Hz
        bench.Write(0x0A, 0x06);        // continuous
        bench.Write(0x0D, 0x08);        // INT1: watermark
        bench.Write(0x10, 0x40);
        bench.Write(0x11, 0x40);
        bench.Wait(0.040);
        bench.Fifo();                   // the accelerometer's alone, while the gyroscope starts
        bench.Wait(3 * 64 * Period);
        Assert.Equal(6, bench.Unread);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Wait(64 * Period);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(0x80, bench.Read(0x3B));
        var words = bench.Fifo();
        Assert.Equal([1, 2, 1, 2, 1, 2, 1, 2], words.Select(word => word.Tag));
        Assert.Equal([0, 0, 1, 1, 2, 2, 3, 3], words.Select(word => word.Slot - words[0].Slot & 3));
        Assert.Equal(Math.Round(20 / 8.75e-3), BinaryPrimitives.ReadInt16LittleEndian(words[0].Data.AsSpan(2)));
        Assert.Equal(16393, BinaryPrimitives.ReadInt16LittleEndian(words[1].Data.AsSpan(4)));
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Wait(64 * Period);
        bench.Write(0x0A, 0x00);        // bypass empties it
        Assert.Equal(0, bench.Unread);
    }

    [Fact(DisplayName = "LSM6DSOX: a full FIFO stops in FIFO mode and loses its oldest words in continuous mode, with an overrun")]
    public void FifoFull()
    {
        foreach (bool continuous in new[] { false, true })
        {
            var bench = new Bench();
            bench.Write(0x09, 0x08);    // the accelerometer at 1667 Hz
            bench.Write(0x0A, continuous ? 0x06 : 0x01);
            bench.Write(0x10, 0x80);
            bench.Wait(511.5 * 4 * Period);
            Assert.Equal(0x20 | 0x80 | 511 >> 8, bench.Read(0x3B));     // full at the next word; the watermark is 0
            bench.Accelerate(1, 0, 0);
            bench.Wait(4 * 4 * Period);
            Assert.Equal(512, bench.Unread);
            Assert.Equal(continuous ? 0x40 : 0, bench.Read(0x3B) & 0x40);
            var words = bench.Fifo();
            Assert.Equal(continuous ? 4 : 1, words.Count(word => 0 != word.Data[0]));
            bench.Wait(4 * 4 * Period);
            Assert.Equal(continuous ? 4 : 0, bench.Unread);
        }
    }

    [Fact(DisplayName = "LSM6DSOX: the FIFO stores timestamps, temperatures, and configuration changes between the samples")]
    public void FifoOtherWords()
    {
        var bench = new Bench();
        bench.Imu.Temperature = 27;
        bench.Write(0x19, 0x20);        // CTRL10_C: TIMESTAMP_EN
        bench.Write(0x08, 0x10);        // FIFO_CTRL2: ODRCHG_EN
        bench.Write(0x09, 0x04);
        bench.Write(0x0A, 0x76);        // timestamp in each slot, temperature at 52 Hz, continuous
        bench.Write(0x10, 0x40);
        bench.Wait(64 * Period);
        bench.Fifo();
        bench.Wait(2 * 64 * Period);
        var words = bench.Fifo();
        Assert.Equal([4, 2, 4, 3, 2], words.Select(word => word.Tag));
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(words[0].Data), second = BinaryPrimitives.ReadUInt32LittleEndian(words[2].Data);
        Assert.InRange(second - first, 383u, 385u);     // 9.6 ms at 25 us
        Assert.Equal(0x04, words[0].Data[5]);           // BDR_XL
        Assert.Equal(512, BinaryPrimitives.ReadInt16LittleEndian(words[3].Data));

        bench.Write(0x10, 0x48);        // ±4 g
        bench.Wait(64 * Period);
        words = bench.Fifo();
        Assert.Equal([5, 4, 2], words.Select(word => word.Tag).Where(tag => 3 != tag));
        Assert.Equal(2, words[0].Data[2] >> 6);         // FS_XL
        Assert.Equal(4, words[0].Data[4]);              // ODR_XL
    }

    [Fact(DisplayName = "LSM6DSOX: the FIFO's compression gives the words of AN5272's example")]
    public void FifoCompression()
    {
        // AN5272, table 94: the words' tags and bytes; the samples follow from them.
        (int Tag, byte[] Data)[] expected =
        [
            (0x02, Whole(335, 132, 15493)), (0x06, Whole(353, 150, 16518)),
            (0x09, [0x5C, 0x0B, 0x43, 0x0D, 0x33, 0xF8]), (0x09, [0x9E, 0x04, 0x03, 0xEC, 0xC2, 0x03]),
            (0x08, [0xFB, 0x0A, 0x15, 0x0E, 0xEE, 0xF0]), (0x09, [0x80, 0xD8, 0x64, 0x20, 0x97, 0x2B]),
        ];
        var samples = new List<int[]>();
        foreach (var (tag, data) in expected)
        {
            if (0x08 > tag)
            {
                samples.Add(Enumerable.Range(0, 3).Select(axis => (int)BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(2 * axis))).ToArray());
                continue;
            }
            for (int i = 0; (0x09 == tag ? 3 : 2) > i; ++i)
            {
                int packed = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2 * i));
                int Difference(int axis) => 0x09 == tag ? (packed >> 5 * axis & 0x1F ^ 0x10) - 0x10 : (sbyte)data[3 * i + axis];
                samples.Add(samples[^1].Select((value, axis) => value + Difference(axis)).ToArray());
            }
        }
        Assert.Equal([349, 144, 16520], samples[2]);
        Assert.Equal([339, 155, 16521], samples[4]);

        var bench = new Bench();
        bench.Write(0x01, 0x80);        // the embedded functions' registers
        bench.Write(0x05, 0x08);        // EMB_FUNC_EN_B: FIFO_COMPR_EN
        bench.Write(0x01, 0x00);
        bench.Write(0x08, 0x40);        // FIFO_CTRL2: FIFO_COMPR_RT_EN
        bench.Write(0x09, 0x04);
        bench.Write(0x0A, 0x06);
        bench.Write(0x10, 0x40);
        foreach (var sample in samples)
        {
            bench.Accelerate(sample[0] * 0.061e-3, sample[1] * 0.061e-3, sample[2] * 0.061e-3);
            bench.Wait(64 * Period);
        }
        var words = bench.Fifo();
        Assert.Equal(expected.Select(word => word.Tag), words.Select(word => word.Tag));
        Assert.Equal(expected.Select(word => Convert.ToHexString(word.Data)), words.Select(word => Convert.ToHexString(word.Data)));

        static byte[] Whole(params short[] values) => values.SelectMany(value => new[] { (byte)value, (byte)(value >> 8) }).ToArray();
    }

    [Fact(DisplayName = "LSM6DSOX: free fall shows on INT1 while it lasts, or latched until its source register is read")]
    public void FreeFallEvent()
    {
        var bench = new Bench();
        // AN5272, section 5.3's example: ±2 g, 416 Hz, 312 mg, 6 samples.
        bench.Write(0x10, 0x60);
        bench.Write(0x58, 0x80);        // INTERRUPTS_ENABLE
        bench.Write(0x5D, 0x33);
        bench.Write(0x5E, 0x10);        // INT1: free fall
        bench.Wait(0.05);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Accelerate(0, 0, 0.1);
        bench.Wait(6 * 16 * Period);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Wait(16 * Period);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(0x01, bench.Read(0x1A) & 0x01);
        Assert.Equal(0x20, bench.Read(0x1B) & 0x20);
        bench.Accelerate(0, 0, 1);
        bench.Wait(16 * Period);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);

        bench.Write(0x56, 0x41);        // LIR, INT_CLR_ON_READ
        bench.Accelerate(0, 0, 0);
        bench.Wait(8 * 16 * Period);
        bench.Accelerate(0, 0, 1);
        bench.Wait(0.1);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(0x20, bench.Read(0x1B) & 0x20);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
    }

    [Fact(DisplayName = "LSM6DSOX: wake-up names the axis that moved, and inactivity slows the accelerometer until then")]
    public void WakeUpAndInactivity()
    {
        var bench = new Bench();
        // AN5272, section 5.6's example: 208 Hz, 62.5 mg, and SLEEP_DUR 1 (512 samples) for inactivity.
        bench.Write(0x10, 0x50);
        bench.Write(0x5B, 0x02);
        bench.Write(0x5C, 0x01);
        bench.Write(0x58, 0xA0);        // INTERRUPTS_ENABLE, INACT_EN 01: the accelerometer to 12.5 Hz
        bench.Write(0x5F, 0x20);        // INT2: wake-up
        bench.Wait(2.4);
        Assert.Equal(0, bench.Read(0x1B) & 0x10);
        bench.Wait(0.2);
        Assert.Equal(0x10, bench.Read(0x1B) & 0x10);
        bench.Read(0x28, 6);
        bench.Wait(0.070);
        bench.Read(0x28, 6);
        bench.Wait(0.030);              // six samples at 208 Hz, but no more than one at 12.5 Hz
        int ready = 0;
        for (int i = 0; 50 > i; ++i)
        {
            ready += bench.Read(0x1E) & 1;
            bench.Read(0x28, 6);
            bench.Wait(0.008);
        }
        Assert.InRange(ready, 4, 6);
        bench.Accelerate(0, 0.5, 1);
        bench.Wait(0.082);
        Assert.Equal(0x08 | 0x02, bench.Read(0x1B) & 0x1F);     // WU_IA and Y_WU, awake
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt2);
        bench.Wait(0.05);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt2);
    }

    [Fact(DisplayName = "LSM6DSOX: 6D detection tells the axis that points up when the sensor is turned")]
    public void Orientation()
    {
        var bench = new Bench();
        bench.Write(0x10, 0x60);
        bench.Write(0x59, 0x40);        // SIXD_THS: 60 degrees
        bench.Write(0x58, 0x80);
        bench.Write(0x56, 0x01);        // latched
        bench.Write(0x5E, 0x04);        // INT1: 6D
        bench.Wait(0.02);
        Assert.Equal(0x40 | 0x20, bench.Read(0x1D));        // ZH
        bench.Wait(0.02);
        Assert.Equal(0x20, bench.Read(0x1D));
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Accelerate(-1, 0, 0);
        bench.Wait(0.02);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(0x40 | 0x01, bench.Read(0x1D));        // XL
    }

    [Fact(DisplayName = "LSM6DSOX: a tap and a double tap show in TAP_SRC and on INT1, by AN5272's examples")]
    public void Taps()
    {
        var bench = new Bench();
        // AN5272, section 5.5.4: ±2 g at 416 Hz, thresholds of 562.5 mg; here INT_DUR2 is the double tap's 7Fh.
        bench.Write(0x10, 0x60);
        bench.Write(0x56, 0x0E);
        bench.Write(0x57, 0x09);
        bench.Write(0x58, 0x89);
        bench.Write(0x59, 0x09);
        bench.Write(0x5A, 0x7F);
        bench.Write(0x5E, 0x40);        // INT1: single tap
        bench.Wait(0.1);
        Assert.Equal(0, bench.Read(0x1C));
        bench.Imu.Tap();
        bench.Wait(0.02);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(0x40 | 0x20 | 0x08 | 0x01, bench.Read(0x1C));      // single, negative, Z
        bench.Wait(0.1);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);

        bench.Write(0x5B, 0x80);        // SINGLE_DOUBLE_TAP
        bench.Write(0x5E, 0x08);        // INT1: double tap
        bench.Wait(1);
        bench.Imu.Tap();
        bench.Wait(0.02);
        Assert.Equal(Lsm6dsoxPin.Low, bench.Imu.Interrupt1);
        bench.Wait(0.2);
        bench.Imu.Tap();
        bench.Wait(0.02);
        Assert.Equal(Lsm6dsoxPin.High, bench.Imu.Interrupt1);
        Assert.Equal(0x10, bench.Read(0x1C) & 0x10);
        // Two taps too far apart are single ones.
        bench.Wait(1);
        bench.Imu.Tap();
        bench.Wait(0.8);
        bench.Imu.Tap();
        bench.Wait(0.02);
        Assert.Equal(0x20, bench.Read(0x1C) & 0x30);
    }

    [Fact(DisplayName = "LSM6DSOX: the step counter counts after its debounce of 10 steps, interrupts, and is reset by its bit")]
    public void Steps()
    {
        var bench = new Bench();
        // AN5272, section 6.1's example.
        bench.Write(0x01, 0x80);
        bench.Write(0x04, 0x08);        // EMB_FUNC_EN_A: PEDO_EN
        bench.Write(0x0A, 0x08);        // EMB_FUNC_INT1: INT1_STEP_DETECTOR
        bench.Write(0x01, 0x00);
        bench.Write(0x5E, 0x02);        // MD1_CFG: INT1_EMB_FUNC
        bench.Write(0x10, 0x28);        // 26 Hz, ±4 g
        bench.Imu.StepsPerMinute = 120;
        ushort Counted()
        {
            bench.Write(0x01, 0x80);
            ushort steps = BinaryPrimitives.ReadUInt16LittleEndian(bench.Read(0x62, 2));
            bench.Write(0x01, 0x00);
            return steps;
        }
        bench.Wait(4.8);
        Assert.Equal(0, Counted());
        int interrupts = 0;
        for (int i = 0; 136 > i; ++i)   // to 10 s, a sample at a time
        {
            bench.Wait(256 * Period);
            if (Lsm6dsoxPin.High == bench.Imu.Interrupt1) ++interrupts;
        }
        Assert.InRange(Counted(), 19, 20);
        Assert.InRange(interrupts, 10, 11);     // one for the first 10 steps, then one a step
        bench.Imu.StepsPerMinute = 0;
        bench.Wait(2);
        Assert.InRange(Counted(), 19, 20);
        bench.Write(0x01, 0x80);
        bench.Write(0x64, 0x80);        // EMB_FUNC_SRC: PEDO_RST_STEP
        bench.Write(0x01, 0x00);
        Assert.Equal(0, Counted());
    }

    [Fact(DisplayName = "LSM6DSOX: tilt is found when the sensor has turned by more than 35 degrees")]
    public void Tilt()
    {
        var bench = new Bench();
        bench.Write(0x01, 0x80);
        bench.Write(0x04, 0x10);        // TILT_EN
        bench.Write(0x17, 0x80);        // PAGE_RW: latched
        bench.Write(0x01, 0x00);
        bench.Write(0x10, 0x20);
        bench.Wait(3);
        bench.Accelerate(0, Math.Sin(30 * Math.PI / 180), Math.Cos(30 * Math.PI / 180));
        bench.Wait(1);
        Assert.Equal(0, bench.Read(0x35));
        bench.Accelerate(0, Math.Sin(40 * Math.PI / 180), Math.Cos(40 * Math.PI / 180));
        bench.Wait(1);
        Assert.Equal(0x10, bench.Read(0x35));
        Assert.Equal(0, bench.Read(0x35));
    }

    [Fact(DisplayName = "LSM6DSOX: on a breadboard, INT1 drives 3.3 V, DO selects the address, and the Tap control taps")]
    public void OnBreadboard()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "imu", Type = "lsm6dsox", X = 100, Y = 0 });
        foreach (var (from, to) in new[] { ("VIN", "3V3"), ("DO", "3V3"), ("GND", "GND1"), ("SDA", "A4"), ("SCL", "A5"), ("INT1", "D2") })
            project.Wires.Add(new Wire { From = $"imu.{from}", To = $"uno.{to}" });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        simulation.PowerOn();
        simulation.RunMilliseconds(1);
        var controls = simulation.Part<SensorControls>("imu");
        var imu = (Lsm6dsox)controls.Sensor;
        Assert.Equal(0x6B, imu.Address);
        void Write(byte register, byte value)
        {
            imu.Connect(false);
            imu.Write(register);
            imu.Write(value);
            imu.Stop();
        }
        double Pin() => simulation.Volts(new PinRef("imu", "INT1"));
        Assert.InRange(Pin(), 0, 0.1);
        Write(0x10, 0x60);
        Write(0x56, 0x0E);
        Write(0x57, 0x09);
        Write(0x58, 0x89);
        Write(0x59, 0x09);
        Write(0x5A, 0x06);
        Write(0x5E, 0x40);
        simulation.RunMilliseconds(50);
        Assert.InRange(Pin(), 0, 0.1);
        controls.Set(8, 1);
        controls.Set(8, 0);
        double highest = 0;
        for (int i = 0; 40 > i; ++i)
        {
            simulation.RunMilliseconds(1);
            highest = Math.Max(highest, Pin());
        }
        Assert.InRange(highest, 3.2, 3.31);
        Assert.InRange(Pin(), 0, 0.1);
    }

    [Fact(DisplayName = "LSM6DSR: its WHO_AM_I is 0x6B, also after a software reset, and FS_4000 gives 140 mdps per LSB")]
    public void Lsm6dsr()
    {
        double time = 0;
        var imu = new Lsm6dsox(now: () => time, model: Lsm6dsModel.Lsm6dsr) { AngularRate = (3500, 0, 0) };
        void Write(byte register, byte value)
        {
            imu.Connect(false);
            imu.Write(register);
            imu.Write(value);
            imu.Stop();
        }
        int Read(byte register)
        {
            imu.Connect(false);
            imu.Write(register);
            imu.Connect(true);
            int value = imu.Read(false);
            imu.Stop();
            return value;
        }
        Assert.Equal(0x6B, Read(0x0F));
        Write(0x12, 0x01);
        time += 0.1;
        Assert.Equal(0x6B, Read(0x0F));
        Write(0x12, 0x44);
        Write(0x11, 0x41);              // 104 Hz, FS_4000
        time += 0.5;
        imu.Update();
        Assert.Equal(3500 / 0.140, (short)(Read(0x22) | Read(0x23) << 8), 1.0);
    }

    [Theory(DisplayName = "LSM6DSR: on a breadboard it answers on I2C with CS high, at the address SA0 gives, and not without pull-up resistors")]
    [InlineData("3V3", "3V3", true, 0x6B)]
    [InlineData("GND2", "3V3", true, 0x6A)]
    [InlineData("GND2", "GND2", true, 0)]
    [InlineData("3V3", "3V3", false, 0)]
    public void Lsm6dsrOnBreadboard(string addressPin, string select, bool pullUps, int expected)
    {
        var program = UBoardSim.Avr.AvrAssembler.Assemble("""
            ; Looks for a device at 0x6A, then at 0x6B, and leaves the address that answers in r20.
                  ldi r16, 72
                  sts 0xB8, r16
                  clr r20
                  ldi r21, 0x6A
            next: ldi r16, 0xA4
                  call go
                  mov r16, r21
                  lsl r16
                  sts 0xBB, r16
                  ldi r16, 0x84
                  call go
                  lds r17, 0xB9
                  andi r17, 0xF8
                  cpi r17, 0x18
                  brne none
                  mov r20, r21
            none: ldi r16, 0x94
                  sts 0xBC, r16
                  ldi r18, 0
            wait: dec r18
                  brne wait
                  inc r21
                  cpi r21, 0x6C
                  brne next
                  out 0x1E, r20       ; GPIOR0
            done: rjmp done
            go:   sts 0xBC, r16
            busy: lds r16, 0xBC
                  sbrs r16, 7
                  rjmp busy
                  ret
            """, UBoardSim.Avr.AvrAssembler.FlashBytes);
        Assert.True(program.Succeeded, string.Join("\n", program.Errors));
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "imu", Type = CircuitSimulation.Lsm6dsr, X = 100, Y = 0 });
        foreach (var (id, x) in pullUps ? new[] { ("up1", 200), ("up2", 300) } : [])
        {
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = "resistor", X = x, Y = 0, Legs = new() { ["1"] = new(x, 0), ["2"] = new(x + 4, 0) }, Params = new() { ["ohms"] = Project.Value(4700) },
            });
        }
        var pullUpWires = new[] { ("up1.1", "3V3"), ("up1.2", "A4"), ("up2.1", "3V3"), ("up2.2", "A5") };
        foreach (var (from, to) in new[] { ("imu.VDD", "3V3"), ("imu.VDDIO", "3V3"), ("imu.GND", "GND1"), ("imu.SDA", "A4"), ("imu.SCL", "A5"), ("imu.SA0", addressPin),
            ("imu.CS", select) }.Concat(pullUps ? pullUpWires : []))
        {
            project.Wires.Add(new Wire { From = from, To = $"uno.{to}" });
        }
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), programs: new Dictionary<string, string> { ["uno"] = program.ToIntelHex() });
        simulation.PowerOn();
        simulation.RunMilliseconds(100);
        Assert.Equal(expected, simulation.Boards["uno"].Cpu.ReadData(0x3E));
    }
}
