// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/gpio.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using System.Numerics;

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// Where a chip's GPIO matrix keeps its fields (ESP-IDF components/soc/&lt;chip&gt;/register/soc/gpio_reg.h and
/// include/soc/gpio_pins.h): GPIO_FUNCn_IN_SEL_CFG holds the pin in its low <see cref="InputPinBits"/> bits, the
/// inversion in the next bit, and SIG_IN_SEL (through the matrix) in the one after; <see cref="ConstantHigh"/> and
/// <see cref="ConstantLow"/> in the pin field select a constant level. GPIO_FUNCn_OUT_SEL_CFG holds the output signal
/// under <see cref="OutputSignalMask"/> and its inversion at <see cref="OutputInvertBit"/>; signal
/// <see cref="SimpleOutput"/> (SIG_GPIO_OUT_IDX) is the pin's GPIO_OUT bit. <see cref="PinCount"/> is the number of
/// pins (SOC_GPIO_PIN_COUNT).
/// </summary>
public sealed record GpioMatrixLayout(int PinCount, int InputPinBits, uint ConstantHigh, uint ConstantLow,
    uint OutputSignalMask, int OutputInvertBit, uint SimpleOutput)
{
    /// <summary>The ESP32-S3's layout: 6-bit pin field, 0x38 high and 0x3C low, 9-bit output signal. The ESP32-S2
    /// uses it too: its fields are the same, and its 47 pins are counted as 49.</summary>
    public static readonly GpioMatrixLayout Esp32S3 = new(49, 6, 0x38, 0x3C, 0x1FF, 9, 0x100);

    /// <summary>The ESP32-C3's layout (TRM chapter 5): 5-bit pin field, 0x1E high and 0x1F low, 8-bit output signal.
    /// </summary>
    public static readonly GpioMatrixLayout Esp32C3 = new(22, 5, 0x1E, 0x1F, 0xFF, 8, 0x80);

    /// <summary>The ESP32-C6's layout (TRM chapter 7): 6-bit pin field, 0x38 high and 0x3C low, 8-bit output signal.
    /// </summary>
    public static readonly GpioMatrixLayout Esp32C6 = new(31, 6, 0x38, 0x3C, 0xFF, 8, 0x80);

    /// <summary>The mask of the pin field of GPIO_FUNCn_IN_SEL_CFG.</summary>
    public uint InputPinMask => (1u << InputPinBits) - 1;

    /// <summary>GPIO_FUNCn_IN_INV_SEL.</summary>
    public uint InputInvert => 1u << InputPinBits;

    /// <summary>GPIO_SIGn_IN_SEL: the signal comes through the matrix.</summary>
    public uint InputThroughMatrix => 1u << (InputPinBits + 1);

    /// <summary>GPIO_FUNCn_OEN_SEL, the bit after the output inversion: set, GPIO_ENABLE enables the pin's output;
    /// clear, the peripheral's output enable does.</summary>
    public int OutputEnableSelectBit => OutputInvertBit + 1;

    /// <summary>GPIO_FUNCn_OEN_INV_SEL: inverts the peripheral's output enable.</summary>
    public int OutputEnableInvertBit => OutputInvertBit + 2;
}

/// <summary>
/// The GPIO matrix of up to 49 pins (the ESP32-S3's; the chip's <see cref="GpioMatrixLayout"/> gives its own count and
/// field widths): the output, enable, and input words, each pin's configuration and interrupt type, the function
/// selection tables, and the strapping register (<see cref="StrapPins"/>). A pin's input level is the level a host
/// drives on it, else its own output if it is enabled, else its pulls (a pin with both pulls reads high, and a floating
/// pin reads <see cref="FloatingHigh"/>). A pin whose GPIO_PINn_PAD_DRIVER is set is open drain: it drives low and
/// releases the pin for high. A peripheral signal reaches a pin through the matrix (GPIO_FUNCn_OUT_SEL, its output
/// enabled by GPIO_ENABLE or, with OEN_SEL clear, by the peripheral) or through an IO MUX function of the pin
/// (<see cref="DirectOutput"/>), and a pin reaches a peripheral's input through the matrix or through the IO MUX
/// (<see cref="DirectInput"/>).
/// </summary>
public sealed partial class Gpio : EspDevice
{
    public const int Pins = 49;
    const ulong PinMask = (1ul << Pins) - 1;

