// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>What the peripherals of a chip with the AVRxt core share: the core, its data space, the Configuration Change
/// Protection, the interrupt controller, and the clock.</summary>
public sealed class XtSystem
{
    /// <summary>The data address of CPU.CCP.</summary>
    private const int ProtectionAddress = 0x34;

    /// <param name="flash">The flash, in words.</param>
    /// <param name="interruptControllerAddress">The data address of CPUINT.</param>
    /// <param name="clockAddress">The data address of CLKCTRL.</param>
    public XtSystem(ushort[] flash, XtMemoryMap map, int interruptControllerAddress = 0x110, int clockAddress = 0x60)
    {
        Space = new XtDataSpace(map);
        Protection = new XtProtection(Space, ProtectionAddress);
        Space.Protection = Protection;
        Interrupts = new XtInterrupts(Space, Protection, interruptControllerAddress);
        Cpu = new AvrCpu(flash, Space, AvrCore.Xt)
        {
            InterruptUnit = Interrupts,
            Instructions = Instructions,
            CoreRegisterWritten = Protection.CoreRegisterWritten,
        };
        Clock = new XtClock(this, clockAddress);
    }

    /// <summary>The instructions that not every AVR has and these chips do.</summary>
    public const AvrInstructionGroups Instructions =
        AvrInstructionGroups.Multiply | AvrInstructionGroups.LongJump | AvrInstructionGroups.SpmPostIncrement;

    public AvrCpu Cpu { get; }

    public XtDataSpace Space { get; }

    public XtProtection Protection { get; }

    public XtInterrupts Interrupts { get; }

    public XtClock Clock { get; }

    /// <summary>The peripherals, in the order they were made.</summary>
    public List<XtPeripheral> Peripherals { get; } = [];

    /// <summary>Whether a sleep mode has stopped the main clock, and with it the edge detection of most pins.</summary>
    public bool MainClockStopped { get; set; }

    /// <summary>Resets the core, the registers, and the peripherals. SRAM keeps its contents.</summary>
    public void Reset()
    {
        Cpu.Reset();
        Cpu.SREG = 0;
        MainClockStopped = false;
        Protection.Close();
        Space.ResetRegisters();
        foreach (var peripheral in Peripherals)
        {
            peripheral.Reset();
        }
    }

    /// <summary>Runs one instruction, then what is due.</summary>
    public void RunInstruction()
    {
        AvrInstruction.Execute(Cpu);
        Protection.InstructionDone();
    }
}
