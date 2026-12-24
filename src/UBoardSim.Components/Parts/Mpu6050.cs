// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References (InvenSense): MPU-6000 and MPU-6050 Register Map and Descriptions, RM-MPU-6000A-00 revisions 3.2 and 4.0, and Product
// Specification, PS-MPU-6000A-00 revisions 3.1 and 3.4. Revision 4.0 of the map leaves out free fall, zero motion, the motion
// detector's durations and status, and the high-pass filter, which revision 3.2 describes and drivers use.

namespace UBoardSim.Components;

/// <summary>
/// An MPU-6050 accelerometer and gyroscope (InvenSense) on I2C, address 0x68 (0x69 with AD0 high), as on the GY-521
/// module. It measures <see cref="Acceleration"/>, <see cref="AngularRate"/>, and <see cref="Temperature"/> at the sample rate, or
/// in cycle mode at each wake-up; keeps the samples in its registers and its 1024-byte FIFO; detects free fall, motion, and zero
/// motion; and drives INT. While it sleeps, or without a clock (CLKSEL 7), the registers keep their values.
/// <para>What the documents leave open: the low-pass filter's order (it is of the first order here, with the bandwidths the map
/// gives; its delays differ); what an axis in standby reads (here its last value); the accelerometer's and the gyroscope's
/// outputs while they start (here right from the first sample; the gyroscope takes 30 ms to settle within 1 °/s); the
/// time a device reset takes (none here); and whether INT_STATUS's bits are set while their interrupts are disabled (they are
/// here).</para>
/// <para>Not modeled: the Digital Motion Processor, whose registers are memory; the auxiliary I2C bus, whose registers are
/// memory and whose data reads 0; and FSYNC, which the module connects to ground.</para>
/// <para>Without a clock, every read finds a new sample, and the filters are passed by.</para>
/// </summary>
public sealed class Mpu6050 : II2cDevice, ISelfTimedPart
{
    const int SelfTestX = 0x0D, SampleRateDivider = 0x19, Config = 0x1A, GyroConfig = 0x1B, AccelConfig = 0x1C, FreeFallThreshold = 0x1D,
        FreeFallDuration = 0x1E, MotionThreshold = 0x1F, MotionDuration = 0x20, ZeroMotionThreshold = 0x21, ZeroMotionDuration = 0x22,
        FifoEnable = 0x23, InterruptPinConfig = 0x37, InterruptEnable = 0x38, IntStatus = 0x3A, AccelXoutH = 0x3B, TempOutH = 0x41,
        GyroXoutH = 0x43, ExternalSensorEnd = 0x60, MotionStatus = 0x61, SignalPathReset = 0x68, MotionControl = 0x69, UserControl = 0x6A,
        PwrMgmt1 = 0x6B, PwrMgmt2 = 0x6C, FifoCountH = 0x72, FifoCountL = 0x73, FifoReadWrite = 0x74, WhoAmI = 0x75;

    // INT_ENABLE's and INT_STATUS's bits.
    const int FreeFallEvent = 0x80, MotionEvent = 0x40, ZeroMotionEvent = 0x20, FifoOverflowEvent = 0x10, DataReadyEvent = 0x01;

    /// <summary>The gyroscope's output rate with the low-pass filter off, whose periods time everything; with it on, and for the
    /// accelerometer, the rate is an eighth.</summary>
    const double BaseRate = 8000;
    const int Millisecond = 8;

    const int FifoBytes = 1024;

    /// <summary>INT's pulse when it is not latched (register 55).</summary>
    const double PulseSeconds = 50e-6;

    /// <summary>How much early a time counts as reached: a simulation's timers run up to 1 ns early, and the times are rounded.</summary>
    const double Rounding = 2e-9;

    /// <summary>The detectors' thresholds, in g per LSB (product specification 3.4, section 6.2; revision 3.1 has 1 mg).</summary>
    const double ThresholdG = 0.032;

    /// <summary>The factory trim codes of this part, 16 of 31 for each axis, which chip to chip differ: a self-test adds 0.56 g and
    /// 49 °/s, within the specification's nominal 0.5 g.</summary>
    const int TrimCode = 16;

    readonly Func<double>? now;
    readonly byte[] registers = new byte[128];

    /// <summary>The measurement registers as a read finds them: they are held while a transfer lasts (register map, section 4.18).</summary>
    readonly byte[] shadow = new byte[ExternalSensorEnd + 1 - AccelXoutH];

    readonly Queue<byte> fifo = new();
    byte lastFromFifo;
    int fifoCount;

