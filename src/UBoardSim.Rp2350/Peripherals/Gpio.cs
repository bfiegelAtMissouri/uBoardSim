// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 9 (GPIO: IO_BANK0 and its pad controls); pico-sdk
// src/rp2350/hardware_regs (io_bank0.h, pads_bank0.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The user GPIOs (30 on the QFN60 RP2350A, 48 on the QFN80 RP2350B): the SIO output and output-enable registers
/// (written by SIO or by the GPIO coprocessor), each pin's function select and overrides (IO_BANK0 GPIOn_CTRL), the
/// pad controls (PADS_BANK0) with their input enable and isolation latch, levels driven from outside
/// (<see cref="Drive"/>), and the edge and level interrupts to each core. A pin's level is its output when its output
/// is enabled, else what drives it from outside, else its pull (low when it has none). While a pad's ISO bit is set
/// its output and output enable stay as they were when ISO was set (both 0 after reset). The peripheral functions
/// drive through <see cref="FunctionOutput"/>; without it, only the UART TX pins drive: high, as an idle line.
/// </summary>
public sealed class Gpio : IPinBank
{
    public const int MaxPins = 48;
    public const uint FunctionUart = 2, FunctionSio = 5, FunctionUartAux = 11;
    static readonly int[] UartTxPins = [0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44];
    static readonly int[] UartAuxTxPins = [2, 6, 10, 14, 18, 22, 26, 30, 34, 38, 42, 46];

    public int Pins { get; }
    /// <summary>SIO's output and output enable registers: GPIO 0 to 47, and at 56 to 63 the USB and QSPI pins (see
    /// <see cref="QspiBank"/>).</summary>
    public ulong SioOut, SioOutputEnable;

    /// <summary>The bits of <see cref="SioOut"/> and <see cref="SioOutputEnable"/> that exist.</summary>
    public const ulong SioPins = 0xFF00_FFFF_FFFF_FFFF;
    public readonly uint[] Control = Enumerable.Repeat(0x1Fu, MaxPins).ToArray();
    public readonly uint[] Pad = Enumerable.Repeat(0x116u, MaxPins).ToArray();
    readonly bool?[] external = new bool?[MaxPins];
    readonly (bool Output, bool Enable)[] isolated = new (bool, bool)[MaxPins];
    ulong levels;
    readonly uint[] edges = new uint[6];
    public readonly uint[][] InterruptEnable = [new uint[6], new uint[6]];
    public readonly uint[][] InterruptForce = [new uint[6], new uint[6]];

    public Gpio(int pins = 30) => Pins = pins;

    /// <summary>The pins that the Non-secure state reaches (ACCESSCTRL's GPIO_NSMASK0 and GPIO_NSMASK1), whose interrupts go to
    /// IO_IRQ_BANK0_NS.</summary>
    public ulong NonSecurePins { get; private set; }

    Func<uint, bool>? nonSecureMayUse;

    /// <summary>Takes a change of ACCESSCTRL: the Non-secure state's pins, and which peripherals (by their permission
    /// register) it may use. A pin of the Non-secure state that has a Secure peripheral selected changes to the null
    /// function (datasheet section 10.6.1).</summary>
    public void ApplySecurity(ulong pins, Func<uint, bool> mayUse)
    {
        NonSecurePins = pins & ((1UL << Pins) - 1);
        nonSecureMayUse = mayUse;
        ulong changed = 0;
        for (ulong rest = NonSecurePins; 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            uint allowed = AllowedControl(pin, Control[pin]);
            if (allowed == Control[pin]) continue;
            Control[pin] = allowed;
            changed |= 1UL << pin;
        }
        if (0 != changed) Update(changed);
    }

    /// <summary><paramref name="control"/> for a pin, with the null function in place of one it may not select.</summary>
    uint AllowedControl(int pin, uint control)
    {
        const uint nullFunction = 0x1F;
        return 0 == (NonSecurePins & 1UL << pin) || PeripheralPermissions(pin, control & nullFunction) is not uint register
            || true == nonSecureMayUse?.Invoke(register) ? control : control | nullFunction;
    }

