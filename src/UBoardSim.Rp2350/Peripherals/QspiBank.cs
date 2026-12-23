// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 9 (GPIO), 9.11.2 (IO_QSPI), 9.11.4 (PADS_QSPI), and 10.6.1 (GPIO access control);
// pico-sdk src/rp2350/hardware_regs (io_qspi.h, pads_qspi.h).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The QSPI and USB pins as GPIOs, in the order of their bits in SIO's GPIO_HI registers from bit 24: USB DP and DM, SCLK,
/// CSn, and SD0 to SD3. Each has its function select and overrides (IO_QSPI), the QSPI pins a pad control with its pulls,
/// input enable, and isolation latch (PADS_QSPI), and all of them edge and level interrupts to each core. SIO drives the pins
/// that select it. With the XIP function, SCLK and CSn hold an idle bus's levels: the transfers do not show. What drives the
/// pins from outside is the board: a pull-up on CSn, or the BOOTSEL button (<see cref="QspiPins"/>).
/// </summary>
public sealed class QspiBank : IRpDevice, ISecurityFilter
{
    public const int Pins = 8;
    const int Sclk = 2, ChipSelect = 3, FirstData = 4;

    /// <summary>The place of the pins in the 64-bit form of SIO's GPIO registers.</summary>
    public const int SioShift = 56;

    const uint NullFunction = 0x1F, FunctionXip = 0, FunctionUart = 2, FunctionI2c = 3, FunctionUartAux = 11;
    const uint Isolated = 0x100, OutputDisable = 0x80, InputEnable = 0x40, PullUp = 8, PullDown = 4;

    readonly Gpio gpio;
    readonly QspiPins outside;
    readonly uint[] control = new uint[Pins], pad = new uint[Pins];
    readonly (bool Output, bool Enable)[] latched = new (bool, bool)[Pins];
    readonly uint[] interruptEnable = new uint[Targets], interruptForce = new uint[Targets];
    uint levels, interruptSignals, edges, voltageSelect;

    // Core 0, core 1, and the wake from dormant mode, which only holds its registers.
    const int Targets = 3;

    public QspiBank(Gpio gpio, QspiPins outside)
    {
        this.gpio = gpio;
        this.outside = outside;
        Pads = new PadsDevice(this);
        outside.Changed = Update;
        ResetControls();
        ResetPads();
        edges = 0;
    }

    /// <summary>The PADS_QSPI registers.</summary>
    public IRpDevice Pads { get; }

    /// <summary>Puts IO_QSPI in its reset state.</summary>
    public void ResetControls()
    {
        Array.Fill(control, NullFunction);
        Array.Clear(interruptEnable);
        Array.Clear(interruptForce);
        Update();
        edges = 0;
    }

    /// <summary>Puts PADS_QSPI in its reset state: isolated, with SD0, SD1, and SCLK pulled down, and SD2, SD3, and CSn up.
    /// </summary>
    public void ResetPads()
    {
        const uint pulledDown = 0x156, pulledUp = 0x15A;
        for (int pin = Sclk; Pins > pin; ++pin) pad[pin] = pin is ChipSelect or >= FirstData + 2 ? pulledUp : pulledDown;
        // The USB pins have no pad control here; nothing pulls or drives them.
        pad[0] = pad[1] = InputEnable;
        Array.Clear(latched);
        voltageSelect = 0;
        Update();
    }

    // ------------------------------------------------------------------------------------------------ Security

    uint nonSecurePins;
    Func<uint, bool>? nonSecureMayUse;

    /// <summary>Takes ACCESSCTRL's settings, as <see cref="Gpio.ApplySecurity"/> does for the other GPIOs.</summary>
    public void ApplySecurity(ulong pins, Func<uint, bool> mayUse)
    {
        nonSecurePins = (uint)(pins >> SioShift);
        nonSecureMayUse = mayUse;
        for (int pin = 0; Pins > pin; ++pin) control[pin] = AllowedControl(pin, control[pin]);
        Update();
    }

    uint AllowedControl(int pin, uint value) => 0 == (nonSecurePins >> pin & 1)
        || PeripheralPermissions(pin, value & NullFunction) is not uint register || true == nonSecureMayUse?.Invoke(register) ? value : value | NullFunction;