    int pointer;
    bool expectPointer;

    /// <summary>The time a part without a clock is at.</summary>
    double countedTime;

    /// <summary>When sampling started, and the present period of <see cref="BaseRate"/> since.</summary>
    double samplingSince;
    long tick;
    double interruptAt = double.NegativeInfinity;

    (double X, double Y, double Z) acceleration = (0, 0, 1), angularRate;
    double temperature = 25;

    /// <summary>The low-pass filters' outputs in g and °/s, and the high-pass filter's state; null before the first sample.</summary>
    double[]? filteredAcceleration, filteredRate, highPassState;
    long filteredAt;

    int freeFallCount, motionCount, zeroMotionCount;
    bool freeFalling, moving, isStill;

    /// <param name="now">The time in seconds; without it, there is always a new sample.</param>
    public Mpu6050(Func<double>? now = null)
    {
        this.now = now;
        Reset();
    }

    public event Action? Changed;

    double Time => now?.Invoke() ?? countedTime;

    bool Set(int register, int mask) => 0 != (registers[register] & mask);

    // ----- Inputs -----

    /// <summary>The level of the AD0 pin, which sets the address's low bit.</summary>
    public bool Ad0High { get; set; }

    public byte Address => (byte)(Ad0High ? 0x69 : 0x68);

    /// <summary>Acceleration in g along x, y, and z (the chip's ranges reach ±16 g).</summary>
    public (double X, double Y, double Z) Acceleration
    {
        get => acceleration;
        set
        {
            TakeSamples();
            acceleration = value;
        }
    }

    /// <summary>Angular rate in degrees per second about x, y, and z (the ranges reach ±2000 °/s).</summary>
    public (double X, double Y, double Z) AngularRate
    {
        get => angularRate;
        set
        {
            TakeSamples();
            angularRate = value;
        }
    }

    /// <summary>Die temperature in °C (the chip's range is -40 to 85).</summary>
    public double Temperature
    {
        get => temperature;
        set
        {
            TakeSamples();
            temperature = value;
        }
    }

    // ----- Sampling -----

    /// <summary>True while the chip sleeps (PWR_MGMT_1 bit 6), as it does after power-up.</summary>
    public bool Sleeping => Set(PwrMgmt1, 0x40);

    bool Stopped => Sleeping || 7 == (registers[PwrMgmt1] & 7);

    /// <summary>Cycle mode: asleep but for one sample of the accelerometer at each wake-up.</summary>
    bool Cycling => Set(PwrMgmt1, 0x20);

    int FilterCode => registers[Config] & 7;

    /// <summary>The periods of <see cref="BaseRate"/> between samples: SMPLRT_DIV + 1 of the gyroscope's output, or the time between
    /// cycle mode's wake-ups at 1.25, 5, 20, or 40 Hz (register 108).</summary>
    int SamplePeriods => Cycling
        ? (registers[PwrMgmt2] >> 6) switch { 0 => 6400, 1 => 1600, 2 => 400, _ => 200 }
        : (1 + registers[SampleRateDivider]) * (FilterCode is 0 or 7 ? 1 : Millisecond);

    /// <summary>The detectors look at the accelerometer's 1 kHz output, or at each wake-up's sample.</summary>
    int DetectionPeriods => Cycling ? SamplePeriods : Millisecond;

    bool Detects => 0 != (registers[FreeFallThreshold] | registers[MotionThreshold] | registers[ZeroMotionThreshold]);

    /// <summary>The period after <see cref="tick"/> in which there is something to do.</summary>
    long NextPeriod
    {
        get
        {
            long next = (tick / SamplePeriods + 1) * SamplePeriods;
            return Detects ? Math.Min(next, (tick / DetectionPeriods + 1) * DetectionPeriods) : next;
        }
    }

    double TimeOf(long period) => samplingSince + period / BaseRate;

    void TakeSamples()
    {
        if (Stopped) return;
        long present = (long)Math.Floor((Time - samplingSince + Rounding) * BaseRate);
        for (long next = NextPeriod; present >= next; next = NextPeriod)
        {
            tick = next;
            Filter();
            if (0 == tick % SamplePeriods) Measure();
            if (Detects && 0 == tick % DetectionPeriods) Detect();
        }
    }

    void RestartSampling()
    {
        samplingSince = Time;
        tick = 0;
        RestartFilters();
    }

    void RestartFilters()
    {
        filteredAcceleration = filteredRate = highPassState = null;
        freeFallCount = motionCount = zeroMotionCount = 0;
        freeFalling = moving = false;
    }