    /// <summary>The ACCESSCTRL register of the peripheral behind a pin's function (datasheet table 677). Null for SIO, and for
    /// F9's trace, clock, and QMI signals, of which the data sheet does not say whether the rule holds.</summary>
    static uint? PeripheralPermissions(int pin, uint function)
    {
        const uint hstx = 0x80, spi0 = 0x90, uart0 = 0xA0, i2c0 = 0x84, pwm = 0x8C, pio0 = 0x4C, usb = 0x48;
        uint number = (uint)pin;
        return function switch
        {
            0 => hstx,
            1 => spi0 + 4 * (number / 8 & 1),
            FunctionUart or FunctionUartAux => uart0 + 4 * ((number + 4) / 8 & 1),
            3 => i2c0 + 4 * (number / 2 & 1),
            4 => pwm,
            6 or 7 or 8 => pio0 + 4 * (function - 6),
            10 => usb,
            _ => null,
        };
    }

    /// <summary>The bits of an interrupt register (four for each of eight pins) that belong to the Non-secure state's pins.
    /// </summary>
    uint NonSecureInterruptBits(int register)
    {
        uint bits = 0;
        for (int i = 0; 8 > i; ++i)
            if (0 != (NonSecurePins >> (8 * register + i) & 1)) bits |= 0xFu << (4 * i);
        return bits;
    }

    int IPinBank.Count => Pins;

    public ulong CycleCount { get; set; }

    public uint Function(int pin) => Control[pin] & 0x1F;

    /// <summary>The pins whose changes <see cref="PinChanged"/> needs as they happen (all of them unless set).
    /// </summary>
    public ulong PinWatchMask { get; set; } = ulong.MaxValue;

    public ulong WatchedPins
    {
        get
        {
            ulong watched = watchers.Mask | (null != PinChanged ? PinWatchMask : 0);
            foreach (var registers in InterruptEnable)
                foreach (uint value in registers)
                    if (0 != value) return ulong.MaxValue;
            return watched;
        }
    }

    /// <summary>The output and output enable of the peripheral function selected on a pin, given the pin and the
    /// function number; null for a function that does not drive the pin.</summary>
    public Func<int, uint, (bool Output, bool Enable)?>? FunctionOutput { get; set; }

    /// <summary>Called when a pin's level changes, with the pin and its new level.</summary>
    public Action<int, bool>? PinChanged { get; set; }

    /// <summary>Called when a pad starts or stops driving its pin and the pin's level stays: an open-drain output that lets its line go
    /// changes nothing until the circuit has answered.</summary>
    public Action<int>? PadChanged { get; set; }

    public void Reset()
    {
        SioOut = SioOutputEnable = 0;
        Array.Fill(Control, 0x1Fu);
        Array.Fill(Pad, 0x116u);
        Array.Clear(isolated);
        Array.Clear(edges);
        foreach (var registers in InterruptEnable) Array.Clear(registers);
        foreach (var registers in InterruptForce) Array.Clear(registers);
        Update();
    }

    /// <summary>Drives pin <paramref name="pin"/> from outside: high, low, or (null) not at all.</summary>
    public void Drive(int pin, bool? level)
    {
        external[pin] = level;
        Update();
    }

    public bool IsDriven(int pin) => null != external[pin];

    (bool Output, bool Enable) PeripheralOutput(int pin)
    {
        uint function = Control[pin] & 0x1F;
        ulong bit = 1UL << pin;
        if (FunctionSio == function) return (0 != (SioOut & bit), 0 != (SioOutputEnable & bit));
        if (FunctionOutput?.Invoke(pin, function) is { } driven) return driven;
        if (FunctionUart == function && UartTxPins.Contains(pin)) return (true, true);
        if (FunctionUartAux == function && UartAuxTxPins.Contains(pin)) return (true, true);
        return (false, false);
    }

    /// <summary>The output and output enable after the CTRL overrides, the pad's output disable, and isolation.
    /// </summary>
    public (bool Output, bool Enable) PadOutput(int pin)
    {
        if (0 != (Pad[pin] & 0x100)) return isolated[pin];
        return Unisolated(pin);
    }

    (bool Output, bool Enable) Unisolated(int pin)
    {
        var (output, enable) = PeripheralOutput(pin);
        uint control = Control[pin];
        output = ((control >> 12) & 3) switch { 0 => output, 1 => !output, 2 => false, _ => true };
        enable = ((control >> 14) & 3) switch { 0 => enable, 1 => !enable, 2 => false, _ => true };
        if (0 != (Pad[pin] & 0x80)) enable = false;
        return (output, enable);
    }

    /// <summary>Writes a pad register, latching the output when ISO is set.</summary>
    public void WritePad(int pin, uint value)
    {
        if (0 == (Pad[pin] & 0x100) && 0 != (value & 0x100)) isolated[pin] = Unisolated(pin);
        Pad[pin] = value & 0x1FF;
        Update();
    }

