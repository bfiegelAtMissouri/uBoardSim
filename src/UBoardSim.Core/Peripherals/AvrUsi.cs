// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATtiny25/45/85 datasheet (Atmel document 2586Q), ATtiny24A/44A/84A datasheet (Atmel document 8183F), and
// ATtiny2313A/4313 datasheet (Atmel document 8246B), section "USI – Universal Serial Interface", Tables "Relations
// between USIWM1:0 and the USI Operation" and "Relations between the USICS1:0 and USICLK Setting"; Atmel application
// notes AVR310 (USI TWI master) and AVR312 (USI TWI slave).

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>A USI's registers, vectors, and pins (DI/SDA, DO, and USCK/SCL, all on one port).</summary>
public sealed record AvrUsiConfig
{
    public required int USICR { get; init; }
    public required int USISR { get; init; }
    public required int USIDR { get; init; }
    public required int USIBR { get; init; }

    /// <summary>The start condition and counter overflow vectors.</summary>
    public required byte StartInterrupt { get; init; }
    public required byte OverflowInterrupt { get; init; }

    /// <summary>The PORTx address of the port of the three pins.</summary>
    public required int Port { get; init; }
    public required int DiPin { get; init; }
    public required int DoPin { get; init; }
    public required int UsckPin { get; init; }
}

/// <summary>
/// The Universal Serial Interface: an 8-bit shift register (USIDR) with its buffer (USIBR), a 4-bit counter, a start
/// condition detector, and a clock hold, in three-wire (SPI modes 0 and 1) or two-wire (I2C) mode.
/// <para>
/// Clocks (USICS1:0, USICLK): 00 with a USICLK strobe shifts USIDR and counts once; 01 shifts and counts on each
/// Timer/Counter0 compare match A; 10 and 11 shift on the positive or negative edge of the USCK pin and count both edges,
/// or, with USICLK set, count only the USITC strobes. Writing USITC toggles USCK's PORTx bit. A shift moves USIDR left,
/// with DI's level in bit 0 (sampled the cycle before, for a strobe or a compare match), and a shift in the same cycle as
/// a USIDR write leaves the written value. A counter overflow (15 to 0) sets USIOIF and copies USIDR to USIBR.
/// </para>
/// <para>
/// DO takes USIDR bit 7 through a latch, open the whole time with an internal clock and with an external one during
/// the half cycle before the shift edge (USCK low for 10, high for 11), so DO changes on the other edge, in the same
/// cycle, as an ATtiny85 measured in three-wire mode (tools/measurements/t85_audit); in two-wire mode SDA changes a
/// cycle after SCL, so a receiver sees SCL fall first. In three-wire
/// mode DO overrides PORTx and DDRx sets its direction. In two-wire mode SDA and SCL are open drain, with no pull-ups:
/// with its DDRx bit set, SDA is pulled low while PORTx or the latch is 0, and SCL while PORTx is 0 or the clock is held.
/// A start (SDA falling while SCL is high) sets USISIF, and from SCL's next falling edge holds SCL low until USISIF is
/// cleared; in mode 11 an overflow also holds SCL low until USIOIF is cleared. A stop (SDA rising while SCL is high) sets
/// USIPF. USIDC reads 1 while USIDR bit 7 differs from SDA. In modes 00 and 01 with an external clock counting both
/// edges, any USCK edge sets USISIF. The flags clear by writing 1, and taking an interrupt does not clear them.
/// </para>
/// <para>
/// The start detector works without a clock, so a start wakes the CPU from any sleep mode; the shift register and the
/// counter need the I/O clock (idle mode only), and PRUSI stops them and blocks the registers.
/// </para>
/// </summary>
public sealed class AvrUsi
{
    // USICR bits
    private const byte USISIE = 0x80, USIOIE = 0x40, USIWM = 0x30, USICS1 = 0x08, USICS0 = 0x04, USICLK = 0x02,
        USITC = 0x01;

