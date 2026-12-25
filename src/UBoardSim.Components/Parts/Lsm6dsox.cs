// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: LSM6DSOX data sheet, DS12814 revision 4, and application note AN5272 revision 5 (STMicroelectronics).

namespace UBoardSim.Components;

/// <summary>
/// The chips of the family that <see cref="Lsm6dsox"/> models. The LSM6DSR (data sheet DS11976 revision 2) has another WHO_AM_I and a gyroscope
/// range of ±4000 dps, and no machine learning core.
/// </summary>
public enum Lsm6dsModel { Lsm6dsox, Lsm6dsr }

/// <summary>How the LSM6DSOX drives an interrupt pin.</summary>
public enum Lsm6dsoxPin
{
    Low, High,

    /// <summary>Not driven: an open-drain output's high level, or INT1 with its pull-down turned off.</summary>
    Open,

    /// <summary>INT1 while no signal is routed to it: an input with a pull-down of about 40 kΩ (data sheet, table 20).</summary>
    PulledDown,
}

/// <summary>
/// An LSM6DSOX accelerometer and gyroscope (STMicroelectronics) on I2C, as on Adafruit's LSM6DSOX breakout (address
/// 0x6A; 0x6B with SA0 high). It measures <see cref="Acceleration"/>, <see cref="AngularRate"/>, and <see cref="Temperature"/> at the
/// output data rates, power modes, and full scales its registers set, and gives each sample its status bits (STATUS_REG) and
/// interrupts on INT1 and INT2. This file has the registers, the sampling, and the pins; Lsm6dsox.Fifo.cs the FIFO, with its
/// compression; and Lsm6dsox.Events.cs free fall, wake-up, orientation, taps, inactivity, steps, significant motion, and tilt.
/// <para>The output data rates are the nominal ones (6667 Hz and its fractions; AN5272, section 6.4). The accelerometer's
/// LPF2 and high-pass filters and the gyroscope's high-pass filter are of the first order, which settles in the samples and
/// seconds that AN5272's tables 11 and 14 give; ST does not state their order. The other filters are not modeled, so a
/// sample is right from the first. The gyroscope has no sample for its 35 ms of turn-on (data sheet, table 3).</para>
/// <para>Not modeled: noise and offsets, the finite state machine, the machine learning core, the sensor hub, and synchronization
/// (S4S), whose registers are memory; DEN (INT2 as an input); the OIS chain, whose outputs read 0; SPI and I3C; and the timestamp's
/// overflow alert.</para>
/// <para>Without a clock, each read finds a new sample of each sensor that is on.</para>
/// </summary>
public sealed partial class Lsm6dsox : II2cDevice, ISelfTimedPart
{
    const byte FuncCfgAccess = 0x01, PinCtrl = 0x02, FifoCtrl1 = 0x07, FifoCtrl2 = 0x08, FifoCtrl3 = 0x09, FifoCtrl4 = 0x0A,
        CounterBdr1 = 0x0B, CounterBdr2 = 0x0C, Int1Ctrl = 0x0D, Int2Ctrl = 0x0E, WhoAmI = 0x0F, Ctrl1Xl = 0x10, Ctrl2G = 0x11,
        Ctrl3C = 0x12, Ctrl4C = 0x13, Ctrl5C = 0x14, Ctrl6C = 0x15, Ctrl7G = 0x16, Ctrl8Xl = 0x17, Ctrl9Xl = 0x18, Ctrl10C = 0x19,
        AllIntSrc = 0x1A, WakeUpSrc = 0x1B, TapSrc = 0x1C, D6dSrc = 0x1D, StatusReg = 0x1E, OutTempL = 0x20, OutxLG = 0x22,
        OutxLA = 0x28, OutzHA = 0x2D, EmbFuncStatusMainPage = 0x35, FifoStatus1 = 0x3A, FifoStatus2 = 0x3B, Timestamp0 = 0x40,
        Timestamp2 = 0x42, TapCfg0 = 0x56, TapCfg1 = 0x57, TapCfg2 = 0x58, TapThs6d = 0x59, IntDur2 = 0x5A, WakeUpThs = 0x5B,
        WakeUpDur = 0x5C, FreeFall = 0x5D, Md1Cfg = 0x5E, Md2Cfg = 0x5F, I3cBusAvb = 0x62, UiIntOis = 0x6F, UiCtrl3Ois = 0x72,
        XOfsUsr = 0x73, ZOfsUsr = 0x75, FifoDataOutTag = 0x78, FifoDataOutZH = 0x7E;