    public bool Level(int pin)
    {
        var (output, enable) = PadOutput(pin);
        return enable ? output : UndrivenLevel(pin);
    }

    /// <summary>The level of a pin that its pad does not drive.</summary>
    bool UndrivenLevel(int pin)
    {
        if (external[pin] is bool driven) return driven;
        // Both pulls enabled make a bus keeper, which holds the pad's last level.
        const uint pullUp = 8, bothPulls = 0xC;
        if (bothPulls == (Pad[pin] & bothPulls)) return 0 != (levels >> pin & 1);
        return 0 != (Pad[pin] & pullUp);
    }

    /// <summary>The input to the peripherals and SIO, after INOVER, while the pad's input is enabled.</summary>
    public bool Input(int pin) => InputFromLevel(pin, Level(pin));

    /// <summary>The signal the interrupts take: the pad's input, while it is enabled, after IRQOVER. INOVER does not reach
    /// it, and setting IRQOVER makes edges (both measured on a Pico 2 W, tools/measurements/rp2350_shared).</summary>
    bool InterruptSignal(int pin, bool level)
    {
        level = 0 != (Pad[pin] & 0x40) && level;
        return ((Control[pin] >> 28) & 3) switch { 0 => level, 1 => !level, 2 => false, _ => true };
    }

    /// <summary>The signal the interrupts take from a pin now.</summary>
    public bool InterruptSignal(int pin) => InterruptSignal(pin, Level(pin));

    bool InputFromLevel(int pin, bool level)
    {
        level = 0 != (Pad[pin] & 0x40) && level;
        return ((Control[pin] >> 16) & 3) switch { 0 => level, 1 => !level, 2 => false, _ => true };
    }

    readonly InputHistory history = new();

    public void RecordInputs(ulong mask)
    {
        ulong now = 0;
        for (ulong rest = mask & ((1UL << Pins) - 1); 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            if (Input(pin)) now |= 1UL << pin;
        }
        history.Record(CycleCount, WithoutPwm(mask), now);
        watchers.Notify(mask);
    }

    public ulong InputsAt(ulong cycle, ulong current) => history.At(cycle, current);

    /// <summary><paramref name="mask"/> without the pins whose function is PWM. A PWM output's level follows from the
    /// cycle it is read in, and its edges are not recorded as they happen, so the synchronizers pass it on as it is
    /// in the cycle they are read.</summary>
    ulong WithoutPwm(ulong mask)
    {
        ulong kept = mask;
        for (ulong rest = mask & ((1UL << Pins) - 1); 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            if (Pwm.Function == (Control[pin] & 0x1F)) kept &= ~(1UL << pin);
        }
        return kept;
    }

    public ulong LastInputChange => history.LastChange;

    readonly PinWatchers watchers = new();

    public void Watch(object watcher, ulong mask, Action changed) => watchers.Set(watcher, mask, changed);

    /// <summary>The inputs as a core reads them in cycle <see cref="CycleCount"/>, by SIO or the GPIO coprocessor: through the
    /// 2-cycle input synchronizer, except for the pins of <see cref="SynchronizerBypass"/>.</summary>
    public ulong SynchronizedInputBits
    {
        get
        {
            ulong current = InputBits;
            if (history.LastChange + 2 <= CycleCount) return current;
            ulong delayed = history.At(2 <= CycleCount ? CycleCount - 2 : 0, current), bypass = SynchronizerBypass?.Invoke() ?? 0;
            return (current & bypass) | (delayed & ~bypass);
        }
    }

    /// <summary>The pins of SYSCFG's PROC_IN_SYNC_BYPASS and PROC_IN_SYNC_BYPASS_HI.</summary>
    public Func<ulong>? SynchronizerBypass { get; set; }

    public ulong InputBits
    {
        get
        {
            ulong bits = 0;
            for (int pin = 0; Pins > pin; ++pin)
                if (Input(pin)) bits |= 1UL << pin;
            return bits;
        }
    }

    /// <summary>Recomputes the levels, latches edges, and reports changes.</summary>
    public void Update() => Update(ulong.MaxValue);