    /// <param name="matrix">The chip's matrix fields; null for the ESP32-S3's.</param>
    public Gpio(GpioMatrixLayout? matrix = null)
    {
        Matrix = matrix ?? GpioMatrixLayout.Esp32S3;
        FunctionInSelect = Enumerable.Repeat(Matrix.ConstantLow, 256).ToArray();
        FunctionOutSelect = Enumerable.Repeat(Matrix.SimpleOutput, Pins).ToArray();
    }

    /// <summary>Where the chip keeps the matrix's fields.</summary>
    public GpioMatrixLayout Matrix { get; }

    /// <summary>The level a pin with no pull, no output, and nothing outside driving it reads: high unless the chip
    /// says otherwise (the ESP32-C3's read low on a XIAO ESP32C3, tools/measurements/c3_pads).</summary>
    public bool FloatingHigh { get; init; } = true;

    /// <summary>Whether a pin with both pulls reads low, as an ESP32-S3's does, and not high.</summary>
    public bool PullDownWins { get; init; }

    readonly RegRam ram = new();
    /// <summary>The levels and output enables the pins are driven with: the GPIO registers', with the RTC GPIO
    /// controller's taking over the pins it enables (see <see cref="SetRtcDrive"/>).</summary>
    public ulong Output, Enable;
    public ulong Input = PinMask, Status;
    ulong digitalOutput, digitalEnable, rtcOutput, rtcEnable;
    public readonly uint[] PinConfig = new uint[Pins];
    public readonly uint[] FunctionInSelect;
    public readonly uint[] FunctionOutSelect;

    /// <summary>The bits of GPIO_STRAP that no pin of <see cref="StrapPins"/> gives.</summary>
    public uint Strap { get; init; }

    /// <summary>The pins whose levels at a reset choose how the mask ROM starts the chip, with their bits in GPIO_STRAP.</summary>
    public (int Pin, int Bit)[] StrapPins { get; init; } = [];

    // GPIO_STRAP since the last reset that sampled the pins, or null until the ROM reads it.
    uint? sampledStrap;

    /// <summary>GPIO_STRAP: the pins' levels when the ROM looks at it first, a few microseconds after the reset.</summary>
    uint SampledStrap => sampledStrap ??= StrapPins.Aggregate(Strap, (value, strap) => Level(strap.Pin) ? value | 1u << strap.Bit : value);

    /// <summary>Takes over what a reset of the chip leaves as it was: the levels from outside and, unless the reset samples the
    /// strapping pins (<paramref name="samplesStraps"/>), the held pads and GPIO_STRAP.</summary>
    internal void ContinueFrom(Gpio old, bool samplesStraps)
    {
        if (!samplesStraps) sampledStrap = old.sampledStrap;
        externalMask = old.externalMask;
        externalLevels = old.externalLevels;
        if (!samplesStraps) (padHold, heldEnables, heldLevels, heldPullUps, heldPullDowns) = (old.padHold, old.heldEnables, old.heldLevels, old.heldPullUps, old.heldPullDowns);
        if (!samplesStraps && 0 != old.lowPowerPins)
        {
            (lowPowerPins, lowPowerPullUps, lowPowerPullDowns) = (old.lowPowerPins, old.lowPowerPullUps, old.lowPowerPullDowns);
            (rtcEnable, rtcOutput) = (old.rtcEnable, old.rtcOutput);
        }
        Drive(Output, Enable);
        Resolve(PinMask);
    }

    ulong pullUp, pullDown, externalMask, externalLevels;
    // The open-drain pins (PinConfig bit 2).
    ulong openDrainPins;

    /// <summary>Called with (pin, level) for each pin whose input level changes, for the peripherals that count or
    /// sample edges.</summary>
    public Action<int, bool>? InputChanged;