    const double StandardGravity = 9.80665;

    /// <summary>The highest output data rate; the others are its fractions (AN5272, table 38).</summary>
    const double BaseRate = 6667;

    /// <summary>What an output or batch data rate's code divides <see cref="BaseRate"/> by; 0 is off. Code 11 is the
    /// accelerometer's 1.6 Hz.</summary>
    static readonly int[] RateDivisors = [0, 512, 256, 128, 64, 32, 16, 8, 4, 2, 1, 4096, 0, 0, 0, 0];

    const int Slowest = 512;            // 12.5 Hz

    /// <summary>How much early a time counts as reached: a simulation's timers run up to 1 ns early, and the times are rounded.</summary>
    const double Rounding = 2e-9;

    const double GyroscopeTurnOnSeconds = 0.035;    // data sheet, table 3
    const double SoftwareResetSeconds = 50e-6;      // AN5272, section 5.7
    const double BootSeconds = 0.010;               // AN5272, section 5.7
    const double DataReadyPulseSeconds = 75e-6;     // data sheet, section 9.10

    /// <summary>What a self-test adds to the acceleration in g. The data sheet gives only its limits, 50 to 1700 mg (table 2).</summary>
    const double AccelerometerSelfTest = 0.5;

    /// <summary>What a self-test adds to the angular rate: a fifth of the full scale, as the data sheet's table 187 gives for the
    /// OIS chain and within table 2's limits for this one.</summary>
    const double GyroscopeSelfTest = 0.2;

    /// <summary>The registers a software reset restores (AN5272, section 5.7).</summary>
    static readonly (int First, int Last)[] SoftwareResetRegisters =
        [(FuncCfgAccess, PinCtrl), (FifoCtrl1, Int2Ctrl), (Ctrl1Xl, Ctrl10C), (TapCfg0, Md2Cfg), (I3cBusAvb, I3cBusAvb), (XOfsUsr, ZOfsUsr)];

    /// <summary>Data sheet, table 21; the registers not listed start at 0.</summary>
    static readonly (int Register, byte Value)[] ResetValues = [(PinCtrl, 0x3F), (WhoAmI, 0x6C), (Ctrl3C, 0x04), (Ctrl9Xl, 0xE0)];

    /// <summary>One of the sensors: how far apart its samples are, and when the next is due, in periods of
    /// <see cref="BaseRate"/>.</summary>
    sealed class Stream
    {
        public int Divisor;
        public long Next = long.MaxValue;

        /// <summary>The samples since it was turned on.</summary>
        public int Samples;
    }

    readonly byte[] user = new byte[128];
    readonly Func<double>? now;
    readonly Stream accelerometer = new(), gyroscope = new(), thermometer = new();

    /// <summary>The output registers' words: temperature, angular rates, and accelerations. While a program reads one with BDU set, the
    /// value it reads is held.</summary>
    readonly short[] outputs = new short[7];
    readonly (short Value, bool LowRead, bool HighRead)?[] held = new (short, bool, bool)?[7];

    (double X, double Y, double Z) acceleration = (0, 0, StandardGravity), angularRate;
    double temperature = 25;

    /// <summary>The time a part without a clock is at.</summary>
    double countedTime;

    /// <summary>The time from which periods of <see cref="BaseRate"/> count, and the present period.</summary>
    double epoch;
    long tick;

    int pointer;
    bool expectPointer;
    bool temperatureReady, gyroscopeReady, accelerometerReady;
    double accelerometerReadyAt = double.NegativeInfinity, gyroscopeReadyAt = double.NegativeInfinity,
        temperatureReadyAt = double.NegativeInfinity;
    double resetUntil = double.NegativeInfinity, bootUntil = double.NegativeInfinity;

    /// <summary>When the gyroscope can give its first sample after it was powered.</summary>
    long gyroscopeUp;
    bool gyroscopePowered;

