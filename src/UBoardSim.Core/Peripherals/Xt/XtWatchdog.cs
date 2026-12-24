// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "WDT - Watchdog Timer".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The watchdog timer (WDT), on the 1.024 kHz clock. It resets the chip when no WDR comes within its period, or in the window
/// mode when one comes too early. What the program does reaches the timer two to three of its clock's cycles later.
/// </summary>
public sealed class XtWatchdog : XtPeripheral
{
    private const byte Lock = 0x80, Busy = 0x01;
    private const double ClockNanos = 32e9 / XtClock.SlowHertz;

    /// <summary>The edges of the timer's clock that a write or a WDR takes to reach it.</summary>
    private const int SynchronizerEdges = 3;

    private readonly AvrRegister control, status;
    private readonly XtResetControl resets;
    private readonly XtAlarm expiry, synchronizer, restart;

    /// <summary>The time until which a WDR comes too early.</summary>
    private double closedUntil;

    public XtWatchdog(XtSystem system, int address, XtResetControl resets)
        : base(system, address)
    {
        this.resets = resets;
        control = Register(0x00);
        status = Register(0x01, Lock);
        system.Space.Protect(control, XtProtectionKey.IoRegister);
        system.Space.Protect(status, XtProtectionKey.IoRegister);
        expiry = Alarm(() => resets.Request(XtResetCause.Watchdog));
        synchronizer = Alarm(() =>
        {
            status.Clear(Busy);
            Start(closed: false);
        });
        restart = Alarm(Restart);
        control.OnWrite(value =>
        {
            if (!status.Has(Lock))
            {
                control.Value = value;
                status.Set(Busy);
                Synchronize(synchronizer);
            }
        });
        status.OnWrite(value => status.Value |= (byte)(value & Lock));
        Cpu.OnWatchdogReset = () =>
        {
            // A second WDR while the first is on its way changes nothing.
            if (Enabled && !restart.Pending)
            {
                Synchronize(restart);
            }
        };
    }

    /// <summary>Whether the timer runs, and with it the 32.768 kHz oscillator.</summary>
    public bool Enabled => 0 != (control.Value & 15);

    /// <summary>Gives CTRLA its value after a reset. Any but 0 also locks it.</summary>
    public void SetFuse(byte value)
    {
        control.ResetValue = value;
        status.ResetValue = 0 == value ? (byte)0 : Lock;
    }

    public override void Reset()
    {
        expiry.Stop();
        synchronizer.Stop();
        restart.Stop();
        Start(closed: false);
    }

    private double Now => System.Clock.TimeNanos;

    private static double Nanos(int setting) => 0 == setting ? 0 : (4 << setting) * ClockNanos;

    private void Synchronize(XtAlarm alarm) => alarm.Set((Math.Floor(Now / ClockNanos) + SynchronizerEdges) * ClockNanos);

    /// <summary>Starts the period. The first one after the timer is enabled has no closed window before it.</summary>
    private void Start(bool closed)
    {
        expiry.Stop();
        closedUntil = Now + (closed ? Nanos(control.Value >> 4) : 0);
        if (Enabled)
        {
            expiry.Set(closedUntil + Nanos(control.Value & 15));
        }
    }

    private void Restart()
    {
        if (Now < closedUntil)
        {
            resets.Request(XtResetCause.Watchdog);
        }
        else
        {
            Start(closed: true);
        }
    }
}
