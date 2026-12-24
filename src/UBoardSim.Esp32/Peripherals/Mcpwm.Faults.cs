// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 36 (Motor Control PWM): 36.3.3 (the PWM carrier and the fault handler
// submodules) and 36.3.4 (fault detection); fields from ESP-IDF soc/esp32s3/register/soc/mcpwm_reg.h. What the manual leaves open is
// as a Feather ESP32-S3 TFT had it (tools/measurements/s3_pwm_faults).

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The last two submodules on the way to an output line: the carrier, which chops a high into pulses, and the fault handler,
/// which holds the lines at the levels that the program chose for a fault.</summary>
public sealed partial class Mcpwm
{
    const uint Carrier = 0x28, FaultConfig = 0x2C, FaultControl = 0x30, FaultStatus = 0x34, FaultDetect = 0xE4;

    /// <summary>The level of an input signal in the GPIO matrix, for the faults, which are levels.</summary>
    Func<int, bool>? inputLevel;

    // The outputs of the dead time submodule, and when a high's first carrier pulse begins, in APB ticks.
    readonly bool[] shaped = new bool[6];
    readonly double[] pulsesFrom = new double[6];

    // The time up to which each line's carrier has been followed.
    readonly double[] followed = new double[6];

    /// <summary>An action that a fault has started on an operator: whether it goes on, and the levels it holds, null where the
    /// action is none.</summary>
    struct Trip
    {
        public bool On, Cause;
        public bool? A, B;

        public readonly bool? Held(int generator) => On ? 0 == generator % 2 ? A : B : null;
    }

    readonly Trip[] cycleByCycle = new Trip[3], oneShot = new Trip[3];
    readonly bool[] faults = new bool[3];

    void ClearFaults()
    {
        foreach (Array state in new Array[] { shaped, followed, cycleByCycle, oneShot, faults }) Array.Clear(state);
        Array.Fill(pulsesFrom, double.PositiveInfinity);
    }

    // CARRIERn_CFG: EN (bit 0), PRESCALE (1 to 4), DUTY (5 to 7), OSHTWTH (8 to 11), OUT_INVERT (12), and IN_INVERT (13).
    static bool CarrierOn(uint config) => 0 != (config & 1);

    /// <summary>An eighth of a carrier period, in APB ticks.</summary>
    double CarrierStep(uint config) => ApbHz * ((registers.Read(ClkCfg) & 0xFF) + 1) / PwmSourceHz * ((config >> 1 & 0xF) + 1);

    // The first pulse lasts OSHTWTH + 1 periods. The carrier then goes on two eighths into its period, which is low until the
    // last DUTY eighths.
    static (double Length, uint Duty) FirstPulse(uint config) => (8 * ((config >> 8 & 0xF) + 1), config >> 5 & 7);

    const double CarrierPhase = 2, StepError = 1e-6;

    static bool CarrierHigh(uint config, double steps)
    {
        var (first, duty) = FirstPulse(config);
        steps += StepError;
        return 0 <= steps && (first > steps || 8 - duty <= (steps + CarrierPhase) % 8);
    }

    /// <summary>The steps after which the carrier next may change.</summary>
    static double NextCarrierStep(uint config, double steps)
    {
        var (first, duty) = FirstPulse(config);
        steps += StepError;
        if (0 > steps) return 0;
        if (first > steps) return first;
        double phase = (steps + CarrierPhase) % 8, period = steps - phase;
        return 0 == duty ? double.PositiveInfinity : period + (8 - duty > phase ? 8 - duty : 8);
    }

    /// <summary>When a line's carrier next may change, in APB ticks, or infinity.</summary>
    double NextCarrierChange(int n, double after)
    {
        uint config = Of(n / 2, Carrier);
        if (!CarrierOn(config) || double.IsPositiveInfinity(pulsesFrom[n])) return double.PositiveInfinity;
        double step = CarrierStep(config);
        return pulsesFrom[n] + NextCarrierStep(config, (after - pulsesFrom[n]) / step) * step;
    }

    /// <summary>A line's level at a time, after the carrier and the fault handler.</summary>
    bool LineAt(int n, double at) => cycleByCycle[n / 2].Held(n) ?? oneShot[n / 2].Held(n) ?? Carried(n, at);

    bool Carried(int n, double at)
    {
        uint config = Of(n / 2, Carrier);
        if (!CarrierOn(config)) return shaped[n];
        return CarrierHigh(config, (at - pulsesFrom[n]) / CarrierStep(config)) != (0 != (config & 1u << 12));
    }

    /// <summary>The dead time submodule's output at a time goes to the carrier and on to the line.</summary>
    void SetOutput(int n, bool level, double at)
    {
        shaped[n] = level;
        uint config = Of(n / 2, Carrier);
        if (!CarrierOn(config) || level == (0 != (config & 1u << 13))) pulsesFrom[n] = double.PositiveInfinity;
        else if (double.IsPositiveInfinity(pulsesFrom[n]))
        {
            // The carrier runs freely, and a high's pulses begin with its next period.
            double period = 8 * CarrierStep(config);
            pulsesFrom[n] = Math.Ceiling(at / period - StepError) * period;
        }
        SetLine(n, at);
    }

