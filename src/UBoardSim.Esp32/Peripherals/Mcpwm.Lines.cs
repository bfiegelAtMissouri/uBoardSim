// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 36 (Motor Control PWM): 36.3.2 (the timers and their
// synchronization) and 36.3.3 (the operators: shadow registers, software force, and the dead time generator's switches S0 to
// S8); fields from ESP-IDF soc/esp32s3/register/soc/mcpwm_reg.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The unit in time: each timer event in its order moves the generators, the dead time submodules, and the output lines, and
/// loads the shadow registers that wait for it. While nothing follows a line, whole pairs of cycles that would only repeat are
/// passed over.
/// </summary>
public sealed partial class Mcpwm
{
    const uint TimerSyncSelect = 0x34, DeadTime = 0x1C, FallingDelay = 0x20, RisingDelay = 0x24, GeneratorConfig = 0x0C, UpdateConfig = 0x10C;
    const uint BypassA = 1u << 15, BypassB = 1u << 16;

    /// <summary>GPIO matrix input signal of SYNC0 (PWMn_SYNC0_IN_IDX); SYNC1 and SYNC2 follow.</summary>
    public readonly int SyncSignal0;

    /// <summary>What happens when a timer comes to a position of its cycle.</summary>
    sealed record Step(ulong Position, bool Zero, bool Period, uint Interrupts, (int Generator, uint Action)[] Actions, int Compared);

    // Events that load shadow registers, as the update methods number them.
    const uint OnZero = 1, OnPeriod = 2, OnSync = 4;

    double now; // APB ticks
    readonly uint[] activeCompare = new uint[6], activeActions = new uint[6], continuousForce = new uint[6];
    readonly uint[] activeRising = new uint[3], activeFalling = new uint[3];
    readonly bool[] generators = new bool[6], outputs = new bool[6];
    readonly bool[] risen = new bool[3], fallen = new bool[3]; // the outputs of the rising and the falling edge delays
    readonly double[] risesAt = [double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity];
    readonly double[] fallsAt = [double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity];

    /// <summary>The generators whose lines something follows now, a bit for each.</summary>
    public Func<uint>? Watched { get; set; }

    /// <summary>Called with a generator (0A, 0B, 1A, and so on) whose line changed and how long ago, in seconds, it did.
    /// </summary>
    public Action<int, double>? LineChanged { get; set; }

    /// <summary>GPIO matrix input signal of fault 0 (PWMn_F0_IN_IDX); faults 1 and 2 follow.</summary>
    internal int FaultSignal0 => SyncSignal0 + 3;

    /// <summary>The level of a generator's output line, after the fault handler.</summary>
    public bool Level(int generator) => 0 != ((Watched?.Invoke() ?? 0) & 1u << generator) ? outputs[generator] : LineAt(generator, now);

    /// <summary>Gives the unit the levels of its input signals.</summary>
    internal void FollowInputs(Func<int, bool> level) => inputLevel = level;

    /// <summary>Puts the generators on the GPIO matrix.</summary>
    internal void Connect(Gpio gpio)
    {
        for (int n = 0; 6 > n; ++n)
        {
            int own = n;
            gpio.ConnectSignal(OutputSignal0 + (uint)n, () => Level(own));
        }
        gpio.ListenOn(Enumerable.Range(CaptureSignal0, 3));
        gpio.ListenOn(Enumerable.Range(SyncSignal0, 6));
        FollowInputs(signal => gpio.Signal(signal) is (_, true));
        int version = -1;
        uint watched = 0;
        Watched = () =>
        {
            if (version == gpio.WatchVersion) return watched;
            watched = gpio.WatchedFrom(OutputSignal0, 6);
            version = gpio.WatchVersion;
            return watched;
        };
        LineChanged = (n, age) => gpio.Report(OutputSignal0 + (uint)n, age);
    }

    /// <summary>A timer tick in APB ticks.</summary>
    double TickLength(int t) => ApbHz / TimerHz(t);

    /// <summary>Where a timer's count is now in its cycle.</summary>
    ulong PositionNow(int t)
    {
        var timer = timers[t];
        ulong cycle = CycleLength(t);
        return timer.Running && 0 != Mode(t) ? (timer.Position + WholeTicks(t)) % cycle : timer.Position % cycle;
    }

    ulong WholeTicks(int t) => (ulong)Math.Max(0, Math.Floor((now - timers[t].At) / TickLength(t) + 1e-6));

