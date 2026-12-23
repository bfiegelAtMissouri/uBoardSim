// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: application note AN5272 revision 5 (STMicroelectronics), section 9.

using System.Numerics;

namespace UBoardSim.Components;

/// <summary>The LSM6DSOX's FIFO: 512 words of a tag and six bytes, batched from the accelerometer, the gyroscope, the thermometer, the
/// timestamp, the step counter, and configuration changes, in its six modes and with its compression. Points the note leaves open: the
/// watermark flag stays clear while the FIFO is empty; reading an empty FIFO gives zeros; a sample taken before its sensor has
/// settled, with DRDY_MASK set, is stored as 7FFFh, the first of the three values the note lists; and in a time slot the timestamp
/// comes first, then the temperature.</summary>
public sealed partial class Lsm6dsox
{
    const int FifoWords = 512;

    // Tags (table 80).
    const int TagGyroscope = 0x01, TagAccelerometer = 0x02, TagTemperature = 0x03, TagTimestamp = 0x04, TagConfiguration = 0x05,
        TagStepCounter = 0x12;

    /// <summary>Six data bytes, the first the least significant, and their tag.</summary>
    readonly record struct FifoWord(byte Tag, ulong Data);

    readonly Queue<FifoWord> fifo = new();

    /// <summary>FIFO mode has filled the FIFO, or the trigger of a mode that waits for one has come.</summary>
    bool fifoStopped, fifoTriggered;

    bool fifoOverrun, fifoOverrunLatched, batchCounterReached, configurationChanged;
    int batchCount;

    /// <summary>The time slots since the FIFO started, and the words that the last one stored.</summary>
    int timeSlot;
    int slotWords = 1;
    long temperatureBatchedAt = long.MinValue / 2;

    /// <summary>FIFO_STATUS1 and FIFO_STATUS2 while a program reads one and then the other with BDU set.</summary>
    int? heldFifoStatus;

    readonly Compressor accelerometerCompressor = new(TagAccelerometer, 0x06), gyroscopeCompressor = new(TagGyroscope, 0x0A);

    int FifoMode => user[FifoCtrl4] & 7;

    int Watermark => user[FifoCtrl1] | (user[FifoCtrl2] & 1) << 8;

    int FifoDepth => Set(FifoCtrl2, 0x80) ? Math.Max(1, Watermark) : FifoWords;        // STOP_ON_WTM

    bool FifoAtWatermark => 0 < fifo.Count && Watermark <= fifo.Count;

    /// <summary>The next time slot's words fill the FIFO.</summary>
    bool FifoNearlyFull => 0 < fifo.Count && FifoDepth <= fifo.Count + slotWords;

    /// <summary>Whether the FIFO stores samples: always in FIFO and continuous modes, and in the bypass-to- modes from their trigger.</summary>
    bool FifoCollects => !fifoStopped && (FifoMode is 1 or 3 or 6 || (FifoMode is 4 or 7 && fifoTriggered));

    /// <summary>Whether a full FIFO stops instead of losing its oldest words.</summary>
    bool FifoKeepsOldest => FifoMode is 1 or 7 || (3 == FifoMode && fifoTriggered);

    void SetFifoMode()
    {
        fifoStopped = fifoTriggered = false;
        // Bypass mode, the reserved modes, and the modes that begin in bypass empty the FIFO.
        if (FifoMode is not (1 or 3 or 6)) EmptyFifo();
    }

    void EmptyFifo()
    {
        fifo.Clear();
        fifoOverrun = fifoOverrunLatched = batchCounterReached = configurationChanged = false;
        batchCount = timeSlot = 0;
        slotWords = 1;
        temperatureBatchedAt = long.MinValue / 2;
        heldFifoStatus = null;
        accelerometerCompressor.Restart();
        gyroscopeCompressor.Restart();
    }

    /// <summary>The bits of a CFG-change word (table 84), which name what a program may change while it samples.</summary>
    ulong Configuration => (ulong)(
        (long)((Set(Ctrl4C, 0x02) ? 1 : 0) | (user[Ctrl6C] & 7) << 1 | (GyroscopeLowPower ? 1 : 0) << 4
            | (user[Ctrl2G] >> 1 & 1) << 5 | (user[Ctrl2G] >> 2 & 3) << 6) << 8
        | (long)((user[Ctrl1Xl] >> 1 & 1) | (user[Ctrl8Xl] >> 5) << 1 | (user[Ctrl6C] >> 4 & 1) << 4
            | (user[Ctrl5C] >> 7) << 5 | (user[Ctrl1Xl] >> 2 & 3) << 6) << 16
        | (long)(user[FifoCtrl2] >> 6 & 1) << 31
        | (long)(user[Ctrl1Xl] >> 4 | user[Ctrl2G] & 0xF0) << 32
        | (long)user[FifoCtrl3] << 40);

