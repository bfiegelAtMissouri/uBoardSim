// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 2.1.5 (bus errors), 2.1.6 (the global exclusive monitor), 3.8.3 (memory protection),
// and 4.2.1 (memory that code cannot run from).

using UBoardSim.Arm;
using UBoardSim.RiscV;

namespace UBoardSim.Rp2350;

/// <summary>
/// A Hazard3 core's way to its <see cref="CoreBus"/>: each access is checked against the core's memory protection, and a
/// refused one becomes a RISC-V access fault. Instructions come only from the ROM, the XIP windows, and SRAM. The wait
/// states of the accesses add up until the core takes them (<see cref="TakeWaitCycles"/>): the pipeline stands still during
/// a load's or store's data phase. The fetch follows the Cortex-M33's measured rules (<see cref="CoreBus.Fetch16"/>), which
/// is unverified for the Hazard3.
/// </summary>
public sealed class Hazard3Bus(CoreBus bus, Hazard3Pmp protection) : IRiscVBus
{
    int waitCycles;

    /// <summary>The core, whose privilege level the checks take.</summary>
    public RiscVCpu? Cpu { get; set; }

    /// <summary>The wait states since the last call.</summary>
    public int TakeWaitCycles()
    {
        int cycles = waitCycles + bus.TakeWaitCycles();
        waitCycles = 0;
        return cycles;
    }

    /// <summary>User mode is Non-secure and unprivileged on the bus, and Machine mode Secure and privileged (datasheet section
    /// 10.6.2).</summary>
    void SetPrivilege(RiscVPrivilege privilege)
    {
        bool machine = RiscVPrivilege.Machine == privilege;
        if (machine == machineAccess) return;
        machineAccess = machine;
        bus.SetSecurity(!machine, machine);
    }

    bool machineAccess = true;

    void Check(uint address, int size, bool write)
    {
        SetPrivilege(Cpu!.LoadStorePrivilege);
        if (!protection.AllowsData(address, write, Cpu!.LoadStorePrivilege))
            throw new RiscVBusException(address, write) { Protection = true };
        waitCycles += bus.AccessWaitCycles(address, size, write);
    }

    public byte Read8(uint address)
    {
        Check(address, 1, false);
        try { return bus.Read8(address); }
        catch (ArmBusException) { throw new RiscVBusException(address); }
    }

    public ushort Read16(uint address)
    {
        Check(address, 2, false);
        try { return bus.Read16(address); }
        catch (ArmBusException) { throw new RiscVBusException(address); }
    }

    public uint Read32(uint address)
    {
        Check(address, 4, false);
        try { return bus.Read32(address); }
        catch (ArmBusException) { throw new RiscVBusException(address); }
    }

    public void Write8(uint address, byte value)
    {
        Check(address, 1, true);
        try { bus.Write8(address, value); }
        catch (ArmBusException) { throw new RiscVBusException(address, true); }
    }

    public void Write16(uint address, ushort value)
    {
        Check(address, 2, true);
        try { bus.Write16(address, value); }
        catch (ArmBusException) { throw new RiscVBusException(address, true); }
    }

    public void Write32(uint address, uint value)
    {
        Check(address, 4, true);
        try { bus.Write32(address, value); }
        catch (ArmBusException) { throw new RiscVBusException(address, true); }
    }

    public ushort Fetch16(uint address)
    {
        var cpu = Cpu!;
        const uint firstPeripheral = 0x4000_0000;
        // The second halfword of a 32-bit instruction is the one 2 past the PC.
        if (firstPeripheral <= address || !protection.AllowsFetch(address, cpu.Privilege)
            || (cpu.Pc + 2 == address && protection.Straddles(cpu.Pc))) throw new RiscVBusException(address);
        SetPrivilege(cpu.Privilege);
        try { return bus.Fetch16(address); }
        catch (ArmBusException) { throw new RiscVBusException(address); }
    }
}