    /// <summary>The timestamp's seconds up to <see cref="timestampSince"/>, from which it runs while that is a number.</summary>
    double timestampSeconds, timestampSince = double.NaN;

    /// <summary>The filters' states, in g and degrees per second.</summary>
    readonly double[] lowPass = new double[3], previous = new double[3], reference = new double[3], gyroscopeLowPass = new double[3];
    bool referenceTaken;

    /// <param name="address">0x6A, or 0x6B with SA0 high.</param>
    /// <param name="now">The time in seconds; without it, each read finds new samples.</param>
    /// <param name="model">The chip of the family.</param>
    public Lsm6dsox(byte address = 0x6A, Func<double>? now = null, Lsm6dsModel model = Lsm6dsModel.Lsm6dsox)
    {
        Model = model;
        this.now = now;
        Sa0High = 0 != (address & 1);
        SetResetValues();
        ResetEmbeddedFunctions();
    }

    public Lsm6dsModel Model { get; }

    void SetResetValues()
    {
        foreach (var (register, value) in ResetValues) user[register] = value;
        if (Lsm6dsModel.Lsm6dsr == Model) user[WhoAmI] = 0x6B;
    }

    /// <summary>The level of the SA0 pin (DO on Adafruit's breakout), the address's low bit.</summary>
    public bool Sa0High { get; set; }

    public byte Address => (byte)(Sa0High ? 0x6B : 0x6A);

    /// <summary>Acceleration along the sensor's X, Y, and Z axes in m/s², gravity included: lying flat, Z reads
    /// +9.81.</summary>
    public (double X, double Y, double Z) Acceleration
    {
        get => acceleration;
        set
        {
            Advance();
            acceleration = value;
        }
    }

    /// <summary>Angular rate about the X, Y, and Z axes in degrees per second.</summary>
    public (double X, double Y, double Z) AngularRate
    {
        get => angularRate;
        set
        {
            Advance();
            angularRate = value;
        }
    }

    /// <summary>The die temperature in °C.</summary>
    public double Temperature
    {
        get => temperature;
        set
        {
            Advance();
            temperature = value;
        }
    }

    public event Action? Changed;

    public double NextChange
    {
        get
        {
            if (0 == (user[Int1Ctrl] | user[Int2Ctrl] | user[Md1Cfg] | user[Md2Cfg])) return double.PositiveInfinity;
            double time = Time, next = double.PositiveInfinity;
            long due = Math.Min(accelerometer.Next, Math.Min(gyroscope.Next, thermometer.Next));
            if (long.MaxValue != due) next = TimeOf(due);
            if (0 != (user[Int1Ctrl] & 0x04) && time < bootUntil - Rounding) next = Math.Min(next, bootUntil);
            if (DataReadyPulsed)
            {
                foreach (double start in new[] { accelerometerReadyAt, gyroscopeReadyAt, temperatureReadyAt })
                {
                    if (time < start + DataReadyPulseSeconds - Rounding) next = Math.Min(next, start + DataReadyPulseSeconds);
                }
            }
            return next;
        }
    }

    public void Update()
    {
        Advance();
        Changed?.Invoke();
    }

    double Time => now?.Invoke() ?? countedTime;

    double TimeOf(long period) => epoch + period / BaseRate;

    bool Set(int register, int mask) => 0 != (user[register] & mask);

    // ----- Sampling -----

    /// <summary>CTRL6_C's XL_HM_MODE or CTRL5_C's XL_ULP_EN, or inactivity, which selects low power.</summary>
    bool AccelerometerLowPower => Set(Ctrl6C, 0x10) || Set(Ctrl5C, 0x80) || (asleep && 0 != InactivityMode);

    bool GyroscopeLowPower => Set(Ctrl7G, 0x80);

    /// <summary>The full scale in g: CTRL1_XL bits 3 and 2, where 1 is ±16 g, or ±2 g with CTRL8_XL's XL_FS_MODE set
    /// (data sheet, table 52).</summary>
    int AccelerometerFullScale => (user[Ctrl1Xl] >> 2 & 3) switch { 0 => 2, 1 => Set(Ctrl8Xl, 0x02) ? 2 : 16, 2 => 4, _ => 8 };

