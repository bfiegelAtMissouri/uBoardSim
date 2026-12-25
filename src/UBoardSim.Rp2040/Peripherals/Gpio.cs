// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.19 (GPIO: IO_BANK0, IO_QSPI, and the pad controls).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The 30 user GPIOs: the SIO output and output-enable registers, each pin's function select and overrides
/// (IO_BANK0 GPIOn_CTRL), the pad pulls (PADS_BANK0), levels driven from outside (<see cref="Drive"/>), and the
/// edge and level interrupts to each core. A pin's level is its output when its output is enabled, else what drives
/// it from outside, else its pull (low when it has none). The peripheral functions drive through
/// <see cref="FunctionOutput"/>; without it, only the UART TX pins drive: high, as an idle line.
/// </summary>
public sealed class Gpio : IPinBank
{
    public const int Pins = 30;
    public const uint FunctionSio = 5, FunctionUart = 2;
    static readonly int[] UartTxPins = [0, 4, 8, 12, 16, 20, 24, 28];

    public uint SioOut, SioOutputEnable;
    public readonly uint[] Control = Enumerable.Repeat(0x1Fu, Pins).ToArray();
    public readonly uint[] Pad = Enumerable.Repeat(0x56u, Pins).ToArray();
    readonly bool?[] external = new bool?[Pins];
    uint levels;
    readonly uint[] edges = new uint[4];
    public readonly uint[][] InterruptEnable = [new uint[4], new uint[4]];
    public readonly uint[][] InterruptForce = [new uint[4], new uint[4]];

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

    /// <summary>Drives pin <paramref name="pin"/> from outside: high, low, or (null) not at all.</summary>
    public void Drive(int pin, bool? level)
    {
        external[pin] = level;
        Update();
    }

    public bool IsDriven(int pin) => null != external[pin];

    /// <summary>The output and output enable of the pin's selected function, before the overrides.</summary>
    public (bool Output, bool Enable) PeripheralOutput(int pin)
    {
        uint function = Control[pin] & 0x1F;
        if (FunctionSio == function) return (0 != (SioOut & (1u << pin)), 0 != (SioOutputEnable & (1u << pin)));
        if (FunctionOutput?.Invoke(pin, function) is { } driven) return driven;
        if (FunctionUart == function && UartTxPins.Contains(pin)) return (true, true);
        return (false, false);
    }