    static double[] Axes((double X, double Y, double Z) value) => [value.X, value.Y, value.Z];

    /// <summary>Brings the low-pass filters to the present period. The input has not changed since the last, so a filter of the first
    /// order needs no steps between.</summary>
    void Filter()
    {
        // The bandwidths in Hz of DLPF_CFG 0 to 7 (register 26). Code 7 is reserved; it runs as 0 here.
        double[] accelerometerBandwidths = [260, 184, 94, 44, 21, 10, 5, 260], gyroscopeBandwidths = [256, 188, 98, 42, 20, 10, 5, 256];
        double seconds = (tick - filteredAt) / BaseRate;
        filteredAt = tick;
        filteredAcceleration = Follow(filteredAcceleration, Axes(acceleration), accelerometerBandwidths[FilterCode]);
        filteredRate = Follow(filteredRate, Axes(angularRate), gyroscopeBandwidths[FilterCode]);

        double[] Follow(double[]? state, double[] input, double bandwidth)
        {
            // In cycle mode each wake-up is a fresh start.
            if (null == state || null == now || Cycling) return input;
            double kept = Math.Exp(-2 * Math.PI * bandwidth * seconds);
            return input.Zip(state, (target, value) => target + (value - target) * kept).ToArray();
        }
    }

    /// <summary>What an axis's self-test adds: the factory trim that the map's formulas give for the trim code (registers 13 to
    /// 16), in g and in °/s; the Y gyroscope's is negative.</summary>
    static readonly double AccelerometerSelfTest = 0.34 * Math.Pow(0.92 / 0.34, (TrimCode - 1) / 30.0),
        GyroscopeSelfTest = 25 * Math.Pow(1.046, TrimCode - 1);

    /// <summary>Puts the readings in the measurement registers at the ranges set: ±2, 4, 8, or 16 g at 16384, 8192,
    /// 4096, or 2048 counts a g; ±250, 500, 1000, or 2000 °/s at 131, 65.5, 32.8, or 16.4 counts a degree per second;
    /// and temperature as 340 counts a degree from 36.53 °C. Then the FIFO takes those FIFO_EN selects.</summary>
    void Measure()
    {
        double accelScale = 16384 >> (registers[AccelConfig] >> 3 & 3);
        double gyroScale = 131.0 / (1 << (registers[GyroConfig] >> 3 & 3));
        for (int axis = 0; 3 > axis; ++axis)
        {
            int bit = 0x80 >> axis;
            // STBY_XA to STBY_ZA are PWR_MGMT_2's bits 5 to 3, STBY_XG to STBY_ZG its bits 2 to 0.
            if (!Set(PwrMgmt2, bit >> 2))
            {
                double test = Set(AccelConfig, bit) ? AccelerometerSelfTest : 0;
                Store(AccelXoutH + 2 * axis, (filteredAcceleration![axis] + test) * accelScale);
            }
            if (!Set(PwrMgmt2, bit >> 5) && !Cycling)
            {
                double test = Set(GyroConfig, bit) ? (1 == axis ? -GyroscopeSelfTest : GyroscopeSelfTest) : 0;
                Store(GyroXoutH + 2 * axis, (filteredRate![axis] + test) * gyroScale);
            }
        }
        if (!Set(PwrMgmt1, 0x08)) Store(TempOutH, (temperature - 36.53) * 340);     // TEMP_DIS

        // EXT_SYNC_SET puts FSYNC's level, low, in the last bit of a reading.
        int synchronized = (registers[Config] >> 3 & 7) switch
        {
            1 => TempOutH, 2 => GyroXoutH, 3 => GyroXoutH + 2, 4 => GyroXoutH + 4, 5 => AccelXoutH, 6 => AccelXoutH + 2,
            7 => AccelXoutH + 4, _ => 0,
        };
        if (0 != synchronized) registers[synchronized + 1] &= 0xFE;

        FillFifo();
        Raise(DataReadyEvent);
    }

    void Store(int register, double value)
    {
        short count = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
        registers[register] = (byte)(count >> 8);
        registers[register + 1] = (byte)count;
    }

    // ----- The FIFO -----

    bool FifoOn => Set(UserControl, 0x40);