    /// <summary>The full scale in degrees per second: the LSM6DSR's FS_4000 (bit 0), CTRL2_G's FS_125 (bit 1), else bits 3 and 2.</summary>
    int GyroscopeFullScale => Lsm6dsModel.Lsm6dsr == Model && Set(Ctrl2G, 0x01) ? 4000 : Set(Ctrl2G, 0x02) ? 125 : 250 << (user[Ctrl2G] >> 2 & 3);

    /// <summary>Takes the samples due by now.</summary>
    void Advance()
    {
        long present = (long)Math.Floor((Time - epoch + Rounding) * BaseRate);
        while (true)
        {
            long due = Math.Min(accelerometer.Next, Math.Min(gyroscope.Next, thermometer.Next));
            if (present < due) break;
            Sample(due);
        }
        tick = Math.Max(tick, present);
    }

    /// <summary>Moves the time of a part without a clock to where each sensor that is on has a new sample.</summary>
    void CountTime()
    {
        double time = countedTime + BootSeconds;
        foreach (var sensor in new[] { accelerometer, gyroscope, thermometer })
        {
            if (long.MaxValue != sensor.Next) time = Math.Max(time, TimeOf(sensor.Next));
        }
        countedTime = time;
    }

    void Sample(long period)
    {
        tick = period;
        bool accelerometerDue = accelerometer.Next == period, gyroscopeDue = gyroscope.Next == period;
        double time = TimeOf(period);
        if (thermometer.Next == period)
        {
            // 256 LSB/°C, 0 at 25 °C.
            outputs[0] = Count((temperature - 25) * 256);
            temperatureReady = true;
            temperatureReadyAt = time;
            Reschedule(thermometer);
        }
        if (gyroscopeDue)
        {
            MeasureAngularRate();
            gyroscopeReady = true;
            Reschedule(gyroscope);
            if (GyroscopeSettled) gyroscopeReadyAt = time;
        }
        if (accelerometerDue)
        {
            MeasureAcceleration(time);
            accelerometerReady = true;
            Reschedule(accelerometer);
            if (AccelerometerSettled) accelerometerReadyAt = time;
        }
        Batch(accelerometerDue, gyroscopeDue);
        if (accelerometerDue)
        {
            DetectEvents();
            if (EmbeddedFunctionsDivisor >= accelerometer.Divisor && 0 == period % EmbeddedFunctionsDivisor) RunEmbeddedFunctions();
        }
    }

    void Reschedule(Stream sensor)
    {
        ++sensor.Samples;
        sensor.Next = (tick / sensor.Divisor + 1) * sensor.Divisor;
    }

    /// <summary>Applies the output data rates of the registers and of inactivity. A sensor turned on has its first sample after a
    /// period; a new rate starts after the present period (AN5272, sections 3.9 and 3.11).</summary>
    void SetRates()
    {
        int accelerometerCode = user[Ctrl1Xl] >> 4, gyroscopeCode = user[Ctrl2G] >> 4;
        int accelerometerDivisor = RateDivisors[accelerometerCode];
        if (11 == accelerometerCode && !AccelerometerLowPower) accelerometerDivisor = Slowest;
        bool slowed = asleep && 0 != accelerometerDivisor && 0 != InactivityMode;
        if (slowed) accelerometerDivisor = Slowest;
        int gyroscopeDivisor = 11 == gyroscopeCode ? 0 : RateDivisors[gyroscopeCode];
        bool powered = 0 != gyroscopeDivisor && !(slowed && 3 == InactivityMode);
        if (!powered || Set(Ctrl4C, 0x40) || (slowed && 2 == InactivityMode)) gyroscopeDivisor = 0;

        bool running = 0 != accelerometer.Divisor || gyroscopePowered;
        if (!running && (0 != accelerometerDivisor || powered))
        {
            epoch = Time;
            tick = 0;
            temperatureBatchedAt = long.MinValue / 2;
        }
        if (powered && !gyroscopePowered) gyroscopeUp = tick + (long)Math.Ceiling(GyroscopeTurnOnSeconds * BaseRate);
        gyroscopePowered = powered;

        // AN5272, section 10: 52 Hz, or the accelerometer's rate when it is slower, at low power, and alone.
        int thermometerDivisor = 0;
        if (0 != accelerometerDivisor || powered)
        {
            thermometerDivisor = RateDivisors[3];
            if (!powered && AccelerometerLowPower) thermometerDivisor = Math.Max(thermometerDivisor, accelerometerDivisor);
        }

        if (0 == accelerometer.Divisor && 0 != accelerometerDivisor) StartAccelerometer();
        SetRate(accelerometer, accelerometerDivisor, tick);
        SetRate(gyroscope, gyroscopeDivisor, Math.Max(tick, gyroscopeUp));
        SetRate(thermometer, thermometerDivisor, tick);
        RunTimestamp(Set(Ctrl10C, 0x20) && (0 != accelerometerDivisor || powered));
    }