    /// <summary>The level of an input signal of the GPIO matrix (GPIO_FUNCn_IN_SEL_CFG, laid out as
    /// <see cref="Matrix"/> gives: on the S3 the pin in bits 0 to 5, inverted by bit 6, through the matrix when bit 7
    /// is set, with 0x38 constant high and 0x3C constant low), and the pin it comes from (-1 for a constant); null if
    /// the signal does not come through the matrix.</summary>
    public (int Pin, bool Level)? Signal(int index)
    {
        if (0 > index || FunctionInSelect.Length <= index) return null;
        uint select = FunctionInSelect[index];
        if (0 == (select & Matrix.InputThroughMatrix)) return null;
        uint field = select & Matrix.InputPinMask;
        bool invert = 0 != (select & Matrix.InputInvert);
        if (Matrix.PinCount > field) return ((int)field, PadLevel((int)field) != invert);
        return (-1, (Matrix.ConstantHigh <= field && Matrix.ConstantLow > field) != invert);
    }

    /// <summary>A pin's level as a peripheral input reads it: what is outside drives it to, else the level of a connected
    /// output signal the pad carries (so a UART receives its own TX pin), else its pulls'. While edges are delivered, the level
    /// is the one at the edge's time. A pad whose input is not enabled reads low.</summary>
    bool PadLevel(int pin) => InputEnabled(pin) && (0 != (filteredPins & (1ul << pin)) ? 0 != (filteredLevels & (1ul << pin)) : 0 != (replayedPins & (1ul << pin)) ? 0 != (replayedLevels & (1ul << pin)) : 0 != (delivering & ~externalMask & (1ul << pin)) ? 0 != (carriedLevels & (1ul << pin)) : 0 == (externalMask & (1ul << pin)) && 0 < signalSources.Count && DrivenLevel(pin) is bool driven
        ? driven : Level(pin));

    /// <summary>Called with an input signal of the matrix just before its setting is written.</summary>
    public Action<uint>? InputRouting { get; set; }

    /// <summary>Whether the matrix inverts input signal <paramref name="index"/>.</summary>
    public bool InputInverted(int index) => 0 != (FunctionInSelect[index] & Matrix.InputInvert);

    /// <summary>The pin whose level input signal <paramref name="index"/> takes through the matrix, or -1.</summary>
    public int SignalPin(int index) => Signal(index) is (int pin, _) ? pin : -1;

    /// <summary>The pin that input signal <paramref name="index"/> comes from, through the matrix or the pin's IO MUX function, or -1.
    /// </summary>
    public int InputPin(int index) => Signal(index) is (int pin, _) ? pin : DirectInput?.Invoke((uint)index) ?? -1;

    /// <summary>Whether a pin is at the level that wakes the chip from light sleep: GPIO_PINn's WAKEUP_ENABLE (bit 10) with a level
    /// interrupt type (bits 7 to 9: 4 low, 5 high).</summary>
    public bool Wakes
    {
        get
        {
            for (ulong pins = typedPins; 0 != pins; pins &= pins - 1)
            {
                int pin = BitOperations.TrailingZeroCount(pins);
                uint type = PinConfig[pin] >> 7 & 7;
                if (0 != (PinConfig[pin] & 1u << 10) && (4 == type || 5 == type) && (5 == type) == InterruptLevel(pin)) return true;
            }
            return false;
        }
    }

    /// <summary>The peripheral output signal a pin's IO MUX function connects to it directly, bypassing the matrix (on
    /// the ESP32-C3, U0TXD on GPIO21 with MCU_SEL 0), or null for the matrix;
    /// <see cref="NoSignal"/> for a function that puts nothing out. Set by the chip.</summary>
    public Func<int, uint?>? DirectOutput
    {
        get;
        set
        {
            field = value;
            for (int pin = 0; Matrix.PinCount > pin; ++pin) Route(pin);
        }
    }