    /// <summary>The ACCESSCTRL register of the peripheral behind a pin's function (pico-sdk's io_qspi.h).</summary>
    static uint? PeripheralPermissions(int pin, uint function)
    {
        const uint qmi = 0xE4, uart0 = 0xA0, uart1 = 0xA4, i2c0 = 0x84, i2c1 = 0x88;
        return function switch
        {
            FunctionXip when Sclk <= pin => qmi,
            FunctionUart or FunctionUartAux => FirstData <= pin ? uart0 : uart1,
            FunctionI2c => 0 == (pin & 2) ? i2c0 : i2c1,
            _ => null,
        };
    }

    /// <summary>The bits of an interrupt register (four for each pin) that belong to the Non-secure state's pins.</summary>
    uint NonSecureInterruptBits
    {
        get
        {
            uint bits = 0;
            for (int pin = 0; Pins > pin; ++pin)
                if (0 != (nonSecurePins >> pin & 1)) bits |= 0xFu << (4 * pin);
            return bits;
        }
    }

    const uint ControlEnd = 8 * Pins, SummaryBase = 0x200, SummaryEnd = 0x218, RawInterruptsOffset = 0x218, TargetBase = 0x21C, TargetEnd = 0x240,
        TargetSize = 12;

    public uint NonSecureBits(uint offset) => offset switch
    {
        < ControlEnd => 0 != (nonSecurePins >> (int)(offset / 8) & 1) ? uint.MaxValue : 0,
        >= SummaryBase and < SummaryEnd => 0 != (offset & 4) ? uint.MaxValue : 0,
        >= RawInterruptsOffset and < TargetEnd => NonSecureInterruptBits,
        _ => 0,
    };

    public bool WriteClears(uint offset) => RawInterruptsOffset == offset;

    // ------------------------------------------------------------------------------------------------ Levels

    (bool Output, bool Enable) Unisolated(int pin)
    {
        ulong bit = 1UL << (SioShift + pin);
        uint function = control[pin] & NullFunction;
        var (output, enable) = function switch
        {
            Gpio.FunctionSio => (0 != (gpio.SioOut & bit), 0 != (gpio.SioOutputEnable & bit)),
            FunctionXip when pin is Sclk or ChipSelect => (ChipSelect == pin, true),
            _ => (false, false),
        };
        output = (control[pin] >> 12 & 3) switch { 0 => output, 1 => !output, 2 => false, _ => true };
        enable = (control[pin] >> 14 & 3) switch { 0 => enable, 1 => !enable, 2 => false, _ => true };
        return (output, enable && 0 == (pad[pin] & OutputDisable));
    }

    (bool Output, bool Enable) PadOutput(int pin) => 0 != (pad[pin] & Isolated) ? latched[pin] : Unisolated(pin);

    bool Level(int pin)
    {
        var (output, enable) = PadOutput(pin);
        if (enable) return output;
        if (ChipSelect == pin) return !outside.BootselPressed;
        uint pulls = pad[pin] & (PullUp | PullDown);
        return (PullUp | PullDown) == pulls ? 0 != (levels >> pin & 1) : PullUp == pulls;
    }

    static bool Override(uint selection, bool level) => selection switch { 0 => level, 1 => !level, 2 => false, _ => true };

    /// <summary>GPIO_HI_IN bits 24 to 31.</summary>
    public uint InputBits
    {
        get
        {
            uint bits = 0;
            for (int pin = 0; Pins > pin; ++pin)
                if (Override(control[pin] >> 16 & 3, 0 != (pad[pin] & InputEnable) && 0 != (levels >> pin & 1))) bits |= 1u << (24 + pin);
            return bits;
        }
    }

    /// <summary>Recomputes the levels and latches edges, after a change of the registers, SIO's outputs, or the button.
    /// </summary>
    public void Update()
    {
        const uint edgeLow = 4, edgeHigh = 8;
        uint now = 0, signals = 0;
        for (int pin = 0; Pins > pin; ++pin)
        {
            bool level = Level(pin);
            if (level) now |= 1u << pin;
            if (Override(control[pin] >> 28 & 3, level && 0 != (pad[pin] & InputEnable))) signals |= 1u << pin;
        }
        for (int pin = 0; Pins > pin; ++pin)
            if (0 != ((signals ^ interruptSignals) >> pin & 1)) edges |= (0 != (signals >> pin & 1) ? edgeHigh : edgeLow) << (4 * pin);
        levels = now;
        interruptSignals = signals;
    }

    // ------------------------------------------------------------------------------------------------ Registers

