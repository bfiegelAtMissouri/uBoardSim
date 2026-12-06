// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/interrupt.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856), and the interrupt response time in the ATmega328P
// datasheet (Microchip document DS40002061A), section "Interrupt Response Time".

namespace UBoardSim.Core.Cpu;

/// <summary>Taking an interrupt.</summary>
public static class AvrInterrupt
{
    /// <summary>
    /// Pushes the program counter (low byte at the higher address, as CALL does), clears the I bit of SREG, adds the
    /// interrupt response time (4 cycles, or 5 with a 22-bit program counter), and jumps to the vector at word address
    /// <paramref name="address"/> of the vector table (<see cref="AvrCpu.InterruptVectorBase"/>). SREG itself is not saved; an interrupt service routine must save it if it changes
    /// SREG.
    /// </summary>
    public static void Raise(AvrCpu cpu, int address)
    {
        int sp = cpu.SP;
        cpu.WriteStack(sp, cpu.PC & 0xFF);
        cpu.WriteStack(sp - 1, (cpu.PC >> 8) & 0xFF);
        if (cpu.Pc22Bits)
        {
            cpu.WriteStack(sp - 2, (cpu.PC >> 16) & 0xFF);
            cpu.ChargeReturnAddress(sp - 2);
        }
        cpu.SP = sp - (cpu.Pc22Bits ? 3 : 2);
        cpu.Data[AvrCpu.StatusRegisterAddress] &= 0x7F;
        cpu.Cycles += cpu.Pc22Bits ? 5 : 4;
        cpu.PC = cpu.InterruptVectorBase + (cpu.HalveVectorAddresses ? address >> 1 : address);
    }
}