    // USISR bits
    private const byte USISIF = 0x80, USIOIF = 0x40, USIPF = 0x20, USIDC = 0x10, USICNT = 0x0F;

    private const int ThreeWire = 0x10, TwoWire = 0x20, TwoWireOverflowHold = 0x30;

    private readonly AvrCpu cpu;
    private readonly AvrRegister USICR;
    private readonly AvrRegister Port;
    private readonly AvrRegister USISR;
    private readonly AvrRegister USIDR;
    private readonly AvrRegister USIBR;
    private readonly AvrUsiConfig config;
    private readonly AvrIoPort port;
    private readonly AvrInterruptConfig startInterrupt;
    private readonly AvrInterruptConfig overflowInterrupt;

    /// <summary>The level DO holds while the latch is closed: high after a reset (released, in two-wire mode), as
    /// AVR310's start condition needs, since it pulls SDA low while SCL has stayed high since the reset.</summary>
    private bool latched = true;

    /// <summary>In two-wire mode the latch opens one cycle after its SCL edge, so a receiver sees SCL fall before SDA
    /// changes. On the chip SDA follows within the cycle, after SCL; in three-wire mode, as measured, DO changes in the
    /// same cycle as USCK.</summary>
    private bool latchOpening;

    /// <summary>USICLK as last written: with an external clock it selects the USITC strobe as the counter's clock. It
    /// reads 0.</summary>
    private bool strobeCounts;

    /// <summary>The cycle of the last USIDR write, the cycle DI last changed, and DI's level before that change.</summary>
    private long dataWriteCycle = long.MinValue;
    private long diChangeCycle = long.MinValue;
    private bool diBefore;

    /// <summary>A start was detected; SCL is held low from its next falling edge until USISIF is cleared.</summary>
    private bool startPending;
    private bool startHold;

    /// <summary>The levels of SDA and SCL as last seen, for the start and stop detector.</summary>
    private bool sdaLevel = true;
    private bool sclLevel = true;

    /// <summary>The pin overrides last applied, so they are applied only when they change.</summary>
    private (bool? DoLevel, bool? SdaLow, bool? SclLow) applied;

    public AvrUsi(AvrCpu cpu, AvrUsiConfig config, AvrIoPort port)
    {
        this.cpu = cpu;
        this.config = config;
        var io = cpu.Io;
        USICR = io[config.USICR];
        Port = io[config.Port];
        USISR = io[config.USISR];
        USIDR = io[config.USIDR];
        USIBR = io[config.USIBR];
        this.port = port;
        startInterrupt = new AvrInterruptConfig
        {
            Address = config.StartInterrupt, FlagRegister = (ushort)config.USISR, FlagMask = USISIF,
            EnableRegister = (ushort)config.USICR, EnableMask = USISIE, Constant = true,
        };
        overflowInterrupt = new AvrInterruptConfig
        {
            Address = config.OverflowInterrupt, FlagRegister = (ushort)config.USISR, FlagMask = USIOIF,
            EnableRegister = (ushort)config.USICR, EnableMask = USIOIE, Constant = true,
        };
        cpu.Io.SetDomain(ClockDomain.Usi, config.USICR, config.USISR, config.USIDR, config.USIBR);

        USICR.OnWrite(value =>
        {
            USICR.Value = (byte)(value & ~(USICLK | USITC));
            strobeCounts = 0 != (value & USICLK);
            cpu.UpdateInterruptEnable(startInterrupt, value);
            cpu.UpdateInterruptEnable(overflowInterrupt, value);
            UpdatePins();
            if (0 != (value & USITC))
            {
                // Toggles USCK's PORTx bit; with an external clock and USICLK set, also clocks the counter.
                if (0 != (value & USICS1) && 0 != (value & USICLK))
                {
                    Count();
                }
                cpu.WriteData(config.Port, (byte)(Port.Value ^ (1 << config.UsckPin)));
            }
            if (0 == (value & USICS1) && 0 == (value & USICS0) && 0 != (value & USICLK))
            {
                Clock(true);
            }
        });
        USISR.OnWrite(value =>
        {
            byte oldValue = USISR.Value;
            byte flags = (byte)(oldValue & (USISIF | USIOIF | USIPF) & ~value);
            USISR.Value = (byte)(flags | (value & USICNT));
            if (0 != (value & USISIF))
            {
                cpu.ClearInterrupt(startInterrupt, false);
                startPending = false;
                startHold = false;
            }
            if (0 != (value & USIOIF))
            {
                cpu.ClearInterrupt(overflowInterrupt, false);
            }
            UpdatePins();
        });
        USISR.OnRead(() =>
        {
            byte value = (byte)(USISR.Value & ~USIDC);
            if (IsTwoWire && (USIDR.Has(0x80)) != port.PinLevel(config.DiPin))
            {
                value |= USIDC;
            }
            return value;
        });
        USIDR.OnWrite(value =>
        {
            USIDR.Value = value;
            dataWriteCycle = cpu.Cycles;
            UpdatePins();
        });
        USIBR.ReadOnly(); // read only

        // PORTx, DDRx, and PINx (which toggles PORTx bits) decide the two-wire drive and DO's direction.
        foreach (var register in new[] { port.Output, port.Direction, port.Input })
        {
            register.Written += _ => UpdatePins();
        }
        port.PinChanged += PinChanged;
    }

