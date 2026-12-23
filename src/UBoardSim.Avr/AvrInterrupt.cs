// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/interrupt.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856), and the interrupt response time in the ATmega328P
// datasheet (Microchip document DS40002061A), section "Interrupt Response Time".

namespace UBoardSim.Avr;

/// <summary>Taking an interrupt.</summary>
public static class AvrInterrupt
{
    /// <summary>
    /// Pushes the program counter (low byte at the higher address, as CALL does), clears SREG's I bit where the core does
    /// (<see cref="AvrCore.InterruptClearsEnable"/>), adds the interrupt response time (<see
    /// cref="AvrCore.InterruptEntryCycles"/>, and one more with a 22-bit program counter), and jumps to the vector at word
    /// address <paramref name="address"/> of the vector table (<see cref="AvrCpu.InterruptVectorBase"/>). SREG is not saved;
    /// an interrupt service routine must save it if it changes SREG.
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
        if (cpu.Core.InterruptClearsEnable)
        {
            cpu.SREG &= 0x7F;
        }
        cpu.Cycles += cpu.Core.InterruptEntryCycles + (cpu.Pc22Bits ? 1 : 0);
        cpu.PC = cpu.InterruptVectorBase + (cpu.HalveVectorAddresses ? address >> 1 : address);
    }
}