    /// <summary>Stores what the present time slot brings. The accelerometer and the gyroscope, at their batch data rates, set the time
    /// slots; the other sensors' words are written with theirs.</summary>
    void Batch(bool accelerometerDue, bool gyroscopeDue)
    {
        int accelerometerBatch = RateDivisors[user[FifoCtrl3] & 0x0F], gyroscopeBatch = RateDivisors[user[FifoCtrl3] >> 4];
        if (11 == user[FifoCtrl3] >> 4) gyroscopeBatch = 1024;      // 6.5 Hz
        bool storesAcceleration = accelerometerDue && 0 != accelerometerBatch && 0 == tick % accelerometerBatch;
        bool storesRate = gyroscopeDue && 0 != gyroscopeBatch && 0 == tick % gyroscopeBatch;
        if (!FifoCollects || (!storesAcceleration && !storesRate)) return;

        slotWords = 0;
        ulong stamp = Timestamp(TimeOf(tick)) | (ulong)user[FifoCtrl3] << 40;
        bool changed = configurationChanged && Set(FifoCtrl2, 0x10);        // ODRCHG_EN
        configurationChanged = false;
        int decimation = (user[FifoCtrl4] >> 6) switch { 1 => 1, 2 => 8, 3 => 32, _ => 0 };
        if (changed)
        {
            bool starting = gyroscopePowered && tick < gyroscopeUp;
            Store(TagConfiguration, Configuration | (starting ? 1UL << 30 : 0));
            Store(TagTimestamp, stamp);
        }
        else if (0 != decimation && Set(Ctrl10C, 0x20) && 0 == timeSlot % decimation)
        {
            Store(TagTimestamp, stamp);
        }
        int temperatureBatch = (user[FifoCtrl4] >> 4 & 3) switch { 1 => 4096, 2 => 512, 3 => 128, _ => 0 };
        if (0 != temperatureBatch && temperatureBatch <= tick - temperatureBatchedAt)
        {
            temperatureBatchedAt = tick;
            Store(TagTemperature, (ushort)outputs[0]);
        }

        int fastest = Math.Min(0 == accelerometer.Divisor ? int.MaxValue : accelerometer.Divisor,
            0 == gyroscope.Divisor ? int.MaxValue : gyroscope.Divisor);
        bool both = 0 != accelerometerBatch && 0 != gyroscopeBatch;
        // Compression works below 1.66 kHz with both sensors batched, and below 3.33 kHz with one (section 9.10).
        bool compresses = Set(FifoCtrl2, 0x40) && 0 != (embedded[EmbFuncEnB] & 0x08) && (both ? 4 : 2) < fastest;
        int uncompressedEvery = (user[FifoCtrl2] >> 1 & 3) switch { 1 => 8, 2 => 16, 3 => 32, _ => int.MaxValue };
        if (storesRate)
        {
            foreach (var (tag, data) in gyroscopeCompressor.Add(BatchedSample(1, GyroscopeSettled), compresses, changed, uncompressedEvery))
                Store(tag, data);
        }
        if (storesAcceleration)
        {
            foreach (var (tag, data) in accelerometerCompressor.Add(BatchedSample(4, AccelerometerSettled), compresses, changed, uncompressedEvery))
                Store(tag, data);
        }
        slotWords = Math.Max(1, slotWords);
        ++timeSlot;

        if (Set(CounterBdr1, 0x20) ? storesRate : storesAcceleration)
        {
            int threshold = (user[CounterBdr1] & 7) << 8 | user[CounterBdr2];
            if (0 != threshold && threshold <= ++batchCount)
            {
                batchCount = 0;
                batchCounterReached = true;
            }
        }
    }

    (int X, int Y, int Z) BatchedSample(int word, bool settled) => settled
        ? (outputs[word], outputs[word + 1], outputs[word + 2])
        : (short.MaxValue, short.MaxValue, short.MaxValue);

    void Store(int tag, ulong data)
    {
        ++slotWords;
        if (fifoStopped) return;
        while (FifoDepth <= fifo.Count)
        {
            if (FifoKeepsOldest)
            {
                fifoStopped = true;
                return;
            }
            fifo.Dequeue();
            fifoOverrun = fifoOverrunLatched = true;
        }
        int name = tag << 3 | (timeSlot & 3) << 1;
        // TAG_PARITY makes the number of ones even (section 9.2.9).
        fifo.Enqueue(new FifoWord((byte)(name | BitOperations.PopCount((uint)name) & 1), data));
        if (FifoKeepsOldest && FifoDepth <= fifo.Count) fifoStopped = true;
    }

