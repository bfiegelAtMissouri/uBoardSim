// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: LSM6DSOX data sheet, DS12814 revision 4, and application note AN5272 revision 5, sections 5 and 6 (STMicroelectronics).

namespace UBoardSim.Components;

/// <summary>The LSM6DSOX's event functions, which look at each acceleration sample, and its embedded functions, which run at
/// 26 Hz. Points ST leaves open: a duration of N samples is N periods from the first sample over (or, for free fall,
/// under) the threshold; the 6D thresholds are the cosines of their angles, in g; a latched event that still holds after its source
/// register is read is latched again at the next sample; and the steps that end the pedometer's debouncing are all counted.
/// <para>The pedometer's algorithm is not published, so steps are not found in the acceleration: <see cref="StepsPerMinute"/>
/// gives them.</para></summary>
public sealed partial class Lsm6dsox
{
    /// <summary>An event's flag: true while the event lasts or, latched, until its source register is read.</summary>
    sealed class EventFlag
    {
        bool active, latched, readBack;

        public bool On => active || latched;

        /// <summary>What the source register tells of the event: the axes, and the sign.</summary>
        public int Detail { get; private set; }

        /// <summary>At each sample: whether the event is there, and whether it is latched.</summary>
        public void Sample(bool isActive, int detail, bool latches)
        {
            if (readBack || !latches) latched = false;
            readBack = false;
            active = isActive;
            if (!latched) Detail = isActive ? detail : 0;
            latched |= isActive && latches;
        }

        /// <summary>Reading the source register ends a latched event at the next sample, or now (INT_CLR_ON_READ).</summary>
        public void Read(bool now)
        {
            if (!latched) return;
            readBack = true;
            if (now) Clear();
        }

        public void Clear()
        {
            active = latched = false;
            Detail = 0;
        }
    }

    readonly EventFlag freeFall = new(), wakeUp = new(), singleTap = new(), doubleTap = new(), orientation = new(), sleepChange = new();

    /// <summary>The samples in a row under free fall's threshold, over wake-up's, and at rest.</summary>
    int falling, waking, resting;

    /// <summary>Inactivity: the acceleration has not changed for SLEEP_DUR.</summary>
    bool asleep;

    /// <summary>D6D_SRC's bits of the position found last and of the sample before, and those of the present sample.</summary>
    int position, positionBefore, overThreshold;

    /// <summary>TAP_CFG2's INACT_EN: whether inactivity slows the accelerometer (1 to 3), and puts the gyroscope to sleep (2) or turns it
    /// off (3).</summary>
    int InactivityMode => user[TapCfg2] >> 5 & 3;

    void ResetEvents()
    {
        foreach (var flag in new[] { freeFall, wakeUp, singleTap, doubleTap, orientation, sleepChange }) flag.Clear();
        falling = waking = resting = 0;
        asleep = false;
        position = positionBefore = overThreshold = 0;
        tapState = TapState.Waiting;
        secondTapUntil = quietUntil = 0;
        singleTapSamples = doubleTapSamples = 0;
    }

    // MD1_CFG's and MD2_CFG's bits.
    const int RouteSleepChange = 0x80, RouteSingleTap = 0x40, RouteWakeUp = 0x20, RouteFreeFall = 0x10, RouteDoubleTap = 0x08,
        RouteOrientation = 0x04, RouteEmbedded = 0x02;

    /// <summary>LIR latches an event only while it is routed to a pin.</summary>
    bool Latches(int route) => Set(TapCfg0, 0x01) && 0 != ((user[Md1Cfg] | user[Md2Cfg]) & route);

    void DetectEvents()
    {
        if (!Set(TapCfg2, 0x80)) return;        // INTERRUPTS_ENABLE
        int before = FifoTriggers;
        bool slept = asleep;

        double fallThreshold = new[] { 0.156, 0.219, 0.250, 0.312, 0.344, 0.406, 0.469, 0.500 }[user[FreeFall] & 7];
        falling = sampled.All(a => fallThreshold > Math.Abs(a)) ? falling + 1 : 0;
        int fallDuration = user[FreeFall] >> 3 | user[WakeUpDur] >> 7 << 5;
        freeFall.Sample(fallDuration < falling, 0, Latches(RouteFreeFall));

        DetectMotion();
        DetectOrientation();
        DetectTap();

        if (slept != asleep) SetRates();
        if (0 != (FifoTriggers & ~before) && FifoMode is 3 or 4 or 7) fifoTriggered = true;
    }