    /// <summary>The pin whose IO MUX function feeds a peripheral input signal directly when the signal does not come
    /// through the matrix (on the ESP32-C3, U0RXD from GPIO20 with MCU_SEL 0), or null. Set by the chip.</summary>
    public Func<uint, int?>? DirectInput { get; set; }

    /// <summary>
    /// The level of peripheral input signal <paramref name="index"/>: through the matrix (see <see cref="Signal"/>),
    /// else from the pin whose IO MUX function feeds it, else <paramref name="unconnected"/>.
    /// </summary>
    public bool InputSignal(uint index, bool unconnected = true)
    {
        if (Signal((int)index) is (_, bool level)) return level;
        if (DirectInput?.Invoke(index) is int pin) return PadLevel(pin);
        return unconnected;
    }

    /// <summary>Whether <paramref name="pin"/> is open drain (GPIO_PINn_PAD_DRIVER, bit 2).</summary>
    public bool OpenDrain(int pin) => 0 <= pin && Pins > pin && 0 != (openDrainPins & (1ul << pin));

    /// <summary>The output signal the matrix routes to <paramref name="pin"/> (GPIO_FUNCn_OUT_SEL).</summary>
    public uint OutputSignal(int pin) => 0 <= pin && Pins > pin ? FunctionOutSelect[pin] & Matrix.OutputSignalMask : Matrix.SimpleOutput;

    /// <summary>Whether the matrix inverts the output signal on <paramref name="pin"/> (GPIO_FUNCn_OUT_INV_SEL).
    /// </summary>
    public bool OutputInverted(int pin) => 0 <= pin && Pins > pin && 0 != (FunctionOutSelect[pin] & (1u << Matrix.OutputInvertBit));

    /// <summary>The pins whose output enable is set and to which the matrix routes output signal
    /// <paramref name="signal"/>.</summary>
    public IEnumerable<int> PinsWithSignal(uint signal)
    {
        for (int pin = 0; Matrix.PinCount > pin; ++pin)
            if (signal == OutputSignal(pin) && 0 != (Enable & (1ul << pin))) yield return pin;
    }

    /// <summary>Called with (pin, level) for each pin whose driven output changes.</summary>
    public Action<int, bool>? OutputChanged;

    /// <summary>Brings the devices up to the chip's time, before a level from outside reaches those that time it. Set by a
    /// chip whose devices can be behind it between its rounds.</summary>
    public Action? CatchUp { get; set; }

    /// <summary>Drives a pin from outside; returns whether its level changed.</summary>
    public bool SetInput(int pin, bool level)
    {
        if (Pins <= pin) return false;
        if (!collecting) CatchUp?.Invoke();
        ulong bit = 1ul << pin;
        externalMask |= bit;
        if (level) externalLevels |= bit; else externalLevels &= ~bit;
        return Resolve(bit);
    }

    /// <summary>Drives a pin from outside with a level it has had for <paramref name="age"/> seconds; returns whether its level
    /// changed.</summary>
    public bool SetInput(int pin, bool level, double age)
    {
        double? outer = reportAge;
        // A change that a reported edge caused outside the chip is as old as that edge.
        reportAge ??= age;
        try
        {
            return SetInput(pin, level);
        }
        finally
        {
            reportAge = outer;
        }
    }

    /// <summary>Stops driving a pin from outside; returns whether its level changed.</summary>
    public bool ReleaseInput(int pin)
    {
        if (Pins <= pin) return false;
        if (!collecting) CatchUp?.Invoke();
        externalMask &= ~(1ul << pin);
        return Resolve(1ul << pin);
    }

    /// <summary>An IO_MUX pad register write, after the register has its new value: its pull-up (bit 8), its pull-down (bit 7),
    /// its input enable (bit 9), and its function.</summary>
    public void SetPad(int pin, uint value)
    {
        if (Pins <= pin) return;
        ulong bit = 1ul << pin;
        pullUp = 0 != (value & (1u << 8)) ? pullUp | bit : pullUp & ~bit;
        pullDown = 0 != (value & (1u << 7)) ? pullDown | bit : pullDown & ~bit;
        if (ReadsInputEnable) SetInputEnable(pin, 0 != (value & (1u << 9)));
        Route(pin);
        Resolve(bit);
        SetPinFilter(pin, 0 != (value & (1u << 15)));
    }

