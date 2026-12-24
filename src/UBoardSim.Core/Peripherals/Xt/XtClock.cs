// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "CLKCTRL - Clock Controller" and "Oscillators and
// Clocks".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The sources of the main clock, as MCLKCTRLA's CLKSEL numbers them.</summary>
public enum XtClockSource
{
    /// <summary>The 16/20 MHz internal oscillator.</summary>
    Osc20M,

    /// <summary>The 32.768 kHz internal oscillator.</summary>
    OscUlp32K,

    /// <summary>The 32.768 kHz crystal, or a clock on TOSC1.</summary>
    Xosc32K,

    /// <summary>The clock on the EXTCLK pin.</summary>
    ExtClk,
}

/// <summary>
/// The clock controller (CLKCTRL) and the elapsed time. The core's cycles are the main clock's after its prescaler, so the
/// time of a cycle changes with the source and the division the program selects.
/// </summary>
public sealed class XtClock : XtPeripheral
{
    /// <summary>The 32.768 kHz oscillators.</summary>
    public const double SlowHertz = 32768;

    /// <summary>The start-up time of the 16/20 MHz oscillator.</summary>
    public const double FastStartupNanos = 12_000;

    /// <summary>A step of CAL20M, of the frequency.</summary>
    private const double CalibrationStep = 0.0075;

    /// <summary>The start-up time of the 32.768 kHz internal oscillator: 250 us and four cycles.</summary>
    private const double SlowStartupNanos = 250_000 + 4e9 / SlowHertz;

    private const byte ClockOut = 0x80, SourceMask = 0x03, PrescalerEnable = 0x01;
    private const byte Changing = 0x01, FastStable = 0x10, SlowStable = 0x20, CrystalStable = 0x40, ExternalStarted = 0x80;
    private const byte RunStandby = 0x02, CrystalEnable = 0x01, CrystalIsClock = 0x04;

    /// <summary>The division for each PDIV value. The data sheet reserves the 1s.</summary>
    private static readonly int[] Divisions = [2, 4, 8, 16, 32, 64, 1, 1, 6, 10, 12, 24, 48, 1, 1, 1];

    private readonly AvrRegister control, prescaler, locked, status, fastControl, calibration, temperatureCalibration, slowControl, crystalControl;
    private readonly XtAlarm switching;

    /// <summary>The time and the cycle of the last change of the frequency.</summary>
    private double nanosAtChange;
    private long cyclesAtChange;
    private double fastHertz = 16e6;
    private byte factoryCalibration;

    public XtClock(XtSystem system, int address)
        : base(system, address)
    {
        control = Register(0x00, ClockOut | SourceMask);
        prescaler = Register(0x01, 0x1F, 0x11);
        locked = Register(0x02, 0x01);
        status = Register(0x03, 0);
        fastControl = Register(0x10, RunStandby);
        calibration = Register(0x11, 0x7F);
        temperatureCalibration = Register(0x12, 0x0F);
        slowControl = Register(0x18, RunStandby);
        crystalControl = Register(0x1C, 0x37);
        foreach (var register in (AvrRegister[])[control, prescaler, locked, fastControl, calibration, temperatureCalibration, slowControl, crystalControl])
        {
            system.Space.Protect(register, XtProtectionKey.IoRegister);
        }
        Frequency = fastHertz / Division;
        control.OnWrite(value => { if (!Locked) { SelectSource(value); } });
        prescaler.OnWrite(value => { if (!Locked) { prescaler.Value = value; ChangeFrequency(); } });
        locked.OnWrite(value => locked.Value |= value);
        status.OnRead(Status);
        calibration.OnWrite(value => { if (!CalibrationLocked) { calibration.Value = value; ChangeFrequency(); } });
        temperatureCalibration.OnWrite(value =>
        {
            if (!CalibrationLocked)
            {
                temperatureCalibration.Value = value;
            }
        });
        crystalControl.OnWrite(value =>
            // SEL and CSUT stay as they are while the oscillator is enabled.
            crystalControl.Value = crystalControl.Has(CrystalEnable) ? (byte)(crystalControl.Value & ~0x03 | value & 0x03) : value);
        switching = new XtAlarm(Cpu, this, FinishSwitch);
    }

    /// <summary>Raised just before the frequency changes, and just after.</summary>
    public event Action? FrequencyChanging, FrequencyChanged;

    /// <summary>Raised when CLKOUT is switched on or off.</summary>
    public event Action? ClockOutChanged;

    /// <summary>The source that clocks the chip now.</summary>
    public XtClockSource Source { get; private set; }

    /// <summary>The frequency of the CPU and the peripherals, in hertz.</summary>
    public double Frequency { get; private set; }

    /// <summary>The frequency of the 16/20 MHz oscillator, before the prescaler.</summary>
    public double OscillatorHertz => fastHertz * (1 + CalibrationStep * (calibration.Value - factoryCalibration));

    /// <summary>The frequency of a clock on the EXTCLK pin, or 0 for none.</summary>
    public double ExternalHertz { get; set; }

    /// <summary>Whether a crystal is on TOSC1 and TOSC2, or a clock of its frequency on TOSC1.</summary>
    public bool HasCrystal { get; set; }

    /// <summary>Whether the program puts the main clock on the CLKOUT pin.</summary>
    public bool OutputsClock => control.Has(ClockOut);

    /// <summary>Whether a real-time peripheral (RTC, WDT, or BOD) uses a source, which MCLKSTATUS then shows running.</summary>
    public Func<XtClockSource, bool> Requested { get; set; } = _ => false;