    /// <summary>The events routed to INT2 that switch the FIFO's mode (AN5272, sections 9.7.4 to 9.7.6).</summary>
    int FifoTriggers => user[Md2Cfg] & ((singleTap.On ? RouteSingleTap : 0) | (wakeUp.On ? RouteWakeUp : 0)
        | (freeFall.On ? RouteFreeFall : 0) | (doubleTap.On ? RouteDoubleTap : 0) | (orientation.On ? RouteOrientation : 0));

    /// <summary>Wake-up and inactivity, from the slope filter's output, or the high-pass filter's with SLOPE_FDS set, or the distance from
    /// the user offsets with USR_OFF_ON_WU set too.</summary>
    void DetectMotion()
    {
        double threshold = (user[WakeUpThs] & 0x3F) * AccelerometerFullScale / (Set(WakeUpDur, 0x10) ? 256.0 : 64.0);
        int axes = 0;
        for (int axis = 0; 3 > axis; ++axis)
        {
            double value = !Set(TapCfg0, 0x10) ? slope[axis]
                : Set(WakeUpThs, 0x40) ? LowPassPath(axis) - Offset(axis)
                : highPassed[axis];
            if (threshold < Math.Abs(value)) axes |= 4 >> axis;     // X_WU, Y_WU, Z_WU
        }
        waking = 0 != axes ? waking + 1 : 0;
        bool moved = (user[WakeUpDur] >> 5 & 3) < waking;
        wakeUp.Sample(moved, axes, Latches(RouteWakeUp));

        // Exactly at rest, as no real part is, counts as under any threshold but 0.
        resting = 0 == axes && 0 < threshold ? resting + 1 : 0;
        int duration = user[WakeUpDur] & 0x0F;
        bool sleeps = asleep ? !moved : (0 == duration ? 16 : 512 * duration) <= resting;
        sleepChange.Sample(sleeps != asleep, 0, Latches(RouteSleepChange));
        asleep = sleeps;
    }

    /// <summary>6D and 4D orientation: for two samples in a row, one axis alone is over the threshold.</summary>
    void DetectOrientation()
    {
        double threshold = Math.Cos((80 - 10 * (user[TapThs6d] >> 5 & 3)) * Math.PI / 180);
        bool fourPositions = Set(TapThs6d, 0x80);
        overThreshold = 0;
        for (int axis = 0; (fourPositions ? 2 : 3) > axis; ++axis)
        {
            double a = Set(Ctrl8Xl, 0x01) ? lowPass[axis] : sampled[axis];      // LOW_PASS_ON_6D
            if (threshold < Math.Abs(a)) overThreshold |= (0 < a ? 2 : 1) << 2 * axis;
        }
        bool one = 0 != overThreshold && 0 == (overThreshold & overThreshold - 1);
        bool turned = one && overThreshold == positionBefore && overThreshold != position;
        if (turned) position = overThreshold;
        positionBefore = overThreshold;
        orientation.Sample(turned, 0, Latches(RouteOrientation));
    }

    // ----- Taps (AN5272, section 5.5) -----

    enum TapState
    {
        /// <summary>For the slope to go over the threshold.</summary>
        Waiting,

        /// <summary>Over the threshold, within the shock window.</summary>
        Shock,

        /// <summary>Over the threshold for longer than the shock window: no tap.</summary>
        TooLong,
    }

    TapState tapState;
    int tapAxis, tapDetail, shockSamples;

    /// <summary>How many samples each tap flag stays on: the quiet window.</summary>
    int singleTapSamples, doubleTapSamples;

