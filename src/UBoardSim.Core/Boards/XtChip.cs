// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "RSTCTRL - Reset Controller" and "Wake-Up Time".

using UBoardSim.Avr;
using UBoardSim.Components;
using UBoardSim.Core.Peripherals;
using UBoardSim.Core.Peripherals.Xt;
using UBoardSim.Debug;

namespace UBoardSim.Core.Boards;

/// <summary>
/// A chip with the AVRxt core: the core, the peripherals that every family has, its power and resets, and running it. A family
/// adds its ports and its other peripherals.
/// </summary>
public abstract class XtChip : IAvrDebugTarget, IBoardTime
{
    /// <summary>The time from the release of a reset to the first instruction, without the SUT fuse's.</summary>
    private const double ResetNanos = 200_000;

    /// <summary>The supply voltages at which the chip loses its state, and at which it starts again (POR).</summary>
    private const double PowerLostVolts = 1.2, PowerBackVolts = 1.6;

    private readonly IEepromBackend eeprom;
    private readonly XtOutsideTimers outsideTimers;
    private bool powered, resetPinLow, powerLost;

    /// <param name="map">Where the memories are.</param>
    /// <param name="eeprom">The EEPROM's contents.</param>
    /// <param name="monitorVector">The vector of the BOD's voltage level monitor.</param>
    protected XtChip(XtMemoryMap map, XtFuses fuses, IEepromBackend eeprom, int monitorVector)
    {
        this.eeprom = eeprom;
        var flash = new ushort[map.FlashBytes / 2];
        Array.Fill(flash, (ushort)0xFFFF);
        System = new XtSystem(flash, map);
        Fuses = fuses;
        ResetControl = new XtResetControl(System, 0x40);
        ResetControl.Requested += cause => pendingReset = cause;
        Sleep = new XtSleepControl(System, 0x50);
        BrownOut = new XtBod(System, 0x80, monitorVector, Sleep, ResetControl);
        Watchdog = new XtWatchdog(System, 0x100, ResetControl);
        Crc = new XtCrc(System, 0x120, 1);
        Execution = new CoreExecutionControl(1, address => IAvrDebugTarget.BreakOpcode == Cpu.ProgramWord((int)(address >> 1)),
            resumesPastBreak: true);
        Cpu.Execution = Execution;
        outsideTimers = new XtOutsideTimers(Cpu, Clock);
    }

    /// <summary>The reset that something in the chip asked for during the current step, which ends with it.</summary>
    private XtResetCause? pendingReset;

    /// <summary>What the peripherals share.</summary>
    public XtSystem System { get; }

    public AvrCpu Cpu => System.Cpu;

    public XtClock Clock => System.Clock;

    /// <summary>The fuses. A change takes effect at the next reset.</summary>
    public XtFuses Fuses { get; set; }

    public XtResetControl ResetControl { get; }

    public XtSleepControl Sleep { get; }

    public XtBod BrownOut { get; }

    public XtWatchdog Watchdog { get; }

    public XtCrc Crc { get; }

    public CoreExecutionControl Execution { get; }

    /// <summary>The supply voltage, which is also the analog supply. The chip loses its state when it falls too low, and starts
    /// again when it is back.</summary>
    public double SupplyVolts
    {
        get => BrownOut.SupplyVolts;
        set
        {
            BrownOut.SupplyVolts = value;
            if (powered && powerLost != value < (powerLost ? PowerBackVolts : PowerLostVolts))
            {
                powerLost = !powerLost;
                if (powerLost)
                {
                    ResetSystem();
                }
                else
                {
                    Begin();
                }
            }
            SupplyChanged?.Invoke();
        }
    }

    /// <summary>Raised when the supply voltage changes.</summary>
    public event Action? SupplyChanged;

    /// <summary>Whether the chip is held in reset: its RESET pin is low, it has no power or too little, or the check of its
    /// flash has failed.</summary>
    public bool HeldInReset => !powered || powerLost || resetPinLow || BrownOut.HoldsReset || Crc.HoldsStart;

    /// <summary>The time since power-on, in seconds.</summary>
    public double TimeSeconds => Clock.TimeNanos / 1e9;

    /// <summary>Raised after a reset has put the chip in its initial state.</summary>
    public event Action<XtResetCause>? HasReset;

    /// <summary>Loads the fuses into the peripherals that take them, before their registers are reset.</summary>
    protected virtual void LoadFuses()
    {
        Clock.SetFuses(Fuses.OscillatorHertz, Fuses.CalibrationLocked, FactoryCalibration);
        BrownOut.SetFuse(Fuses.Bodcfg);
        Watchdog.SetFuse(Fuses.Wdtcfg);
        Crc.Fuses = Fuses;
    }

    /// <summary>CAL20M as the factory set it.</summary>
    protected abstract byte FactoryCalibration { get; }

    /// <summary>Loads an Intel HEX program into the flash.</summary>
    public int LoadHex(string hexText) => IntelHex.Load(hexText, Cpu);

    public void LoadProgram(ReadOnlySpan<byte> image) => Cpu.LoadProgramBytes(image);

    /// <summary>Turns the power on: SRAM starts from 0, and time too.</summary>
    public void PowerOn()
    {
        powered = true;
        powerLost = PowerBackVolts > SupplyVolts;
        Begin();
        outsideTimers.RestartTime();
    }

    private void Begin()
    {
        System.Space.ClearSram();
        Cpu.GeneralRegisters.Clear();
        Reset(XtResetCause.PowerOn);
    }

