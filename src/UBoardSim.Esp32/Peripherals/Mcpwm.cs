// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A motor control PWM unit: three timers, three operators with two comparators and two generators each, and three
/// capture channels. Timers count the PWM clock (PLL_F160M over CLK_CFG's prescaler, over the timer's prescaler) up,
/// down, or up and down, raising their TEZ, TEP, and stop interrupts and the operators' TEA and TEB interrupts, and the
/// generators' levels follow (Mcpwm.Lines.cs). The periods, comparators, actions, continuous forces, and dead times have
/// shadow registers that load as their update methods say. A generator's PWM is also worked out from its actions on one
/// timer period (see <see cref="Output"/>). Capture channels latch the capture timer (the 80 MHz APB clock) on the edges
/// of their input signals. Mcpwm.Faults.cs has the carrier and the fault handler.
/// </summary>
public sealed partial class Mcpwm : EspDevice
{
    const uint ClkCfg = 0x00, TimerBase = 0x04, TimerStride = 0x10, OperatorTimerSel = 0x38;
    const uint OperatorBase = 0x3C, OperatorStride = 0x38;
    // Within an operator: GENn_TSTMP_A and _B, GENn_FORCE, GENn_A and GENn_B.
    const uint CompareA = 0x04, CompareB = 0x08, Force = 0x10, GeneratorA = 0x14;
    const uint CapTimerCfg = 0xE8, CapChannelCfg = 0xF0, CapChannel = 0xFC, CapStatus = 0x108;
    const uint IntEna = 0x110, IntRaw = 0x114, IntSt = 0x118, IntClr = 0x11C, Version = 0x124, VersionOnC6 = 0x12C;

    const double ApbHz = 80_000_000;

    /// <summary>The clock that CLK_CFG divides: PLL_F160M, or on the ESP32-C6 what the PCR gives.</summary>
    public Func<double> SourceHz { get; init; } = () => 160_000_000;

    /// <summary>GPIO matrix output signal of operator 0's generator A (ESP-IDF soc/gpio_sig_map.h: PWMn_OUT0A_IDX);
    /// the six generators follow in order 0A, 0B, 1A, 1B, 2A, 2B.</summary>
    public readonly uint OutputSignal0;

    /// <summary>GPIO matrix input signal of capture channel 0 (PWMn_CAP0_IN_IDX); channels 1 and 2 follow.</summary>
    public readonly int CaptureSignal0;

    sealed class Timer
    {
        public bool Running;
        /// <summary>Stop at the next zero (TEZ) or period (TEP) event, or not at all.</summary>
        public bool? StopAtPeriod;
        /// <summary>A position in the counting cycle, in timer ticks, and when the count came to it, in APB ticks.</summary>
        public ulong Position;
        public double At;
        /// <summary>The period's active register.</summary>
        public uint Period = 0xFF;
        /// <summary>What happens at which positions, or null to work it out again.</summary>
        public Step[]? Steps;
    }

    readonly Timer[] timers = [new(), new(), new()];
    readonly RegRam registers = new();
    uint interruptRaw, interruptEnable;
    ulong captureTime;
    double captureOwed;
    readonly int[] captureEdges = new int[3];

    readonly uint version, versionOffset = Version;

    public Mcpwm(int unit)
        : this(0 == unit ? 160u : 166u, 0 == unit ? 166 : 175, 0 == unit ? 160 : 169, 0x0150_9110) { }

    Mcpwm(uint outputSignal0, int captureSignal0, int syncSignal0, uint version)
    {
        (OutputSignal0, CaptureSignal0, SyncSignal0, this.version) = (outputSignal0, captureSignal0, syncSignal0, version);
        ModuleReset();
    }

    /// <summary>The classic ESP32's unit: the same registers but for the version (ESP-IDF soc/esp32/register/soc/mcpwm_reg.h),
    /// and that chip's signals in the GPIO matrix.</summary>
    public static Mcpwm ForEsp32(int unit) =>
        new(0 == unit ? 32u : 108u, 0 == unit ? 109 : 112, 0 == unit ? 31 : 103, 34_632_240);