    /// <summary>Recomputes the levels of the pins in <paramref name="mask"/> only.</summary>
    public void Update(ulong mask)
    {
        ulong driven = drivenPads & ~(ulong)mask;
        ulong now = levels & ~mask, inputs = 0, signals = interruptSignals & ~mask;
        for (ulong rest = mask & ((1UL << Pins) - 1); 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            var (output, enable) = PadOutput(pin);
            bool level = enable ? output : UndrivenLevel(pin);
            if (enable) driven |= 1UL << pin;
            if (level) now |= 1UL << pin;
            if (InputFromLevel(pin, level)) inputs |= 1UL << pin;
            if (InterruptSignal(pin, level)) signals |= 1UL << pin;
        }
        history.Record(CycleCount, WithoutPwm(mask), inputs);
        LatchEdges(signals);
        ulong changed = now ^ levels;
        levels = now;
        for (ulong rest = changed; 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            PinChanged?.Invoke(pin, 0 != (now & 1UL << pin));
        }
        ulong padsChanged = (driven ^ drivenPads) & ~changed;
        drivenPads = driven;
        if (null != PadChanged)
            for (ulong rest = padsChanged; 0 != rest; rest &= rest - 1) PadChanged(System.Numerics.BitOperations.TrailingZeroCount(rest));
        watchers.Notify(mask);
    }

    /// <summary>The pads that drove their pins at the last update.</summary>
    ulong drivenPads;

    /// <summary>The signals the interrupts took at the last update.</summary>
    ulong interruptSignals;

    void LatchEdges(ulong signals)
    {
        const uint edgeLow = 4, edgeHigh = 8;
        ulong changed = signals ^ interruptSignals;
        interruptSignals = signals;
        for (; 0 != changed; changed &= changed - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(changed);
            edges[pin / 8] |= (0 != (signals & 1UL << pin) ? edgeHigh : edgeLow) << (4 * (pin % 8));
        }
    }

    /// <summary>INTRn: the level bits as they are now and the latched edges.</summary>
    public uint RawInterrupts(int register)
    {
        uint value = edges[register];
        for (int i = 0; 8 > i; ++i)
        {
            int pin = register * 8 + i;
            if (Pins <= pin) break;
            value |= (InterruptSignal(pin) ? 2u : 1u) << (4 * i);
        }
        return value;
    }

    public void ClearEdges(int register, uint value) => edges[register] &= ~(value & 0xCCCC_CCCC);

    uint Status(int core, int register) => (RawInterrupts(register) & InterruptEnable[core][register])
        | InterruptForce[core][register];

    /// <summary>Whether IO_IRQ_BANK0, or with <paramref name="nonSecure"/> IO_IRQ_BANK0_NS, is asserted to core
    /// <paramref name="core"/>.</summary>
    public bool Interrupt(int core, bool nonSecure = false)
    {
        if (nonSecure && 0 == NonSecurePins) return false;
        for (int r = 0; 6 > r; ++r)
        {
            if (0 == (InterruptForce[core][r] | InterruptEnable[core][r])) continue;
            uint status = Status(core, r);
            if (0 != NonSecurePins) status &= nonSecure ? NonSecureInterruptBits(r) : ~NonSecureInterruptBits(r);
            if (0 != status) return true;
        }
        return false;
    }

    /// <summary>The IO_BANK0 registers: each pin's STATUS and CTRL at 8n and 8n + 4, the interrupt summaries, and
    /// INTR, INTE, INTF, and INTS for each core (the dormant-wake set is kept but never wakes).</summary>
    public IRpDevice IoBank0 => ioBank0 ??= new IoBank0Device(this);
    IRpDevice? ioBank0;

    /// <summary>The PADS_BANK0 registers: VOLTAGE_SELECT, each pin's pad, and SWCLK and SWD.</summary>
    public IRpDevice PadsBank0 => padsBank0 ??= new PadsBank0Device(this);
    IRpDevice? padsBank0;

    sealed class IoBank0Device(Gpio gpio) : IRpDevice, ISecurityFilter
    {
        readonly uint[] dormantWake = new uint[18];

        public uint NonSecureBits(uint offset) => offset switch
        {
            < 8 * MaxPins => 0 != (gpio.NonSecurePins >> (int)(offset / 8) & 1) ? uint.MaxValue : 0,
            // The Non-secure state's own summaries, and the interrupt registers' bits of its pins.
            >= 0x200 and <= 0x22C => 0 != (offset & 8) ? uint.MaxValue : 0,
            >= 0x230 and <= 0x31C => gpio.NonSecureInterruptBits((int)(offset - 0x230) / 4 % 6),
            _ => 0,
        };

        public bool WriteClears(uint offset) => offset is >= 0x230 and <= 0x244;

