// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/gpio.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), "I/O-Ports" and
// "External Interrupts".

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>An external interrupt (INTn) and the registers that control it.</summary>
public sealed class AvrExternalInterrupt
{
    /// <summary>EICRA or EICRB, whichever holds the ISCn1:ISCn0 bits for this interrupt.</summary>
    public required int EICR { get; init; }

    public required int EIMSK { get; init; }

    public required int EIFR { get; init; }

    /// <summary>Position of the ISCn0 bit in the EICRx register.</summary>
    public required int IscOffset { get; init; }

    /// <summary>Bit index in the EIMSK and EIFR registers (0-7).</summary>
    public required int Index { get; init; }

    /// <summary>Interrupt vector word address.</summary>
    public required byte Interrupt { get; init; }

    /// <summary>
    /// Edges are detected without the I/O clock, so they wake the CPU from every sleep mode (INT3:0 on the
    /// ATmega2560). Otherwise edge detection samples the pin with the I/O clock, which every sleep mode but idle stops.
    /// </summary>
    public bool AsynchronousEdges { get; init; }
}

/// <summary>A pin change interrupt (PCINTn group) and the registers that control it.</summary>
public sealed class AvrPinChangeInterrupt
{
    /// <summary>Bit index in PCICR and PCIFR.</summary>
    public required int PCIE { get; init; }

    public required int PCICR { get; init; }

    public required int PCIFR { get; init; }

    public required int PCMSK { get; init; }

    /// <summary>Interrupt vector word address.</summary>
    public required byte PinChangeInterrupt { get; init; }

    /// <summary>The port pins that belong to this pin change group.</summary>
    public required int Mask { get; init; }

    /// <summary>Bit position in PCMSK of port pin 0.</summary>
    public required int Offset { get; init; }
}

/// <summary>A GPIO port's register addresses and interrupts.</summary>
public sealed class AvrPortConfig
{
    public required int PIN { get; init; }

    public required int DDR { get; init; }

    public required int PORT { get; init; }

    public AvrPinChangeInterrupt? PinChange { get; init; }

    /// <summary>The external interrupt on each port pin, by pin number, or null for pins without one.</summary>
    public required IReadOnlyList<AvrExternalInterrupt?> ExternalInterrupts { get; init; }

    /// <summary>
    /// The pins the port has (bits of PINx, DDRx, and PORTx); the bits of missing pins read 0 and ignore writes. Port G
    /// of the ATmega2560 has 6 pins (0x3F).
    /// </summary>
    public byte ImplementedPins { get; init; } = 0xFF;
}

/// <summary>The state of a pin as the outside world sees it.</summary>
public enum PinState { Low, High, Input, InputPullUp }

/// <summary>
/// How a function that is not the port takes over a pin, whatever DDRx, PORTx, and PUD hold: an input with its
/// pull-up (JTAG TCK, TMS, and TDI), an input without one (JTAG TDO, tri-stated), or disconnected from the port (the
/// Timer/Counter2 oscillator: no pull-up, and PINx reads 0).
/// </summary>
public enum PortFunctionOverride { None, InputPullUp, Input, Disconnected }

/// <summary>How a timer's compare output unit overrides a GPIO pin.</summary>
public enum PinOverrideMode { None, Enable, Set, Clear, Toggle }

/// <summary>Called when the port's output value or direction changes, with the new and previous output values.</summary>
public delegate void GpioListener(byte value, byte oldValue);

/// <summary>Register addresses and interrupts of the GPIO ports (ATmega328P: ports B, C, and D).</summary>
public static class AvrPortConfigs
{
    public static readonly AvrExternalInterrupt INT0 = new()
    {
        EICR = 0x69, EIMSK = 0x3D, EIFR = 0x3C, Index = 0, IscOffset = 0, Interrupt = 2,
    };

    public static readonly AvrExternalInterrupt INT1 = new()
    {
        EICR = 0x69, EIMSK = 0x3D, EIFR = 0x3C, Index = 1, IscOffset = 2, Interrupt = 4,
    };