    static void SetRate(Stream sensor, int divisor, long after)
    {
        if (divisor == sensor.Divisor) return;
        if (0 == divisor)
        {
            sensor.Next = long.MaxValue;
        }
        else if (0 == sensor.Divisor)
        {
            sensor.Samples = 0;
            sensor.Next = (after / divisor + 1) * divisor;
        }
        sensor.Divisor = divisor;
    }

    void StartAccelerometer()
    {
        Array.Clear(lowPass);
        Array.Clear(previous);
        referenceTaken = false;
        ResetEvents();
    }

    void MeasureAngularRate()
    {
        int fullScale = GyroscopeFullScale;
        // 4.375 mdps per LSB at ±125 dps, and in proportion (data sheet, table 2).
        double sensitivity = fullScale / 125 * 4.375e-3;
        double test = (user[Ctrl5C] >> 2 & 3) switch { 1 => GyroscopeSelfTest, 3 => -GyroscopeSelfTest, _ => 0 } * fullScale;
        // The high-pass filter's cutoffs (table 69); it works in high-performance mode only.
        double[] cutoffs = [0.016, 0.065, 0.260, 1.04];
        double share = 1 - Math.Exp(-2 * Math.PI * cutoffs[user[Ctrl7G] >> 4 & 3] * gyroscope.Divisor / BaseRate);
        bool highPass = Set(Ctrl7G, 0x40) && !GyroscopeLowPower;
        double[] rates = [angularRate.X, angularRate.Y, angularRate.Z];
        for (int axis = 0; 3 > axis; ++axis)
        {
            double rate = rates[axis] + test;
            if (highPass)
            {
                gyroscopeLowPass[axis] += share * (rate - gyroscopeLowPass[axis]);
                rate -= gyroscopeLowPass[axis];
            }
            else
            {
                gyroscopeLowPass[axis] = 0;
            }
            outputs[1 + axis] = Count(rate / sensitivity);
        }
    }

    /// <summary>The acceleration sampled last, in g, within the full scale, and what the filters make of it: the output
    /// of LPF1, which free fall takes; of the slope filter, for taps; and of LPF2 and the high-pass filter.</summary>
    readonly double[] sampled = new double[3], slope = new double[3], highPassed = new double[3];

    void MeasureAcceleration(double time)
    {
        int fullScale = AccelerometerFullScale;
        // 0.061 mg per LSB at ±2 g, and in proportion (data sheet, table 2).
        double sensitivity = fullScale / 2 * 0.061e-3;
        double test = (user[Ctrl5C] & 3) switch { 1 => AccelerometerSelfTest, 2 => -AccelerometerSelfTest, _ => 0 };
        int filter = user[Ctrl8Xl] >> 5;
        // LPF2's and the high-pass filter's cutoffs as fractions of the output data rate (table 72).
        int[] fractions = [4, 10, 20, 45, 100, 200, 400, 800];
        double share = 1 - Math.Exp(-2 * Math.PI / fractions[filter]);
        bool highPassOut = Set(Ctrl8Xl, 0x04), referenceMode = highPassOut && 0 != filter && Set(Ctrl8Xl, 0x10);
        if (!referenceMode) referenceTaken = false;
        double[] accelerations =
        [
            acceleration.X / StandardGravity, acceleration.Y / StandardGravity, acceleration.Z / StandardGravity + TapAcceleration(time),
        ];
        for (int axis = 0; 3 > axis; ++axis)
        {
            double a = Math.Clamp(accelerations[axis] + test, short.MinValue * sensitivity, short.MaxValue * sensitivity);
            slope[axis] = (a - previous[axis]) / 2;
            previous[axis] = a;
            sampled[axis] = a;
            // FASTSETTL_MODE_XL has the filter take the second sample after power-down as its state (table 71).
            lowPass[axis] = 1 == accelerometer.Samples && Set(Ctrl8Xl, 0x08) ? a : lowPass[axis] + share * (a - lowPass[axis]);
            if (referenceMode && !referenceTaken) reference[axis] = a;
            highPassed[axis] = 0 == filter ? slope[axis] : referenceMode ? a - reference[axis] : a - lowPass[axis];
            double output = highPassOut ? highPassed[axis] : LowPassPath(axis) - (Set(Ctrl7G, 0x02) ? Offset(axis) : 0);
            outputs[4 + axis] = Count(output / sensitivity);
        }
        referenceTaken = referenceMode;
    }