        public uint Read(uint offset)
        {
            if (8 * (uint)MaxPins > offset)
            {
                int pin = (int)(offset / 8);
                if (gpio.Pins <= pin) return 0;
                if (4 == (offset & 7)) return gpio.Control[pin];
                var (output, enable) = gpio.PadOutput(pin);
                return (output ? 1u << 9 : 0) | (enable ? 1u << 13 : 0) | (gpio.Level(pin) ? 1u << 17 : 0)
                    | (gpio.InterruptSignal(pin) ? 1u << 26 : 0);
            }
            switch (offset)
            {
                case >= 0x200 and <= 0x21C:
                {
                    // IRQSUMMARY_PROCn_SECUREm and NONSECUREm: a bit per pin of the state with an interrupt to that core.
                    int core = (int)((offset - 0x200) / 16), half = (int)((offset >> 2) & 1);
                    bool nonSecure = 0 != ((offset >> 3) & 1);
                    uint summary = 0;
                    for (int i = 0; 32 > i; ++i)
                    {
                        int pin = half * 32 + i;
                        if (gpio.Pins <= pin) break;
                        if (nonSecure != (0 != (gpio.NonSecurePins >> pin & 1))) continue;
                        if (0 != (gpio.Status(core, pin / 8) & (0xFu << (4 * (pin % 8))))) summary |= 1u << i;
                    }
                    return summary;
                }
                case >= 0x230 and <= 0x244: return gpio.RawInterrupts((int)(offset - 0x230) / 4);
                case >= 0x248 and <= 0x2D4:
                {
                    int core = (int)((offset - 0x248) / 0x48), kind = (int)((offset - 0x248) % 0x48 / 0x18);
                    int register = (int)((offset - 0x248) % 0x18 / 4);
                    return kind switch
                    {
                        0 => gpio.InterruptEnable[core][register],
                        1 => gpio.InterruptForce[core][register],
                        _ => gpio.Status(core, register),
                    };
                }
                case >= 0x2D8 and <= 0x31C: return dormantWake[(offset - 0x2D8) / 4];
                default: return 0;
            }
        }

        public void Write(uint offset, uint value)
        {
            if (8 * (uint)MaxPins > offset)
            {
                int pin = (int)(offset / 8);
                if (4 == (offset & 7) && gpio.Pins > pin)
                {
                    gpio.Control[pin] = gpio.AllowedControl(pin, value & 0x3003_F01F);
                    gpio.Update();
                }
                return;
            }
            switch (offset)
            {
                case >= 0x230 and <= 0x244: gpio.ClearEdges((int)(offset - 0x230) / 4, value); break;
                case >= 0x248 and <= 0x2D4:
                {
                    int core = (int)((offset - 0x248) / 0x48), kind = (int)((offset - 0x248) % 0x48 / 0x18);
                    int register = (int)((offset - 0x248) % 0x18 / 4);
                    if (0 == kind) gpio.InterruptEnable[core][register] = value;
                    else if (1 == kind) gpio.InterruptForce[core][register] = value;
                    break;
                }
                case >= 0x2D8 and <= 0x31C: dormantWake[(offset - 0x2D8) / 4] = value; break;
            }
        }
    }

    sealed class PadsBank0Device(Gpio gpio) : IRpDevice, ISecurityFilter
    {
        /// <summary>A pad's register for the pins of the Non-secure state. (Stepping A2's erratum RP2350-E3, which takes the wrong
        /// bits of the mask on the RP2350A, is fixed in the stepping simulated here.)</summary>
        public uint NonSecureBits(uint offset)
        {
            int pin = (int)(offset / 4) - 1;
            return 0 <= pin && MaxPins > pin && 0 != (gpio.NonSecurePins >> pin & 1) ? uint.MaxValue : 0;
        }

        uint voltageSelect;
        readonly uint[] debug = [0x5A, 0x5A];

        public uint Read(uint offset)
        {
            if (0 == offset) return voltageSelect;
            int pin = (int)(offset / 4) - 1;
            if (MaxPins > pin) return gpio.Pins > pin ? gpio.Pad[pin] : 0;
            return 2 > pin - MaxPins ? debug[pin - MaxPins] : 0;
        }

        public void Write(uint offset, uint value)
        {
            if (0 == offset)
            {
                voltageSelect = value & 1;
                return;
            }
            int pin = (int)(offset / 4) - 1;
            if (MaxPins > pin)
            {
                if (gpio.Pins > pin) gpio.WritePad(pin, value);
            }
            else if (2 > pin - MaxPins) debug[pin - MaxPins] = value & 0x1FF;
        }
    }
}
