// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// A motor control PWM unit: three timers, three operators with two comparators and two generators each, and three
/// capture channels. Timers count the PWM clock (PLL_F160M over CLK_CFG's prescaler, over the timer's prescaler) up,
/// down, or up and down, raising their TEZ, TEP, and stop interrupts and the operators' TEA and TEB interrupts. A
/// generator's output is worked out from its actions on one timer period (see <see cref="Output"/>). Capture channels
/// latch the capture timer (the 80 MHz APB clock) on the edges of their input signals. Shadow registers are not
/// modeled (writes take effect at once), nor are dead time, the carrier, fault handling, synchronization, or the
/// one-time software force.
/// </summary>
public sealed class Mcpwm : IEspDevice
{
    const uint ClkCfg = 0x00, TimerBase = 0x04, TimerStride = 0x10, OperatorTimerSel = 0x38;
    const uint OperatorBase = 0x3C, OperatorStride = 0x38;
    // Within an operator: GENn_TSTMP_A and _B, GENn_FORCE, GENn_A and GENn_B.
    const uint CompareA = 0x04, CompareB = 0x08, Force = 0x10, GeneratorA = 0x14;
    const uint CapTimerCfg = 0xE8, CapChannelCfg = 0xF0, CapChannel = 0xFC, CapStatus = 0x108;
    const uint IntEna = 0x110, IntRaw = 0x114, IntSt = 0x118, IntClr = 0x11C, Version = 0x124;