    /// <summary>Turns the power off: the pins go to high impedance.</summary>
    public void PowerOff()
    {
        ResetSystem();
        powered = false;
    }

    private void ResetSystem()
    {
        System.Reset();
        outsideTimers.SetAlarm();
    }

    /// <summary>Presses (true) or releases the reset button. The chip starts at the release. Without RSTPINCFG the pin is an
    /// I/O pin, and nothing happens.</summary>
    public void HoldResetPin(bool low)
    {
        if (!Fuses.ResetPinEnabled || resetPinLow == low)
        {
            return;
        }
        resetPinLow = low;
        if (powered)
        {
            Reset(XtResetCause.External);
        }
    }

    /// <summary>Resets the chip. The CPU runs after the start-up time.</summary>
    public void Reset(XtResetCause cause)
    {
        pendingReset = null;
        ResetControl.Note(cause);
        LoadFuses();
        ResetSystem();
        bool supply = XtResetCause.PowerOn == cause || XtResetCause.BrownOut == cause;
        double nanos = ResetNanos + (supply ? Fuses.StartupMilliseconds * 1e6 : 0);
        Cpu.StalledUntil = Cpu.Cycles + (long)Math.Ceiling(nanos * Clock.Frequency / 1e9);
        HasReset?.Invoke(cause);
    }

    /// <summary>Does <paramref name="action"/> after a time that the chip's clock settings and resets do not change.</summary>
    public void Schedule(double delaySeconds, Action action) => outsideTimers.Add(delaySeconds * 1e9, action);

    /// <summary>Whether the CPU cannot run now.</summary>
    private bool Halted => HeldInReset || Cpu.Cycles < Cpu.StalledUntil || null != Cpu.Unsupported;

    /// <summary>The cycle to go to while the CPU does not run: that of the next event, or of the end of the halt.</summary>
    private long NextCycle(long limit)
    {
        long next = Math.Min(Cpu.Events.NextCycles ?? long.MaxValue, limit);
        if (!HeldInReset && Cpu.Cycles < Cpu.StalledUntil)
        {
            next = Math.Min(next, Cpu.StalledUntil);
        }
        return Math.Max(next, Cpu.Cycles);
    }

    /// <summary>Runs one instruction, or goes to the next event while the CPU halts or sleeps, but not past
    /// <paramref name="limit"/>.</summary>
    public void Step(long limit = long.MaxValue)
    {
        if (Halted || Cpu.Sleeping && !Cpu.WakesNow)
        {
            long next = NextCycle(limit);
            Cpu.Cycles = long.MaxValue == next ? Cpu.Cycles + 1 : next;
        }
        else if (!Cpu.Sleeping)
        {
            if (Execution.HaltBefore(0, 2 * (uint)Cpu.PC))
            {
                return; // halted for a debugger: no instruction, no time
            }
            System.RunInstruction();
            Execution.AfterStep(0);
        }
        Cpu.Tick();
        if (pendingReset is { } cause)
        {
            Reset(cause);
        }
    }

    /// <summary>Runs for a number of cycles of the main clock. The last instruction may take a few more.</summary>
    public void RunCycles(long cycles)
    {
        long end = Cpu.Cycles + cycles;
        while (Cpu.Cycles < end && !Execution.Halted)
        {
            Step(end);
        }
    }

    /// <summary>Runs until the time since power-on is <paramref name="nanos"/>, whatever the clock's frequency becomes.
    /// </summary>
    public void RunUntil(double nanos)
    {
        while (Clock.TimeNanos < nanos && !Execution.Halted)
        {
            StepTowards(nanos);
        }
    }

    /// <summary>Does one <see cref="Step"/>, but does not go past a time while the CPU halts or sleeps.</summary>
    public void StepTowards(double nanos) =>
        Step(Cpu.Cycles + Math.Max(1, (long)Math.Ceiling((nanos - Clock.TimeNanos) * Clock.Frequency / 1e9)));

    public void RunMilliseconds(double milliseconds) => RunUntil(Clock.TimeNanos + milliseconds * 1e6);

    AvrCpu IAvrDebugTarget.DebugCpu => Cpu;

    void IAvrDebugTarget.DebugReset() => PowerOn();

    byte? IAvrDebugTarget.DebugRead(uint address)
    {
        if (IAvrDebugTarget.DataBase > address)
        {
            return Cpu.ProgramBytesLength > address ? Cpu.ReadProgramByte((int)address) : null;
        }
        if (IAvrDebugTarget.EepromBase > address)
        {
            return Cpu.Peek((int)(address - IAvrDebugTarget.DataBase));
        }
        uint offset = address - IAvrDebugTarget.EepromBase;
        return System.Space.Map.EepromBytes > offset ? eeprom.ReadMemory((int)offset) : null;
    }

    bool IAvrDebugTarget.DebugWrite(uint address, byte value)
    {
        if (IAvrDebugTarget.DataBase > address)
        {
            Cpu.WriteProgramByte((int)address, value);
            return Cpu.ProgramBytesLength > address;
        }
        if (IAvrDebugTarget.EepromBase > address)
        {
            Cpu.Poke((int)(address - IAvrDebugTarget.DataBase), value);
            return true;
        }
        int offset = (int)(address - IAvrDebugTarget.EepromBase);
        if (System.Space.Map.EepromBytes <= offset)
        {
            return false;
        }
        eeprom.EraseMemory(offset);
        eeprom.WriteMemory(offset, value);
        return true;
    }
}