    uint RawInterrupts
    {
        get
        {
            uint value = edges;
            for (int pin = 0; Pins > pin; ++pin) value |= (0 != (interruptSignals >> pin & 1) ? 2u : 1u) << (4 * pin);
            return value;
        }
    }

    uint Status(int target) => (RawInterrupts & interruptEnable[target]) | interruptForce[target];

    /// <summary>Whether IO_IRQ_QSPI, or with <paramref name="nonSecure"/> IO_IRQ_QSPI_NS, is asserted to a core.</summary>
    public bool Interrupt(int core, bool nonSecure)
    {
        if (0 == (interruptEnable[core] | interruptForce[core])) return false;
        uint bits = NonSecureInterruptBits;
        return 0 != (Status(core) & (nonSecure ? bits : ~bits));
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case < ControlEnd:
            {
                int pin = (int)(offset / 8);
                if (4 == (offset & 7)) return control[pin];
                if (0 != (offset & 7)) return 0;
                var (output, enable) = PadOutput(pin);
                return (output ? 1u << 9 : 0) | (enable ? 1u << 13 : 0) | (levels >> pin & 1) << 17 | (interruptSignals >> pin & 1) << 26;
            }
            case >= SummaryBase and < SummaryEnd:
            {
                // IRQSUMMARY: for each target the Secure pins with an interrupt, then the Non-secure ones.
                uint status = Status((int)((offset - SummaryBase) / 8)), summary = 0;
                for (int pin = 0; Pins > pin; ++pin)
                    if (0 != (status >> (4 * pin) & 0xF)) summary |= 1u << pin;
                return 0 != (offset & 4) ? summary & nonSecurePins : summary & ~nonSecurePins;
            }
            case RawInterruptsOffset: return RawInterrupts;
            case >= TargetBase and < TargetEnd:
            {
                int target = (int)((offset - TargetBase) / TargetSize);
                return ((offset - TargetBase) % TargetSize) switch { 0 => interruptEnable[target], 4 => interruptForce[target], _ => Status(target) };
            }
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        const uint controlWritable = 0x3003_F01F, edgeBits = 0xCCCC_CCCC;
        switch (offset)
        {
            case < ControlEnd:
                if (4 != (offset & 7)) return;
                control[offset / 8] = AllowedControl((int)(offset / 8), value & controlWritable);
                Update();
                break;
            case RawInterruptsOffset: edges &= ~(value & edgeBits); break;
            case >= TargetBase and < TargetEnd:
            {
                int target = (int)((offset - TargetBase) / TargetSize);
                uint field = (offset - TargetBase) % TargetSize;
                if (0 == field) interruptEnable[target] = value;
                else if (4 == field) interruptForce[target] = value;
                break;
            }
        }
    }

    /// <summary>PADS_QSPI: VOLTAGE_SELECT, SCLK, SD0 to SD3, and CSn.</summary>
    sealed class PadsDevice(QspiBank pins) : IRpDevice, ISecurityFilter
    {
        static readonly int[] order = [Sclk, FirstData, FirstData + 1, FirstData + 2, FirstData + 3, ChipSelect];

        static int? Pin(uint offset) => 4 <= offset && 4 * (uint)order.Length >= offset ? order[offset / 4 - 1] : null;

        public uint NonSecureBits(uint offset) => Pin(offset) is int pin && 0 != (pins.nonSecurePins >> pin & 1) ? uint.MaxValue : 0;

        public uint Read(uint offset) => 0 == offset ? pins.voltageSelect : Pin(offset) is int pin ? pins.pad[pin] : 0;

        public void Write(uint offset, uint value)
        {
            if (0 == offset) pins.voltageSelect = value & 1;
            if (Pin(offset) is not int pin) return;
            if (0 == (pins.pad[pin] & Isolated) && 0 != (value & Isolated)) pins.latched[pin] = pins.Unisolated(pin);
            pins.pad[pin] = value & 0x1FF;
            pins.Update();
        }
    }
}

/// <summary>What the board connects to the QSPI pins: the BOOTSEL button, which pulls CSn low against its pull-up. It lasts
/// through resets.</summary>
public sealed class QspiPins
{
    bool bootselPressed;

    /// <summary>Whether the BOOTSEL button is held.</summary>
    public bool BootselPressed
    {
        get => bootselPressed;
        set
        {
            bootselPressed = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Called when the button changes.</summary>
    internal Action? Changed { get; set; }
}