    /// <summary>The output and output enable after the CTRL overrides.</summary>
    public (bool Output, bool Enable) PadOutput(int pin)
    {
        var (output, enable) = PeripheralOutput(pin);
        uint control = Control[pin];
        output = ((control >> 8) & 3) switch { 0 => output, 1 => !output, 2 => false, _ => true };
        enable = ((control >> 12) & 3) switch { 0 => enable, 1 => !enable, 2 => false, _ => true };
        // PADS OD (output disable) wins.
        if (0 != (Pad[pin] & 0x80)) enable = false;
        return (output, enable);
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

    /// <summary>GPIO_IN as SIO reads it in cycle <see cref="CycleCount"/>: through the 2-cycle input synchronizer,
    /// except for the pins set in <paramref name="bypass"/> (SYSCFG PROC_IN_SYNC_BYPASS).</summary>
    public uint SynchronizedInputBits(uint bypass)
    {
        uint current = InputBits;
        if (history.LastChange + 2 <= CycleCount) return current;
        uint delayed = (uint)history.At(2 <= CycleCount ? CycleCount - 2 : 0, current);
        return (current & bypass) | (delayed & ~bypass);
    }

    public uint InputBits
    {
        get
        {
            uint bits = 0;
            for (int pin = 0; Pins > pin; ++pin)
                if (Input(pin)) bits |= 1u << pin;
            return bits;
        }
    }

    /// <summary>Recomputes the levels, latches edges, and reports changes.</summary>
    public void Update() => Update(ulong.MaxValue);

    /// <summary>Recomputes the levels of the pins in <paramref name="mask"/> only.</summary>
    public void Update(ulong mask)
    {
        uint driven = drivenPads & ~(uint)mask;
        uint now = levels & ~(uint)mask, inputs = 0, signals = interruptSignals & ~(uint)mask;
        for (uint rest = (uint)mask & ((1u << Pins) - 1); 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            var (output, enable) = PadOutput(pin);
            bool level = enable ? output : UndrivenLevel(pin);
            if (enable) driven |= 1u << pin;
            if (level) now |= 1u << pin;
            if (InputFromLevel(pin, level)) inputs |= 1u << pin;
            if (InterruptSignal(pin, level)) signals |= 1u << pin;
        }
        uint changed = now ^ levels;
        levels = now;
        LatchEdges(signals);
        history.Record(CycleCount, WithoutPwm(mask), inputs);
        for (uint rest = changed; 0 != rest; rest &= rest - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(rest);
            PinChanged?.Invoke(pin, 0 != (now & 1u << pin));
        }
        uint padsChanged = (driven ^ drivenPads) & ~changed;
        drivenPads = driven;
        if (null != PadChanged)
            for (uint rest = padsChanged; 0 != rest; rest &= rest - 1) PadChanged(System.Numerics.BitOperations.TrailingZeroCount(rest));
        watchers.Notify(mask);
    }

    /// <summary>The pads that drove their pins at the last update.</summary>
    uint drivenPads;

    /// <summary>The signals the interrupts took at the last update.</summary>
    uint interruptSignals;

    void LatchEdges(uint signals)
    {
        const uint edgeLow = 4, edgeHigh = 8;
        uint changed = signals ^ interruptSignals;
        interruptSignals = signals;
        for (; 0 != changed; changed &= changed - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(changed);
            edges[pin / 8] |= (0 != (signals & 1u << pin) ? edgeHigh : edgeLow) << (4 * (pin % 8));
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

    /// <summary>Whether IO_IRQ_BANK0 is asserted to core <paramref name="core"/>.</summary>
    public bool Interrupt(int core)
    {
        for (int r = 0; 4 > r; ++r)
        {
            if (0 != InterruptForce[core][r]) return true;
            if (0 != InterruptEnable[core][r] && 0 != (RawInterrupts(r) & InterruptEnable[core][r])) return true;
        }
        return false;
    }
}

/// <summary>IO_BANK0: each pin's STATUS and CTRL, and the interrupt registers of both cores.</summary>
public sealed class IoBank0(Gpio gpio) : IRpDevice
{
    public uint Read(uint offset)
    {
        if (0xF0 > offset)
        {
            int pin = (int)(offset / 8);
            if (0 != (offset & 4)) return gpio.Control[pin];
            var (output, enable) = gpio.PadOutput(pin);
            bool input = gpio.Input(pin);
            var (peripheralOutput, peripheralEnable) = gpio.PeripheralOutput(pin);
            bool pad = gpio.Level(pin), enabledPad = 0 != (gpio.Pad[pin] & 0x40) && pad;
            // STATUS: OUTFROMPERI (8), OUTTOPAD (9), OEFROMPERI (12), OETOPAD (13), INFROMPAD (17), INTOPERI (19),
            // IRQFROMPAD (24), and IRQTOPROC (26), which on a Pico 2 W is the signal the interrupts take.
            return (peripheralOutput ? 1u << 8 : 0) | (output ? 1u << 9 : 0) | (peripheralEnable ? 1u << 12 : 0)
                | (enable ? 1u << 13 : 0) | (pad ? 1u << 17 : 0) | (input ? 1u << 19 : 0) | (enabledPad ? 1u << 24 : 0)
                | (gpio.InterruptSignal(pin) ? 1u << 26 : 0);
        }
        return offset switch
        {
            >= 0xF0 and <= 0xFC => gpio.RawInterrupts((int)(offset - 0xF0) / 4),
            >= 0x100 and <= 0x10C => gpio.InterruptEnable[0][(offset - 0x100) / 4],
            >= 0x110 and <= 0x11C => gpio.InterruptForce[0][(offset - 0x110) / 4],
            >= 0x120 and <= 0x12C => Status(0, (int)(offset - 0x120) / 4),
            >= 0x130 and <= 0x13C => gpio.InterruptEnable[1][(offset - 0x130) / 4],
            >= 0x140 and <= 0x14C => gpio.InterruptForce[1][(offset - 0x140) / 4],
            >= 0x150 and <= 0x15C => Status(1, (int)(offset - 0x150) / 4),
            _ => 0,
        };
    }

    uint Status(int core, int register) =>
        (gpio.RawInterrupts(register) & gpio.InterruptEnable[core][register]) | gpio.InterruptForce[core][register];

    public void Write(uint offset, uint value)
    {
        if (0xF0 > offset)
        {
            if (0 != (offset & 4))
            {
                gpio.Control[offset / 8] = value & 0x3333_331F;
                gpio.Update();
            }
            return;
        }
        switch (offset)
        {
            case >= 0xF0 and <= 0xFC: gpio.ClearEdges((int)(offset - 0xF0) / 4, value); break;
            case >= 0x100 and <= 0x10C: gpio.InterruptEnable[0][(offset - 0x100) / 4] = value; break;
            case >= 0x110 and <= 0x11C: gpio.InterruptForce[0][(offset - 0x110) / 4] = value; break;
            case >= 0x130 and <= 0x13C: gpio.InterruptEnable[1][(offset - 0x130) / 4] = value; break;
            case >= 0x140 and <= 0x14C: gpio.InterruptForce[1][(offset - 0x140) / 4] = value; break;
        }
    }
}

/// <summary>PADS_BANK0: VOLTAGE_SELECT and each pin's pad control.</summary>
public sealed class PadsBank0(Gpio gpio) : IRpDevice
{
    uint voltageSelect;

    public uint Read(uint offset) => offset switch
    {
        0 => voltageSelect,
        >= 4 and <= 0x78 => gpio.Pad[(offset - 4) / 4],
        // SWCLK and SWD.
        0x7C => 0xDA,
        0x80 => 0x5A,
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        if (0 == offset) voltageSelect = value & 1;
        else if (4 <= offset && 0x78 >= offset)
        {
            gpio.Pad[(offset - 4) / 4] = value & 0xFF;
            gpio.Update();
        }
    }
}

/// <summary>
/// IO_QSPI: the six QSPI pins' CTRL registers. The chip select's output override (GPIO_QSPI_SS_CTRL OUTOVER)
/// drives the flash's select through the SSI. The chip select reads high (BOOTSEL not pressed) unless
/// <see cref="BootselPressed"/>.
/// </summary>
public sealed class IoQspi(Ssi ssi) : IRpDevice
{
    readonly uint[] control = Enumerable.Repeat(0x1Fu, 6).ToArray();

    /// <summary>The BOOTSEL button holds the chip select low.</summary>
    public bool BootselPressed { get; set; }

    /// <summary>The QSPI pins as SIO GPIO_HI_IN reads them: SCLK, SS, SD0 to SD3.</summary>
    public uint InputBits => BootselPressed ? 0x3Cu : 0x3E;

    public uint Read(uint offset) => offset switch
    {
        < 0x30 when 0 != (offset & 4) => control[offset / 8],
        < 0x30 => 0,
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        if (0x30 > offset && 0 != (offset & 4))
        {
            control[offset / 8] = value;
            if (1 == offset / 8)
                ssi.ChipSelectOverride = ((value >> 8) & 3) switch { 2 => true, 3 => false, _ => null };
        }
    }
}
