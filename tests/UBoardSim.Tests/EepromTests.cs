// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/eeprom.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class EepromTests
{
    // EEPROM registers
    private const int EECR = 0x3F, EEDR = 0x40, EEARL = 0x41, EEARH = 0x42;
    private const int SREG = 95;

    // Register bit names
    private const byte EERE = 1;
    private const byte EEPE = 2;
    private const byte EEMPE = 4;
    private const byte EERIE = 8;
    private const byte EEPM0 = 16;
    private const byte EEPM1 = 32;

    private static (AvrCpu Cpu, EepromMemoryBackend Backend, AvrEeprom Eeprom) Create(ushort[]? program = null)
    {
        var cpu = new AvrCpu(program ?? new ushort[0x1000], new AvrDataSpace());
        var backend = new EepromMemoryBackend(1024);
        return (cpu, backend, new AvrEeprom(cpu, backend));
    }

    private static void StartWrite(AvrCpu cpu, byte value, int address, byte mode = 0)
    {
        cpu.WriteData(EEDR, value);
        cpu.WriteData(EEARL, (byte)(address & 0xFF));
        cpu.WriteData(EEARH, (byte)(address >> 8));
        cpu.WriteData(EECR, (byte)(EEMPE | mode));
        cpu.WriteData(EECR, (byte)(EEPE | mode));
    }

    [Fact(DisplayName = "EEPROM Reading the EEPROM: should return 0xff when reading from an empty location")]
    public void ReadEmpty()
    {
        var (cpu, _, _) = Create();
        cpu.WriteData(EEARL, 0);
        cpu.WriteData(EEARH, 0);
        cpu.WriteData(EECR, EERE);
        cpu.Tick();
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(0xFF, cpu.Data[EEDR]);
    }

    [Fact(DisplayName = "EEPROM Reading the EEPROM: should return the value stored at the given EEPROM address")]
    public void ReadStored()
    {
        var (cpu, backend, _) = Create();
        backend.Memory[0x250] = 0x42;
        cpu.WriteData(EEARL, 0x50);
        cpu.WriteData(EEARH, 0x2);
        cpu.WriteData(EECR, EERE);
        cpu.Tick();
        Assert.Equal(0x42, cpu.Data[EEDR]);
    }

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should write a byte to the given EEPROM address")]
    public void WriteByte()
    {
        var (cpu, backend, _) = Create();
        StartWrite(cpu, 0x55, 15);
        cpu.Tick();
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x55, backend.Memory[15]);
        Assert.Equal(EEPE, cpu.Data[EECR] & EEPE);
    }

    private static ushort[] ProgramWithMode(int modeBit) => TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE EEARL, {EEARL - 0x20}
            _REPLACE EEDR, {EEDR - 0x20}
            _REPLACE EECR, {EECR - 0x20}

            LDI r16, 0x55
            OUT EEDR, r16
            LDI r16, 9
            OUT EEARL, r16
            SBI EECR, {modeBit}
            SBI EECR, 2     ; EECR |= EEMPE
            SBI EECR, 1     ; EECR |= EEPE
            """).Program;

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should not erase the memory when writing if EEPM1 is high")]
    public void WriteOnly()
    {
        var program = ProgramWithMode(5); // EEPM1
        var (cpu, backend, _) = Create(program);
        backend.Memory[9] = 0x0F; // high four bits are cleared
        new TestProgramRunner(cpu).RunInstructions(7);

        // EEPROM was 0x0f, and our program wrote 0x55. Since write (without erase) only clears bits, we expect 0x05.
        Assert.Equal(0x05, backend.Memory[9]);
    }

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should clear the EEPE bit and fire an interrupt when write has been completed")]
    public void InterruptOnComplete()
    {
        var (cpu, backend, _) = Create();
        cpu.WriteData(EEDR, 0x55);
        cpu.WriteData(EEARL, 15);
        cpu.WriteData(EEARH, 0);
        cpu.WriteData(EECR, EEMPE);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.WriteData(EECR, EEPE | EERIE);
        cpu.Cycles += 1000;
        cpu.Tick();
        // At this point, write shouldn't be complete yet
        Assert.Equal(EEPE, cpu.Data[EECR] & EEPE);
        Assert.Equal(0, cpu.PC);
        cpu.Cycles += 10_000_000;
        // And now, 10 million cycles later, it should.
        cpu.Tick();
        Assert.Equal(0x55, backend.Memory[15]);
        Assert.Equal(0, cpu.Data[EECR] & EEPE);
        Assert.Equal(0x2C, cpu.PC); // EEPROM Ready interrupt
    }

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should clear the fire an interrupt when there is a pending interrupt and the interrupt flag is enabled (issue #110)")]
    public void PendingInterruptOnEnable()
    {
        var (cpu, backend, _) = Create();
        cpu.WriteData(EEDR, 0x55);
        cpu.WriteData(EEARL, 15);
        cpu.WriteData(EEARH, 0);
        cpu.WriteData(EECR, EEMPE);
        cpu.Data[SREG] = 0x80; // SREG: I-------
        cpu.WriteData(EECR, EEPE);
        cpu.Cycles += 1000;
        cpu.Tick();
        Assert.Equal(EEPE, cpu.Data[EECR] & EEPE);
        Assert.Equal(0, cpu.PC);
        cpu.Cycles += 10_000_000;
        cpu.Tick();
        Assert.Equal(0x55, backend.Memory[15]);
        Assert.Equal(0, cpu.Data[EECR] & EEPE);
        cpu.WriteData(EECR, EERIE);
        cpu.Tick();
        Assert.Equal(0x2C, cpu.PC); // EEPROM Ready interrupt
    }

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should skip the write if EEMPE is clear")]
    public void SkipWithoutMasterEnable()
    {
        var (cpu, backend, _) = Create();
        cpu.WriteData(EEDR, 0x55);
        cpu.WriteData(EEARL, 15);
        cpu.WriteData(EEARH, 0);
        cpu.WriteData(EECR, EEMPE);
        cpu.Cycles = 8; // waiting for more than 4 cycles should clear EEMPE
        cpu.Tick();
        cpu.WriteData(EECR, EEPE);
        cpu.Tick();
        // Ensure that nothing was written, and EEPE bit is clear
        Assert.Equal(8, cpu.Cycles);
        Assert.Equal(0xFF, backend.Memory[15]);
        Assert.Equal(0, cpu.Data[EECR] & EEPE);
    }

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should skip the write if another write is already in progress")]
    public void SkipWhileWriting()
    {
        var (cpu, backend, _) = Create();
        StartWrite(cpu, 0x55, 15);
        cpu.Tick();
        Assert.Equal(2, cpu.Cycles);

        // Write 0x66 to address 16 (first write is still in progress)
        StartWrite(cpu, 0x66, 16);
        cpu.Tick();

        // Ensure that second write didn't happen
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x55, backend.Memory[15]);
        Assert.Equal(0xFF, backend.Memory[16]);
    }

    [Fact(DisplayName = "EEPROM Writing to the EEPROM: should write two bytes sucessfully")]
    public void TwoBytes()
    {
        var (cpu, backend, _) = Create();
        StartWrite(cpu, 0x55, 15);
        cpu.Tick();
        Assert.Equal(2, cpu.Cycles);

        // wait long enough time for the first write to finish
        cpu.Cycles += 10_000_000;
        cpu.Tick();

        StartWrite(cpu, 0x66, 16);
        cpu.Tick();

        // Ensure both writes took place
        Assert.Equal(10_000_004, cpu.Cycles);
        Assert.Equal(0x55, backend.Memory[15]);
        Assert.Equal(0x66, backend.Memory[16]);
    }

    [Fact(DisplayName = "EEPROM EEPROM erase: should only erase the memory when EEPM0 is high")]
    public void EraseOnly()
    {
        var program = ProgramWithMode(4); // EEPM0
        var (cpu, backend, _) = Create(program);
        backend.Memory[9] = 0x22;
        new TestProgramRunner(cpu).RunInstructions(7);
        Assert.Equal(0xFF, backend.Memory[9]);
    }

    // Tests of the datasheet behavior where uBoardSim differs from avr8js.

    [Theory(DisplayName = "EEPROM (datasheet): programming takes 3.4 ms atomic, 1.8 ms erase only, 1.8 ms write only")]
    [InlineData(0, 54_400)]
    [InlineData(EEPM0, 28_800)]
    [InlineData(EEPM1, 28_800)]
    public void ProgrammingTime(byte mode, long cycles)
    {
        var (cpu, _, eeprom) = Create();
        long start = cpu.Cycles;
        StartWrite(cpu, 0x55, 15, mode);
        Assert.True(eeprom.WriteInProgress);
        cpu.Cycles = start + cycles - 1;
        cpu.Tick();
        Assert.Equal(EEPE, cpu.Data[EECR] & EEPE);
        cpu.Cycles = start + cycles;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[EECR] & EEPE);
        Assert.False(eeprom.WriteInProgress);
    }

    [Fact(DisplayName = "EEPROM (datasheet): the EEPROM cannot be read while a write is in progress")]
    public void NoReadWhileWriting()
    {
        var (cpu, backend, _) = Create();
        backend.Memory[20] = 0x42;
        StartWrite(cpu, 0x55, 15);
        cpu.WriteData(EEARL, 20);
        cpu.WriteData(EECR, EERE);
        Assert.Equal(0x55, cpu.Data[EEDR]);
        Assert.Equal(EEPE, cpu.Data[EECR] & EEPE);
    }

    [Fact(DisplayName = "EEPROM (datasheet): writes to EEPM are ignored while a write is in progress")]
    public void EepmLockedWhileWriting()
    {
        var (cpu, _, _) = Create();
        StartWrite(cpu, 0x55, 15);
        cpu.WriteData(EECR, EEPM1 | EEPM0);
        Assert.Equal(0, cpu.Data[EECR] & (EEPM1 | EEPM0));
        cpu.Cycles += 100_000;
        cpu.Tick();
        cpu.WriteData(EECR, EEPM1);
        Assert.Equal(EEPM1, cpu.Data[EECR] & (EEPM1 | EEPM0));
    }

    [Fact(DisplayName = "EEPROM: the address wraps at the 1 KB EEPROM size")]
    public void AddressMasked()
    {
        var (cpu, backend, _) = Create();
        StartWrite(cpu, 0x55, 0x0405);
        Assert.Equal(0x55, backend.Memory[5]);
    }
}