    /// <summary>Brings a timer's position up to now, before its clock or its cycle changes.</summary>
    void Settle(int t)
    {
        var timer = timers[t];
        if (timer.Running && 0 != Mode(t))
        {
            ulong whole = WholeTicks(t);
            timer.Position = (timer.Position + whole) % CycleLength(t);
            timer.At += whole * TickLength(t);
        }
        else timer.At = now;
    }

    uint Of(int op, uint offset) => registers.Read(OperatorBase + (uint)op * OperatorStride + offset);

    /// <summary>GLOBAL_UP_EN and, for an operator, OPn_UP_EN.</summary>
    bool Updates(int op = -1) => registers.Read(UpdateConfig) is var config && 0 != (config & 1) && (0 > op || 0 != (config & 4u << (2 * op)));

    /// <summary>GENn_A_SHDW_FULL and GENn_B_SHDW_FULL: a comparator's shadow register waits to be loaded.</summary>
    uint ShadowsFull(int op) =>
        (activeCompare[2 * op] != (Of(op, CompareA) & 0xFFFF) ? 1u << 8 : 0) | (activeCompare[2 * op + 1] != (Of(op, CompareB) & 0xFFFF) ? 1u << 9 : 0);

    /// <summary>A write to a timer's or an operator's register, or to the update controls.</summary>
    void Configure(uint offset, uint value)
    {
        uint old = registers.Read(offset);
        bool timerRegister = TimerBase <= offset && TimerSyncSelect > offset;
        int t = timerRegister ? (int)((offset - TimerBase) / TimerStride) : -1;
        if (ClkCfg == offset)
            for (int n = 0; 3 > n; ++n) Settle(n);
        else if (timerRegister && 0x0C != (offset - TimerBase) % TimerStride) Settle(t);
        registers.Write(offset, value);
        if (UpdateConfig == offset)
        {
            // A toggle of a FORCE_UP bit loads every shadow register at once.
            uint toggled = old ^ value;
            for (int n = 0; 3 > n; ++n)
                if (0 != (toggled & 2)) LoadPeriod(n, force: true);
            for (int op = 0; 3 > op; ++op)
                if (0 != (toggled & (2 | 8u << (2 * op)))) LoadOperator(op, 0, force: true);
        }
        if (timerRegister)
        {
            switch ((offset - TimerBase) % TimerStride)
            {
                case 4: StartCommand(t, value & 7); break;
                case 8:
                    // TIMERn_SYNC_SW: a toggle is a software sync, which also goes out.
                    if (0 != ((old ^ value) & 2))
                    {
                        TakeSync(t, now);
                        Synchronize(1 + (uint)t, now);
                    }
                    break;
            }
        }
        for (int n = 0; 3 > n; ++n) LoadPeriod(n);
        for (int op = 0; 3 > op; ++op) LoadOperator(op, 0);
        if (OperatorBase <= offset && CapTimerCfg > offset && Force == (offset - OperatorBase) % OperatorStride)
        {
            // GENn_A_NCIFORCE and GENn_B_NCIFORCE: a toggle sets the level until the next action.
            int op = (int)((offset - OperatorBase) / OperatorStride);
            if (0 != ((old ^ value) & 1u << 10)) Act(2 * op, (value >> 11) & 3, now, oneTime: true);
            if (0 != ((old ^ value) & 1u << 13)) Act(2 * op + 1, (value >> 14) & 3, now, oneTime: true);
        }
        if (OperatorBase <= offset && FaultDetect > offset && FaultControl == (offset - OperatorBase) % OperatorStride)
            ControlFaults((int)((offset - OperatorBase) / OperatorStride), old, value);
        DetectFaults(now);
        TakeFaults(now);
        foreach (var timer in timers) timer.Steps = null;
        for (int op = 0; 3 > op; ++op) Shape(op, now);
    }

    // An update method of 0 loads at once; a bit loads on its event.
    static bool Loads(uint method, uint events, bool force) => force || 0 == method || (0 == (method & 8) && 0 != (method & events));

    void LoadPeriod(int t, uint events = 0, bool force = false)
    {
        uint config = TimerConfig0(t), method = (config >> 24) & 3;
        // TIMERn_PERIOD_UPMETHOD: bit 0 TEZ, bit 1 sync.
        if (!force && !(Updates() && (0 == method || (0 != (method & 1) && 0 != (events & OnZero)) || (0 != (method & 2) && 0 != (events & OnSync))))) return;
        uint period = (config >> 8) & 0xFFFF;
        if (period == timers[t].Period) return;
        timers[t].Period = period;
        timers[t].Steps = null;
    }