    double LowPassPath(int axis) => Set(Ctrl1Xl, 0x02) ? lowPass[axis] : sampled[axis];

    /// <summary>The user offset in g: 2^-10 g per LSB, or 2^-6 g with CTRL6_C's USR_OFF_W set.</summary>
    double Offset(int axis) => (sbyte)user[XOfsUsr + axis] / (Set(Ctrl6C, 0x08) ? 64.0 : 1024.0);

    static short Count(double value) => (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);

    // The samples to discard after a sensor is turned on (AN5272, tables 13, 18, and 19), which CTRL4_C's DRDY_MASK acts on.
    bool AccelerometerSettled => !Set(Ctrl4C, 0x08) || AccelerometerLowPower
        || accelerometer.Divisor switch { 1 => 32, 2 => 10, 4 => 4, _ => 1 } < accelerometer.Samples;
    bool GyroscopeSettled => !Set(Ctrl4C, 0x08)
        || (GyroscopeLowPower ? 1 : gyroscope.Divisor switch { 1 or 2 or 4 => 0, Slowest => 2, _ => 3 }) < gyroscope.Samples;

    // ----- The timestamp, 25 us a count, which runs while a sensor is on (AN5272, section 6.4) -----

    void RunTimestamp(bool run)
    {
        if (run != double.IsNaN(timestampSince)) return;
        double time = Time;
        if (!run) timestampSeconds += time - timestampSince;
        timestampSince = run ? time : double.NaN;
    }

    uint Timestamp(double time) =>
        (uint)(long)((timestampSeconds + (double.IsNaN(timestampSince) ? 0 : Math.Max(0, time - timestampSince))) * 40_000 + 1e-6);

    // ----- INT1 and INT2 -----

    bool DataReadyPulsed => Set(CounterBdr1, 0x80);

    bool DataReadySignal(bool ready, bool settled, double since) =>
        DataReadyPulsed ? Time < since + DataReadyPulseSeconds - Rounding : ready && settled;

    /// <summary>The signals INT1_CTRL or INT2_CTRL and MD1_CFG or MD2_CFG route to a pin.</summary>
    bool Routed(int control, int functions)
    {
        byte selected = user[control];
        bool first = Int1Ctrl == control;
        return (0 != (selected & 0x01) && DataReadySignal(accelerometerReady, AccelerometerSettled, accelerometerReadyAt))
            || (0 != (selected & 0x02) && DataReadySignal(gyroscopeReady, GyroscopeSettled, gyroscopeReadyAt))
            || (0 != (selected & 0x04) && (first ? Time < bootUntil - Rounding : DataReadySignal(temperatureReady, true, temperatureReadyAt)))
            || (0 != (selected & 0x08) && FifoAtWatermark)
            || (0 != (selected & 0x10) && fifoOverrun)
            || (0 != (selected & 0x20) && FifoNearlyFull)
            || (0 != (selected & 0x40) && batchCounterReached)
            || EventRouted(user[functions], first ? EmbFuncInt1 : EmbFuncInt2);
    }

    Lsm6dsoxPin Drive(bool active)
    {
        bool high = active != Set(Ctrl3C, 0x20);        // H_LACTIVE
        return !high ? Lsm6dsoxPin.Low : Set(Ctrl3C, 0x10) ? Lsm6dsoxPin.Open : Lsm6dsoxPin.High;     // PP_OD
    }