    public bool Level(int pin) => Pins > pin && 0 != (Input & (1ul << pin));

    /// <summary>How many ticks of the RTC slow clock a pin that read high goes on reading high after the last pull-up or output
    /// lets it go, on the charge of the pin itself; 0 for a chip whose pins do not.</summary>
    public int FloatingHold { get; init; }

    // The pins that do so now, and when each stops; those that float, which at power-on carry no charge; and those that something on the
    // board drains at once.
    ulong heldPins, floatingPins = PinMask, drainedPins;
    ulong slowTicks;
    readonly ulong[] heldUntil = new ulong[Pins];

    /// <summary>Something on the board, such as an LED, draws a pin's level down as soon as nothing drives the pin.</summary>
    public void SetDrained(int pin) => drainedPins |= 1ul << pin;

    // The pins a peripheral drove high until the change being resolved.
    ulong carriedHigh;

    void HoldFloating(ulong floating, ulong mask)
    {
        ulong released = floating & mask & (~floatingPins & Input | carriedHigh);
        floatingPins = (floatingPins & ~mask) | (floating & mask);
        heldPins = (heldPins & (floating | ~mask)) | released;
        for (; 0 != released; released &= released - 1)
            heldUntil[BitOperations.TrailingZeroCount(released)] = slowTicks + (ulong)FloatingHold;
    }

    public override ClockDomain? Clock => 0 < FloatingHold ? ClockDomain.RtcSlow : null;

    public override bool KeepsDeadline => true;

    public override ulong? NextDeadline
    {
        get
        {
            if (0 == heldPins) return null;
            ulong first = ulong.MaxValue;
            for (ulong pins = heldPins; 0 != pins; pins &= pins - 1) first = Math.Min(first, heldUntil[BitOperations.TrailingZeroCount(pins)]);
            return first > slowTicks ? first - slowTicks : 0;
        }
    }

    public override void Tick(ulong ticks)
    {
        slowTicks += ticks;
        ulong ended = 0;
        for (ulong pins = heldPins; 0 != pins; pins &= pins - 1)
        {
            int pin = BitOperations.TrailingZeroCount(pins);
            if (heldUntil[pin] <= slowTicks) ended |= 1ul << pin;
        }
        if (0 == ended) return;
        heldPins &= ~ended;
        Resolve(ended);
    }

    ulong boardPullUps, weakBoardPullUps;

    /// <summary>Turns on or off a pull-up resistor the board puts on a pin outside the chip, stronger than the pad's
    /// pull-down: the pin reads high while nothing drives it, whatever its pulls.</summary>
    public void SetBoardPullUp(int pin, bool on)
    {
        if (Pins <= pin) return;
        ulong bit = 1ul << pin;
        boardPullUps = on ? boardPullUps | bit : boardPullUps & ~bit;
        drainedPins |= bit; // the resistor leads to the supply, which is off when it does not pull up
        Resolve(bit);
    }

    /// <summary>A pull-up resistor on the board, weaker than the pad's pull-down: the pin reads high while nothing drives it and
    /// its pull-down is off.</summary>
    public void SetWeakBoardPullUp(int pin)
    {
        weakBoardPullUps |= 1ul << pin;
        Resolve(1ul << pin);
    }

    /// <summary>The level that something outside drives a pin to, or null.</summary>
    public bool? OutsideLevel(int pin) => 0 == (externalMask & 1ul << pin) ? null : 0 != (externalLevels & 1ul << pin);

    readonly Dictionary<uint, Func<bool>> signalSources = [], signalEnables = [];
    readonly HashSet<uint> padEnabledSignals = [];