    void LoadOperator(int op, uint events, bool force = false)
    {
        if (!force && !Updates(op)) return;
        uint stamps = Of(op, 0), dead = Of(op, DeadTime), config = Of(op, GeneratorConfig);
        bool changed = false;
        void Load(ref uint active, uint value, uint method)
        {
            if (value == active || !Loads(method & 0xF, events, force)) return;
            active = value;
            changed = true;
        }
        Load(ref activeCompare[2 * op], Of(op, CompareA) & 0xFFFF, stamps);
        Load(ref activeCompare[2 * op + 1], Of(op, CompareB) & 0xFFFF, stamps >> 4);
        Load(ref activeActions[2 * op], Of(op, GeneratorA), config);
        Load(ref activeActions[2 * op + 1], Of(op, GeneratorA + 4), config);
        if (changed) timers[OperatorTimer(op)].Steps = null;
        Load(ref activeFalling[op], Of(op, FallingDelay) & 0xFFFF, dead);
        Load(ref activeRising[op], Of(op, RisingDelay) & 0xFFFF, dead >> 4);
        // GENn_CNTUFORCE_UPMETHOD: TEZ, TEP, TEA, TEB, sync, and none, a bit each.
        uint method = Of(op, Force) & 0x3F;
        uint forceEvents = (events & 3) | (0 != (events & OnSync) ? 0x10u : 0);
        if (force || 0 == method || (0 == (method & 0x20) && 0 != (method & forceEvents))) LoadForce(op);
    }

    /// <summary>GENn_A_CNTUFORCE_MODE and GENn_B_CNTUFORCE_MODE: 1 holds the output low and 2 high. A released output keeps its
    /// level until the next action.</summary>
    void LoadForce(int op)
    {
        for (int b = 0; 2 > b; ++b)
        {
            uint mode = (Of(op, Force) >> (6 + 2 * b)) & 3;
            continuousForce[2 * op + b] = mode;
            if (1 == mode || 2 == mode) generators[2 * op + b] = 2 == mode;
        }
    }

    Step[] StepsOf(int t)
    {
        if (timers[t].Steps is { } known) return known;
        ulong cycle = CycleLength(t);
        // Up counting reaches zero at 0 and the period at the last position; down counting the reverse; up and down counting
        // starts at zero and turns at the period.
        ulong zeroAt = 2 == Mode(t) ? cycle - 1 : 0, periodAt = Mode(t) switch { 1 => cycle - 1, 2 => 0, _ => Period(t) % cycle };
        var steps = new SortedDictionary<ulong, (uint Interrupts, List<(int, uint)> Actions, int Compared)>();
        void Add(ulong position, uint interrupts, int compared = 0)
        {
            var (raised, actions, both) = steps.GetValueOrDefault(position, (0, [], 0));
            steps[position] = (raised | interrupts, actions, both | compared);
        }
        Add(zeroAt, 1u << (3 + t));
        Add(periodAt, 1u << (6 + t));
        for (int op = 0; 3 > op; ++op)
        {
            if (t != OperatorTimer(op)) continue;
            foreach (var (position, _) in PositionsOf(t, activeCompare[2 * op])) Add(position % cycle, 1u << (15 + op), 1 << (2 * op));
            foreach (var (position, _) in PositionsOf(t, activeCompare[2 * op + 1])) Add(position % cycle, 1u << (18 + op), 2 << (2 * op));
            for (int b = 0; 2 > b; ++b)
                foreach (var (position, _, action) in EventsOf(2 * op + b))
                    if (0 != action) steps[position % cycle].Actions.Add((2 * op + b, action));
        }
        return timers[t].Steps = steps.Select(step => new Step(step.Key, step.Key == zeroAt, step.Key == periodAt, step.Value.Interrupts,
            step.Value.Actions.ToArray(), step.Value.Compared)).ToArray();
    }