    const double PwmSourceHz = 160_000_000, ApbHz = 80_000_000;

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
        /// <summary>Position in the counting cycle, in timer ticks, and the fraction of a tick owed.</summary>
        public ulong Position;
        public double Owed;
    }

    readonly Timer[] timers = [new(), new(), new()];
    readonly RegRam registers = new();
    uint interruptRaw, interruptEnable;
    ulong captureTime;
    double captureOwed;
    readonly int[] captureEdges = new int[3];

    public Mcpwm(int unit)
    {
        OutputSignal0 = 0 == unit ? 160u : 166u;
        CaptureSignal0 = 0 == unit ? 166 : 175;
    }

    public ClockDomain? Clock => ClockDomain.Apb;

    public ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;

    uint TimerConfig0(int t) => registers.Read(TimerBase + (uint)t * TimerStride);

    uint TimerConfig1(int t) => registers.Read(TimerBase + (uint)t * TimerStride + 4);

    /// <summary>Timer ticks a second: the 160 MHz source over (CLK_CFG PRESCALE + 1) over (TIMERn PRESCALE + 1).
    /// </summary>
    public double TimerHz(int t) =>
        PwmSourceHz / ((registers.Read(ClkCfg) & 0xFF) + 1) / ((TimerConfig0(t) & 0xFF) + 1);

    /// <summary>TIMERn_PERIOD (bits 8 to 23 of CFG0).</summary>
    uint Period(int t) => (TimerConfig0(t) >> 8) & 0xFFFF;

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

    public uint Read(uint offset)
    {
        if (TimerBase + 0x0C <= offset && TimerBase + 3 * TimerStride > offset && 0x0C == (offset - TimerBase) % TimerStride)
        {
            // TIMERn_STATUS: VALUE (bits 0 to 15) and DIRECTION (bit 16, 1 counting down).
            int t = (int)((offset - TimerBase) / TimerStride);
            var (value, down) = CounterAt(t, timers[t].Position);
            return value | (down ? 1u << 16 : 0);
        }
        return offset switch
        {
            IntRaw => interruptRaw,
            IntSt => interruptRaw & interruptEnable,
            IntEna => interruptEnable,
            Version => 0x0100_0000,
            _ => registers.Read(offset),
        };
    }

    public WriteEffect Write(uint offset, uint value)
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
            default:
                registers.Write(offset, value);
                if (TimerBase <= offset && TimerBase + 3 * TimerStride > offset && 4 == (offset - TimerBase) % TimerStride)
                    StartCommand((int)((offset - TimerBase) / TimerStride), value & 7);
                break;
        }
        return WriteEffect.None;
    }

    /// <summary>TIMERn_START (bits 0 to 2 of CFG1): 0 stop at the next TEZ, 1 stop at the next TEP, 2 run, 3 run and
    /// stop at the next TEZ, 4 run and stop at the next TEP.</summary>
    void StartCommand(int t, uint start)
    {
        var timer = timers[t];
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

    public void Tick(ulong ticks)
    {
        for (int t = 0; 3 > t; ++t)
        {
            var timer = timers[t];
            if (!timer.Running || 0 == Mode(t)) continue;
            timer.Owed += ticks * TimerHz(t) / ApbHz;
            ulong steps = (ulong)Math.Floor(timer.Owed);
            if (0 == steps) continue;
            timer.Owed -= steps;
            Advance(t, steps);
        }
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

    void Advance(int t, ulong steps)
    {
        var timer = timers[t];
        ulong cycle = CycleLength(t);
        ulong from = timer.Position % cycle;
        // Zero and period events: up counting reaches zero at 0 and the period at the last position; down counting
        // the reverse; up and down counting starts at zero and turns at the period.
        ulong zeroAt = 2 == Mode(t) ? cycle - 1 : 0;
        ulong periodAt = Mode(t) switch { 1 => cycle - 1, 2 => 0, _ => Period(t) };
        if (timer.StopAtPeriod is bool atPeriod)
        {
            ulong stop = Until(from, atPeriod ? periodAt : zeroAt, cycle);
            if (stop <= steps)
            {
                Events(t, from, stop, cycle, zeroAt, periodAt);
                timer.Position = (from + stop) % cycle;
                timer.Running = false;
                timer.StopAtPeriod = null;
                interruptRaw |= 1u << t;
                return;
            }
        }
        Events(t, from, steps, cycle, zeroAt, periodAt);
        timer.Position = (from + steps) % cycle;
    }

    /// <summary>Raises the TEZ, TEP, TEA, and TEB interrupts for events in the <paramref name="steps"/> ticks after
    /// <paramref name="from"/>.</summary>
    void Events(int t, ulong from, ulong steps, ulong cycle, ulong zeroAt, ulong periodAt)
    {
        if (Until(from, zeroAt, cycle) <= steps) interruptRaw |= 1u << (3 + t);
        if (Until(from, periodAt, cycle) <= steps) interruptRaw |= 1u << (6 + t);
        for (int op = 0; 3 > op; ++op)
        {
            if (t != OperatorTimer(op)) continue;
            uint baseOffset = OperatorBase + (uint)op * OperatorStride;
            if (PositionsOf(t, registers.Read(baseOffset + CompareA) & 0xFFFF).Any(p => Until(from, p.Position, cycle) <= steps))
                interruptRaw |= 1u << (15 + op);
            if (PositionsOf(t, registers.Read(baseOffset + CompareB) & 0xFFFF).Any(p => Until(from, p.Position, cycle) <= steps))
                interruptRaw |= 1u << (18 + op);
        }
    }

    /// <summary>OPERATORn_TIMERSEL: the timer an operator follows.</summary>
    int OperatorTimer(int op) => Math.Min(2, (int)((registers.Read(OperatorTimerSel) >> (2 * op)) & 3));

    public ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            for (int t = 0; 3 > t; ++t)
            {
                var timer = timers[t];
                // Only enabled timer events need a deadline; the comparator events are found when time passes.
                uint wanted = (1u << t | 1u << (3 + t) | 1u << (6 + t)) & interruptEnable;
                if (!timer.Running || 0 == Mode(t) || 0 == wanted) continue;
                ulong cycle = CycleLength(t);
                ulong apbPerTick = (ulong)Math.Ceiling(ApbHz / TimerHz(t));
                ulong ticks = Until(timer.Position % cycle, 0, cycle) * apbPerTick;
                if (3 == Mode(t)) ticks = Math.Min(ticks, Until(timer.Position % cycle, Period(t), cycle) * apbPerTick);
                best = null == best ? ticks : Math.Min(best.Value, ticks);
            }
            return best;
        }
    }

    /// <summary>
    /// A pin changed level: each enabled capture channel that takes that pin latches the capture timer on the edges
    /// its CAPn_MODE selects (bit 1 falling, bit 2 rising, after CAPn_IN_INVERT), every CAPn_PRESCALE + 1 such edges,
    /// and raises its interrupt. CAP_STATUS bit n records the latched edge (1 falling).
    /// </summary>
    public void Edge(Gpio gpio, int pin, bool level)
    {
        for (int n = 0; 3 > n; ++n)
        {
            uint config = registers.Read(CapChannelCfg + (uint)n * 4);
            if (0 == (config & 1) || gpio.Signal(CaptureSignal0 + n) is not var (signalPin, signalLevel) || pin != signalPin)
                continue;
            bool rising = signalLevel != (0 != (config & (1u << 11)));
            if (0 == (config & (rising ? 1u << 2 : 1u << 1))) continue;
            if (++captureEdges[n] <= ((config >> 3) & 0xFF)) continue;
            captureEdges[n] = 0;
            Capture(n, !rising, gpio.EdgeAge);
        }
    }

    /// <param name="age">How long ago the edge came, in seconds: the capture timer counts the 80 MHz APB clock.</param>
    void Capture(int n, bool falling, double age = 0)
    {
        registers.Write(CapChannel + (uint)n * 4, (uint)(captureTime - (ulong)Math.Round(age * 80_000_000)));
        uint status = registers.Read(CapStatus) & ~(1u << n);
        registers.Write(CapStatus, status | (falling ? 1u << n : 0));
        interruptRaw |= 1u << (27 + n);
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
        bool b = 1 == index % 2;
        uint baseOffset = OperatorBase + (uint)op * OperatorStride;
        int t = OperatorTimer(op);
        // GENn_FORCE: A_CNTUFORCE_MODE (bits 6 and 7), B_CNTUFORCE_MODE (bits 8 and 9): 1 low, 2 high.
        uint forced = (registers.Read(baseOffset + Force) >> (b ? 8 : 6)) & 3;
        double cycleHz = TimerHz(t) / CycleLength(t);
        if (1 == forced) return (cycleHz, 0);
        if (2 == forced) return (cycleHz, 65535);
        if (!timers[t].Running || 0 == Mode(t)) return null;
        uint actions = registers.Read(baseOffset + GeneratorA + (b ? 4u : 0));
        ulong cycle = CycleLength(t);
        var events = new List<(ulong Position, int Order, uint Action)>();
        int Shift(bool down, int field) => (down ? 12 : 0) + 2 * field;
        void Add(ulong position, int order, bool down, int field) =>
            events.Add((position, order, (actions >> Shift(down, field)) & 3));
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
        foreach (var (position, down) in PositionsOf(t, registers.Read(baseOffset + CompareA) & 0xFFFF))
            Add(position, 1, down, 2);
        foreach (var (position, down) in PositionsOf(t, registers.Read(baseOffset + CompareB) & 0xFFFF))
            Add(position, 2, down, 3);
        events.Sort((x, y) => 0 != x.Position.CompareTo(y.Position) ? x.Position.CompareTo(y.Position) : x.Order.CompareTo(y.Order));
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
