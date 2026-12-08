// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), the MCUCR register
// descriptions in sections "Interrupts" (IVSEL, IVCE), "I/O-Ports" (PUD), and "Power Management and Sleep Modes"
// (BODS, BODSE); ATmega640/1280/1281/2560/2561 datasheet (Atmel document 2549Q), the MCUCR register descriptions
// (JTD, PUD, IVSEL, IVCE); ATtiny25/45/85 datasheet (Atmel document 2586Q), the MCUCR register description (BODS, PUD,
// SE, SM1:0, BODSE, ISC01:00).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The MCUCR address and the bits that the part has besides PUD.</summary>
public sealed record AvrMcuControlConfig
{
    public required int MCUCR { get; init; }

    /// <summary>The PUD, BODS, and BODSE bits: 0x10, 0x40, and 0x20 on the ATmega328P; 0x40, 0x80, and 0x04 on the
    /// ATtiny25/45/85.</summary>
    public byte PudMask { get; init; } = 0x10;
    public byte BodsMask { get; init; } = 0x40;
    public byte BodseMask { get; init; } = 0x20;

    /// <summary>IVSEL and IVCE, the interrupt vector select (not on parts without a boot loader section).</summary>
    public bool HasIvsel { get; init; } = true;

    /// <summary>The bits of other functions that MCUCR holds, stored as written: SE, SM1:0, and ISC01:00 on the
    /// ATtiny25/45/85, whose sleep mode control and external interrupt sense control read them.</summary>
    public byte SharedBits { get; init; }

    /// <summary>BODS and BODSE, the brown-out detector sleep disable (the ATmega328P).</summary>
    public bool HasBods { get; init; }

    /// <summary>The register with BODS and BODSE when it is not MCUCR: BODCR on the ATtiny2313A/4313, whose bits are
    /// named BPDS and BPDSE. 0 for MCUCR.</summary>
    public int BodsRegister { get; init; }

    /// <summary>JTD, the JTAG interface disable (the ATmega2560).</summary>
    public bool HasJtd { get; init; }

    /// <summary>The PORTx address of the port with the JTAG pins (0 for none), and the pin numbers of TCK, TMS, TDO,
    /// and TDI.</summary>
    public int JtagPort { get; init; }
    public IReadOnlyList<int> JtagPins { get; init; } = [];
}

/// <summary>The MCU control registers of the supported parts.</summary>
public static class AvrMcuControlConfigs
{
    public static readonly AvrMcuControlConfig Atmega328 = new() { MCUCR = 0x55, HasBods = true };

    /// <summary>The ATmega2560: TCK, TMS, TDO, and TDI are PF4 to PF7.</summary>
    public static readonly AvrMcuControlConfig Atmega2560 = new()
    {
        MCUCR = 0x55, HasJtd = true, JtagPort = 0x31, JtagPins = [4, 5, 6, 7],
    };

    /// <summary>The ATtiny25/45/85 and ATtiny24/44/84: BODS (bit 7), PUD (6), SE (5), SM1:0 (4:3), BODSE (2), and
    /// ISC01:00 (1:0).</summary>
    public static readonly AvrMcuControlConfig Attiny85 = new()
    {
        MCUCR = 0x55, HasBods = true, PudMask = 0x40, BodsMask = 0x80, BodseMask = 0x04, HasIvsel = false,
        SharedBits = 0x3B,
    };
}

/// <summary>
/// MCUCR, the MCU Control Register. PUD disables the pull-ups of every port. IVSEL moves the interrupt vectors to the
/// start of the boot loader section; it changes only by the timed sequence (IVCE written to 1, then within 4 cycles
/// IVSEL written with IVCE 0), and interrupts are not taken from the cycle IVCE is set until after the instruction
/// that follows the IVSEL write, or for 4 cycles. BODS turns the brown-out detector off for a sleep: it is set by
/// writing BODS and BODSE to 1, then within 4 cycles BODS to 1 and BODSE to 0, and clears itself 3 cycles later. JTD
/// changes only when it is written with the same value twice within 4 cycles. While the JTAGEN fuse is programmed and
/// JTD is 0, the JTAG interface has the JTAG pins (PF4 to PF7 on the ATmega2560): they are not port pins, TCK, TMS, and
/// TDI have their pull-ups on (through a reset too), and TDO is tri-stated (the JTAG protocol itself is not modeled,
/// so TDO never shifts data out).
/// </summary>
public sealed class AvrMcuControl
{
    private const byte JTD = 0x80, IVSEL = 0x02, IVCE = 0x01;
    private readonly byte PUD, BODS, BODSE;

