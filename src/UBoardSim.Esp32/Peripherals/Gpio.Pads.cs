// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 6 (IO MUX and GPIO Matrix), and a Feather ESP32-S3 TFT
// (tools/measurements/s3_pad_logic).

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>What a chip's 256 output signals carry, 64 to a word, while the simulator has no model of their peripheral: their
/// levels, and those whose peripheral does not enable the pad.</summary>
public sealed record IdleSignals(ulong[] High, ulong[] Disabled);

/// <summary>The pads that a chip's low-power system has taken, a bit for each pin: its pins, those that carry a low-power peripheral's
/// signal and not the pin controller's output, and what the controller sets for them.</summary>
public readonly record struct LowPowerPads(ulong Pins, ulong Signals, ulong Enable, ulong Output, ulong PullUps, ulong PullDowns, ulong OpenDrain,
    ulong Inputs);

/// <summary>
/// The pads between the pins and the matrix: the input enable (<see cref="ReadsInputEnable"/>), the hold that keeps a pad as it
/// is whatever the registers say (<see cref="SetHold"/>), and the levels of signals without a model (<see cref="Idle"/>).
/// </summary>
public sealed partial class Gpio
{
    /// <summary>What <see cref="DirectOutput"/> gives for an IO MUX function that puts nothing out.</summary>
    public const uint NoSignal = uint.MaxValue;

    ulong inputEnables = PinMask;
    ulong padHold, heldEnables, heldLevels, heldPullUps, heldPullDowns;
    // The pins whose matrix output, and whose output enable, GPIO_FUNCn_OUT_SEL_CFG inverts.
    ulong outputInverts, enableInverts;

    /// <summary>Whether a pad with FUN_IE (bit 9 of its IO MUX register) clear reads 0, as an ESP32-S3's, ESP32-C3's, and ESP32-C6's does.</summary>
    public bool ReadsInputEnable { get; init; }

    /// <summary>The levels of the output signals nothing models, or null to leave a pin that carries one undriven.</summary>
    public IdleSignals? Idle { get; init; }

    /// <summary>Whether what is on the pin reaches GPIO_IN, the interrupts, and the matrix.</summary>
    public bool InputEnabled(int pin) => 0 != (InputEnables & 1ul << pin);

    ulong InputEnables => 0 == lowPower.Pins ? inputEnables : inputEnables & ~lowPower.Pins | lowPower.Inputs;

    // A pad's pulls, but for a hold's.
    ulong OwnPullUps => pullUp & ~lowPower.Pins | lowPower.PullUps;

    ulong OwnPullDowns => pullDown & ~lowPower.Pins | lowPower.PullDowns;

    ulong PullUps => OwnPullUps & ~padHold | heldPullUps;

    ulong PullDowns => OwnPullDowns & ~padHold | heldPullDowns;

    // The pins that carry a peripheral's signal, not GPIO_OUT.
    ulong CarryingPins => (signalPins & ~lowPower.Pins | lowPower.Signals) & ~padHold & ~rtcEnable;

    /// <summary>The chip sleeps deeply without power for the settings of its digital pads: these are neither driven nor pulled, but for what
    /// a pad's hold keeps.</summary>
    public void LosePower()
    {
        pullUp = pullDown = digitalOutput = digitalEnable = signalPins = outputInverts = enableInverts = 0;
        Drive(Output, Enable);
        Resolve(PinMask);
    }

    LowPowerPads lowPower;

    /// <summary>Gives pins to the low-power system, whose settings their pads take instead of IO_MUX's and the matrix's. A pin that carries
    /// a low-power peripheral's signal has it from <see cref="DirectOutput"/>.</summary>
    public void SetLowPowerPads(LowPowerPads pads)
    {
        ulong oldOutput = Output, oldEnable = Enable, changed = pads.Pins | lowPower.Pins;
        lowPower = pads;
        rtcEnable = pads.Enable & ~pads.Signals & ~(pads.OpenDrain & pads.Output);
        rtcOutput = pads.Output;
        routesChanged = true;
        Drive(oldOutput, oldEnable);
        Resolve(changed);
    }

    /// <summary>The level of an input signal that no IO MUX function takes in, such as the CPUs' GPIO_IN ports: the matrix gives it
    /// whether GPIO_SIGn_IN_SEL is set or not.</summary>
    public bool MatrixSignal(int index)
    {
        uint select = FunctionInSelect[index], field = select & Matrix.InputPinMask;
        return (Matrix.PinCount > field ? PadLevel((int)field) : Matrix.ConstantHigh <= field && Matrix.ConstantLow > field) != (0 != (select & Matrix.InputInvert));
    }

