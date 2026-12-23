// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "SLPCTRL - Sleep Controller".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The sleep controller (SLPCTRL). Idle stops the CPU alone. Standby also stops the peripherals that do not run in it, and the
/// main clock when none does. Power-Down stops them all. The peripherals on the 32.768 kHz clock (RTC, PIT, WDT, and BOD) see
/// to themselves.
/// </summary>
public sealed class XtSleepControl : XtPeripheral
{
    private const byte SleepEnable = 0x01, ModeBits = 0x06;
    private const int Idle = 0, Standby = 1;

    public XtSleepControl(XtSystem system, int address)
        : base(system, address)
    {
        Register(0x00, ModeBits | SleepEnable);
        Cpu.SleepControl = new SleepControlBits(address, SleepEnable, ModeBits);
        Cpu.SleepChanged += SleepChanged;
    }

    /// <summary>The mode the chip sleeps in, or null while it runs.</summary>
    public int? Mode { get; private set; }

    /// <summary>Whether the chip is in Standby.</summary>
    public bool InStandby => Standby == Mode;

    /// <summary>Raised when the chip goes to sleep and when it runs again.</summary>
    public event Action? Changed;

    public override void Reset() => Mode = null;

    private void SleepChanged(bool sleeping)
    {
        Mode = sleeping ? Cpu.SleepMode : null;
        System.Protection.Close();
        int stopped = 0;
        bool clockRuns = !sleeping || Idle == Mode;
        if (!clockRuns)
        {
            foreach (var peripheral in System.Peripherals)
            {
                if (Standby == Mode && peripheral.RunsInStandby)
                {
                    clockRuns = true;
                }
                else
                {
                    stopped |= 1 << (int)peripheral.Domain;
                }
            }
            if (!clockRuns)
            {
                stopped |= 1 << (int)ClockDomain.Io;
            }
        }
        System.MainClockStopped = !clockRuns;
        Cpu.SleepStartupCycles = clockRuns ? 0 : (long)Math.Ceiling(System.Clock.StartupNanos * System.Clock.Frequency / 1e9);
        Cpu.Events.SetFrozen(stopped);
        Changed?.Invoke();
    }
}