    void MoveLines(ulong ticks)
    {
        now += ticks;
        bool synchronized = 0 != ((registers.Read(TimerBase + 8) | registers.Read(TimerBase + TimerStride + 8) | registers.Read(TimerBase + 2 * TimerStride + 8)) & 1);
        uint watched = Watched?.Invoke() ?? 0;
        if (0 == watched && !synchronized)
            for (int t = 0; 3 > t; ++t) PassOver(t);
        while (true)
        {
            double first = double.PositiveInfinity;
            int which = -1;
            for (int t = 0; 3 > t; ++t)
            {
                if (!timers[t].Running || 0 == Mode(t)) continue;
                double at = NextStep(t).At;
                if (at < first) (first, which) = (at, t);
            }
            for (int op = 0; 3 > op; ++op)
            {
                if (risesAt[op] < first) (first, which) = (risesAt[op], 3 + op);
                if (fallsAt[op] < first) (first, which) = (fallsAt[op], 6 + op);
            }
            for (int n = 0; 6 > n; ++n)
            {
                // The carrier of a line that nothing follows is worked out when its level is read.
                if (0 == (watched & 1u << n)) followed[n] = now;
                else if (NextCarrierChange(n, followed[n]) is var at && at < first) (first, which) = (at, 9 + n);
            }
            if (0 > which || now + 1e-6 < first) return;
            if (3 > which) Reach(which, first);
            else if (9 <= which) SetLine(which - 9, first);
            else
            {
                int op = which % 3;
                if (6 > which)
                {
                    risesAt[op] = double.PositiveInfinity;
                    risen[op] = true;
                }
                else
                {
                    fallsAt[op] = double.PositiveInfinity;
                    fallen[op] = false;
                }
                Shape(op, first);
            }
        }
    }

    /// <summary>Leaves out pairs of cycles that repeat the ones before and after them.</summary>
    void PassOver(int t)
    {
        var timer = timers[t];
        if (!timer.Running || 0 == Mode(t) || null != timer.StopAtPeriod) return;
        double cycle = CycleLength(t) * TickLength(t);
        double cycles = Math.Floor((now - timer.At) / cycle);
        if (6 <= cycles) timer.At += 2 * Math.Floor((cycles - 4) / 2) * cycle;
    }

    (Step Step, double At) NextStep(int t)
    {
        var timer = timers[t];
        var steps = StepsOf(t);
        ulong cycle = CycleLength(t), position = timer.Position % cycle;
        foreach (var step in steps)
            if (step.Position > position) return (step, timer.At + (step.Position - position) * TickLength(t));
        return (steps[0], timer.At + (steps[0].Position + cycle - position) * TickLength(t));
    }

    void Reach(int t, double at)
    {
        var timer = timers[t];
        var step = NextStep(t).Step;
        timer.Position = step.Position;
        timer.At = at;
        interruptRaw |= step.Interrupts;
        uint events = (step.Zero ? OnZero : 0) | (step.Period ? OnPeriod : 0);
        if (0 != events)
        {
            LoadPeriod(t, events);
            // Counting down, the zero is the cycle's last position, whatever the new period.
            if (step.Zero && 2 == Mode(t)) timer.Position = CycleLength(t) - 1;
            for (int op = 0; 3 > op; ++op)
                if (t == OperatorTimer(op)) LoadOperator(op, events);
            step = StepsOf(t).FirstOrDefault(other => other.Position == timer.Position, step);
        }
        for (int op = 0; 3 > op; ++op)
        {
            // GENn_CNTUFORCE_UPMETHOD's TEA and TEB.
            if (0 != ((step.Compared >> (2 * op)) & (Of(op, Force) >> 2) & 3) && 0 == (Of(op, Force) & 0x20) && Updates(op)) LoadForce(op);
        }
        for (int op = 0; 3 > op; ++op)
            if (t == OperatorTimer(op)) Refresh(op, events, at);
        foreach (var (generator, action) in step.Actions) Act(generator, action, at, shape: false);
        for (int op = 0; 3 > op; ++op)
            if (t == OperatorTimer(op)) Shape(op, at);
        if (timer.StopAtPeriod is bool atPeriod && (atPeriod ? step.Period : step.Zero))
        {
            timer.Running = false;
            timer.StopAtPeriod = null;
            interruptRaw |= 1u << t;
        }
        // TIMERn_SYNCO_SEL: 1 sends TEZ and 2 TEP.
        uint sends = (registers.Read(TimerBase + (uint)t * TimerStride + 8) >> 2) & 3;
        if ((step.Zero && 1 == sends) || (step.Period && 2 == sends)) Synchronize(1 + (uint)t, at);
    }

    /// <summary>A sync signal reaches the timers that select it: 1 to 3 the timers' outputs, 4 to 6 SYNC0 to SYNC2 from the
    /// GPIO matrix.</summary>
    void Synchronize(uint source, double at, int depth = 0)
    {
        for (int t = 0; 3 > t; ++t)
        {
            if (source != ((registers.Read(TimerSyncSelect) >> (3 * t)) & 7)) continue;
            TakeSync(t, at);
            // TIMERn_SYNCO_SEL 0 passes the sync on.
            if (0 == ((registers.Read(TimerBase + (uint)t * TimerStride + 8) >> 2) & 3) && 3 > depth) Synchronize(1 + (uint)t, at, depth + 1);
        }
    }