    void SetInputEnable(int pin, bool on)
    {
        ulong bit = 1ul << pin;
        if (on == (0 != (inputEnables & bit))) return;
        if (0 != (lowPower.Pins & bit))
        {
            inputEnables ^= bit;
            return;
        }
        bool high = 0 != (Filtered(InputWithSignals()) & bit);
        if (!on && high) NoteEdge(pin, false);
        inputEnables ^= bit;
        if (on && high) NoteEdge(pin, true);
    }

    /// <summary>Holds the pads of <paramref name="pins"/>: each keeps its output, its output enable, and its pulls as they are
    /// until it is released, when it takes what the registers say by then.</summary>
    public void SetHold(ulong pins)
    {
        pins &= PinMask;
        if (pins == padHold) return;
        ulong oldOutput = Output, oldEnable = Enable, changed = pins ^ padHold;
        for (ulong added = pins & ~padHold; 0 != added; added &= added - 1)
        {
            int pin = BitOperations.TrailingZeroCount(added);
            ulong bit = 1ul << pin;
            bool? driven = DrivenLevel(pin);
            if (null != driven) heldEnables |= bit;
            if (true == driven) heldLevels |= bit;
            heldPullUps |= OwnPullUps & bit;
            heldPullDowns |= OwnPullDowns & bit;
        }
        padHold = pins;
        heldEnables &= pins;
        heldLevels &= pins;
        heldPullUps &= pins;
        heldPullDowns &= pins;
        routesChanged = true;
        Drive(oldOutput, oldEnable);
        Resolve(changed);
    }

    /// <summary>Notes whether <paramref name="pin"/> carries GPIO_OUT or a peripheral's signal, and how the matrix inverts it.
    /// </summary>
    void Route(int pin)
    {
        ulong bit = 1ul << pin, oldOutput = Output, oldEnable = Enable;
        uint select = FunctionOutSelect[pin];
        bool carries = Matrix.SimpleOutput != OutputSignal(pin) || null != DirectOutput?.Invoke(pin);
        ulong signals = carries ? signalPins | bit : signalPins & ~bit;
        ulong outputs = 0 != (select & 1u << Matrix.OutputInvertBit) ? outputInverts | bit : outputInverts & ~bit;
        ulong enables = 0 != (select & 1u << Matrix.OutputEnableInvertBit) ? enableInverts | bit : enableInverts & ~bit;
        routesChanged = true;
        if (signals == signalPins && outputs == outputInverts && enables == enableInverts) return;
        (signalPins, outputInverts, enableInverts) = (signals, outputs, enables);
        Drive(oldOutput, oldEnable);
        Resolve(bit);
    }

    /// <summary>The level of output signal <paramref name="signal"/>, or null if nothing says.</summary>
    bool? SignalLevel(uint signal)
    {
        if (signalSources.TryGetValue(signal, out var source)) return source();
        if (null == Idle || NoSignal == signal) return null;
        return 0 != (Idle.High[signal >> 6 & 3] & 1ul << (int)(signal & 63));
    }

    bool PeripheralEnables(uint signal) => signalEnables.TryGetValue(signal, out var enabled) ? enabled()
        : signalSources.ContainsKey(signal) || null == Idle || NoSignal == signal || 0 == (Idle.Disabled[signal >> 6 & 3] & 1ul << (int)(signal & 63));