    /// <summary>A word is taken from the FIFO when its last byte is read.</summary>
    byte ReadFifo(int register)
    {
        if (!fifo.TryPeek(out var word)) return 0;
        byte value = FifoDataOutTag == register ? word.Tag : (byte)(word.Data >> 8 * (register - FifoDataOutTag - 1));
        if (FifoDataOutZH == register)
        {
            fifo.Dequeue();
            fifoOverrun = false;
        }
        return value;
    }

    byte ReadFifoStatus(int register)
    {
        int status = fifo.Count | (FifoAtWatermark ? 0x8000 : 0) | (fifoOverrun ? 0x4000 : 0) | (FifoNearlyFull ? 0x2000 : 0)
            | (batchCounterReached ? 0x1000 : 0) | (fifoOverrunLatched ? 0x0800 : 0);
        if (FifoStatus1 == register)
        {
            heldFifoStatus = Set(Ctrl3C, 0x40) ? status : null;
            return (byte)status;
        }
        status = heldFifoStatus ?? status;
        heldFifoStatus = null;
        batchCounterReached = fifoOverrunLatched = false;
        return (byte)(status >> 8);
    }

    /// <summary>
    /// The FIFO's compression of one sensor (AN5272, section 9.10): the first sample is stored whole, and each later word holds
    /// three samples as 5-bit differences from the one before, or two as 8-bit differences, or one whole, whichever fits first
    /// once three samples wait.
    /// </summary>
    sealed class Compressor(int plainTag, int firstCompressedTag)
    {
        readonly List<(int X, int Y, int Z)> waiting = [];
        (int X, int Y, int Z) last;
        bool started;
        int sinceWhole;

        // Tags follow one another: whole two slots late, whole one slot late, two differences, three differences.
        int TwoLate => firstCompressedTag;
        int OneLate => firstCompressedTag + 1;
        int TwoTogether => firstCompressedTag + 2;
        int ThreeTogether => firstCompressedTag + 3;

        public void Restart()
        {
            waiting.Clear();
            started = false;
        }

        /// <summary>The words that a sample completes. A change of configuration has the waiting samples stored whole, and the present
        /// one too (section 9.10.3).</summary>
        public IEnumerable<(int Tag, ulong Data)> Add((int X, int Y, int Z) sample, bool compresses, bool changed, int wholeEvery)
        {
            if (!compresses || changed)
            {
                for (int i = 0; waiting.Count > i; ++i) yield return (1 == waiting.Count - i ? OneLate : TwoLate, Whole(waiting[i]));
                Restart();
            }
            if (!compresses || !started)
            {
                started = compresses;
                last = sample;
                sinceWhole = 0;
                yield return (plainTag, Whole(sample));
                yield break;
            }
            waiting.Add(sample);
            ++sinceWhole;
            if (3 > waiting.Count) yield break;
            var first = Difference(waiting[0], last);
            var second = Difference(waiting[1], waiting[0]);
            var third = Difference(waiting[2], waiting[1]);
            bool wholeDue = wholeEvery <= sinceWhole;
            if (!wholeDue && Fits(first, 16) && Fits(second, 16) && Fits(third, 16))
            {
                yield return (ThreeTogether, Packed(first) | Packed(second) << 16 | Packed(third) << 32);
                Take(3);
            }
            else if (!wholeDue && Fits(first, 128) && Fits(second, 128))
            {
                yield return (TwoTogether, Bytes(first) | Bytes(second) << 24);
                Take(2);
            }
            else
            {
                yield return (TwoLate, Whole(waiting[0]));
                sinceWhole = waiting.Count - 1;
                Take(1);
            }
        }

        void Take(int count)
        {
            last = waiting[count - 1];
            waiting.RemoveRange(0, count);
        }

        static (int X, int Y, int Z) Difference((int X, int Y, int Z) a, (int X, int Y, int Z) b) => (a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        static bool Fits((int X, int Y, int Z) d, int limit) =>
            -limit <= d.X && limit > d.X && -limit <= d.Y && limit > d.Y && -limit <= d.Z && limit > d.Z;

        static ulong Whole((int X, int Y, int Z) s) => (ushort)s.X | (ulong)(ushort)s.Y << 16 | (ulong)(ushort)s.Z << 32;

        /// <summary>Three 5-bit differences; bit 15 repeats Z's sign, as table 94's words have it.</summary>
        static ulong Packed((int X, int Y, int Z) d) => (ulong)((d.X & 0x1F) | (d.Y & 0x1F) << 5 | (d.Z & 0x3F) << 10);

        static ulong Bytes((int X, int Y, int Z) d) => (ulong)((d.X & 0xFF) | (d.Y & 0xFF) << 8 | (d.Z & 0xFF) << 16);
    }
}