    /// <summary>The ESP32-C6's unit: the same registers but for the version, below which it has the event task matrix's EVT_EN and TASK_EN,
    /// and that chip's signals.</summary>
    public Mcpwm(uint outputSignal0, int captureSignal0, int syncSignal0) : this(outputSignal0, captureSignal0, syncSignal0, 0x0220_1240) =>
        versionOffset = VersionOnC6;

    /// <summary>SYSTEM_PWMn_RST: the registers' reset values, with those that are not 0 (soc/mcpwm_reg.h), and every timer
    /// stopped.</summary>
    protected override void Clear()
    {
        for (uint offset = 0; VersionOnC6 >= offset; offset += 4) registers.Set(offset, 0);
        for (int t = 0; 3 > t; ++t) timers[t] = new Timer();
        interruptRaw = interruptEnable = 0;
        foreach (uint[] active in new[] { activeCompare, activeActions, continuousForce, activeRising, activeFalling }) Array.Clear(active);
        Array.Clear(generators);
        ClearFaults();
        registers.Set(UpdateConfig, 0x55);
        for (uint t = 0; 3 > t; ++t) registers.Set(TimerBase + t * TimerStride, 0xFF00);
        for (uint op = 0; 3 > op; ++op)
        {
            registers.Set(OperatorBase + op * OperatorStride + Force, 0x20);
            registers.Set(OperatorBase + op * OperatorStride + DeadTime, BypassA | BypassB);
        }
        for (int op = 0; 3 > op; ++op) Shape(op, now);
    }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    uint TimerConfig0(int t) => registers.Read(TimerBase + (uint)t * TimerStride);

    uint TimerConfig1(int t) => registers.Read(TimerBase + (uint)t * TimerStride + 4);

    /// <summary>Timer ticks a second: the 160 MHz source over (CLK_CFG PRESCALE + 1) over (TIMERn PRESCALE + 1).
    /// </summary>
    public double TimerHz(int t) =>
        SourceHz() / ((registers.Read(ClkCfg) & 0xFF) + 1) / ((TimerConfig0(t) & 0xFF) + 1);

    /// <summary>The active register of TIMERn_PERIOD (bits 8 to 23 of CFG0).</summary>
    uint Period(int t) => timers[t].Period;

    /// <summary>TIMERn_MOD (bits 3 and 4 of CFG1): 0 frozen, 1 up, 2 down, 3 up and down.</summary>
    int Mode(int t) => (int)((TimerConfig1(t) >> 3) & 3);

    /// <summary>Timer ticks in one counting cycle: period + 1 counting one way, twice the period counting both.</summary>
    ulong CycleLength(int t) => 3 == Mode(t) ? Math.Max(2ul * Period(t), 1) : Period(t) + 1ul;

    /// <summary>The counter value and whether it counts down, at a position in the cycle.</summary>
    (uint Value, bool Down) CounterAt(int t, ulong position)
    {
        uint period = Period(t);
        return Mode(t) switch
        {
            2 => (period - (uint)position, true),
            3 => position < period ? ((uint)position, false) : ((uint)(2 * period - position), true),
            _ => ((uint)position, false),
        };
    }

    /// <summary>Positions in the cycle where the counter reaches <paramref name="value"/> (with the direction).
    /// </summary>
    IEnumerable<(ulong Position, bool Down)> PositionsOf(int t, uint value)
    {
        uint period = Period(t);
        if (value > period) yield break;
        switch (Mode(t))
        {
            case 2: yield return (period - value, true); break;
            case 3:
                if (period != value) yield return (value, false);
                if (0 != value) yield return (2ul * period - value, true);
                if (period == value) yield return (value, false);
                break;
            default: yield return (value, false); break;
        }
    }