    private byte Control => USICR.Value;

    private int WireMode => Control & USIWM;

    private bool IsTwoWire => TwoWire <= WireMode;

    /// <summary>The external clock (USCK) shifts, and with USICLK clear it is counted too.</summary>
    private bool ExternalClock => 0 != (Control & USICS1);

    /// <summary>The level DO (or SDA) puts out: USIDR bit 7 through the latch.</summary>
    private bool OutputLevel => LatchOpen ? USIDR.Has(0x80) : latched;

    /// <summary>The latch is open with an internal clock, and with an external one in the half cycle before the shift
    /// edge.</summary>
    private bool LatchOpen => !ExternalClock || (!latchOpening && (0 == (Control & USICS0) ? !sclLevel : sclLevel));

    public void Reset()
    {
        USICR.Value = 0;
        USISR.Value = 0;
        USIDR.Value = 0;
        USIBR.Value = 0;
        latched = true;
        latchOpening = false;
        strobeCounts = false;
        startPending = false;
        startHold = false;
        dataWriteCycle = long.MinValue;
        diChangeCycle = long.MinValue;
        sdaLevel = port.PinLevel(config.DiPin);
        sclLevel = port.PinLevel(config.UsckPin);
        applied = (null, null, null);
        port.SetPortFunctionOverride(config.DiPin, PortFunctionOverride.None);
        port.SetPortFunctionOverride(config.UsckPin, PortFunctionOverride.None);
        port.PeripheralOverridePin(config.DoPin, null, null);
    }

    /// <summary>A Timer/Counter0 compare match A: with USICS1:0 = 01, shifts and counts.</summary>
    public void TimerCompareMatch()
    {
        if (!ExternalClock && 0 != (Control & USICS0) && !cpu.Events.IsFrozen(ClockDomain.Usi))
        {
            Clock(true);
        }
    }

    /// <summary>Shifts USIDR (with DI from the cycle before when <paramref name="previousCycleSample"/>) and, with an
    /// internal clock, counts.</summary>
    private void Clock(bool previousCycleSample)
    {
        if (cpu.Events.IsFrozen(ClockDomain.Usi))
        {
            return;
        }
        Shift(previousCycleSample && cpu.Cycles == diChangeCycle ? diBefore : port.PinLevel(config.DiPin));
        Count();
    }

    private void Shift(bool di)
    {
        if (cpu.Cycles == dataWriteCycle)
        {
            return; // a write in the same cycle wins
        }
        USIDR.Value = (byte)((USIDR.Value << 1) | (di ? 1 : 0));
        UpdatePins();
    }

