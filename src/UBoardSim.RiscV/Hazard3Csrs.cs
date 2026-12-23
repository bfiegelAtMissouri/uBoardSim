// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 3.8.9 (Hazard3's control and status registers), and erratum RP2350-E29; Hazard3
// release v1.0-rc1, hdl/hazard3_csr.v and hdl/hazard3_triggers.v (Apache 2.0).

namespace UBoardSim.RiscV;

/// <summary>
/// The CSRs of a Hazard3 core beyond the standard ones of <see cref="RiscVCpu"/>, as the RP2350 has them: the interrupt
/// controller's (<see cref="Hazard3InterruptController"/>), the memory protection's (<see cref="Hazard3Pmp"/>), MSLEEP
/// (which holds what is written; the depth of sleep changes nothing), menvcfg and menvcfgh (which read 0), and the trigger
/// module's: four triggers that match the address of an instruction and raise the breakpoint exception while tcontrol.mte is
/// set, before it executes. DCSR, DPC, and DMDATA0 exist only in debug mode, so they are illegal here.
/// </summary>
public sealed class Hazard3Csrs : IRiscVCustomCsrs
{
    public const int Msleep = 0xBF0, Menvcfg = 0x30A, Menvcfgh = 0x31A, Tselect = 0x7A0, Tdata1 = 0x7A1, Tdata2 = 0x7A2,
        Tinfo = 0x7A4, Tcontrol = 0x7A5;

    const int Triggers = 4;

    // tdata1 (mcontrol): the type (2, an address match), the action (bit 12: 0 a breakpoint exception, 1 debug mode), and
    // the enables for machine mode, user mode, and execution.
    const uint TriggerType = 0x2000_0000, TriggerAction = 1u << 12, TriggerMachine = 1u << 6, TriggerUser = 1u << 3,
        TriggerExecute = 1u << 2, AddressMatchInfo = 1u << 2;

    const uint TriggersEnabled = 1u << 3, TriggersWereEnabled = 1u << 7;

    readonly RiscVCpu cpu;
    readonly uint[] triggerControl = new uint[Triggers], triggerAddress = new uint[Triggers];
    readonly uint?[] hooked = new uint?[Triggers];
    uint sleep, triggerSelect, triggersEnabled;

    /// <param name="cpu">The core, which asks this object for its CSRs from now on.</param>
    /// <param name="interrupts">The number of external interrupts.</param>
    /// <param name="protection">The core's memory protection, which its bus asks.</param>
    public Hazard3Csrs(RiscVCpu cpu, int interrupts, Hazard3Pmp protection)
    {
        Protection = protection;
        this.cpu = cpu;
        Interrupts = new Hazard3InterruptController(cpu, interrupts);
        cpu.CustomCsrs = this;
    }

    public Hazard3InterruptController Interrupts { get; }

    public Hazard3Pmp Protection { get; }

    public void Reset()
    {
        Interrupts.Reset();
        Protection.Reset();
        sleep = triggerSelect = triggersEnabled = 0;
        Array.Clear(triggerControl);
        Array.Clear(triggerAddress);
        PlaceTriggers();
    }

    public bool Implements(int number) => number is Msleep or Menvcfg or Menvcfgh or (>= Tselect and <= Tdata2) or Tinfo
        or Tcontrol || Hazard3InterruptController.Implements(number) || Hazard3Pmp.Implements(number);

    public uint Read(int number, uint operand) => Read(number, operand, RiscVCsrOperation.Set);

    public uint Read(int number, uint operand, RiscVCsrOperation operation)
    {
        if (Hazard3InterruptController.Implements(number)) return Interrupts.Read(number, operand, operation);
        if (Hazard3Pmp.Implements(number)) return Protection.Read(number);
        return number switch
        {
            Msleep => sleep,
            Tselect => triggerSelect,
            Tdata1 => TriggerType | triggerControl[triggerSelect],
            Tdata2 => triggerAddress[triggerSelect],
            Tinfo => AddressMatchInfo,
            Tcontrol => triggersEnabled,
            _ => 0,
        };
    }

    public void Write(int number, uint value) => Write(number, value, value, RiscVCsrOperation.Write);

    public void Write(int number, uint value, uint operand, RiscVCsrOperation operation)
    {
        if (Hazard3InterruptController.Implements(number))
        {
            Interrupts.Write(number, value, operand, operation);
            return;
        }
        if (Hazard3Pmp.Implements(number))
        {
            Protection.Write(number, value);
            return;
        }
        switch (number)
        {
            case Msleep: sleep = value & 7; return;
            case Tselect: triggerSelect = value & (Triggers - 1); return;
            case Tdata1:
                // DMODE (bit 27) is writable only from debug mode, so it stays 0.
                triggerControl[triggerSelect] = value & (TriggerAction | TriggerMachine | TriggerUser | TriggerExecute);
                break;
            case Tdata2: triggerAddress[triggerSelect] = value; break;
            case Tcontrol: triggersEnabled = value & (TriggersEnabled | TriggersWereEnabled); return;
            default: return;
        }
        PlaceTriggers();
    }

    /// <summary>Puts a hook in the core at each trigger's address.</summary>
    void PlaceTriggers()
    {
        for (int i = 0; Triggers > i; ++i)
        {
            if (hooked[i] is uint old) cpu.SetHook(old, null);
            hooked[i] = null;
        }
        for (int i = 0; Triggers > i; ++i)
        {
            if (0 == (triggerControl[i] & TriggerExecute)) continue;
            hooked[i] = triggerAddress[i];
            cpu.SetHook(triggerAddress[i], Triggered);
        }
    }

    bool Triggered(RiscVCpu core)
    {
        if (0 == (triggersEnabled & TriggersEnabled)) return false;
        uint mode = RiscVPrivilege.Machine == core.Privilege ? TriggerMachine : TriggerUser;
        for (int i = 0; Triggers > i; ++i)
        {
            // An action of 1 needs DMODE, so without a debugger it does nothing.
            if (core.Pc != triggerAddress[i] || 0 == (triggerControl[i] & TriggerExecute)
                || 0 == (triggerControl[i] & mode) || 0 != (triggerControl[i] & TriggerAction)) continue;
            core.RaiseTriggerBreakpoint(writesCsr: true);
            return true;
        }
        return false;
    }

    public void TrapEntered(uint cause)
    {
        Interrupts.TrapEntered(cause);
        triggersEnabled = 0 != (triggersEnabled & TriggersEnabled) ? TriggersWereEnabled : 0;
    }

    public void TrapReturned()
    {
        Interrupts.TrapReturned();
        uint previous = triggersEnabled & TriggersWereEnabled;
        triggersEnabled = 0 != previous ? previous | TriggersEnabled : 0;
    }
}