    /// <summary>The samples left of the first tap's quiet window, and of the time in which a second may begin.</summary>
    int quietUntil, secondTapUntil;
    bool isSecondTap;

    void DetectTap()
    {
        int shock = user[IntDur2] & 3, quiet = user[IntDur2] >> 2 & 3, duration = user[IntDur2] >> 4;
        int shockWindow = 0 == shock ? 4 : 8 * shock, quietWindow = 0 == quiet ? 2 : 4 * quiet;
        int secondWindow = 0 == duration ? 16 : 32 * duration;
        singleTapSamples = Math.Max(0, singleTapSamples - 1);
        doubleTapSamples = Math.Max(0, doubleTapSamples - 1);

        // A second tap must begin after the quiet window, in which nothing may go over the threshold.
        bool isQuiet = 0 < quietUntil;
        if (isQuiet) --quietUntil;
        else if (0 < secondTapUntil) --secondTapUntil;

        if (TapState.Waiting == tapState)
        {
            // While the accelerometer is inactive there are no taps.
            int? axis = asleep ? null : AxisOfTap();
            if (axis is { } over)
            {
                tapState = TapState.Shock;
                tapAxis = over;
                tapDetail = 4 >> over | (0 > slope[over] ? 8 : 0);
                shockSamples = 0;
                isSecondTap = !isQuiet && 0 < secondTapUntil;
                quietUntil = secondTapUntil = 0;
            }
        }
        else if (TapThreshold(tapAxis) < Math.Abs(slope[tapAxis]))
        {
            if (shockWindow <= ++shockSamples) tapState = TapState.TooLong;
        }
        else
        {
            if (TapState.Shock == tapState)
            {
                bool detectsDouble = Set(WakeUpThs, 0x80);      // SINGLE_DOUBLE_TAP
                singleTapSamples = quietWindow;
                if (detectsDouble && isSecondTap)
                {
                    doubleTapSamples = quietWindow;
                }
                else if (detectsDouble)
                {
                    quietUntil = quietWindow;
                    secondTapUntil = secondWindow;
                }
            }
            tapState = TapState.Waiting;
        }
        singleTap.Sample(0 < singleTapSamples, tapDetail, Latches(RouteSingleTap) && !Set(WakeUpThs, 0x80));
        doubleTap.Sample(0 < doubleTapSamples, tapDetail, Latches(RouteDoubleTap));
    }

    /// <summary>A tap threshold in g: 1/32 of the full scale per LSB, from TAP_CFG1 (X), TAP_CFG2 (Y), or TAP_THS_6D (Z).</summary>
    double TapThreshold(int axis) => (user[TapCfg1 + axis] & 0x1F) * AccelerometerFullScale / 32.0;

    /// <summary>The axis over its threshold that TAP_PRIORITY puts first (data sheet, table 148), or null.</summary>
    int? AxisOfTap()
    {
        const int X = 0, Y = 1, Z = 2;
        int[] order = (user[TapCfg1] >> 5) switch
        {
            1 => [Y, X, Z], 2 => [X, Z, Y], 3 or 7 => [Z, Y, X], 5 => [Y, Z, X], 6 => [Z, X, Y], _ => [X, Y, Z],
        };
        foreach (int axis in order)
        {
            // TAP_X_EN, TAP_Y_EN, and TAP_Z_EN are TAP_CFG0's bits 3 to 1.
            if (Set(TapCfg0, 8 >> axis) && TapThreshold(axis) < Math.Abs(slope[axis])) return axis;
        }
        return null;
    }

    double tappedAt = double.NegativeInfinity;

    /// <summary>A knock on the top of the board: -3 g along Z that dies away with a time constant of 8 ms, which goes over the thresholds of
    /// ST's examples once. A real knock's shape depends on the board and on what holds it.</summary>
    public void Tap()
    {
        Advance();
        tappedAt = Time;
    }

    double TapAcceleration(double time)
    {
        const double PeakG = 3, DecaySeconds = 0.008;
        double since = time - tappedAt;
        return 0 > since || 0.2 < since ? 0 : -PeakG * Math.Exp(-since / DecaySeconds);
    }

