// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 3.2.1 (non-maskable interrupt) and 3.7.5.1 (Cortex-M33 EPPB registers).

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// One Cortex-M33's EPPB registers at 0xE0080000: NMI_MASK0 and NMI_MASK1, which select the interrupt lines that assert the
/// core's NMI, and SLEEPCTRL. A sleeping core takes no time to wake here, so SLEEPCTRL's bits change nothing; WICENACK
/// follows WICENREQ at once.
/// </summary>
public sealed class ExternalPrivateBus
{
    public const uint Base = 0xE008_0000;
    const uint NmiMask0 = 0x0, NmiMask1 = 0x4, SleepControl = 0x8;
    const uint LightSleep = 1, WakeUpControllerRequest = 2, WakeUpControllerAcknowledge = 4;

    ulong nmiMask;
    uint sleepControl = WakeUpControllerRequest;
    bool asserted;

    public static bool Contains(uint address) => Base == (address & 0xFFFF_F000);

    public void Reset()
    {
        nmiMask = 0;
        sleepControl = WakeUpControllerRequest;
        asserted = false;
    }

    public uint Read(uint offset) => offset switch
    {
        NmiMask0 => (uint)nmiMask,
        NmiMask1 => (uint)(nmiMask >> 32),
        SleepControl => sleepControl | (0 != (sleepControl & WakeUpControllerRequest) ? WakeUpControllerAcknowledge : 0),
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        const uint upperLines = 0xF_FFFF;
        switch (offset)
        {
            case NmiMask0: nmiMask = (nmiMask & ~0xFFFF_FFFFul) | value; break;
            case NmiMask1: nmiMask = (nmiMask & 0xFFFF_FFFF) | (ulong)(value & upperLines) << 32; break;
            case SleepControl: sleepControl = value & (LightSleep | WakeUpControllerRequest); break;
        }
    }

    /// <summary>Whether the interrupt lines have just asserted NMI: a selected line is high and none was before.</summary>
    public bool RaisesNmi(ulong lines)
    {
        bool before = asserted;
        asserted = 0 != (lines & nmiMask);
        return asserted && !before;
    }
}