    /// <summary>Takes output signal <paramref name="signal"/>'s level from <paramref name="level"/>: a pin the matrix
    /// routes it to, with its output enabled, drives that level (inverted as GPIO_FUNCn_OUT_INV_SEL says; see
    /// <see cref="DrivenLevel"/>), and GPIO_IN reads it while nothing outside drives the pin. The signal is sampled when
    /// it is read; the peripheral reports its edges with <see cref="Report"/> while it is <see cref="Watched"/>.</summary>
    /// <param name="enabled">The peripheral's output enable of the signal; null for one that is always enabled.</param>
    /// <param name="padEnabled">GPIO_ENABLE enables the signal too, whatever OEN_SEL says.</param>
    public void ConnectSignal(uint signal, Func<bool> level, Func<bool>? enabled = null, bool padEnabled = false)
    {
        if (padEnabled) padEnabledSignals.Add(signal);
        signalSources[signal] = level;
        if (null != enabled) signalEnables[signal] = enabled;
        routesChanged = true;
    }

    // The pins to which the matrix or the IO MUX routes a peripheral's output signal.
    ulong signalPins;

    bool Resolve(ulong mask)
    {
        mask &= PinMask;
        // An open-drain pin releases the pin for high, and GPIO_OUT does not drive a pin that carries a peripheral's signal
        // (InputWithSignals adds the levels of those).
        ulong enabled = Enable & ~(openDrainPins & Output) & ~CarryingPins;
        if (0 < FloatingHold) HoldFloating(~(enabled | externalMask | PullUps | PullDowns | boardPullUps | weakBoardPullUps | drainedPins) & PinMask, mask);
        ulong passive = PullUps & ~(PullDownWins ? PullDowns : 0) | boardPullUps | weakBoardPullUps & ~PullDowns | heldPins | (FloatingHigh ? ~PullDowns : 0);
        ulong driven = (Output & enabled) | (passive & ~enabled);
        ulong levels = (externalLevels & externalMask) | (driven & ~externalMask);
        ulong changed = (Input ^ levels) & mask;
        Input = (Input & ~mask) | (levels & mask);
        bool any = 0 != changed;
        while (0 != changed)
        {
            int pin = BitOperations.TrailingZeroCount(changed);
            bool level = 0 != (Input & (1ul << pin));
            // An edge that a reported one caused outside the chip, over a wire, waits for the devices as that one does.
            if (collecting && reportAge is double age)
            {
                if (0 == (filteredPins & 1ul << pin)) NoteEdge(pin, level);
                Enqueue(age, pin, level, false);
            }
            else PassEdge(pin, level, reportAge ?? 0);
            changed &= changed - 1;
        }
        return any;
    }

