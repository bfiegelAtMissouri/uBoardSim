// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.RiscV;

namespace UBoardSim.Tests;

/// <summary>
/// The parts of a Hazard3 core that the standard RISC-V core lacks, as the RP2350 has them: the Xh3 instructions, the
/// interrupt controller, the memory protection, the triggers, and the CSRs' reset values. References: RP2350 Datasheet,
/// section 3.8 and errata RP2350-E6, E7, E29, and E31; Hazard3's documentation and its commit 617a7f6e, which describes the
/// cause of E31.
/// </summary>
public class Hazard3Tests
{
    const uint Start = RiscVTestBus.RamStart, Handler = Start + 0x1000, Data = Start + 0x2000;
    const int CsrWrite = 1, CsrSet = 2, CsrClear = 3, CsrSetImmediate = 6, CsrClearImmediate = 7;
    const uint Block = 0x0000_2033, Unblock = 0x0010_2033;

    static (RiscVCpu Cpu, RiscVTestBus Bus, Hazard3Csrs Csrs) Core(params uint[] program)
    {
        var bus = new RiscVTestBus();
        bus.Load(Start, program);
        var cpu = new RiscVCpu(bus, RiscVCoreConfiguration.Hazard3 with { ResetVector = Start, ResetTrapVector = Handler });
        var csrs = new Hazard3Csrs(cpu, 52, new Hazard3Pmp());
        return (cpu, bus, csrs);
    }

    static uint Csr(RiscVCpu cpu, int number)
    {
        Assert.True(cpu.TryReadCsr(number, out uint value));
        return value;
    }

    /// <summary>Executes one CSR instruction with <paramref name="operand"/> in x5; returns what it read.</summary>
    static uint Execute(RiscVCpu cpu, RiscVTestBus bus, int funct3, int csr, uint operand)
    {
        const uint scratch = Start + 0x3000;
        uint pc = cpu.Pc;
        bus.Load(scratch, RiscVEncoder.Csr(funct3, 6, csr, 5));
        cpu.SetX(5, operand);
        cpu.Pc = scratch;
        cpu.Step();
        Assert.Equal(scratch + 4, cpu.Pc);
        cpu.Pc = pc;
        return cpu.GetX(6);
    }

    [Fact(DisplayName = "Hazard3: a reset core has the RP2350's ID registers, vectors, inhibited counters, and MPP")]
    public void ResetValues()
    {
        var cpu = new RiscVCpu(new RiscVTestBus(), RiscVCoreConfiguration.Hazard3);
        Assert.Equal(0x7DFCu, cpu.Pc);
        Assert.Equal(0x7FFCu, Csr(cpu, RiscVCpu.Mtvec));
        Assert.Equal(0x1800u, Csr(cpu, RiscVCpu.Mstatus) & 0x1800);
        Assert.Equal(0x493u, Csr(cpu, 0xF11));
        Assert.Equal(0x1Bu, Csr(cpu, 0xF12));
        Assert.Equal(0x86FC_4E3Fu, Csr(cpu, 0xF13));
        Assert.Equal(5u, Csr(cpu, 0x320));
        Assert.Equal(0x4090_1105u, Csr(cpu, RiscVCpu.Misa));
    }

    [Fact(DisplayName = "Hazard3: MTVEC keeps every bit but bit 1, and mstatus.MPP takes the nearest implemented mode")]
    public void WarlFields()
    {
        var (cpu, bus, _) = Core();
        Execute(cpu, bus, CsrWrite, RiscVCpu.Mtvec, 0xFFFF_FFFF);
        Assert.Equal(0xFFFF_FFFDu, Csr(cpu, RiscVCpu.Mtvec));
        // MPP: U 0, S 1 (absent), 2 reserved, M 3.
        uint[] expected = [0, 0, 3, 3];
        for (uint mode = 0; 4 > mode; ++mode)
        {
            Execute(cpu, bus, CsrWrite, RiscVCpu.Mstatus, mode << 11);
            Assert.Equal(expected[mode], (Csr(cpu, RiscVCpu.Mstatus) >> 11) & 3);
        }
    }