    public override uint Read(uint offset)
    {
        DetectFaults(now);
        if (TimerBase + 0x0C <= offset && TimerBase + 3 * TimerStride > offset && 0x0C == (offset - TimerBase) % TimerStride)
        {
            // TIMERn_STATUS: VALUE (bits 0 to 15) and DIRECTION (bit 16, 1 counting down).
            int t = (int)((offset - TimerBase) / TimerStride);
            var (value, down) = CounterAt(t, PositionNow(t));
            return value | (down ? 1u << 16 : 0);
        }
        return offset switch
        {
            IntRaw => interruptRaw,
            IntSt => interruptRaw & interruptEnable,
            IntEna => interruptEnable,
            FaultDetect => registers.Read(offset) & 0x3F | FaultEvents,
            >= OperatorBase and < OperatorBase + 3 * OperatorStride when FaultStatus == (offset - OperatorBase) % OperatorStride =>
                FaultStatusOf((int)((offset - OperatorBase) / OperatorStride)),
            _ when versionOffset == offset => version,
            >= OperatorBase and < OperatorBase + 3 * OperatorStride when 0 == (offset - OperatorBase) % OperatorStride =>
                registers.Read(offset) | ShadowsFull((int)((offset - OperatorBase) / OperatorStride)),
            _ => registers.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case IntEna: interruptEnable = value & 0x3FFF_FFFF; break;
            case IntClr: interruptRaw &= ~value; break;
            case >= CapChannelCfg and < CapChannel:
            {
                // CAPn_SW (bit 12) captures at once.
                registers.Write(offset, value & ~(1u << 12));
                if (0 != (value & (1u << 12))) Capture((int)((offset - CapChannelCfg) / 4), false);
                break;
            }
            case < CapTimerCfg or UpdateConfig: Configure(offset, value); break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    /// <summary>TIMERn_START (bits 0 to 2 of CFG1): 0 stop at the next TEZ, 1 stop at the next TEP, 2 run, 3 run and
    /// stop at the next TEZ, 4 run and stop at the next TEP.</summary>
    void StartCommand(int t, uint start)
    {
        var timer = timers[t];
        if (!timer.Running) timer.At = now;
        switch (start)
        {
            case 0: timer.StopAtPeriod = false; break;
            case 1: timer.StopAtPeriod = true; break;
            case 2:
                timer.Running = true;
                timer.StopAtPeriod = null;
                break;
            case 3:
                timer.Running = true;
                timer.StopAtPeriod = false;
                break;
            case 4:
                timer.Running = true;
                timer.StopAtPeriod = true;
                break;
        }
    }

    public override void Tick(ulong ticks)
    {
        MoveLines(ticks);
        DetectFaults(now);
        if (0 != (registers.Read(CapTimerCfg) & 1))
        {
            captureOwed += ticks;
            ulong whole = (ulong)captureOwed;
            captureOwed -= whole;
            captureTime += whole;
        }
    }

    /// <summary>Ticks after <paramref name="from"/> (1 to the cycle length) until the cycle reaches
    /// <paramref name="at"/>.</summary>
    static ulong Until(ulong from, ulong at, ulong cycle) => (at + cycle - from - 1) % cycle + 1;

    /// <summary>OPERATORn_TIMERSEL: the timer an operator follows.</summary>
    int OperatorTimer(int op) => Math.Min(2, (int)((registers.Read(OperatorTimerSel) >> (2 * op)) & 3));

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            for (int t = 0; 3 > t; ++t)
            {
                if (!timers[t].Running || 0 == Mode(t)) continue;
                double length = TickLength(t);
                ulong cycle = CycleLength(t);
                foreach (var step in StepsOf(t))
                {
                    if (0 == (step.Interrupts & interruptEnable) && (timers[t].StopAtPeriod is not bool atPeriod || 0 == (interruptEnable & 1u << t) || !(atPeriod ? step.Period : step.Zero)))
                        continue;
                    ulong wait = (ulong)Math.Max(1, Math.Ceiling(timers[t].At + Until(timers[t].Position % cycle, step.Position, cycle) * length - now));
                    if (null == best || wait < best) best = wait;
                }
            }
            return best;
        }
    }