    private void Count()
    {
        if (cpu.Events.IsFrozen(ClockDomain.Usi))
        {
            return;
        }
        byte status = USISR.Value;
        int count = (status + 1) & USICNT;
        USISR.Value = (byte)((status & ~USICNT) | count);
        if (0 == count)
        {
            USIBR.Value = USIDR.Value;
            cpu.SetInterruptFlag(overflowInterrupt);
            UpdatePins();
        }
    }

    private void PinChanged(int pin, bool level)
    {
        if (config.DiPin == pin)
        {
            diBefore = sdaLevel;
            diChangeCycle = cpu.Cycles;
            sdaLevel = level;
            if (IsTwoWire && sclLevel)
            {
                if (!level)
                {
                    // A start condition: set at once, without a clock.
                    startPending = true;
                    cpu.SetInterruptFlag(startInterrupt);
                }
                else
                {
                    USISR.Set(USIPF);
                }
            }
            return;
        }
        if (config.UsckPin != pin)
        {
            return;
        }
        bool shiftEdge = (0 == (Control & USICS0)) == level;
        if (ExternalClock && shiftEdge)
        {
            latched = USIDR.Has(0x80); // the latch closes, then the register shifts
        }
        else if (ExternalClock && IsTwoWire && !latchOpening)
        {
            latchOpening = true;
            cpu.Events.Add(() =>
            {
                latchOpening = false;
                UpdatePins();
            }, 1);
        }
        sclLevel = level;
        if (!level && startPending && IsTwoWire)
        {
            startHold = true;
        }
        if (ExternalClock && !cpu.Events.IsFrozen(ClockDomain.Usi))
        {
            if (shiftEdge)
            {
                Shift(port.PinLevel(config.DiPin));
            }
            if (!strobeCounts)
            {
                if (!IsTwoWire)
                {
                    cpu.SetInterruptFlag(startInterrupt); // any edge, in modes 00 and 01
                }
                Count();
            }
        }
        UpdatePins();
    }

    /// <summary>Applies the wire mode to the three pins.</summary>
    private void UpdatePins()
    {
        int mode = WireMode;
        bool? doLevel = ThreeWire == mode ? OutputLevel : null;
        bool? sdaLow = null, sclLow = null;
        if (IsTwoWire)
        {
            byte ddr = port.Direction.Value;
            byte portValue = port.Output.Value;
            bool overflowHold = TwoWireOverflowHold == mode && USISR.Has(USIOIF);
            sdaLow = 0 != (ddr & (1 << config.DiPin))
                && (0 == (portValue & (1 << config.DiPin)) || !OutputLevel);
            sclLow = 0 != (ddr & (1 << config.UsckPin))
                && (0 == (portValue & (1 << config.UsckPin)) || startHold || overflowHold);
        }
        if ((doLevel, sdaLow, sclLow) == applied)
        {
            return;
        }
        bool wasTwoWire = null != applied.SdaLow;
        applied = (doLevel, sdaLow, sclLow);
        if (null == sdaLow)
        {
            if (wasTwoWire)
            {
                port.SetPortFunctionOverride(config.DiPin, PortFunctionOverride.None);
                port.SetPortFunctionOverride(config.UsckPin, PortFunctionOverride.None);
            }
        }
        else
        {
            if (!wasTwoWire)
            {
                // Open drain with the pull-ups off.
                port.SetPortFunctionOverride(config.DiPin, PortFunctionOverride.Input);
                port.SetPortFunctionOverride(config.UsckPin, PortFunctionOverride.Input);
            }
            port.PeripheralOverridePin(config.DiPin, true == sdaLow ? true : false, true == sdaLow ? false : null);
            port.PeripheralOverridePin(config.UsckPin, true == sclLow ? true : false, true == sclLow ? false : null);
        }
        port.PeripheralOverridePin(config.DoPin, null, doLevel);
    }
}