    bool BothOnInterrupt1 => Set(Ctrl4C, 0x20);

    /// <summary>INT1, which is an input until a program routes a signal to it.</summary>
    public Lsm6dsoxPin Interrupt1
    {
        get
        {
            bool second = BothOnInterrupt1 && 0 != (user[Int2Ctrl] | user[Md2Cfg]);
            if (0 == (user[Int1Ctrl] | user[Md1Cfg]) && !second) return Set(I3cBusAvb, 0x01) ? Lsm6dsoxPin.Open : Lsm6dsoxPin.PulledDown;
            return Drive(Routed(Int1Ctrl, Md1Cfg) || (second && Routed(Int2Ctrl, Md2Cfg)));
        }
    }

    /// <summary>INT2, an output that is low until a program routes a signal to it.</summary>
    public Lsm6dsoxPin Interrupt2 => 0 == (user[Int2Ctrl] | user[Md2Cfg])
        ? Lsm6dsoxPin.Low
        : Drive(!BothOnInterrupt1 && Routed(Int2Ctrl, Md2Cfg));

    // ----- Registers -----

    enum Bank { User, EmbeddedFunctions, SensorHub }

    /// <summary>The registers in reach: FUNC_CFG_ACCESS, itself always in reach, selects them.</summary>
    Bank BankOf(int register) => FuncCfgAccess == register ? Bank.User
        : Set(FuncCfgAccess, 0x80) ? Bank.EmbeddedFunctions
        : Set(FuncCfgAccess, 0x40) ? Bank.SensorHub
        : Bank.User;

    readonly byte[] sensorHub = new byte[128];

