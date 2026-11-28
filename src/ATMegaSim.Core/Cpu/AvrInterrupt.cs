// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/interrupt.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Atmel document 0856).

namespace ATMegaSim.Core.Cpu;

/// <summary>Taking an interrupt.</summary>
public static class AvrInterrupt
{
    /// <summary>
    /// Pushes the program counter (low byte at the higher address, as CALL does), clears the I bit of SREG, adds 2
    /// cycles, and jumps to the vector at word address <paramref name="address"/>. SREG itself is not saved; an
    /// interrupt service routine must save it if it changes SREG.
    /// </summary>
    public static void Raise(AvrCpu cpu, int address)
    {
        int sp = cpu.SP;
        cpu.Poke(sp, cpu.PC & 0xFF);
        cpu.Poke(sp - 1, (cpu.PC >> 8) & 0xFF);
        if (cpu.Pc22Bits)
        {
            cpu.Poke(sp - 2, (cpu.PC >> 16) & 0xFF);
        }
        cpu.SP = sp - (cpu.Pc22Bits ? 3 : 2);
        cpu.Data[AvrCpu.StatusRegisterAddress] &= 0x7F;
        cpu.Cycles += 2;
        cpu.PC = address;
    }
}