    public override bool IsQuiet(uint offset, bool write) => !write;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x4: return (uint)digitalOutput;
            case 0x10: return (uint)(digitalOutput >> 32);
            case 0x20: return (uint)digitalEnable;
            case 0x2C: return (uint)(digitalEnable >> 32);
            case 0x38: return SampledStrap;
            case 0x3C: return (uint)(Filtered(InputWithSignals()) & inputEnables);
            case 0x40: return (uint)((Filtered(InputWithSignals()) & inputEnables) >> 32);
            case 0x44: return (uint)StatusNow;
            case 0x50: return (uint)(StatusNow >> 32);
            case 0x5C: case 0x60: case 0x64: return (uint)(StatusNow & interruptEnables[(offset - 0x5C) / 4]);
            case 0x68: case 0x6C: case 0x70: return (uint)((StatusNow & interruptEnables[(offset - 0x68) / 4]) >> 32);
            case 0x14C: return (uint)LevelsNow;
            case 0x150: return (uint)(LevelsNow >> 32);
            case 0x6FC: return 0x0200_6130;
        }
        if (0x74 <= offset && 0x134 >= offset) return PinConfig[(offset - 0x74) / 4];
        if (0x154 <= offset && 0x550 >= offset) return FunctionInSelect[(offset - 0x154) / 4];
        if (0x554 <= offset && 0x614 >= offset) return FunctionOutSelect[(offset - 0x554) / 4];
        return ram.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        ulong oldOutput = Output, oldEnable = Enable;
        ulong v = value;
        bool outputs = true;
        switch (offset)
        {
            case 0x4: digitalOutput = (digitalOutput & ~0xFFFF_FFFFul) | v; break;
            case 0x8: digitalOutput |= v; break;
            case 0xC: digitalOutput &= ~v; break;
            case 0x10: digitalOutput = (digitalOutput & 0xFFFF_FFFF) | ((v & (PinMask >> 32)) << 32); break;
            case 0x14: digitalOutput |= v << 32; break;
            case 0x18: digitalOutput &= ~(v << 32); break;
            case 0x20: digitalEnable = (digitalEnable & ~0xFFFF_FFFFul) | v; break;
            case 0x24: digitalEnable |= v; break;
            case 0x28: digitalEnable &= ~v; break;
            case 0x2C: digitalEnable = (digitalEnable & 0xFFFF_FFFF) | ((v & (PinMask >> 32)) << 32); break;
            case 0x30: digitalEnable |= v << 32; break;
            case 0x34: digitalEnable &= ~(v << 32); break;
            default:
                outputs = false;
                if (0x44 == offset) Status = (Status & ~0xFFFF_FFFFul) | v;
                else if (0x48 == offset) Status |= v;
                else if (0x4C == offset) Status &= ~v;
                else if (0x50 == offset) Status = (Status & 0xFFFF_FFFF) | (v << 32);
                else if (0x54 == offset) Status |= v << 32;
                else if (0x58 == offset) Status &= ~(v << 32);
                else if (0x74 <= offset && 0x134 >= offset)
                {
                    Configure((int)((offset - 0x74) / 4), value);
                }
                else if (0x154 <= offset && 0x550 >= offset)
                {
                    InputRouting?.Invoke((offset - 0x154) / 4);
                    FunctionInSelect[(offset - 0x154) / 4] = value;
                    routesChanged = true;
                }
                else if (0x554 <= offset && 0x614 >= offset)
                {
                    int pin = (int)((offset - 0x554) / 4);
                    FunctionOutSelect[pin] = value & 0xFFF;
                    Route(pin);
                }
                else ram.Set(offset, value);
                break;
        }
        if (outputs) Drive(oldOutput, oldEnable);
        return WriteEffect.None;
    }

    /// <summary>The RTC GPIO controller's output and output enable for RTC GPIO 0 to 21 (GPIO0 to GPIO21): the pins
    /// it enables follow its output.</summary>
    public void SetRtcDrive(ulong enable, ulong output)
    {
        ulong oldOutput = Output, oldEnable = Enable;
        rtcEnable = enable & 0x3F_FFFF;
        rtcOutput = output & 0x3F_FFFF;
        Drive(oldOutput, oldEnable);
    }

    void Drive(ulong oldOutput, ulong oldEnable)
    {
        ulong output = digitalOutput ^ (outputInverts & ~signalPins), enable = digitalEnable ^ (enableInverts & ~signalPins);
        output = (output & ~rtcEnable) | (rtcOutput & rtcEnable);
        enable = enable & ~lowPowerPins | rtcEnable;
        Output = (output & ~padHold) | heldLevels;
        Enable = (enable & ~padHold) | heldEnables;
        {
            ulong visible = Output & Enable, oldVisible = oldOutput & oldEnable;
            for (ulong diff = (visible ^ oldVisible) & PinMask; 0 != diff; diff &= diff - 1)
            {
                int pin = BitOperations.TrailingZeroCount(diff);
                OutputChanged?.Invoke(pin, 0 != (visible & (1ul << pin)));
            }
            Resolve((oldOutput ^ Output) | (oldEnable ^ Enable));
            // A pin that begins or ceases to drive a peripheral's signal may change its level.
            Refresh();
            for (ulong pins = (oldEnable ^ Enable) & listenedPins & ~externalMask; 0 != pins; pins &= pins - 1)
            {
                int pin = BitOperations.TrailingZeroCount(pins);
                Enqueue(0, pin, CarriedLevel(pin), true);
            }
            if (!collecting) Deliver();
        }
    }
}