    // ----- Source registers -----

    byte ReadSource(int register)
    {
        bool now = Set(TapCfg0, 0x40);      // INT_CLR_ON_READ
        int value;
        switch (register)
        {
            case AllIntSrc:
                value = (sleepChange.On ? 0x20 : 0) | (orientation.On ? 0x10 : 0) | (doubleTap.On ? 0x08 : 0) | (singleTap.On ? 0x04 : 0)
                    | (wakeUp.On ? 0x02 : 0) | (freeFall.On ? 0x01 : 0);
                foreach (var flag in new[] { sleepChange, orientation, doubleTap, singleTap, wakeUp, freeFall }) flag.Read(now);
                break;
            case WakeUpSrc:
                value = (sleepChange.On ? 0x40 : 0) | (freeFall.On ? 0x20 : 0) | (asleep ? 0x10 : 0) | (wakeUp.On ? 0x08 : 0) | wakeUp.Detail;
                foreach (var flag in new[] { sleepChange, freeFall, wakeUp }) flag.Read(now);
                break;
            case TapSrc:
                value = (singleTap.On || doubleTap.On ? 0x40 : 0) | (singleTap.On ? 0x20 : 0) | (doubleTap.On ? 0x10 : 0)
                    | (doubleTap.On ? doubleTap.Detail : singleTap.Detail);
                singleTap.Read(now);
                doubleTap.Read(now);
                break;
            default:
                value = (orientation.On ? 0x40 : 0) | overThreshold;
                orientation.Read(now);
                break;
        }
        return (byte)value;
    }

    /// <summary>Whether an event routed by MD1_CFG or MD2_CFG is on, and among the embedded functions one that EMB_FUNC_INT1 or
    /// EMB_FUNC_INT2 selects.</summary>
    bool EventRouted(byte routes, int embeddedRoutes) =>
        (0 != (routes & RouteSleepChange) && (Set(TapCfg0, 0x20) ? asleep : sleepChange.On))
        || (0 != (routes & RouteSingleTap) && singleTap.On)
        || (0 != (routes & RouteWakeUp) && wakeUp.On)
        || (0 != (routes & RouteFreeFall) && freeFall.On)
        || (0 != (routes & RouteDoubleTap) && doubleTap.On)
        || (0 != (routes & RouteOrientation) && orientation.On)
        || (0 != (routes & RouteEmbedded) && 0 != (embedded[embeddedRoutes] & EmbeddedStatus));

    // ----- Embedded functions, at 26 Hz (AN5272, sections 6.1 to 6.3) -----

    const byte PageSel = 0x02, EmbFuncEnA = 0x04, EmbFuncEnB = 0x05, PageAddress = 0x08, PageValue = 0x09, EmbFuncInt1 = 0x0A, EmbFuncInt2 = 0x0E,
        EmbFuncStatus = 0x12, FsmStatusA = 0x13, MlcStatus = 0x15, PageRw = 0x17, EmbFuncFifoCfg = 0x44, FsmOuts1 = 0x4C, FsmOuts16 = 0x5B,
        StepCounterL = 0x62, StepCounterH = 0x63, EmbFuncSrc = 0x64, EmbFuncInitA = 0x66, EmbFuncInitB = 0x67, Mlc0Src = 0x70, Mlc7Src = 0x77;

    /// <summary>The advanced features' registers, on page 1 (data sheet, table 351).</summary>
    const int PedometerCommand = 0x183, PedometerDebounce = 0x184, PedometerDeltaL = 0x1D0, PedometerDeltaH = 0x1D1;

    // EMB_FUNC_EN_A's, EMB_FUNC_INT1's, EMB_FUNC_STATUS's, and EMB_FUNC_INIT_A's bits.
    const int SignificantMotion = 0x20, Tilt = 0x10, Step = 0x08;

    const int EmbeddedFunctionsDivisor = 256;       // 26 Hz
    const double EmbeddedFunctionsSeconds = EmbeddedFunctionsDivisor / BaseRate;