    /// <summary>The cycles in which BODS and IVSEL can be set after BODSE and IVCE, and the cycles BODS stays set.</summary>
    private const int TimedWindowCycles = 4, BodsActiveCycles = 3;

    private readonly AvrCpu cpu;
    private readonly AvrMcuControlConfig config;
    private bool jtagFuseProgrammed;
    private int bootStartWord;
    private readonly int mcucr;
    private long bodseUntil = long.MinValue;
    private long bodsUntil = long.MinValue;
    private long ivceUntil = long.MinValue;

    /// <summary>The JTD value of the last MCUCR write, and the cycle until which writing it again changes JTD.</summary>
    private byte jtdWritten;
    private long jtdUntil = long.MinValue;

    /// <param name="bootStartWord">The word address that IVSEL moves the interrupt vectors to.</param>
    /// <param name="config">The MCUCR address and bits; null for the ATmega328P's.</param>
    /// <param name="jtagFuseProgrammed">True when the JTAGEN fuse is programmed.</param>
    public AvrMcuControl(AvrCpu cpu, int bootStartWord, AvrMcuControlConfig? config = null,
        bool jtagFuseProgrammed = false)
    {
        this.cpu = cpu;
        this.bootStartWord = bootStartWord;
        config ??= AvrMcuControlConfigs.Atmega328;
        this.config = config;
        this.jtagFuseProgrammed = jtagFuseProgrammed;
        mcucr = config.MCUCR;
        PUD = config.PudMask;
        BODS = config.BodsMask;
        BODSE = config.BodseMask;
        bool hasBods = config.HasBods && 0 == config.BodsRegister;
        bool hasJtd = config.HasJtd;
        bool hasIvsel = config.HasIvsel;
        // A hook already on MCUCR (the external interrupt sense control's, on the ATtiny25/45/85) sees the stored value.
        var sharedHook = cpu.WriteHooks[mcucr];
        cpu.WriteHooks[mcucr] = (value, oldValue, address, mask) =>
        {
            byte kept = (byte)((hasIvsel ? IVSEL : 0) | (hasJtd ? JTD : 0));
            byte stored = (byte)((value & (PUD | config.SharedBits)) | (oldValue & kept));

            if (hasJtd)
            {
                byte jtd = (byte)(value & JTD);
                if (cpu.Cycles < jtdUntil && jtd == jtdWritten)
                {
                    stored = (byte)((stored & ~JTD) | jtd);
                    jtdUntil = long.MinValue;
                }
                else
                {
                    jtdWritten = jtd;
                    jtdUntil = cpu.Cycles + TimedWindowCycles;
                }
            }

            if (hasBods && 0 != (value & BODS) && 0 != (value & BODSE))
            {
                bodseUntil = cpu.Cycles + TimedWindowCycles;
                stored |= BODSE;
                cpu.AddClockEvent(() => cpu.Data[mcucr] &= unchecked((byte)~BODSE), TimedWindowCycles);
            }
            else if (hasBods && 0 != (value & BODS) && cpu.Cycles < bodseUntil)
            {
                bodseUntil = long.MinValue;
                bodsUntil = cpu.Cycles + BodsActiveCycles;
                stored |= BODS;
                cpu.AddClockEvent(() => cpu.Data[mcucr] &= unchecked((byte)~BODS), BodsActiveCycles);
            }
            else if (BodsActive)
            {
                stored |= BODS;
            }

            if (hasIvsel && 0 != (value & IVCE))
            {
                ivceUntil = cpu.Cycles + TimedWindowCycles;
                cpu.InterruptsBlockedUntil = ivceUntil;
                stored |= IVCE;
                cpu.AddClockEvent(() => cpu.Data[mcucr] &= unchecked((byte)~IVCE), TimedWindowCycles);
            }
            else if (hasIvsel && cpu.Cycles < ivceUntil)
            {
                ivceUntil = long.MinValue;
                stored = (byte)((stored & ~IVSEL) | (value & IVSEL));
                cpu.InterruptVectorBase = 0 != (value & IVSEL) ? bootStartWord : 0;
                // Interrupts wait until after the instruction that follows this one.
                cpu.InterruptsBlockedUntil = cpu.Cycles + 2;
            }

            cpu.Data[mcucr] = stored;
            if (0 != ((oldValue ^ stored) & JTD))
            {
                ApplyJtagPins();
            }
            bool pullUpsDisabled = 0 != (stored & PUD);
            if (pullUpsDisabled != cpu.PullUpsDisabled)
            {
                cpu.PullUpsDisabled = pullUpsDisabled;
                foreach (var port in cpu.GpioPorts)
                {
                    port.RefreshPullUps();
                }
            }
            sharedHook?.Invoke(stored, oldValue, address, mask);
            return true;
        };
        if (config.HasBods && 0 != config.BodsRegister)
        {
            AttachBodsRegister(config.BodsRegister);
        }
    }

