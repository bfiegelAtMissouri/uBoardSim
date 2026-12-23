// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "Configuration Change Protection (CCP)", "Stack and
// Stack Pointer", and the CCP register description.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>What a write needs in CPU.CCP before it.</summary>
public enum XtProtectionKey
{
    None,

    /// <summary>0xD8, for protected I/O registers.</summary>
    IoRegister,

    /// <summary>0x9D, for the nonvolatile memory controller's commands and SPM.</summary>
    SelfProgramming,
}

/// <summary>
/// The Configuration Change Protection (CPU.CCP). Its key opens the protected registers for the next four instructions, or to
/// the first store, load from nonvolatile memory, or SLEEP among them. Interrupts wait while it is open, and for up to four
/// instructions after a write of SPL, which the next write of an I/O register ends.
/// </summary>
public sealed class XtProtection
{
    private const byte SelfProgrammingKey = 0x9D, IoRegisterKey = 0xD8;
    private const int OpenInstructions = 4;

    private XtProtectionKey open;
    private int instructionsLeft, instructionsAfterStackWrite;

    public XtProtection(XtDataSpace space, int address)
    {
        Register = space.Add(address);
        Register.OnRead(() => (byte)(XtProtectionKey.IoRegister == open ? 0x01 : XtProtectionKey.SelfProgramming == open ? 0x02 : 0));
        Register.OnWrite(key =>
        {
            instructionsAfterStackWrite = 0;
            open = key switch
            {
                IoRegisterKey => XtProtectionKey.IoRegister,
                SelfProgrammingKey => XtProtectionKey.SelfProgramming,
                _ => XtProtectionKey.None,
            };
            instructionsLeft = OpenInstructions + 1; // this instruction, too
        });
    }

    public AvrRegister Register { get; }

    /// <summary>Whether interrupts wait.</summary>
    public bool HoldsInterrupts => XtProtectionKey.None != open || 0 < instructionsAfterStackWrite;

    /// <summary>Whether a write that needs <paramref name="key"/> takes effect now.</summary>
    public bool IsOpen(XtProtectionKey key) => open == key;

    /// <summary>Ends the open time, and the wait after a write of SPL.</summary>
    public void Close()
    {
        open = XtProtectionKey.None;
        instructionsAfterStackWrite = 0;
    }

    /// <summary>An instruction wrote a register that the core holds.</summary>
    public void CoreRegisterWritten(int classicAddress)
    {
        Close();
        if (AvrCpu.StackPointerAddress == classicAddress)
        {
            instructionsAfterStackWrite = OpenInstructions + 1;
        }
    }

    /// <summary>An instruction has run.</summary>
    public void InstructionDone()
    {
        if (XtProtectionKey.None != open && 0 == --instructionsLeft)
        {
            open = XtProtectionKey.None;
        }
        if (0 < instructionsAfterStackWrite)
        {
            --instructionsAfterStackWrite;
        }
    }
}
