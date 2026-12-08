// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: the GDB manual, appendix "Target Descriptions" (the target description format with the feature
// org.gnu.gdb.arm.m-profile).

using UBoardSim.Arm;
using UBoardSim.Debug;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for a dual-core Arm chip (an RP2040 or RP2350), without the transport (see
/// <see cref="MultiCoreGdbStub"/>). The target description has the M-profile registers r0 to r12, sp, lr, pc, and
/// xpsr, numbered 0 to 16, 32 bits each, little-endian. Writes into the flash's XIP window (from 0x10000000) program
/// the flash, so GDB's "load" works. "monitor reset" leaves the chip halted in the boot ROM.
/// </summary>
public sealed class ArmGdbStub : MultiCoreGdbStub
{
    private const int Registers = 17, XpsrRegister = 16;
    private const string Description =
        "<?xml version=\"1.0\"?>\n<!DOCTYPE target SYSTEM \"gdb-target.dtd\">\n<target version=\"1.0\">\n"
        + "<architecture>arm</architecture>\n<feature name=\"org.gnu.gdb.arm.m-profile\">\n"
        + "<reg name=\"r0\" bitsize=\"32\"/>\n<reg name=\"r1\" bitsize=\"32\"/>\n<reg name=\"r2\" bitsize=\"32\"/>\n"
        + "<reg name=\"r3\" bitsize=\"32\"/>\n<reg name=\"r4\" bitsize=\"32\"/>\n<reg name=\"r5\" bitsize=\"32\"/>\n"
        + "<reg name=\"r6\" bitsize=\"32\"/>\n<reg name=\"r7\" bitsize=\"32\"/>\n<reg name=\"r8\" bitsize=\"32\"/>\n"
        + "<reg name=\"r9\" bitsize=\"32\"/>\n<reg name=\"r10\" bitsize=\"32\"/>\n<reg name=\"r11\" bitsize=\"32\"/>\n"
        + "<reg name=\"r12\" bitsize=\"32\"/>\n<reg name=\"sp\" bitsize=\"32\" type=\"data_ptr\"/>\n"
        + "<reg name=\"lr\" bitsize=\"32\"/>\n<reg name=\"pc\" bitsize=\"32\" type=\"code_ptr\"/>\n"
        + "<reg name=\"xpsr\" bitsize=\"32\"/>\n</feature>\n</target>\n";

    private readonly IArmDebugTarget target;

    public ArmGdbStub(IArmDebugTarget target) => this.target = target;

    protected override CoreExecutionControl Execution => target.Execution;

    protected override int RegisterCount => Registers;

    protected override string TargetDescription => Description;

    protected override byte[] ReadRegister(int core, int index) => BitConverter.GetBytes(
        XpsrRegister == index ? target.GetXpsr(core) : target.GetRegister(core, index));

    protected override bool WriteRegister(int core, int index, byte[] value)
    {
        if (4 > value.Length)
        {
            return false;
        }
        uint word = BitConverter.ToUInt32(value, 0);
        if (XpsrRegister == index)
        {
            target.SetXpsrFlags(core, word);
        }
        else
        {
            target.SetRegister(core, index, word);
        }
        return true;
    }

    protected override uint GetPc(int core) => target.GetRegister(core, 15);

    protected override void SetPc(int core, uint value) => target.SetRegister(core, 15, value);

    protected override byte? DebugRead(uint address) => target.DebugRead(address);

    protected override bool DebugWrite(uint address, byte value) => target.DebugWrite(address, value);

    protected override void DebugReset() => target.DebugReset();
}