    readonly byte[] embedded = new byte[128];

    /// <summary>The advanced features' pages of 256 registers.</summary>
    readonly byte[] pages = new byte[16 * 256];

    readonly EventFlag stepDetected = new(), significantMotion = new(), tilted = new();
    ushort steps;
    bool stepCounted, stepsOverflowed, stepsInPeriod;
    int stepsInRow, stepsSinceMotion, sinceTiltStart;
    double sinceStep, stepShare, sinceStepPeriod;
    bool stepInPeriodSoFar;
    readonly double[] tiltStart = new double[3];

    /// <summary>The steps a minute that the sensor's wearer takes; 0 standing. Only the embedded functions see them: the acceleration
    /// stays as set.</summary>
    public double StepsPerMinute { get; set; }

    void ResetEmbeddedFunctions()
    {
        // Data sheet, table 239.
        embedded[PageSel] = 0x01;
        embedded[0x5F] = 0x4B;      // EMB_FUNC_ODR_CFG_B
        embedded[0x60] = 0x15;      // EMB_FUNC_ODR_CFG_C
        // Data sheet, tables 350 and 351: the magnetometer's sensitivity, matrix, and axes, and the pedometer's debounce.
        foreach (var (register, value) in new (int, byte)[]
            {
                (0x0BA, 0x24), (0x0BB, 0x16), (0x0C7, 0x3C), (0x0CD, 0x3C), (0x0D1, 0x3C), (0x0D4, 0x05), (0x0D5, 0x02),
                (PedometerDebounce, 0x0A), (0x1E9, 0x3C),
            })
            pages[register] = value;
    }

    bool EmbeddedEnabled(int function) => 0 != (embedded[EmbFuncEnA] & function);

    int EmbeddedStatus => (stepDetected.On ? Step : 0) | (tilted.On ? Tilt : 0) | (significantMotion.On ? SignificantMotion : 0);

    void RunEmbeddedFunctions()
    {
        bool latches = 0 != (embedded[PageRw] & 0x80);       // EMB_FUNC_LIR
        stepCounted = stepsOverflowed = false;
        sinceStep += EmbeddedFunctionsSeconds;
        int counted = 0;
        // Significant motion runs the step counter too.
        if (EmbeddedEnabled(Step | SignificantMotion))
        {
            stepShare += StepsPerMinute / 60 * EmbeddedFunctionsSeconds;
            if (1 <= stepShare)
            {
                --stepShare;
                counted = TakeStep();
            }
        }
        if (0 < counted)
        {
            stepsOverflowed = ushort.MaxValue < steps + counted;
            steps += (ushort)counted;
            stepCounted = stepInPeriodSoFar = true;
            // Table 87: the step counter, and the timestamp.
            if (0 != (embedded[EmbFuncFifoCfg] & 0x40) && FifoCollects)
                Store(TagStepCounter, steps | (ulong)Timestamp(TimeOf(tick)) << 16);
        }

        // PEDO_SC_DELTAT, 6.4 ms a count, asks for one interrupt a period in which there were steps.
        double period = 6.4e-3 * (pages[PedometerDeltaL] | pages[PedometerDeltaH] << 8);
        stepsInPeriod = false;
        sinceStepPeriod += EmbeddedFunctionsSeconds;
        if (0 == period || !Set(Ctrl10C, 0x20))
        {
            sinceStepPeriod = 0;
        }
        else if (period <= sinceStepPeriod)
        {
            sinceStepPeriod -= period;
            stepsInPeriod = stepInPeriodSoFar;
            stepInPeriodSoFar = false;
        }
        bool isStep = 0 != (pages[PedometerCommand] & 0x08) ? stepsOverflowed : 0 == period ? stepCounted : stepsInPeriod;      // table 37
        stepDetected.Sample(isStep && EmbeddedEnabled(Step), 0, latches);

        stepsSinceMotion += counted;
        bool moved = EmbeddedEnabled(SignificantMotion) && 10 < stepsSinceMotion;
        if (moved) stepsSinceMotion = 0;
        significantMotion.Sample(moved, 0, latches);

        tilted.Sample(EmbeddedEnabled(Tilt) && HasTilted(), 0, latches);
    }