    public bool Connect(bool read)
    {
        if (Set(Ctrl4C, 0x04)) return false;        // I2C_disable
        if (read)
        {
            if (null == now) CountTime();
            Advance();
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
        Advance();
        switch (BankOf(pointer))
        {
            case Bank.User:
                WriteUser(pointer, value);
                break;
            case Bank.EmbeddedFunctions:
                WriteEmbedded(pointer, value);
                break;
            default:
                // SENSOR_HUB_1 to 18 and STATUS_MASTER are read only (data sheet, table 418).
                if (pointer is >= 0x14 and <= 0x21) sensorHub[pointer] = value;
                break;
        }
        pointer = Following(pointer);
        SetRates();
        Changed?.Invoke();
        return true;
    }

    void WriteUser(int register, byte value)
    {
        ulong configuration = Configuration;
        switch (register)
        {
            case Ctrl3C:
                user[Ctrl3C] = (byte)(value & 0x7E);
                if (0 != (value & 0x80)) bootUntil = Time + BootSeconds;
                if (0 != (value & 0x01)) ResetSoftware();
                break;
            case Timestamp2:
                if (0xAA == value)
                {
                    timestampSeconds = 0;
                    if (!double.IsNaN(timestampSince)) timestampSince = Time;
                }
                break;
            case FifoCtrl4:
                user[FifoCtrl4] = value;
                SetFifoMode();
                break;
            case CounterBdr1:
                user[CounterBdr1] = (byte)(value & 0xBF);
                if (0 != (value & 0x40)) batchCount = 0;        // RST_COUNTER_BDR
                break;
            case TapCfg2:
                user[TapCfg2] = value;
                if (0 == (value & 0x80)) ResetEvents();
                break;
            case >= UiIntOis and <= UiCtrl3Ois:
                if (Set(FuncCfgAccess, 0x01)) user[register] = value;       // OIS_CTRL_FROM_UI
                break;
            case FuncCfgAccess or PinCtrl or (>= 0x04 and <= Int2Ctrl) or (>= Ctrl1Xl and <= Ctrl10C)
                or (>= TapCfg0 and <= I3cBusAvb) or (>= XOfsUsr and <= ZOfsUsr):
                user[register] = value;
                break;
        }
        if (Configuration != configuration) configurationChanged = true;
    }

    void ResetSoftware()
    {
        foreach (var (first, last) in SoftwareResetRegisters) Array.Clear(user, first, last - first + 1);
        SetResetValues();
        resetUntil = Time + SoftwareResetSeconds;
        SetFifoMode();
        ResetEvents();
    }

    /// <summary>The supply came on: every register starts at its reset value, and the chip boots.</summary>
    public void PowerOn()
    {
        Array.Clear(user);
        Array.Clear(embedded);
        Array.Clear(pages);
        Array.Clear(sensorHub);
        Array.Clear(outputs);
        Array.Clear(held);
        ResetSoftware();
        ResetEmbeddedFunctions();
        SetRates();
        resetUntil = double.NegativeInfinity;
        bootUntil = Time + BootSeconds;
        accelerometerReady = gyroscopeReady = temperatureReady = false;
        accelerometerReadyAt = gyroscopeReadyAt = temperatureReadyAt = double.NegativeInfinity;
        timestampSeconds = 0;
        steps = 0;
        Changed?.Invoke();
    }

    public byte Read(bool ack)
    {
        Advance();
        byte value = BankOf(pointer) switch
        {
            Bank.User => ReadUser(pointer),
            Bank.EmbeddedFunctions => ReadEmbedded(pointer),
            _ => sensorHub[pointer],
        };
        pointer = Following(pointer);
        Changed?.Invoke();
        return value;
    }

    public void Stop()
    {
    }

    /// <summary>The next register of a multi-byte access: the next address (IF_INC), but from the FIFO's last data register its
    /// first, and round the outputs or the source registers as CTRL5_C selects (AN5272, section 4.7).</summary>
    int Following(int register)
    {
        if (!Set(Ctrl3C, 0x04)) return register;
        if (Bank.User == BankOf(register))
        {
            int rounding = user[Ctrl5C] >> 5 & 3;
            if (FifoDataOutZH == register) return FifoDataOutTag;
            if (OutzHA == register && 1 == rounding) return OutxLA;
            if (OutzHA == register && 3 == rounding) return OutxLG;
            if (OutxLA - 1 == register && 2 == rounding) return OutxLG;
            if (Set(Ctrl5C, 0x10))
            {
                if (StatusReg == register) return EmbFuncStatusMainPage;
                if (FifoStatus2 == register) return AllIntSrc;
            }
        }
        return register + 1 & 0x7F;
    }

    byte ReadUser(int register)
    {
        switch (register)
        {
            case Ctrl3C:
                return (byte)(user[Ctrl3C] | (Time < bootUntil ? 0x80 : 0) | (Time < resetUntil ? 0x01 : 0));
            case StatusReg:
                return (byte)((accelerometerReady ? 1 : 0) | (gyroscopeReady ? 2 : 0) | (temperatureReady ? 4 : 0));
            case >= OutTempL and <= OutzHA:
                return ReadOutput(register);
            case AllIntSrc or WakeUpSrc or TapSrc or D6dSrc:
                return ReadSource(register);
            case EmbFuncStatusMainPage:
                return ReadEmbedded(EmbFuncStatus);
            case FifoStatus1 or FifoStatus2:
                return ReadFifoStatus(register);
            case >= Timestamp0 and < Timestamp0 + 4:
                return (byte)(Timestamp(Time) >> 8 * (register - Timestamp0));
            case >= FifoDataOutTag and <= FifoDataOutZH:
                return ReadFifo(register);
            default:
                return user[register];
        }
    }

    /// <summary>An output register. With BDU set, the word is held from the first read of either byte until both are read. Reading the
    /// high byte of any axis clears its sensor's data ready (AN5272, sections 4.3 and 4.4).</summary>
    byte ReadOutput(int register)
    {
        int word = (register - OutTempL) / 2;
        bool high = 0 != (register & 1);
        short value = outputs[word];
        if (Set(Ctrl3C, 0x40))
        {
            var (first, lowRead, highRead) = held[word] ?? (value, false, false);
            value = first;
            (lowRead, highRead) = (lowRead || !high, highRead || high);
            held[word] = lowRead && highRead ? null : (first, lowRead, highRead);
        }
        else
        {
            held[word] = null;
        }
        if (high)
        {
            if (0 == word) temperatureReady = false;
            else if (4 > word) gyroscopeReady = false;
            else accelerometerReady = false;
        }
        return (byte)(high ? value >> 8 : value);
    }
}