    /// <summary>True while the JTAG interface has its pins: JTAGEN programmed and JTD 0.</summary>
    /// <summary>Takes new fuses: the boot loader section's start (where IVSEL moves the vectors) and JTAGEN.</summary>
    public void SetFuses(int bootStartWord, bool jtagFuseProgrammed)
    {
        this.bootStartWord = bootStartWord;
        this.jtagFuseProgrammed = jtagFuseProgrammed;
    }

    public bool JtagEnabled => jtagFuseProgrammed && 0 != config.JtagPort && 0 == (cpu.Data[mcucr] & JTD);

    /// <summary>BODS and BODSE in their own register (BODCR): the same timed sequence as in MCUCR, and the other bits
    /// read 0.</summary>
    private void AttachBodsRegister(int register)
    {
        cpu.WriteHooks[register] = (value, _, _, _) =>
        {
            byte stored = 0;
            if (0 != (value & BODS) && 0 != (value & BODSE))
            {
                bodseUntil = cpu.Cycles + TimedWindowCycles;
                stored |= BODSE;
                cpu.AddClockEvent(() => cpu.Data[register] &= unchecked((byte)~BODSE), TimedWindowCycles);
            }
            else if (0 != (value & BODS) && cpu.Cycles < bodseUntil)
            {
                bodseUntil = long.MinValue;
                bodsUntil = cpu.Cycles + BodsActiveCycles;
                stored |= BODS;
                cpu.AddClockEvent(() => cpu.Data[register] &= unchecked((byte)~BODS), BodsActiveCycles);
            }
            else if (BodsActive)
            {
                stored |= BODS;
            }
            cpu.Data[register] = stored;
            return true;
        };
    }

    /// <summary>Gives the JTAG pins to the JTAG interface or back to their port, as <see cref="JtagEnabled"/> says.
    /// The board calls this after it resets the ports.</summary>
    public void ApplyJtagPins()
    {
        if (0 == config.JtagPort || !cpu.GpioByPort.TryGetValue(config.JtagPort, out var port))
        {
            return;
        }
        bool enabled = JtagEnabled;
        for (int index = 0; config.JtagPins.Count > index; ++index)
        {
            // TDO (the third pin) is tri-stated without a pull-up; the others have their pull-ups on.
            var mode = !enabled ? PortFunctionOverride.None
                : 2 == index ? PortFunctionOverride.Input : PortFunctionOverride.InputPullUp;
            port.SetPortFunctionOverride(config.JtagPins[index], mode);
        }
    }

    /// <summary>True while BODS is set: a SLEEP now turns the brown-out detector off.</summary>
    public bool BodsActive => cpu.Cycles < bodsUntil;

    /// <summary>Clears MCUCR after a reset: the pull-ups enabled, and the vectors at address 0.</summary>
    public void Reset()
    {
        cpu.Data[mcucr] = 0;
        if (0 != config.BodsRegister)
        {
            cpu.Data[config.BodsRegister] = 0;
        }
        jtdUntil = long.MinValue;
        bodseUntil = long.MinValue;
        bodsUntil = long.MinValue;
        ivceUntil = long.MinValue;
        cpu.InterruptVectorBase = 0;
        if (cpu.PullUpsDisabled)
        {
            cpu.PullUpsDisabled = false;
            foreach (var port in cpu.GpioPorts)
            {
                port.RefreshPullUps();
            }
        }
    }
}
