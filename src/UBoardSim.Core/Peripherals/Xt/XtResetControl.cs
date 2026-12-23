// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "RSTCTRL - Reset Controller".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>What resets a chip, as RSTFR's bits show it.</summary>
public enum XtResetCause : byte
{
    PowerOn = 0x01,
    BrownOut = 0x02,
    External = 0x04,
    Watchdog = 0x08,
    Software = 0x10,
    Programmer = 0x20,
}

/// <summary>The reset controller (RSTCTRL): the flags of what reset the chip, which stay until the program clears them or the
/// power comes on, and the software reset.</summary>
public sealed class XtResetControl : XtPeripheral
{
    private readonly AvrRegister flags;
    private byte kept;

    public XtResetControl(XtSystem system, int address)
        : base(system, address)
    {
        flags = Register(0x00, 0x3F);
        flags.AddFlags(0x3F);
        var software = Register(0x01, 0x01);
        system.Space.Protect(software, XtProtectionKey.IoRegister);
        software.OnWrite(value =>
        {
            if (0 != value)
            {
                Requested?.Invoke(XtResetCause.Software);
            }
        });
    }

    /// <summary>Raised when something in the chip asks for a reset.</summary>
    public event Action<XtResetCause>? Requested;

    /// <summary>Asks for a reset.</summary>
    public void Request(XtResetCause cause) => Requested?.Invoke(cause);

    /// <summary>Notes what resets the chip, before its registers are reset.</summary>
    public void Note(XtResetCause cause) => kept = (byte)(XtResetCause.PowerOn == cause ? 0x01 : flags.Value | (byte)cause);

    public override void Reset() => flags.Value = kept;
}