    /// <summary>The time since power-on, in nanoseconds.</summary>
    public double TimeNanos => NanosAt(Cpu.Cycles);

    /// <summary>The time of a cycle since the frequency last changed.</summary>
    public double NanosAt(long cycle) => nanosAtChange + (cycle - cyclesAtChange) / Frequency * 1e9;

    /// <summary>The main clock runs in Standby while RUNSTDBY of its source says so.</summary>
    public override bool RunsInStandby => Source switch
    {
        XtClockSource.Osc20M => fastControl.Has(RunStandby),
        XtClockSource.OscUlp32K => slowControl.Has(RunStandby),
        XtClockSource.Xosc32K => crystalControl.Has(RunStandby),
        _ => false,
    };

    /// <summary>The time the main clock takes to start after a sleep mode stopped it.</summary>
    public double StartupNanos => Source switch
    {
        XtClockSource.Osc20M => FastStartupNanos,
        XtClockSource.OscUlp32K => SlowStartupNanos,
        XtClockSource.Xosc32K => CrystalStartupNanos,
        _ => 0 < ExternalHertz ? 2e9 / ExternalHertz : 0,
    };

    /// <summary>What the fuses and the signature row give the oscillator at a reset.</summary>
    /// <param name="hertz">The oscillator's frequency: 16 or 20 MHz.</param>
    /// <param name="calibrationLocked">The OSCLOCK fuse.</param>
    /// <param name="factory">CAL20M as the factory set it, at which the oscillator has that frequency.</param>
    public void SetFuses(double hertz, bool calibrationLocked, byte factory)
    {
        fastHertz = hertz;
        factoryCalibration = factory;
        calibration.ResetValue = factory;
        temperatureCalibration.ResetValue = (byte)(calibrationLocked ? 0x80 : 0);
        locked.ResetValue = (byte)(calibrationLocked ? 1 : 0);
    }

    public override void Reset()
    {
        switching.Stop();
        Source = XtClockSource.Osc20M;
        ChangeFrequency();
    }

    /// <summary>Starts the time again from 0 at the current cycle, as at power-on.</summary>
    public void RestartTime()
    {
        nanosAtChange = 0;
        cyclesAtChange = Cpu.Cycles;
    }

    private int Division => prescaler.Has(PrescalerEnable) ? Divisions[prescaler.Value >> 1] : 1;

    private bool Locked => locked.Has(1);

    private bool CalibrationLocked => temperatureCalibration.Has(0x80) || Locked && XtClockSource.Osc20M == Source;

    private double CrystalStartupNanos => crystalControl.Has(CrystalIsClock)
        ? 2e9 / SlowHertz
        : (new[] { 1024, 16384, 32768, 65536 })[crystalControl.Value >> 4 & 3] / SlowHertz * 1e9;

    private double SourceHertz => Source switch
    {
        XtClockSource.Osc20M => OscillatorHertz,
        XtClockSource.ExtClk => ExternalHertz,
        _ => SlowHertz,
    };

    private void ChangeFrequency()
    {
        double hertz = SourceHertz / Division;
        if (hertz == Frequency)
        {
            return;
        }
        FrequencyChanging?.Invoke();
        nanosAtChange = TimeNanos;
        cyclesAtChange = Cpu.Cycles;
        Frequency = hertz;
        FrequencyChanged?.Invoke();
    }

    private bool Available(XtClockSource source) => source switch
    {
        XtClockSource.Xosc32K => HasCrystal && crystalControl.Has(CrystalEnable),
        XtClockSource.ExtClk => 0 < ExternalHertz,
        _ => true,
    };

    /// <summary>A write of MCLKCTRLA. The switch waits for the new source to run; for one that never does, it waits until a
    /// reset.</summary>
    private void SelectSource(byte value)
    {
        if (status.Has(Changing) && Available((XtClockSource)(control.Value & SourceMask)) is false)
        {
            value = (byte)(value & ~SourceMask | control.Value & SourceMask);
        }
        bool wasOut = OutputsClock;
        control.Value = value;
        if (wasOut != OutputsClock)
        {
            ClockOutChanged?.Invoke();
        }
        var wanted = (XtClockSource)(value & SourceMask);
        if (wanted == Source)
        {
            switching.Stop();
            status.Clear(Changing);
            return;
        }
        status.Set(Changing);
        if (Available(wanted) && !switching.Pending)
        {
            switching.Set(TimeNanos + (Requested(wanted) ? 0 : wanted switch
            {
                XtClockSource.Osc20M => FastStartupNanos,
                XtClockSource.OscUlp32K => SlowStartupNanos,
                XtClockSource.Xosc32K => CrystalStartupNanos,
                _ => 2e9 / ExternalHertz,
            }));
        }
    }

    private void FinishSwitch()
    {
        Source = (XtClockSource)(control.Value & SourceMask);
        status.Clear(Changing);
        ChangeFrequency();
    }

    private byte Status()
    {
        bool Runs(XtClockSource source) => Available(source) && (source == Source || Requested(source));
        return (byte)(status.Value & Changing
            | (Runs(XtClockSource.Osc20M) ? FastStable : 0)
            | (Runs(XtClockSource.OscUlp32K) ? SlowStable : 0)
            | (Runs(XtClockSource.Xosc32K) ? CrystalStable : 0)
            | (Runs(XtClockSource.ExtClk) ? ExternalStarted : 0));
    }
}