    [Theory(DisplayName = "Hazard3: h3.bextm and h3.bextmi extract up to 8 bits")]
    [InlineData(0x1234_5678u, 4, 4, 0x7u)]
    [InlineData(0x1234_5678u, 8, 8, 0x56u)]
    [InlineData(0xFFFF_FFFFu, 28, 8, 0xFu)]
    [InlineData(0x0000_0002u, 1, 1, 0x1u)]
    public void BitExtract(uint value, int shift, int bits, uint expected)
    {
        // The encodings are those of pico-sdk's hardware/hazard3/instructions.h.
        var (cpu, _, _) = Core(RiscVEncoder.R((bits - 1) << 1, 7, 5, 0, 6, 0x0B),
            RiscVEncoder.I(shift | (bits - 1) << 6, 5, 4, 8, 0x0B));
        cpu.SetX(5, value);
        cpu.SetX(7, (uint)shift);
        cpu.Step();
        cpu.Step();
        Assert.Equal(expected, cpu.GetX(6));
        Assert.Equal(expected, cpu.GetX(8));
    }

    [Fact(DisplayName = "Hazard3: h3.block waits for an unblock signal or an enabled interrupt, and falls through once after a signal")]
    public void BlockAndUnblock()
    {
        var (cpu, _, _) = Core(Block, Block, Unblock, Block);
        int sent = 0;
        cpu.UnblockSent = () => ++sent;
        cpu.Step();
        Assert.True(cpu.Asleep);
        Assert.Equal(100, cpu.SkipWait(100));
        cpu.SignalUnblock();
        Assert.False(cpu.Asleep);
        // The signal ended the first wait, so the second one waits again; an interrupt enabled in mie ends it, though
        // mstatus.MIE is clear and no handler runs.
        while (Start + 8 > cpu.Pc) cpu.Step();
        Assert.True(cpu.Asleep);
        cpu.TryWriteCsr(RiscVCpu.Mie, 1u << RiscVCpu.MachineTimerInterrupt);
        cpu.SetInterruptLine(RiscVCpu.MachineTimerInterrupt, true);
        Assert.False(cpu.Asleep);
        while (Start + 12 > cpu.Pc) cpu.Step();
        Assert.Equal(1, sent);
        cpu.SetInterruptLine(RiscVCpu.MachineTimerInterrupt, false);
        cpu.SignalUnblock();
        cpu.Step();
        Assert.False(cpu.Asleep);
        Assert.Equal(Start + 16, cpu.Pc);
    }