    void FillFifo()
    {
        if (!FifoOn) return;
        // In the order of the registers: FIFO_EN's bits 3 (acceleration), 7 (temperature), and 6 to 4 (angular rates).
        foreach (var (mask, first, count) in new[] { (0x08, AccelXoutH, 6), (0x80, TempOutH, 2), (0x40, GyroXoutH, 2), (0x20, GyroXoutH + 2, 2), (0x10, GyroXoutH + 4, 2) })
        {
            if (!Set(FifoEnable, mask)) continue;
            for (int i = 0; count > i; ++i) Push(registers[first + i]);
        }
    }

    /// <summary>A byte into the FIFO; a full one loses its oldest.</summary>
    void Push(byte value)
    {
        if (FifoBytes == fifo.Count)
        {
            fifo.Dequeue();
            Raise(FifoOverflowEvent);
        }
        fifo.Enqueue(value);
    }

    // ----- Free fall, motion, and zero motion (product specification 3.1, section 8; register map 3.2, registers 28 to 34, 97, and 105) -----

    void Detect()
    {
        var input = filteredAcceleration!;
        // The detectors start 4 ms, and ACCEL_ON_DELAY more, after the accelerometer wakes (register 105).
        if (!Cycling && (4 + (registers[MotionControl] >> 4 & 3)) * Millisecond > tick) return;

        double[] cutoffs = [0, 5, 2.5, 1.25, 0.63, 0, 0, 0];
        int filter = registers[AccelConfig] & 7;
        // Reset (0) follows the input, so nothing passes; hold (7) keeps the sample it began with; else the state is a low-pass filter's.
        double share = 0 == filter ? 1 : 7 == filter ? 0 : 1 - Math.Exp(-2 * Math.PI * cutoffs[filter] * DetectionPeriods / BaseRate);
        highPassState = null == highPassState ? input : highPassState.Zip(input, (state, value) => state + (value - state) * share).ToArray();
        var highPassed = input.Zip(highPassState, (value, state) => value - state).ToArray();

        bool falls = input.All(a => registers[FreeFallThreshold] * ThresholdG > Math.Abs(a));
        if (Count(ref freeFallCount, falls, registers[FreeFallDuration], registers[MotionControl] >> 2 & 3, ref freeFalling)) Raise(FreeFallEvent);

        double motionThreshold = registers[MotionThreshold] * ThresholdG;
        bool moves = 0 != registers[MotionThreshold] && highPassed.Any(a => motionThreshold < Math.Abs(a));
        if (Count(ref motionCount, moves, registers[MotionDuration], registers[MotionControl] & 3, ref moving))
        {
            // MOT_XNEG, MOT_XPOS, and so on to MOT_ZPOS in bits 7 to 2.
            for (int axis = 0; 3 > axis; ++axis)
            {
                if (motionThreshold < Math.Abs(highPassed[axis])) registers[MotionStatus] |= (byte)((0 > highPassed[axis] ? 0x80 : 0x40) >> 2 * axis);
            }
            Raise(MotionEvent);
        }

        bool rests = highPassed.All(a => registers[ZeroMotionThreshold] * ThresholdG > Math.Abs(a));
        zeroMotionCount = rests ? zeroMotionCount + DetectionPeriods / Millisecond : 0;
        bool still = rests && (isStill || 64 * Math.Max(1, (int)registers[ZeroMotionDuration]) <= zeroMotionCount);
        if (still == isStill) return;
        isStill = still;
        registers[MotionStatus] = (byte)(registers[MotionStatus] & 0xFE | (isStill ? 1 : 0));
        Raise(ZeroMotionEvent);
    }

    /// <summary>A detector's counter: up by one for a qualifying sample, and down by 1, 2, or 4, or to 0, for another. Returns whether it has
    /// just reached its duration; it can again once it has been back to 0.</summary>
    static bool Count(ref int count, bool qualifies, int duration, int decrement, ref bool reached)
    {
        int goal = Math.Max(1, duration);
        count = qualifies ? Math.Min(goal, count + 1) : 0 == decrement ? 0 : Math.Max(0, count - (1 << decrement - 1));
        if (0 == count) reached = false;
        if (reached || goal > count) return false;
        reached = true;
        return true;
    }

    // ----- INT -----

    void Raise(int source)
    {
        registers[IntStatus] |= (byte)source;
        if (Set(InterruptEnable, source)) interruptAt = TimeOf(tick);
    }

    bool Latched => Set(InterruptPinConfig, 0x20);

    bool Pulsing => interruptAt + PulseSeconds - Rounding > Time;

