// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// A peripheral of a chip with the AVRxt core: an instance of its kind, whose registers begin at a base address of the chip's
/// data space. The families share the kinds and differ in the instances.
/// </summary>
/// <param name="system">What the chip's peripherals share.</param>
/// <param name="address">The data address of the first register.</param>
/// <param name="domain">The clock that a sleep mode stops while the peripheral does not run in it; <see
/// cref="ClockDomain.System"/> for a peripheral with no work of its own to stop.</param>
public abstract class XtPeripheral
{
    private readonly int address;

    protected XtPeripheral(XtSystem system, int address, ClockDomain domain = ClockDomain.System)
    {
        System = system;
        this.address = address;
        Domain = domain;
        system.Peripherals.Add(this);
    }

    protected XtSystem System { get; }

    protected AvrCpu Cpu => System.Cpu;

    /// <summary>The clock of the peripheral's work.</summary>
    public ClockDomain Domain { get; }

    /// <summary>Whether the peripheral keeps the main clock running in Standby, for its RUNSTDBY bit. In Idle every peripheral
    /// runs, and in Power-Down none does.</summary>
    public virtual bool RunsInStandby => false;

    /// <summary>Puts what is not in the registers in its state after a reset. The registers have theirs already.</summary>
    public virtual void Reset()
    {
    }

    /// <summary>Makes a register of the peripheral.</summary>
    protected AvrRegister Register(int offset, byte writable = 0xFF, byte atReset = 0) => System.Space.Add(address + offset, writable, atReset);

    /// <summary>Makes a 16-bit register of the peripheral, whose TEMP is <paramref name="temp"/>.</summary>
    protected XtWordRegister Word(int offset, AvrRegister temp, ushort atReset = 0, ushort writable = 0xFFFF) =>
        new(System.Space, address + offset, temp, atReset, writable);

    /// <summary>Makes an alarm for work that the main clock does not time.</summary>
    protected XtAlarm Alarm(Action action) => new(Cpu, System.Clock, action);

    /// <summary>Schedules <paramref name="action"/> in the peripheral's clock domain.</summary>
    protected void After(long cycles, Action action) => Cpu.Events.Add(action, cycles, Domain);
}