    [Fact(DisplayName = "Hazard3: mstatus.MIE masks interrupts in user mode too (erratum RP2350-E7)")]
    public void InterruptEnableInUserMode()
    {
        var (cpu, bus, _) = Core(RiscVEncoder.Mret, RiscVEncoder.Addi(1, 1, 1), RiscVEncoder.Addi(1, 1, 1));
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 0);
        cpu.TryWriteCsr(RiscVCpu.Mepc, Start + 4);
        cpu.TryWriteCsr(RiscVCpu.Mie, 1u << RiscVCpu.MachineTimerInterrupt);
        cpu.SetInterruptLine(RiscVCpu.MachineTimerInterrupt, true);
        cpu.Step();
        Assert.Equal(RiscVPrivilege.User, cpu.Privilege);
        cpu.Step();
        Assert.Equal(1u, cpu.GetX(1));
        Assert.Equal(RiscVPrivilege.User, cpu.Privilege);
    }

    [Fact(DisplayName = "Hazard3: MEIEA, MEIFA, and MEIPRA are windows on the interrupts that the operand's low bits select")]
    public void InterruptArrays()
    {
        var (cpu, bus, csrs) = Core();
        // Interrupts 51 and 20: window 3 bit 3, window 1 bit 4.
        Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 0xFFFF_0003);
        Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 0x0010_0001);
        Assert.Equal(0x000F_0000u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 3));
        Assert.Equal(0x0010_0000u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 1));
        Execute(cpu, bus, CsrClear, Hazard3InterruptController.Meiea, 0x0001_0003);
        Assert.Equal(0x000E_0000u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 3));
        csrs.Interrupts.SetLines(1ul << 20);
        Assert.Equal(0x0010_0000u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meipa, 1));
        Assert.Equal(0u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meipa, 0));
        // Interrupt 20's priority is the first of window 5.
        Execute(cpu, bus, CsrWrite, Hazard3InterruptController.Meipra, 0x000A_0005);
        Assert.Equal(0x000A_0000u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meipra, 5));
    }

    [Fact(DisplayName = "Hazard3: MEINEXT gives the pending interrupt of the highest priority, the lowest numbered of equals, and clears its forced bit")]
    public void NextInterrupt()
    {
        var (cpu, bus, csrs) = Core();
        Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 0xFFFF_0000);
        csrs.Interrupts.SetLines(1ul << 3 | 1ul << 5);
        Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meifa, 0x0080_0000);
        Assert.Equal(3u << 2, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meinext, 0));
        Execute(cpu, bus, CsrWrite, Hazard3InterruptController.Meipra, 0x2000_0001); // interrupt 7: priority 2
        Assert.Equal(7u << 2, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meinext, 0));
        Assert.Equal(0u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meifa, 0));
        Assert.Equal(3u << 2, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meinext, 0));
        csrs.Interrupts.SetLines(0);
        Assert.Equal(0x8000_0000u, Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meinext, 0));
    }

    [Fact(DisplayName = "Hazard3: an interrupt's entry raises MEICONTEXT.PREEMPT above its priority, a higher one preempts, and MRET restores it")]
    public void Preemption()
    {
        var (cpu, bus, csrs) = Core(RiscVEncoder.Addi(1, 1, 1));
        bus.Load(Handler, RiscVEncoder.Mret);
        Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meiea, 0xFFFF_0000);
        Execute(cpu, bus, CsrWrite, Hazard3InterruptController.Meipra, 0x0053_0000); // interrupts 0 and 1: 3 and 5
        cpu.TryWriteCsr(RiscVCpu.Mie, 1u << RiscVCpu.MachineExternalInterrupt);
        cpu.TryWriteCsr(RiscVCpu.Mstatus, 8);
        csrs.Interrupts.SetLines(1);
        Assert.True(cpu.InterruptPending);
        cpu.Step();
        Assert.Equal(0x8000_000Bu, Csr(cpu, RiscVCpu.Mcause));
        uint context = Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meicontext, 0);
        Assert.Equal(4u, (context >> 16) & 0x1F);
        Assert.Equal(1u, context & 1); // MRETEIRQ
        // Interrupt 0 no longer drives mip.MEIP, and interrupt 1 of priority 5 does.
        Assert.Equal(0u, cpu.InterruptLines);
        csrs.Interrupts.SetLines(3);
        Assert.Equal(1u << RiscVCpu.MachineExternalInterrupt, cpu.InterruptLines);
        csrs.Interrupts.SetLines(0);
        cpu.Pc = Handler;
        cpu.Step();
        Assert.Equal(0u, (Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meicontext, 0) >> 16) & 0x1F);
    }

    [Fact(DisplayName = "Hazard3: MEICONTEXT.CLEARTS clears mie's timer and software enables, and reads them to be restored")]
    public void SavesTimerAndSoftwareEnables()
    {
        var (cpu, bus, _) = Core();
        const uint both = 1u << RiscVCpu.MachineTimerInterrupt | 1u << RiscVCpu.MachineSoftwareInterrupt;
        cpu.TryWriteCsr(RiscVCpu.Mie, both);
        uint saved = Execute(cpu, bus, CsrSet, Hazard3InterruptController.Meicontext, 2);
        Assert.Equal(0xCu, saved & 0xC);
        Assert.Equal(0u, Csr(cpu, RiscVCpu.Mie));
        Execute(cpu, bus, CsrWrite, Hazard3InterruptController.Meicontext, saved);
        Assert.Equal(both, Csr(cpu, RiscVCpu.Mie));
    }

    [Fact(DisplayName = "Hazard3: PMP regions are naturally aligned, of 32 bytes at least, with R at bit 2 and X at bit 0 (erratum RP2350-E6)")]
    public void MemoryProtection()
    {
        var pmp = new Hazard3Pmp();
        // 0x20000000 to 0x200000FF, read only: NAPOT and bit 2.
        pmp.Write(Hazard3Pmp.Pmpaddr0, 0x2000_0000 >> 2 | 0x1F);
        pmp.Write(Hazard3Pmp.Pmpcfg0, 0x1C);
        Assert.True(pmp.AllowsData(0x2000_00FF, false, RiscVPrivilege.User));
        Assert.False(pmp.AllowsData(0x2000_00FF, true, RiscVPrivilege.User));
        Assert.False(pmp.AllowsFetch(0x2000_0000, RiscVPrivilege.User));
        Assert.False(pmp.AllowsData(0x2000_0100, false, RiscVPrivilege.User));
        // Machine mode is free of it until PMPCFGM0 or the lock bit applies it.
        Assert.True(pmp.AllowsData(0x2000_0000, true, RiscVPrivilege.Machine));
        pmp.Write(Hazard3Pmp.Pmpcfgm0, 1);
        Assert.False(pmp.AllowsData(0x2000_0000, true, RiscVPrivilege.Machine));
        pmp.Write(Hazard3Pmp.Pmpcfgm0, 0);
        pmp.Write(Hazard3Pmp.Pmpcfg0, 0x9C);
        Assert.False(pmp.AllowsData(0x2000_0000, true, RiscVPrivilege.Machine));
        pmp.Write(Hazard3Pmp.Pmpcfg0, 0);
        Assert.Equal(0x9Cu, pmp.Read(Hazard3Pmp.Pmpcfg0));
        // TOR and NA4 are not implemented, and the granule bits of a disabled region read 1.
        pmp.Reset();
        pmp.Write(Hazard3Pmp.Pmpcfg0, 0x0F);
        Assert.Equal(0x07u, pmp.Read(Hazard3Pmp.Pmpcfg0));
        pmp.Write(Hazard3Pmp.Pmpaddr0, 0);
        Assert.Equal(3u, pmp.Read(Hazard3Pmp.Pmpaddr0));
    }

    [Fact(DisplayName = "Hazard3: the fixed PMP regions give user mode the ROM, the peripherals, and SIO, but not SRAM")]
    public void FixedRegions()
    {
        var pmp = new Hazard3Pmp();
        Assert.True(pmp.AllowsFetch(0x0000_7FFE, RiscVPrivilege.User));
        Assert.True(pmp.AllowsData(0x4000_0000, true, RiscVPrivilege.User));
        Assert.True(pmp.AllowsData(0x5FFF_FFFF, true, RiscVPrivilege.User));
        Assert.True(pmp.AllowsData(0xD000_0000, true, RiscVPrivilege.User));
        Assert.False(pmp.AllowsData(0x1000_0000, false, RiscVPrivilege.User));
        Assert.False(pmp.AllowsData(0x2000_0000, false, RiscVPrivilege.User));
        Assert.Equal(0x001F_1F1Fu, pmp.Read(Hazard3Pmp.Pmpcfg0 + 2));
        Assert.Equal(0x01FF_FFFFu, pmp.Read(Hazard3Pmp.Pmpaddr0 + 8));
    }

    [Fact(DisplayName = "Hazard3: a trigger raises the breakpoint exception before its instruction, whose CSR write still happens (erratum RP2350-E29)")]
    public void AddressTrigger()
    {
        var (cpu, bus, _) = Core(RiscVEncoder.Addi(1, 1, 1), RiscVEncoder.Csr(CsrWrite, 0, RiscVCpu.Mscratch, 7));
        Execute(cpu, bus, CsrWrite, Hazard3Csrs.Tselect, 2);
        Execute(cpu, bus, CsrWrite, Hazard3Csrs.Tdata2, Start + 4);
        Execute(cpu, bus, CsrWrite, Hazard3Csrs.Tdata1, 1u << 6 | 1u << 2);
        Execute(cpu, bus, CsrWrite, Hazard3Csrs.Tcontrol, 1u << 3);
        cpu.SetX(7, 0x1234);
        cpu.Step();
        cpu.Step();
        Assert.Equal((uint)RiscVCpu.Breakpoint, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(Start + 4, Csr(cpu, RiscVCpu.Mepc));
        Assert.Equal(0x1234u, Csr(cpu, RiscVCpu.Mscratch));
        Assert.Equal(1u << 7, Csr(cpu, Hazard3Csrs.Tcontrol));
    }

    [Fact(DisplayName = "Hazard3: LR.W and SC.W ask the chip's monitor, and an AMO on memory without exclusive accesses faults")]
    public void ExclusiveAccesses()
    {
        var (cpu, bus, _) = Core(RiscVEncoder.Amo(0x02, 6, 5, 0), RiscVEncoder.Amo(0x03, 8, 5, 7),
            RiscVEncoder.Amo(0x00, 6, 5, 7));
        bool holds = false, supported = true;
        cpu.ExclusiveRead = _ => supported;
        cpu.ExclusiveWrite = _ => holds;
        cpu.SetX(5, Data);
        cpu.SetX(7, 42);
        cpu.Step();
        cpu.Step();
        Assert.Equal(1u, cpu.GetX(8));
        Assert.Equal(0u, bus.Word(Data));
        cpu.Pc = Start;
        holds = true;
        cpu.Step();
        cpu.Step();
        Assert.Equal(0u, cpu.GetX(8));
        Assert.Equal(42u, bus.Word(Data));
        supported = false;
        cpu.Step();
        Assert.Equal((uint)RiscVCpu.StoreAccessFault, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(42u, bus.Word(Data));
    }

    [Theory(DisplayName = "Hazard3: a load of CM.POPRET that faults keeps the registers before it, and the last one gives mepc the return address (E31)")]
    [InlineData(0xBE52, 1, true)]                           // cm.popret {ra, s0}, 16
    [InlineData(0xBE52, 0, false)]
    [InlineData(0xBE42, 0, false)]                          // cm.popret {ra}, 16
    [InlineData(0xBC52, 1, false)]                          // cm.popretz {ra, s0}, 16
    [InlineData(0xBA52, 1, false)]                          // cm.pop {ra, s0}, 16
    public void PopReturnFault(ushort instruction, int failing, bool erratum)
    {
        // The frame's failing word is the first one past the RAM.
        const uint returnAddress = Start + 0x80, ramEnd = RiscVTestBus.RamStart + (64 << 10);
        var (cpu, bus, _) = Core();
        int registers = 0x50 == (instruction & 0xF0) ? 2 : 1;
        uint stack = ramEnd - 16 + 4 * (uint)(registers - failing);
        bus.Load16(Start, instruction);
        if (0 < failing) bus.Load(ramEnd - 4, returnAddress);
        cpu.SetX(2, stack);
        cpu.SetX(1, 0x55);
        cpu.SetX(8, 0x88);
        cpu.Step();
        Assert.Equal((uint)RiscVCpu.LoadAccessFault, Csr(cpu, RiscVCpu.Mcause));
        Assert.Equal(erratum ? returnAddress : Start, Csr(cpu, RiscVCpu.Mepc));
        Assert.Equal((stack, 0 < failing ? returnAddress : 0x55, 0x88u), (cpu.GetX(2), cpu.GetX(1), cpu.GetX(8)));
    }
}