    /// <summary>INT's level: a pulse at each enabled interrupt or, latched, active until the status is cleared; active high, or
    /// low with INT_LEVEL set.</summary>
    public bool InterruptPinHigh
    {
        get
        {
            bool active = Latched ? 0 != (registers[InterruptEnable] & registers[IntStatus]) : Pulsing;
            return active != Set(InterruptPinConfig, 0x80);
        }
    }

    /// <summary>True when INT is an open drain (INT_OPEN) instead of push-pull.</summary>
    public bool InterruptOpenDrain => Set(InterruptPinConfig, 0x40);

    public double NextChange
    {
        get
        {
            double pulseEnd = !Latched && Pulsing ? interruptAt + PulseSeconds : double.PositiveInfinity;
            return Stopped || 0 == registers[InterruptEnable] ? pulseEnd : Math.Min(pulseEnd, TimeOf(NextPeriod));
        }
    }

    /// <summary>Takes the samples due by now.</summary>
    public void Update()
    {
        TakeSamples();
        Changed?.Invoke();
    }

    // ----- Registers -----

    /// <summary>The supply came on: every register starts at its reset value.</summary>
    public void PowerOn()
    {
        Reset();
        Changed?.Invoke();
    }

    void Reset()
    {
        Array.Clear(registers);
        Array.Clear(shadow);
        registers[PwrMgmt1] = 0x40;
        registers[WhoAmI] = 0x68;
        // XA_TEST[4:2] and XG_TEST[4:0]; the accelerometers' low bits, in register 16, are 0.
        for (int axis = 0; 3 > axis; ++axis) registers[SelfTestX + axis] = TrimCode >> 2 << 5 | TrimCode;
        fifo.Clear();
        fifoCount = 0;
        interruptAt = double.NegativeInfinity;
        isStill = false;
        RestartSampling();
    }

    public bool Connect(bool read)
    {
        if (!read)
        {
            expectPointer = true;
            return true;
        }
        if (null == now && !Stopped) countedTime = TimeOf(tick + SamplePeriods);
        Update();
        Array.Copy(registers, AccelXoutH, shadow, 0, shadow.Length);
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
        bool wasStopped = Stopped;
        int periods = SamplePeriods;
        int written = pointer;
        if (FifoReadWrite != pointer) pointer = (pointer + 1) & 0x7F;
        switch (written)
        {
            case PwrMgmt1 when 0 != (value & 0x80):
                Reset();
                break;
            case UserControl:
                registers[UserControl] = (byte)(value & 0xF8);
                // FIFO_RESET works while FIFO_EN is 0.
                if (0 != (value & 0x04) && !FifoOn) fifo.Clear();
                if (0 != (value & 0x01))
                {
                    RestartFilters();
                    Array.Clear(registers, AccelXoutH, shadow.Length);
                }
                break;
            case SignalPathReset:
                if (0 != (value & 0x07)) RestartFilters();
                break;
            case FifoReadWrite:
                if (FifoOn) Push(value);
                break;
            case WhoAmI or IntStatus or MotionStatus or FifoCountH or FifoCountL or (>= AccelXoutH and <= ExternalSensorEnd):
                break;
            default:
                registers[written] = value;
                break;
        }
        if (wasStopped != Stopped || periods != SamplePeriods) RestartSampling();
        Update();
        return true;
    }

    public byte Read(bool ack)
    {
        byte value;
        switch (pointer)
        {
            case >= AccelXoutH and <= ExternalSensorEnd:
                value = shadow[pointer - AccelXoutH];
                break;
            case MotionStatus:
                value = registers[MotionStatus];
                registers[MotionStatus] &= 0x01;        // zero motion stays until there is motion
                break;
            case FifoCountH:
                // Both bytes are taken when the high one is read (registers 114 and 115).
                fifoCount = fifo.Count;
                value = (byte)(fifoCount >> 8);
                break;
            case FifoCountL:
                value = (byte)fifoCount;
                break;
            case FifoReadWrite:
                // An empty FIFO gives the last byte again (register 116).
                if (FifoOn && fifo.TryDequeue(out byte next)) lastFromFifo = next;
                value = lastFromFifo;
                break;
            default:
                value = registers[pointer];
                break;
        }
        // Reading INT_STATUS clears it; with INT_RD_CLEAR, so does reading any register.
        if (IntStatus == pointer || Set(InterruptPinConfig, 0x10))
        {
            registers[IntStatus] = 0;
            Changed?.Invoke();
        }
        if (FifoReadWrite != pointer) pointer = (pointer + 1) & 0x7F;
        return value;
    }

    public void Stop()
    {
    }
}
