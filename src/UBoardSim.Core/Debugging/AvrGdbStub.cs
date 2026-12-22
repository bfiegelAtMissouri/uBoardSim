// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: avr-gdb's register layout (r0 to r31, SREG, SP, and PC as a byte address) and its address spaces (flash from
// 0, data from 0x800000, EEPROM from 0x810000).

using UBoardSim.Avr;
using UBoardSim.Debug;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// GDB's remote serial protocol for an AVR chip, without the transport (see <see cref="MultiCoreGdbStub"/>), for avr-gdb.
/// Registers 0 to 31 are r0 to r31, 32 is SREG, 33 SP (2 bytes), and 34 PC (a byte address, 4 bytes), little-endian.
/// Memory below 0x800000 is the flash, from 0x800000 the data space (registers, I/O, and SRAM, read and written without
/// the side effects of an instruction's access), and from 0x810000 the EEPROM. Breakpoints are on flash byte addresses;
/// watchpoints on data addresses. "monitor reset" leaves the chip halted at its reset address.
/// </summary>
public sealed class AvrGdbStub(IAvrDebugTarget target) : MultiCoreGdbStub
{
    private const int StatusRegister = 32, StackPointer = 33, ProgramCounter = 34;

    private AvrCpu Cpu => target.DebugCpu;

    protected override CoreExecutionControl Execution => target.Execution;

    protected override int RegisterCount => 35;

    protected override string Offsets => "Text=0;Data=0;Bss=0";

    protected override bool CanBreakAt(uint address) => IAvrDebugTarget.DataBase > address && 0 == (address & 1);

    protected override bool CanWatch(uint address) => address is >= IAvrDebugTarget.DataBase and < IAvrDebugTarget.EepromBase;

    protected override byte[] ReadRegister(int core, int index) => index switch
    {
        StatusRegister => [Cpu.Data[AvrCpu.StatusRegisterAddress]],
        StackPointer => [(byte)Cpu.SP, (byte)(Cpu.SP >> 8)],
        ProgramCounter => BitConverter.GetBytes(GetPc(core)),
        _ => [Cpu.Data[index]],
    };

    protected override bool WriteRegister(int core, int index, byte[] value)
    {
        switch (index)
        {
            case StatusRegister:
                Cpu.Data[AvrCpu.StatusRegisterAddress] = value[0];
                break;
            case StackPointer:
                Cpu.SP = value[0] | value[1] << 8;
                break;
            case ProgramCounter:
                SetPc(core, BitConverter.ToUInt32(value));
                break;
            default:
                Cpu.Data[index] = value[0];
                break;
        }
        return true;
    }

    protected override uint GetPc(int core) => 2 * (uint)Cpu.PC;

    protected override void SetPc(int core, uint value) => Cpu.PC = (int)(value >> 1);

    protected override byte? DebugRead(uint address) => target.DebugRead(address);

    protected override bool DebugWrite(uint address, byte value) => target.DebugWrite(address, value);

    protected override void DebugReset() => target.DebugReset();
}
