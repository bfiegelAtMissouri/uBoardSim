// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "BOD - Brown-out Detector" and "BOD and POR
// Characteristics" (the typical values).

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The brown-out detector (BOD), which holds the chip in reset while the supply is below its level, and its voltage
/// level monitor, which interrupts before that.</summary>
public sealed class XtBod : XtPeripheral
{
    private const byte SleepModeBits = 0x03;
    private const int Disabled = 0, Sampled = 2;
    private const int Above = 1, Crossing = 2;
    private const double HysteresisVolts = 0.025, DetectionNanos = 7_000;

    /// <summary>The periods of the sampled mode, by SAMPFREQ.</summary>
    private const double FastSampleNanos = 32e9 / XtClock.SlowHertz, SlowSampleNanos = 8 * FastSampleNanos;

    /// <summary>The monitor's levels, above the detector's.</summary>
    private static readonly double[] MonitorRatios = [1.04, 1.13, 1.25, 1.25];

    private readonly AvrRegister control, level, monitorLevel, interruptControl, flags, status;
    private readonly XtSleepControl sleep;
    private readonly XtResetControl resets;
    private readonly XtAlarm detection;

    /// <param name="monitorVector">The vector of VLM.</param>
    public XtBod(XtSystem system, int address, int monitorVector, XtSleepControl sleep, XtResetControl resets)
        : base(system, address)
    {
        this.sleep = sleep;
        this.resets = resets;
        control = Register(0x00, SleepModeBits);
        system.Space.Protect(control, XtProtectionKey.IoRegister, SleepModeBits);
        level = Register(0x01, 0);
        monitorLevel = Register(0x08, 0x03);
        interruptControl = Register(0x09, 0x07);
        flags = Register(0x0A, 0x01);
        flags.AddFlags(0x01);
        status = Register(0x0B, 0);
        detection = Alarm(Compare);
        control.OnWrite(value =>
        {
            control.Value = (byte)(control.Value & ~SleepModeBits | value);
            Check();
        });
        monitorLevel.Changed += Check;
        sleep.Changed += Check;
        system.Interrupts.Add(monitorVector, flags, interruptControl, 0x01);
    }

    /// <summary>Whether the detector holds the chip in reset.</summary>
    public bool HoldsReset { get; private set; }

    /// <summary>The supply voltage.</summary>
    public double SupplyVolts
    {
        get => supplyVolts;
        set
        {
            supplyVolts = value;
            Check();
        }
    }

    private double supplyVolts = 5;

    /// <summary>Whether the detector runs in its sampled mode, for which the 32.768 kHz oscillator runs.</summary>
    public bool Samples => Sampled == Mode;

    /// <summary>Gives CTRLA and CTRLB their values after a reset: the BODCFG fuse.</summary>
    public void SetFuse(byte value)
    {
        control.ResetValue = (byte)(value & 0x1F);
        level.ResetValue = (byte)(value >> 5);
    }

    public override void Reset()
    {
        detection.Stop();
        Check();
    }

    private int Mode => sleep.Mode is null or 0 ? control.Value >> 2 & 3 : control.Value & SleepModeBits;

    private double LevelVolts => level.Value switch
    {
        0 => 1.8,
        2 => 2.6,
        7 => 4.3,
        _ => 1.8 + 2.5 * level.Value / 7,
    };

    private bool SupplyIsLow => supplyVolts < LevelVolts + (HoldsReset ? HysteresisVolts : 0);

    private bool SupplyIsBelowMonitor => supplyVolts < LevelVolts * MonitorRatios[monitorLevel.Value] + (status.Has(1) ? HysteresisVolts : 0);

    /// <summary>Compares the supply once the detector has seen it long enough, when that changes something.</summary>
    private void Check()
    {
        if (detection.Pending || Disabled == Mode && !HoldsReset || SupplyIsLow == HoldsReset && SupplyIsBelowMonitor == status.Has(1))
        {
            return;
        }
        double now = System.Clock.TimeNanos;
        double period = control.Has(0x10) ? SlowSampleNanos : FastSampleNanos;
        detection.Set(Samples ? (Math.Floor(now / period) + 1) * period : now + DetectionNanos);
    }

    private void Compare()
    {
        bool below = SupplyIsBelowMonitor;
        if (below != status.Has(1) && Disabled != Mode)
        {
            status.Value = (byte)(below ? 1 : 0);
            int condition = interruptControl.Value >> 1 & 3;
            if (Crossing == condition || below != (Above == condition))
            {
                flags.Set(1);
            }
        }
        bool low = SupplyIsLow && (HoldsReset || Disabled != Mode);
        if (low != HoldsReset)
        {
            // The chip stays in reset from here until the supply is back, and starts then.
            HoldsReset = low;
            resets.Request(XtResetCause.BrownOut);
        }
    }
}