    void SetLine(int n, double at)
    {
        followed[n] = at;
        bool level = LineAt(n, at);
        if (level == outputs[n]) return;
        outputs[n] = level;
        if (0 != ((Watched?.Invoke() ?? 0) & 1u << n)) LineChanged?.Invoke(n, Math.Max(0, now - at) / ApbHz);
    }

    void SetLines(int op, double at)
    {
        SetLine(2 * op, at);
        SetLine(2 * op + 1, at);
    }

    /// <summary>Compares the fault inputs with FAULT_DETECT (EN in bits 0 to 2, POLE in 3 to 5), at a time.</summary>
    void DetectFaults(double at)
    {
        uint config = registers.Read(FaultDetect);
        if (0 == (config & 7) && !faults[0] && !faults[1] && !faults[2]) return;
        for (int n = 0; 3 > n; ++n)
        {
            bool active = 0 != (config & 1u << n) && (inputLevel?.Invoke(FaultSignal0 + n) ?? false) == (0 != (config & 8u << n));
            if (active == faults[n]) continue;
            faults[n] = active;
            // FAULTn and FAULTn_CLR.
            interruptRaw |= (active ? 1u << 9 : 1u << 12) << n;
            TakeFaults(at);
        }
    }

    /// <summary>The faults of FHn_CFG0's F2, F1, and F0 bits, from <paramref name="shift"/> on, that go on.</summary>
    bool Causes(uint config, int shift)
    {
        for (int n = 0; 3 > n; ++n)
            if (faults[n] && 0 != (config & 1u << (shift + 2 - n))) return true;
        return false;
    }

    void TakeFaults(double at)
    {
        for (int op = 0; 3 > op; ++op)
        {
            uint config = Of(op, FaultConfig);
            bool cycle = Causes(config, 1), one = Causes(config, 5);
            if (cycle && !cycleByCycle[op].Cause) Start(cycleByCycle, op, at);
            if (one && !oneShot[op].Cause) Start(oneShot, op, at);
            (cycleByCycle[op].Cause, oneShot[op].Cause) = (cycle, one);
        }
    }

    /// <summary>Starts an action (FHn_CFG0: for each line and kind, 2 bits for a timer that counts down and 2 for one that counts
    /// up): 1 holds the line low, 2 high, and 3 at the other level than it has.</summary>
    void Start(Trip[] kind, int op, double at)
    {
        bool one = kind == oneShot;
        uint actions = Of(op, FaultConfig) >> (one ? 12 : 8);
        int t = OperatorTimer(op);
        if (!CounterAt(t, PositionNow(t)).Down) actions >>= 2;
        bool? Hold(int n, uint action) => (action & 3) switch { 1 => false, 2 => true, 3 => !LineAt(n, at), _ => null };
        kind[op] = kind[op] with { On = true, A = Hold(2 * op, actions), B = Hold(2 * op + 1, actions >> 8) };
        // FHn_CBC and FHn_OST.
        interruptRaw |= (one ? 1u << 24 : 1u << 21) << op;
        SetLines(op, at);
    }

    /// <summary>Ends an action, which starts again while its fault goes on.</summary>
    void End(Trip[] kind, int op, double at)
    {
        if (!kind[op].On) return;
        kind[op].On = false;
        if (kind[op].Cause) Start(kind, op, at);
        else SetLines(op, at);
    }

    /// <summary>FHn_CFG1's CBCPULSE (bits 1 and 2) ends a cycle-by-cycle action at the timer's zero or period.</summary>
    void Refresh(int op, uint events, double at)
    {
        if (0 != (Of(op, FaultControl) >> 1 & events & 3)) End(cycleByCycle, op, at);
    }

    /// <summary>FHn_CFG1: a rising CLR_OST (bit 0) ends a one-shot action, and toggles of FORCE_CBC (bit 3) and FORCE_OST (bit 4)
    /// start one, with SW_CBC and SW_OST (FHn_CFG0 bits 0 and 4).</summary>
    void ControlFaults(int op, uint old, uint value)
    {
        uint config = Of(op, FaultConfig), toggled = old ^ value;
        if (0 != (value & ~old & 1)) End(oneShot, op, now);
        if (0 != (toggled & 8) && 0 != (config & 1)) Start(cycleByCycle, op, now);
        if (0 != (toggled & 0x10) && 0 != (config & 0x10)) Start(oneShot, op, now);
    }

    /// <summary>FHn_STATUS: the faults that go on, by the kind of action they cause (cycle by cycle in bit 0, one-shot in bit 1). It
    /// does not show an action that goes on after its fault, or that software started.</summary>
    uint FaultStatusOf(int op) => (cycleByCycle[op].Cause ? 1u : 0) | (oneShot[op].Cause ? 2u : 0);

    uint FaultEvents => (faults[0] ? 1u << 6 : 0) | (faults[1] ? 1u << 7 : 0) | (faults[2] ? 1u << 8 : 0);
}