    /// <summary>A pin changed level: the sync and the capture signals that come from it did.</summary>
    public void Edge(Gpio gpio, int pin, bool level)
    {
        EdgeOnThree(SyncSignal0);
        EdgeOnThree(FaultSignal0);
        EdgeOnThree(CaptureSignal0);

        void EdgeOnThree(int first)
        {
            for (int signal = first; first + 3 > signal; ++signal)
                if (gpio.Signal(signal) is var (signalPin, signalLevel) && pin == signalPin) InputChanged(signal, signalLevel, gpio.EdgeAge);
        }
    }

    /// <summary>
    /// An input signal changed level <paramref name="age"/> seconds ago. A rising edge of a sync signal (after
    /// EXTERNAL_SYNCIn_INVERT) synchronizes the timers. An enabled capture channel latches the capture timer on the edges
    /// its CAPn_MODE selects (bit 1 falling, bit 2 rising, after CAPn_IN_INVERT), every CAPn_PRESCALE + 1 such edges,
    /// and raises its interrupt. CAP_STATUS bit n records the latched edge (1 falling).
    /// </summary>
    public void InputChanged(int signal, bool level, double age = 0)
    {
        if (SyncSignal0 <= signal && SyncSignal0 + 3 > signal)
        {
            // EXTERNAL_SYNCIn_INVERT: bits 9 to 11 of TIMER_SYNCI_CFG.
            int sync = signal - SyncSignal0;
            if (level == (0 == (registers.Read(TimerSyncSelect) & 1u << (9 + sync)))) Synchronize(4 + (uint)sync, now - age * ApbHz);
        }
        if (FaultSignal0 <= signal && FaultSignal0 + 3 > signal) DetectFaults(now - age * ApbHz);
        if (CaptureSignal0 > signal || CaptureSignal0 + 3 <= signal) return;
        int n = signal - CaptureSignal0;
        uint config = registers.Read(CapChannelCfg + (uint)n * 4);
        if (0 == (config & 1)) return;
        bool rising = level != (0 != (config & (1u << 11)));
        if (0 == (config & (rising ? 1u << 2 : 1u << 1))) return;
        if (++captureEdges[n] <= ((config >> 3) & 0xFF)) return;
        captureEdges[n] = 0;
        Capture(n, !rising, age);
    }

    /// <summary>APB ticks until the next timer event or delayed edge, at which an output may change, or null.</summary>
    public ulong? TicksToChange()
    {
        double first = double.PositiveInfinity;
        for (int t = 0; 3 > t; ++t)
            if (timers[t].Running && 0 != Mode(t)) first = Math.Min(first, NextStep(t).At);
        for (int op = 0; 3 > op; ++op) first = Math.Min(first, Math.Min(risesAt[op], fallsAt[op]));
        for (int n = 0; 6 > n; ++n) first = Math.Min(first, NextCarrierChange(n, now));
        return double.IsPositiveInfinity(first) ? null : (ulong)Math.Max(1, Math.Ceiling(first - now));
    }

    /// <param name="age">How long ago the edge came, in seconds: the capture timer counts the 80 MHz APB clock.</param>
    void Capture(int n, bool falling, double age = 0)
    {
        registers.Write(CapChannel + (uint)n * 4, (uint)(captureTime - (ulong)Math.Round(age * 80_000_000)));
        uint status = registers.Read(CapStatus) & ~(1u << n);
        registers.Write(CapStatus, status | (falling ? 1u << n : 0));
        interruptRaw |= 1u << (27 + n);
    }