    /// <summary>With TIMERn_SYNCI_EN, a sync sets the count to TIMERn_PHASE, counting down with PHASE_DIRECTION set in
    /// up-down mode.</summary>
    void TakeSync(int t, double at)
    {
        uint sync = registers.Read(TimerBase + (uint)t * TimerStride + 8);
        if (0 == (sync & 1)) return;
        var timer = timers[t];
        LoadPeriod(t, OnSync);
        uint period = Period(t), phase = Math.Min((sync >> 4) & 0xFFFF, period);
        bool down = 2 == Mode(t) || (3 == Mode(t) && 0 != (sync & 1u << 20));
        timer.Position = 2 == Mode(t) ? period - phase : (down ? 2ul * period - phase : phase) % CycleLength(t);
        // The prescaler runs on: the tick under way ends when it would have.
        if (timer.Running) timer.At += Math.Max(0, Math.Floor((at - timer.At) / TickLength(t) + 1e-6)) * TickLength(t);
        else timer.At = at;
        for (int op = 0; 3 > op; ++op)
        {
            if (t != OperatorTimer(op)) continue;
            LoadOperator(op, OnSync);
            // GENn_T0_SEL and GENn_T1_SEL: 3 takes the sync as the event T0 or T1.
            uint config = Of(op, GeneratorConfig);
            for (int b = 0; 2 > b; ++b)
                for (int n = 0; 2 > n; ++n)
                    if (3 == ((config >> (4 + 3 * n)) & 7)) Act(2 * op + b, (activeActions[2 * op + b] >> ((down ? 20 : 8) + 2 * n)) & 3, at, shape: false);
            Shape(op, at);
        }
    }

    /// <summary>An action on a generator: 1 low, 2 high, 3 toggle (for a one-time force, none).</summary>
    void Act(int generator, uint action, double at, bool oneTime = false, bool shape = true)
    {
        if (continuousForce[generator] is 1 or 2) return;
        generators[generator] = action switch { 1 => false, 2 => true, 3 when !oneTime => !generators[generator], _ => generators[generator] };
        if (shape) Shape(generator / 2, at);
    }

    /// <summary>
    /// The dead time submodule: a rising edge delayed by RED + 1 ticks and a falling edge by FED + 1, of the PWM clock or, with
    /// DTn_CLK_SEL, the timer's. S4 and S5 choose generator B for the rising and the falling edge's path, S2 and S3 invert
    /// them, S1 and S0 take outputs A and B past them, S6 and S7 give each output the other's, and S8 puts both delays on
    /// output B's path.
    /// </summary>
    void Shape(int op, double at)
    {
        bool a = generators[2 * op], b = generators[2 * op + 1];
        uint config = Of(op, DeadTime);
        bool Switch(int bit) => 0 != (config & 1u << bit);
        if ((BypassA | BypassB) != (config & (BypassA | BypassB)))
        {
            double clock = ApbHz * ((registers.Read(ClkCfg) & 0xFF) + 1) / PwmSourceHz, tick = clock, early = 0;
            // On a Feather ESP32-S3 TFT the timer's clock ended each delay two PWM clocks early (tools/measurements/
            // motor_and_sound): the edge comes that long after the tick that begins the count.
            if (Switch(17)) (tick, early) = (TickLength(OperatorTimer(op)), 2 * clock);
            bool rising = Switch(11) ? b : a;
            if (!rising)
            {
                risen[op] = false;
                risesAt[op] = double.PositiveInfinity;
            }
            else if (!risen[op] && double.IsPositiveInfinity(risesAt[op])) risesAt[op] = at + Math.Max(0, (activeRising[op] + 1) * tick - early);
            bool falling = Switch(8) ? risen[op] : Switch(12) ? b : a;
            if (falling)
            {
                fallen[op] = true;
                fallsAt[op] = double.PositiveInfinity;
            }
            else if (fallen[op] && double.IsPositiveInfinity(fallsAt[op])) fallsAt[op] = at + Math.Max(0, (activeFalling[op] + 1) * tick - early);
        }
        else
        {
            risen[op] = a;
            fallen[op] = b;
            risesAt[op] = fallsAt[op] = double.PositiveInfinity;
        }
        bool outA = Switch(15) ? a : risen[op] != Switch(13), outB = Switch(16) ? b : fallen[op] != Switch(14);
        SetOutput(2 * op, Switch(9) ? outB : outA, at);
        SetOutput(2 * op + 1, Switch(10) ? outA : outB, at);
    }
}