    /// <summary>A step: how many the counter goes up by. The first PEDO_DEB_STEPS_CONF steps in a row only end the debouncing, which 1.2 s
    /// without a step starts again.</summary>
    int TakeStep()
    {
        stepsInRow = 1.2 < sinceStep ? 1 : stepsInRow + 1;
        sinceStep = 0;
        int debounce = Math.Max(1, (int)pages[PedometerDebounce]);
        return debounce > stepsInRow ? 0 : debounce == stepsInRow ? debounce : 1;
    }

    /// <summary>The acceleration has turned by more than 35 degrees from where it was when tilt detection started, 2 s or more
    /// ago, or from the last tilt.</summary>
    bool HasTilted()
    {
        if (0 == sinceTiltStart++) sampled.CopyTo(tiltStart, 0);
        double lengths = Math.Sqrt(sampled.Sum(a => a * a) * tiltStart.Sum(a => a * a));
        if (0 == lengths || 2 > sinceTiltStart * EmbeddedFunctionsSeconds) return false;
        double cosine = sampled.Zip(tiltStart, (a, b) => a * b).Sum() / lengths;
        if (Math.Cos(35 * Math.PI / 180) <= cosine) return false;
        sampled.CopyTo(tiltStart, 0);
        return true;
    }

    void WriteEmbedded(int register, byte value)
    {
        switch (register)
        {
            case EmbFuncEnA:
                if (0 != (value & ~embedded[EmbFuncEnA] & Tilt)) sinceTiltStart = 0;
                if (0 != (value & ~embedded[EmbFuncEnA] & SignificantMotion)) stepsSinceMotion = 0;
                embedded[EmbFuncEnA] = value;
                break;
            case EmbFuncInitA:
                if (0 != (value & Tilt)) sinceTiltStart = 0;
                if (0 != (value & SignificantMotion)) stepsSinceMotion = 0;
                if (0 != (value & Step)) stepsInRow = 0;
                break;
            case EmbFuncInitB:
                if (0 == (value & 0x08)) break;     // FIFO_COMPR_INIT
                accelerometerCompressor.Restart();
                gyroscopeCompressor.Restart();
                break;
            case EmbFuncSrc:
                if (0 != (value & 0x80)) steps = 0;     // PEDO_RST_STEP
                break;
            case PageValue:
                // PAGE_WRITE; the address goes on to the next register (data sheet, section 14).
                if (0 != (embedded[PageRw] & 0x40)) pages[NextPageRegister()] = value;
                break;
            case (>= EmbFuncStatus and <= MlcStatus) or (>= FsmOuts1 and <= FsmOuts16) or StepCounterL or StepCounterH
                or (>= Mlc0Src and <= Mlc7Src):
                break;
            default:
                embedded[register] = value;
                break;
        }
    }

    int NextPageRegister() => embedded[PageSel] >> 4 << 8 | embedded[PageAddress]++;

    byte ReadEmbedded(int register)
    {
        switch (register)
        {
            case EmbFuncStatus:
            {
                byte status = (byte)EmbeddedStatus;
                stepDetected.Read(true);
                tilted.Read(true);
                significantMotion.Read(true);
                return status;
            }
            case StepCounterL:
                return (byte)steps;
            case StepCounterH:
                return (byte)(steps >> 8);
            case EmbFuncSrc:
            {
                bool periodic = 0 != (pages[PedometerDeltaL] | pages[PedometerDeltaH]);
                return (byte)((stepCounted ? 0x20 : 0) | (stepsInPeriod ? 0x10 : 0) | (stepsOverflowed ? 0x08 : 0)
                    | (stepCounted && !periodic ? 0x04 : 0));
            }
            case PageValue:
                return 0 != (embedded[PageRw] & 0x20) ? pages[NextPageRegister()] : (byte)0;     // PAGE_READ
            default:
                return embedded[register];
        }
    }
}