    /// <summary>What a generator does over a cycle of its timer: its actions by position, in the order they take effect. Events
    /// at the same count apply in the order zero, A, B, period, so the last one wins.</summary>
    List<(ulong Position, int Order, uint Action)> EventsOf(int index)
    {
        int op = index / 2, t = OperatorTimer(op);
        uint actions = activeActions[index];
        ulong cycle = CycleLength(t);
        var events = new List<(ulong Position, int Order, uint Action)>();
        void Add(ulong position, int order, bool down, int field) =>
            events.Add((position, order, (actions >> ((down ? 12 : 0) + 2 * field)) & 3));
        // Fields: 0 TEZ, 1 TEP, 2 TEA, 3 TEB.
        switch (Mode(t))
        {
            case 1:
                Add(0, 0, false, 0);
                Add(cycle - 1, 3, false, 1);
                break;
            case 2:
                Add(0, 0, true, 1);
                Add(cycle - 1, 3, true, 0);
                break;
            default:
                // Counting both ways, zero is an up-counting event and the period a down-counting one (as in the
                // ESP-IDF MCPWM guide's dual-edge examples).
                Add(0, 0, false, 0);
                Add(Period(t), 3, true, 1);
                break;
        }
        foreach (var (position, down) in PositionsOf(t, activeCompare[2 * op])) Add(position, 1, down, 2);
        foreach (var (position, down) in PositionsOf(t, activeCompare[2 * op + 1])) Add(position, 2, down, 3);
        events.Sort((x, y) => 0 != x.Position.CompareTo(y.Position) ? x.Position.CompareTo(y.Position) : x.Order.CompareTo(y.Order));
        return events;
    }

    /// <summary>
    /// The PWM a pin carries if the GPIO matrix routes one of this unit's generators to it: the frequency and the
    /// duty (0 to 65535, high time over the period). A continuous software force gives a steady low or high; a
    /// stopped or frozen timer gives null. Otherwise the generator's actions (GENn_A and GENn_B: 0 none, 1 low, 2
    /// high, 3 toggle, on UTEZ, UTEP, UTEA, UTEB, DTEZ, DTEP, DTEA, and DTEB) are played over the timer's cycle,
    /// twice when toggles make the waveform repeat every second cycle; events at the same count apply in the order
    /// zero, A, B, period, so the last one listed wins.
    /// </summary>
    public (double Hz, int Duty)? Output(Gpio gpio, int pin)
    {
        if (0 > pin || Gpio.Pins <= pin) return null;
        uint signal = gpio.FunctionOutSelect[pin] & 0x1FF;
        if (OutputSignal0 > signal || OutputSignal0 + 6 <= signal) return null;
        int index = (int)(signal - OutputSignal0);
        int op = index / 2;
        int t = OperatorTimer(op);
        uint forced = continuousForce[index];
        double cycleHz = TimerHz(t) / CycleLength(t);
        if ((cycleByCycle[op].Held(index) ?? oneShot[op].Held(index)) is bool held) return (cycleHz, held ? 65535 : 0);
        if (1 == forced) return (cycleHz, 0);
        if (2 == forced) return (cycleHz, 65535);
        if (!timers[t].Running || 0 == Mode(t)) return null;
        ulong cycle = CycleLength(t);
        var events = EventsOf(index);
        // Play two cycles from low; the second shows the steady waveform unless toggles flip it, in which case the
        // waveform spans both.
        bool level = false;
        bool StepCycle(ref bool current, out ulong high)
        {
            high = 0;
            bool start = current;
            ulong last = 0;
            for (int e = 0; events.Count > e; ++e)
            {
                if (current) high += events[e].Position - last;
                last = events[e].Position;
                current = events[e].Action switch { 1 => false, 2 => true, 3 => !current, _ => current };
            }
            if (current) high += cycle - last;
            return start == current;
        }
        StepCycle(ref level, out _);
        bool repeats = StepCycle(ref level, out ulong highTime);
        if (repeats) return (cycleHz, (int)Math.Round(65535.0 * highTime / cycle));
        StepCycle(ref level, out ulong secondHigh);
        return (cycleHz / 2, (int)Math.Round(65535.0 * (highTime + secondHigh) / (2 * cycle)));
    }
}