    /// <summary>The level <paramref name="pin"/>'s pad drives, or null if it does not drive the pin: its output is not
    /// enabled, it is open drain and the level is high, or it carries an output signal that is not modeled as a level. A held
    /// pad drives what it did when the hold began, and one that the RTC GPIO controller enables follows that. An IO MUX
    /// function's signal (<see cref="DirectOutput"/>) is enabled by the peripheral; through the matrix, GPIO_OUT's bit for
    /// SIG_GPIO_OUT_IDX is enabled by GPIO_ENABLE, and a connected signal's level (see <see cref="ConnectSignal"/>) by
    /// GPIO_ENABLE when OEN_SEL is set and by the peripheral when it is clear; OEN_INV_SEL inverts the enable, and OUT_INV_SEL
    /// the level.</summary>
    public bool? DrivenLevel(int pin)
    {
        if (0 > pin || Matrix.PinCount <= pin) return null;
        ulong bit = 1ul << pin;
        if (0 != (padHold & bit)) return 0 == (heldEnables & bit) ? null : 0 != (heldLevels & bit);
        bool? level;
        if (0 == (CarryingPins & bit)) level = 0 == (Enable & bit) ? null : 0 != (Output & bit);
        else if (DirectOutput?.Invoke(pin) is uint direct) level = PeripheralEnables(direct) ? SignalLevel(direct) : null;
        else
        {
            uint signal = OutputSignal(pin);
            bool byPad = 0 != (FunctionOutSelect[pin] & 1u << Matrix.OutputEnableSelectBit), padOn = 0 != (Enable & bit);
            bool enabled = byPad ? padOn : PeripheralEnables(signal) || (padOn && padEnabledSignals.Contains(signal));
            level = enabled == (0 == (enableInverts & bit)) ? SignalLevel(signal) : null;
            if (OutputInverted(pin)) level = !level;
        }
        return true == level && OpenDrain(pin) ? null : level;
    }

    /// <summary>The pins' levels, those of the connected output signals among them.</summary>
    ulong InputWithSignals()
    {
        ulong input = Input;
        for (ulong pins = CarryingPins & ~externalMask; 0 != pins; pins &= pins - 1)
        {
            int pin = BitOperations.TrailingZeroCount(pins);
            if (DrivenLevel(pin) is not bool level) continue;
            input = level ? input | 1ul << pin : input & ~(1ul << pin);
        }
        return input;
    }

    // ------------------------------------------------------------------------------------------------ Interrupts

    // The pins with an interrupt type, and those whose status reaches the CPUs' interrupt, their NMI, and the SDIO's (INT_ENA's bits
    // 0 to 2).
    ulong typedPins;
    readonly ulong[] interruptEnables = new ulong[3];

    /// <summary>GPIO_PINn_REG: the interrupt's type and enables, and the pad's driver.</summary>
    void Configure(int pin, uint value)
    {
        ulong bit = 1ul << pin;
        // A level interrupt's status stays set when the type changes.
        if (LevelHolds(pin)) Status |= bit;
        PinConfig[pin] = value;
        for (int target = 0; interruptEnables.Length > target; ++target)
            interruptEnables[target] = 0 != (value & 1u << (13 + target)) ? interruptEnables[target] | bit : interruptEnables[target] & ~bit;
        typedPins = 0 != (value & 7 << 7) ? typedPins | bit : typedPins & ~bit;
        routesChanged = true;
        ulong openDrain = 0 != (value & 4) ? openDrainPins | bit : openDrainPins & ~bit;
        if (openDrain == openDrainPins) return;
        // A pin that a peripheral drove high and now releases keeps its charge, as one that GPIO_OUT drove does.
        if (0 < FloatingHold && 0 != (CarryingPins & bit) && true == DrivenLevel(pin)) carriedHigh = bit;
        openDrainPins = openDrain;
        Resolve(bit);
        carriedHigh = 0;
    }

    /// <summary>Whether the level that <paramref name="pin"/>'s level interrupt (type 4 low, 5 high) waits for is there.</summary>
    bool LevelHolds(int pin) => ((PinConfig[pin] >> 7) & 7) switch { 4 => !InterruptLevel(pin), 5 => InterruptLevel(pin), _ => false };

    /// <summary>GPIO_STATUS_NEXT: the level interrupts whose level is there.</summary>
    ulong LevelsNow
    {
        get
        {
            Refresh();
            ulong levels = 0;
            for (ulong pins = typedPins; 0 != pins; pins &= pins - 1)
            {
                int pin = BitOperations.TrailingZeroCount(pins);
                if (LevelHolds(pin)) levels |= 1ul << pin;
            }
            return levels;
        }
    }

    ulong StatusNow => Status | LevelsNow;

    /// <summary>The GPIO interrupt and, on a chip that names a second source, its NMI.</summary>
    public override ulong InterruptSources
    {
        get
        {
            if (0 == (interruptEnables[0] | interruptEnables[1])) return 0;
            ulong status = StatusNow;
            return (0 != (status & interruptEnables[0]) ? 1ul : 0) | (0 != (status & interruptEnables[1]) ? 2ul : 0);
        }
    }
}