    public static readonly AvrPinChangeInterrupt PCINT0 = new()
    {
        PCIE = 0, PCICR = 0x68, PCIFR = 0x3B, PCMSK = 0x6B, PinChangeInterrupt = 6, Mask = 0xFF, Offset = 0,
    };

    public static readonly AvrPinChangeInterrupt PCINT1 = new()
    {
        PCIE = 1, PCICR = 0x68, PCIFR = 0x3B, PCMSK = 0x6C, PinChangeInterrupt = 8, Mask = 0xFF, Offset = 0,
    };

    public static readonly AvrPinChangeInterrupt PCINT2 = new()
    {
        PCIE = 2, PCICR = 0x68, PCIFR = 0x3B, PCMSK = 0x6D, PinChangeInterrupt = 10, Mask = 0xFF, Offset = 0,
    };

    public static readonly AvrPortConfig PortA = new() { PIN = 0x20, DDR = 0x21, PORT = 0x22, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortB = new()
    {
        PIN = 0x23, DDR = 0x24, PORT = 0x25, PinChange = PCINT0, ExternalInterrupts = [],
    };

    /// <summary>Port C: PC0 to PC6 (PC6 is RESET unless RSTDISBL is programmed).</summary>
    public static readonly AvrPortConfig PortC = new()
    {
        PIN = 0x26, DDR = 0x27, PORT = 0x28, PinChange = PCINT1, ExternalInterrupts = [], ImplementedPins = 0x7F,
    };

    /// <summary>Port D: INT0 is on PD2 and INT1 on PD3.</summary>
    public static readonly AvrPortConfig PortD = new()
    {
        PIN = 0x29, DDR = 0x2A, PORT = 0x2B, PinChange = PCINT2, ExternalInterrupts = [null, null, INT0, INT1],
    };

    public static readonly AvrPortConfig PortE = new() { PIN = 0x2C, DDR = 0x2D, PORT = 0x2E, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortF = new() { PIN = 0x2F, DDR = 0x30, PORT = 0x31, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortG = new() { PIN = 0x32, DDR = 0x33, PORT = 0x34, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortH = new() { PIN = 0x100, DDR = 0x101, PORT = 0x102, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortJ = new() { PIN = 0x103, DDR = 0x104, PORT = 0x105, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortK = new() { PIN = 0x106, DDR = 0x107, PORT = 0x108, ExternalInterrupts = [] };

    public static readonly AvrPortConfig PortL = new() { PIN = 0x109, DDR = 0x10A, PORT = 0x10B, ExternalInterrupts = [] };
}

/// <summary>
/// A GPIO port: the PINx, DDRx, and PORTx registers, input pin values set from outside, the external interrupts
/// (INTn) and pin change interrupt on its pins, and timer overrides of its pins.
/// </summary>
public sealed class AvrIoPort
{
    /// <summary>ISCn1:ISCn0 sense control values.</summary>
    private enum InterruptMode { LowLevel, Change, FallingEdge, RisingEdge }

    /// <summary>Per pin, called when the pin's level changes; timers use this for external clock inputs.</summary>
    public Action<bool>?[] ExternalClockListeners { get; } = new Action<bool>?[8];

    public AvrPortConfig PortConfig { get; }

    /// <summary>Pins whose high output level is open collector (high reads as an input).</summary>
    public byte OpenCollector { get; set; }

    private readonly AvrCpu cpu;
    private readonly AvrInterruptConfig?[] externalInts;
    private readonly AvrInterruptConfig? pcint;
    private readonly List<GpioListener> listeners = [];
    private byte pinValue;

    /// <summary>The pins with a level applied from outside (<see cref="SetPin"/>); the others are unconnected.</summary>
    private byte appliedPins;
    private byte overrideMask = 0xFF;
    private byte overrideValue;

    // Peripheral overrides (USART, SPI): pins forced to be outputs or inputs whatever DDRx holds, and pins whose
    // output level the peripheral drives.
    private byte forcedOutput;
    private byte forcedInput;
    private byte peripheralMask;
    private byte peripheralValue;
    private byte lastValue;
    private byte lastDdr;
    private byte lastPin;

    /// <summary>PINx as the CPU reads it until <see cref="pinSyncedCycle"/>: the input synchronizer holds a change back,
    /// so an IN right after an OUT that changes a pin reads the old level, as the datasheet's "nop" example says and an
    /// ATtiny85 measured (tools/measurements/t85_audit).</summary>
    private byte syncPin;

    /// <summary>The changes of PINx not yet through the synchronizer, oldest first: each value and the cycle from which
    /// the CPU reads it.</summary>
    private readonly Queue<(long Cycle, byte Value)> pinChanges = new();

    public AvrIoPort(AvrCpu cpu, AvrPortConfig portConfig)
    {
        this.cpu = cpu;
        PortConfig = portConfig;
        if (!cpu.GpioPorts.Contains(this))
        {
            cpu.GpioPorts.Add(this);
        }
        cpu.GpioByPort[portConfig.PORT] = this;

        cpu.WriteHooks[portConfig.DDR] = (value, _, _, _) =>
        {
            byte portValue = cpu.Data[portConfig.PORT];
            cpu.Data[portConfig.DDR] = (byte)(value & Implemented);
            WriteGpio(portValue, EffectiveDdr);
            UpdatePinRegister(EffectiveDdr);
            return true;
        };
        cpu.WriteHooks[portConfig.PORT] = (value, _, _, _) =>
        {
            value &= Implemented;
            cpu.Data[portConfig.PORT] = value;
            UpdateModulatedPins();
            WriteGpio(value, EffectiveDdr);
            UpdatePinRegister(EffectiveDdr);
            return true;
        };
        cpu.ReadHooks[portConfig.PIN] = _ => SynchronizedPin;
        cpu.WriteHooks[portConfig.PIN] = (value, _, _, mask) =>
        {
            // Writing 1 to a PIN bit toggles the PORT bit.
            byte oldPortValue = cpu.Data[portConfig.PORT];
            byte portValue = (byte)(oldPortValue ^ (value & mask & Implemented));
            cpu.Data[portConfig.PORT] = portValue;
            UpdateModulatedPins();
            WriteGpio(portValue, EffectiveDdr);
            UpdatePinRegister(EffectiveDdr);
            return true;
        };

        // External interrupts
        var externalInterrupts = portConfig.ExternalInterrupts;
        externalInts = externalInterrupts
            .Select(externalConfig => null == externalConfig
                ? null
                : new AvrInterruptConfig
                {
                    Address = externalConfig.Interrupt,
                    FlagRegister = (ushort)externalConfig.EIFR,
                    FlagMask = (byte)(1 << externalConfig.Index),
                    EnableRegister = (ushort)externalConfig.EIMSK,
                    EnableMask = (byte)(1 << externalConfig.Index),
                })
            .ToArray();
        foreach (int eicr in externalInterrupts.Select(item => item?.EICR ?? 0).Distinct())
        {
            AttachInterruptHook(eicr);
        }
        int eimsk = externalInterrupts.FirstOrDefault(item => null != item && 0 != item.EIMSK)?.EIMSK ?? 0;
        AttachInterruptHook(eimsk, InterruptRegister.Mask);
        int eifr = externalInterrupts.FirstOrDefault(item => null != item && 0 != item.EIFR)?.EIFR ?? 0;
        AttachInterruptHook(eifr, InterruptRegister.Flag);

        // Pin change interrupts
        var pinChange = portConfig.PinChange;
        pcint = null == pinChange
            ? null
            : new AvrInterruptConfig
            {
                Address = pinChange.PinChangeInterrupt,
                FlagRegister = (ushort)pinChange.PCIFR,
                FlagMask = (byte)(1 << pinChange.PCIE),
                EnableRegister = (ushort)pinChange.PCICR,
                EnableMask = (byte)(1 << pinChange.PCIE),
            };
        if (null != pinChange)
        {
            int pcifr = pinChange.PCIFR;
            int pcmsk = pinChange.PCMSK;
            // GIFR holds both INTF0 and PCIF on the ATtiny25/45/85: the external interrupt's hook runs too.
            var sharedFlagHook = cpu.WriteHooks[pcifr];
            cpu.WriteHooks[pcifr] = (value, oldValue, address, mask) =>
            {
                sharedFlagHook?.Invoke(value, oldValue, address, mask);
                foreach (var gpio in cpu.GpioPorts)
                {
                    if (null != gpio.pcint)
                    {
                        cpu.ClearInterruptByFlag(gpio.pcint, value);
                    }
                }
                return true;
            };
            cpu.WriteHooks[pcmsk] = (value, _, _, _) =>
            {
                cpu.Data[pcmsk] = value;
                foreach (var gpio in cpu.GpioPorts)
                {
                    if (null != gpio.pcint)
                    {
                        cpu.UpdateInterruptEnable(gpio.pcint, value);
                    }
                }
                return true;
            };
        }
    }

    /// <summary>
    /// Sets PORTx and DDRx to 0 (every pin an input without pull-up) and releases timer overrides, as a reset does.
    /// Listeners are told if the outputs change. Levels applied from outside are kept.
    /// </summary>
    public void Reset()
    {
        foreach (var outputs in compareOutputs)
        {
            outputs.Clear();
        }
        overrideMask = 0xFF;
        overrideValue = 0;
        forcedOutput = 0;
        forcedInput = 0;
        functionPullUps = 0;
        functionNoPullUps = 0;
        functionDisconnected = 0;
        peripheralMask = 0;
        peripheralValue = 0;
        digitalInputDisabled = 0;
        cpu.Data[PortConfig.PORT] = 0;
        cpu.Data[PortConfig.DDR] = 0;
        WriteGpio(0, 0);
        UpdatePinRegister(0);
    }

    public void AddListener(GpioListener listener) => listeners.Add(listener);

    /// <summary>The pins that exist as port pins now: the implemented pins less those that a fuse gives to another
    /// function (<see cref="SetPinUnavailable"/>).</summary>
    private byte Implemented => (byte)(PortConfig.ImplementedPins & ~unavailablePins);

    private byte unavailablePins;

    /// <summary>
    /// Makes pin <paramref name="pin"/> a port pin or not: the RESET pin while RSTDISBL is unprogrammed is not one, so
    /// its DDRx, PORTx, and PINx bits read 0 (datasheet "Alternate Functions of Port C", PC6) and writes leave them 0.
    /// The pin is disconnected from the port, as an input. A board calls this; a port reset keeps it.
    /// </summary>
    public void SetPinUnavailable(int pin, bool unavailable)
    {
        byte pinMask = (byte)(1 << pin);
        unavailablePins = (byte)(unavailable ? unavailablePins | pinMask : unavailablePins & ~pinMask);
        SetPortFunctionOverride(pin, unavailable ? PortFunctionOverride.Disconnected : PortFunctionOverride.None);
        if (unavailable)
        {
            cpu.Data[PortConfig.DDR] &= (byte)~pinMask;
            cpu.Data[PortConfig.PORT] &= (byte)~pinMask;
            WriteGpio(cpu.Data[PortConfig.PORT], EffectiveDdr);
            UpdatePinRegister(EffectiveDdr);
        }
    }

    /// <summary>Tells the listeners that the pin states may have changed because MCUCR.PUD changed, and reads the
    /// unconnected input pins again.</summary>
    public void RefreshPullUps()
    {
        UpdatePinRegister(EffectiveDdr);
        foreach (var listener in listeners.ToArray())
        {
            listener(lastValue, lastValue);
        }
    }

    public void RemoveListener(GpioListener listener) => listeners.RemoveAll(l => l == listener);

    /// <summary>
    /// The state of pin <paramref name="index"/> (0-7): Low or High for an output pin, Input for an input pin, and
    /// InputPullUp for an input pin with its internal pull-up resistor enabled.
    /// </summary>
    public PinState GetPinState(int index)
    {
        byte ddr = EffectiveDdr;
        int bitMask = 1 << index;
        var openState = 0 != (PullUps & bitMask) ? PinState.InputPullUp : PinState.Input;
        var highValue = 0 != (OpenCollector & bitMask) ? openState : PinState.High;
        if (0 != (ddr & bitMask))
        {
            return 0 != (lastValue & bitMask) ? highValue : PinState.Low;
        }
        return openState;
    }

    /// <summary>Sets the level applied to pin <paramref name="index"/> from outside; reading PINx returns it while the
    /// pin is an input.</summary>
    public void SetPin(int index, bool value)
    {
        int bitMask = 1 << index;
        appliedPins |= (byte)bitMask;
        pinValue &= (byte)~bitMask;
        if (value)
        {
            pinValue |= (byte)bitMask;
        }
        UpdatePinRegister(EffectiveDdr);
    }

    /// <summary>
    /// Stops applying a level to pin <paramref name="index"/> from outside, as when nothing drives the wire. An
    /// unconnected input reads 1 with its pull-up enabled and 0 without it (a floating CMOS input has no defined
    /// level; the simulator reads it as 0).
    /// </summary>
    public void ReleasePin(int index)
    {
        appliedPins &= (byte)~(1 << index);
        UpdatePinRegister(EffectiveDdr);
    }

    /// <summary>The level of pin <paramref name="index"/> as the PINx register reads it.</summary>
    public bool PinLevel(int index) => 0 != (cpu.Data[PortConfig.PIN] & (1 << index));

    /// <summary>
    /// Raised when the level of a pin, as the PINx register reads it, changes: with the pin number and the new level.
    /// This is the level on the wire, whether the microcontroller or a part drives it.
    /// </summary>
    public event Action<int, bool>? PinChanged;

    /// <summary>
    /// Used by peripherals that take over a pin (USART, SPI). <paramref name="output"/> true makes the pin an output
    /// and false an input, whatever DDRx holds; null gives the direction back to DDRx. <paramref name="level"/> sets
    /// the level the pin drives while it is an output; null gives the level back to PORTx (and the timers).
    /// </summary>
    public void PeripheralOverridePin(int pin, bool? output, bool? level)
    {
        byte pinMask = (byte)(1 << pin);
        forcedOutput = (byte)(true == output ? forcedOutput | pinMask : forcedOutput & ~pinMask);
        forcedInput = (byte)(false == output ? forcedInput | pinMask : forcedInput & ~pinMask);
        peripheralMask = (byte)(null != level ? peripheralMask | pinMask : peripheralMask & ~pinMask);
        peripheralValue = (byte)(true == level ? peripheralValue | pinMask : peripheralValue & ~pinMask);
        WriteGpio(cpu.Data[PortConfig.PORT], EffectiveDdr);
        UpdatePinRegister(EffectiveDdr);
    }

    // Pins taken over by another function (PortFunctionOverride): with their pull-up forced on, and disconnected.
    private byte functionPullUps;
    private byte functionNoPullUps;
    private byte functionDisconnected;

    /// <summary>Takes pin <paramref name="pin"/> from the port for another function, or gives it back
    /// (<see cref="PortFunctionOverride.None"/>).</summary>
    public void SetPortFunctionOverride(int pin, PortFunctionOverride mode)
    {
        byte pinMask = (byte)(1 << pin);
        functionPullUps = (byte)(PortFunctionOverride.InputPullUp == mode
            ? functionPullUps | pinMask
            : functionPullUps & ~pinMask);
        functionNoPullUps = (byte)(PortFunctionOverride.None != mode && PortFunctionOverride.InputPullUp != mode
            ? functionNoPullUps | pinMask
            : functionNoPullUps & ~pinMask);
        functionDisconnected = (byte)(PortFunctionOverride.Disconnected == mode
            ? functionDisconnected | pinMask
            : functionDisconnected & ~pinMask);
        PeripheralOverridePin(pin, PortFunctionOverride.None == mode ? null : false, null);
    }

    /// <summary>DDRx with the peripheral direction overrides applied.</summary>
    private byte EffectiveDdr => (byte)((cpu.Data[PortConfig.DDR] & ~forcedInput) | forcedOutput);

    /// <summary>
    /// Raised when a timer's compare output unit takes over, changes, or releases a pin, with the pin number and the
    /// override. A user interface can use it to show which pins a timer drives; the tests use it to check timers.
    /// </summary>
    public event Action<int, PinOverrideMode>? TimerOverridden;

    /// <summary>The level of each compare output (OCnx) that overrides a pin, by pin, keyed by the timer.</summary>
    private readonly Dictionary<object, bool>[] compareOutputs =
        Enumerable.Range(0, 8).Select(_ => new Dictionary<object, bool>()).ToArray();

    private static readonly object DefaultCompareOutput = new();

    /// <summary>
    /// Used by the timer compare output units to override GPIO pins; programs do not call this.
    /// <paramref name="source"/> is the timer (null for one source). When two compare outputs override the same pin
    /// (OC0A and OC1C on PB7 of the ATmega2560), the output compare modulator combines them: with PORTx of the pin 0,
    /// the pin is the logical AND of the two outputs, and with 1, the OR.
    /// </summary>
    public void TimerOverridePin(int pin, PinOverrideMode mode, object? source = null)
    {
        TimerOverridden?.Invoke(pin, mode);
        source ??= DefaultCompareOutput;
        var outputs = compareOutputs[pin];
        int pinMask = 1 << pin;
        switch (mode)
        {
            case PinOverrideMode.None:
                outputs.Remove(source);
                break;
            case PinOverrideMode.Enable:
                outputs[source] = 0 != (cpu.Data[PortConfig.PORT] & pinMask);
                break;
            case PinOverrideMode.Set:
                outputs[source] = true;
                break;
            case PinOverrideMode.Clear:
                outputs[source] = false;
                break;
            case PinOverrideMode.Toggle:
                outputs[source] = !outputs.GetValueOrDefault(source);
                break;
        }
        UpdateCompareOutputs(pin);
        WriteGpio(cpu.Data[PortConfig.PORT], EffectiveDdr);
        UpdatePinRegister(EffectiveDdr);
    }

    /// <summary>Sets the override of pin <paramref name="pin"/> from the compare outputs that drive it.</summary>
    private void UpdateCompareOutputs(int pin)
    {
        var outputs = compareOutputs[pin];
        int pinMask = 1 << pin;
        bool level;
        switch (outputs.Count)
        {
            case 0:
                overrideMask |= (byte)pinMask;
                overrideValue &= (byte)~pinMask;
                return;
            case 1:
                level = outputs.Values.First();
                break;
            default:
                // The output compare modulator: PORTx selects the modulation type.
                level = 0 != (cpu.Data[PortConfig.PORT] & pinMask)
                    ? outputs.Values.Any(value => value)
                    : outputs.Values.All(value => value);
                break;
        }
        overrideMask &= (byte)~pinMask;
        overrideValue = (byte)(level ? overrideValue | pinMask : overrideValue & ~pinMask);
    }

    /// <summary>Applies a PORTx change to the modulated pins, where PORTx selects AND or OR.</summary>
    private void UpdateModulatedPins()
    {
        for (int pin = 0; 8 > pin; ++pin)
        {
            if (1 < compareOutputs[pin].Count)
            {
                UpdateCompareOutputs(pin);
            }
        }
    }

    /// <summary>The pins whose digital input buffer is disabled (DIDR0, DIDR1): their PINx bits read 0.</summary>
    private byte digitalInputDisabled;

    /// <summary>
    /// Disables or enables the digital input buffer of pin <paramref name="pin"/>, for the DIDR0 and DIDR1 registers:
    /// while it is disabled, the pin's PINx bit always reads 0 (datasheet DIDR0 and DIDR1 descriptions).
    /// </summary>
    public void SetDigitalInputDisabled(int pin, bool disabled)
    {
        byte pinMask = (byte)(1 << pin);
        digitalInputDisabled = (byte)(disabled ? digitalInputDisabled | pinMask : digitalInputDisabled & ~pinMask);
        UpdatePinRegister(EffectiveDdr);
    }

    /// <summary>The pins whose pull-up is on: PORTx set with PUD clear, or forced on by another function.</summary>
    private byte PullUps => (byte)(((cpu.PullUpsDisabled ? 0 : cpu.Data[PortConfig.PORT]) & ~functionNoPullUps)
        | functionPullUps);

    /// <summary>The cycles after a pin changes before an IN or SBIS reads the change.</summary>
    private const int PinSyncCycles = 2;

    /// <summary>PINx as the CPU reads it, through the input synchronizer.</summary>
    private byte SynchronizedPin
    {
        get
        {
            // A change from before the cycle count restarted (a reset or power-on) is through as well.
            while (0 < pinChanges.Count
                   && (cpu.Cycles >= pinChanges.Peek().Cycle || pinChanges.Peek().Cycle > cpu.Cycles + PinSyncCycles))
            {
                syncPin = pinChanges.Dequeue().Value;
            }
            return 0 == pinChanges.Count ? cpu.Data[PortConfig.PIN] : syncPin;
        }
    }

    private void UpdatePinRegister(byte ddr)
    {
        // An input pin reads the level applied to it, or, if nothing is applied, its pull-up (PORTx set, PUD clear).
        byte pullUps = PullUps;
        byte inputLevels = (byte)((pinValue & appliedPins) | (pullUps & ~appliedPins));
        byte newPin = (byte)(((inputLevels & ~ddr) | (lastValue & ddr)) & ~digitalInputDisabled
            & ~functionDisconnected & Implemented);
        if (newPin != cpu.Data[PortConfig.PIN])
        {
            if (0 == pinChanges.Count)
            {
                syncPin = cpu.Data[PortConfig.PIN];
            }
            pinChanges.Enqueue((cpu.Cycles + PinSyncCycles, newPin));
        }
        cpu.Data[PortConfig.PIN] = newPin;
        byte changed = (byte)(lastPin ^ newPin);
        // Recorded before the listeners run, so a listener that changes another pin of this port (SPI slave mode
        // sets MISO when SS changes) is not told about this change again.
        lastPin = newPin;
        for (int index = 0; index < 8; ++index)
        {
            int mask = 1 << index;
            // Skip a pin that a listener has changed again: that change was reported when it happened.
            if (0 != (changed & mask) && (lastPin & mask) == (newPin & mask))
            {
                bool value = 0 != (newPin & (1 << index));
                ToggleInterrupt(index, value);
                ExternalClockListeners[index]?.Invoke(value);
                PinChanged?.Invoke(index, value);
            }
        }
    }

    private void ToggleInterrupt(int pin, bool risingEdge)
    {
        var externalInterrupts = PortConfig.ExternalInterrupts;
        var pinChange = PortConfig.PinChange;
        var externalConfig = pin < externalInterrupts.Count ? externalInterrupts[pin] : null;
        var external = pin < externalInts.Length ? externalInts[pin] : null;
        if (null != external && null != externalConfig)
        {
            var configuration = (InterruptMode)((cpu.Data[externalConfig.EICR] >> externalConfig.IscOffset) & 0x3);
            if (InterruptMode.LowLevel == configuration)
            {
                // The low level interrupt has no flag; it is requested while the pin is low and INTn is enabled.
                if (0 != (cpu.Data[externalConfig.EIMSK] & (1 << externalConfig.Index)))
                {
                    external.Constant = true;
                    if (!risingEdge)
                    {
                        cpu.QueueInterrupt(external);
                    }
                    else
                    {
                        cpu.ClearInterrupt(external, false);
                    }
                }
            }
            else
            {
                // An edge sets INTFn whatever EIMSK holds; the interrupt is taken only if INTn is enabled (datasheet
                // EICRA and EIFR descriptions).
                // Synchronous edge detection needs the I/O clock, which every sleep mode but idle stops.
                external.Constant = false;
                bool edge = InterruptMode.Change == configuration
                    || (InterruptMode.RisingEdge == configuration ? risingEdge : !risingEdge);
                if (edge && (externalConfig.AsynchronousEdges || !cpu.IsFrozen(ClockDomain.Io)))
                {
                    cpu.SetInterruptFlag(external);
                }
            }
        }

        if (null != pinChange && null != pcint && 0 != (pinChange.Mask & (1 << pin)))
        {
            if (0 != (cpu.Data[pinChange.PCMSK] & (1 << (pin + pinChange.Offset))))
            {
                cpu.SetInterruptFlag(pcint);
            }
        }
    }

    private enum InterruptRegister { Other, Mask, Flag }

    private void AttachInterruptHook(int register, InterruptRegister registerType = InterruptRegister.Other)
    {
        if (0 == register)
        {
            return;
        }

        cpu.WriteHooks[register] = (value, _, _, _) =>
        {
            if (InterruptRegister.Flag != registerType)
            {
                cpu.Data[register] = value;
            }
            foreach (var gpio in cpu.GpioPorts)
            {
                foreach (var external in gpio.externalInts)
                {
                    if (null != external && InterruptRegister.Mask == registerType)
                    {
                        cpu.UpdateInterruptEnable(external, value);
                    }
                    if (null != external && !external.Constant && InterruptRegister.Flag == registerType)
                    {
                        cpu.ClearInterruptByFlag(external, value);
                    }
                }

                gpio.CheckExternalInterrupts();
            }

            return true;
        };
    }

    /// <summary>
    /// After a write to EICRx or EIMSK: requests each low level interrupt that is enabled while its pin is low, and
    /// withdraws a low level request that no longer holds (the pin high, INTn disabled, or the sense control changed to
    /// an edge), which would otherwise stay pending.
    /// </summary>
    private void CheckExternalInterrupts()
    {
        var externalInterrupts = PortConfig.ExternalInterrupts;
        for (int pin = 0; pin < 8 && pin < externalInterrupts.Count; ++pin)
        {
            var externalConfig = externalInterrupts[pin];
            var external = pin < externalInts.Length ? externalInts[pin] : null;
            if (null == externalConfig || null == external)
            {
                continue;
            }
            bool pinLow = 0 == (lastPin & (1 << pin));
            bool enabled = 0 != (cpu.Data[externalConfig.EIMSK] & (1 << externalConfig.Index));
            var configuration = (InterruptMode)((cpu.Data[externalConfig.EICR] >> externalConfig.IscOffset) & 0x3);
            if (InterruptMode.LowLevel == configuration && enabled && pinLow)
            {
                external.Constant = true;
                cpu.QueueInterrupt(external);
            }
            else if (external.Constant)
            {
                external.Constant = false;
                cpu.ClearInterrupt(external, false);
            }
        }
    }

    private void WriteGpio(byte value, byte ddr)
    {
        byte driven = (byte)((value & overrideMask) | overrideValue);
        driven = (byte)((driven & ~peripheralMask) | (peripheralValue & peripheralMask));
        byte newValue = (byte)((driven & ddr) | (value & ~ddr));
        byte prevValue = lastValue;
        if (newValue != prevValue || ddr != lastDdr)
        {
            lastValue = newValue;
            lastDdr = ddr;
            // The pin levels first, so a part that reacts to the new drive sees the lines as they now are.
            UpdatePinRegister(ddr);
            foreach (var listener in listeners.ToArray())
            {
                listener(newValue, prevValue);
            }
        }
    }
}
