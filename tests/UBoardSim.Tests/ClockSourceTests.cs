// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The clock source, start-up times, and pins that an ATmega328P-family chip's fuses select. Reference:
/// ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "System Clock and Clock
/// Options" (Table 14-1 and the start-up time tables), "Alternate Functions of Port B" (XTAL1 and XTAL2) and "Alternate
/// Functions of Port C" (PC6 and RSTDISBL: "If PC6 is used as a reset pin, DDC6, PORTC6 and PINC6 will all read 0").
/// </summary>
public class ClockSourceTests
{
    private const int PINB = 0x23, DDRB = 0x24, PORTB = 0x25, PINC = 0x26, DDRC = 0x27, PORTC = 0x28, CLKPR = 0x61;

    private static Atmega328pChip Chip(byte low, byte high = 0xDF, long crystalHz = 16_000_000,
        string source = "loop: rjmp loop")
    {
        var chip = new Atmega328pChip(crystalHz, fuses: new AvrFuses { Low = low, High = high });
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    [Theory(DisplayName = "Clock source: CKSEL3:0 and SUT1:0 select the source, its frequency, and the start-up times")]
    // low fuse, kind, oscillator Hz (0: the crystal's), power-down start-up CK, reset delay ms
    [InlineData(0xFF, AvrClockSourceKind.Crystal, 0, 16 * 1024, 65)]     // the Uno: crystal, slowly rising power
    [InlineData(0xDF, AvrClockSourceKind.Crystal, 0, 16 * 1024, 0)]      // crystal, BOD enabled
    [InlineData(0xC6, AvrClockSourceKind.Crystal, 0, 258, 4.1)]          // ceramic resonator, fast rising power
    [InlineData(0xE6, AvrClockSourceKind.Crystal, 0, 1024, 0)]           // ceramic resonator, BOD enabled
    [InlineData(0xE2, AvrClockSourceKind.CalibratedRc, 8e6, 6, 65)]       // the internal RC oscillator, the default
    [InlineData(0xC3, AvrClockSourceKind.Rc128kHz, 128e3, 6, 0)]
    [InlineData(0xD0, AvrClockSourceKind.ExternalClock, 0, 6, 4.1)]
    [InlineData(0xE4, AvrClockSourceKind.LowFrequencyCrystal, 0, 1024, 65)]
    [InlineData(0xE5, AvrClockSourceKind.LowFrequencyCrystal, 0, 32 * 1024, 65)]
    [InlineData(0xE1, AvrClockSourceKind.Reserved, 0, 0, 0)]             // CKSEL3:0 = 0001
    [InlineData(0xF2, AvrClockSourceKind.Reserved, 0, 0, 0)]             // the internal RC oscillator, SUT1:0 = 11
    public void Decoding(int low, AvrClockSourceKind kind, double oscillatorHz, long powerDownClocks, double delayMs)
    {
        var source = AvrClockSource.AtmegaX8((byte)low, false);
        Assert.Equal(kind, source.Kind);
        if (AvrClockSourceKind.Reserved == kind)
        {
            return;
        }
        Assert.Equal(0 == oscillatorHz ? null : oscillatorHz, source.OscillatorHz);
        Assert.Equal(powerDownClocks, source.PowerDownStartupClocks);
        Assert.Equal(19, source.ResetClocks);
        Assert.Equal(delayMs / 1000, source.ResetDelaySeconds, 9);
    }

    [Fact(DisplayName = "Clock source: with RSTDISBL programmed, SUT1:0 = 00 of the internal oscillators waits 4.1 ms, for programming mode")]
    public void ResetDisabledStartUp()
    {
        Assert.Equal(0, AvrClockSource.AtmegaX8(0xC2, false).ResetDelaySeconds);
        Assert.Equal(4.1e-3, AvrClockSource.AtmegaX8(0xC2, true).ResetDelaySeconds, 9);
        Assert.Equal(4.1e-3, AvrClockSource.AtmegaX8(0xC3, true).ResetDelaySeconds, 9);
    }

    [Fact(DisplayName = "Clock source: the internal RC oscillator runs the chip at 8 MHz whatever crystal is given, and CKDIV8 starts CLKPR at a division of 8 (1 MHz)")]
    public void InternalOscillatorAndCkdiv8()
    {
        var rc = Chip(0xE2, crystalHz: 20_000_000);
        Assert.Equal(8_000_000, rc.CpuFrequencyHz);
        Assert.Equal(0, rc.Cpu.Data[CLKPR]);
        Assert.Equal(19 + (long)Math.Round(65e-3 * 8e6), rc.ResetTimeout);

        var divided = Chip(0x62); // the factory setting
        Assert.Equal(1_000_000, divided.CpuFrequencyHz);
        Assert.Equal(8_000_000, divided.SourceFrequencyHz);
        Assert.Equal(3, divided.Cpu.Data[CLKPR]);
        Assert.Equal(1_000_000, divided.Clock.Frequency);
        Assert.Equal(1, divided.PowerManagement.PowerDownStartupCycles); // 6 CK of the oscillator, divided by 8

        var crystal = Chip(0xFF, crystalHz: 12_000_000);
        Assert.Equal(12_000_000, crystal.CpuFrequencyHz);
        Assert.Equal(16 * 1024, crystal.PowerManagement.PowerDownStartupCycles);
    }

    [Fact(DisplayName = "Clock source: with a crystal, PB6 and PB7 are XTAL1 and XTAL2 and read 0; with the internal oscillator they are port pins; an external clock takes PB6 alone")]
    public void XtalPins()
    {
        foreach (var (low, pb6Port, pb7Port) in new (byte, bool, bool)[] { (0xFF, false, false), (0xE2, true, true), (0xE0, false, true) })
        {
            var chip = Chip(low);
            var port = chip.Port('B');
            port.SetPin(6, true);
            port.SetPin(7, true);
            Assert.Equal((pb6Port ? 0x40 : 0) | (pb7Port ? 0x80 : 0), chip.Cpu.ReadData(PINB) & 0xC0);
            port.SetPin(6, false);
            port.SetPin(7, false);
            chip.Cpu.WriteData(DDRB, 0xC0);
            chip.Cpu.WriteData(PORTB, 0xC0);
            Assert.Equal(pb6Port ? PinState.High : PinState.Input, port.GetPinState(6));
            Assert.Equal(pb7Port ? PinState.High : PinState.Input, port.GetPinState(7));
        }
    }

    [Fact(DisplayName = "Clock source: with RSTDISBL unprogrammed, PC6 is RESET: DDC6, PORTC6, and PINC6 read 0; programmed, PC6 is a port pin and the RESET line does nothing")]
    public void ResetPin()
    {
        var normal = Chip(0xFF);
        normal.Cpu.WriteData(DDRC, 0x40);
        normal.Cpu.WriteData(PORTC, 0x40);
        normal.Port('C').SetPin(6, true);
        Assert.Equal(0, normal.Cpu.ReadData(DDRC) & 0x40);
        Assert.Equal(0, normal.Cpu.ReadData(PORTC) & 0x40);
        Assert.Equal(0, normal.Cpu.ReadData(PINC) & 0x40);
        normal.HoldResetPin(true);
        Assert.True(normal.HeldInReset);

        var disabled = Chip(0xFF, high: 0x5F); // RSTDISBL programmed
        Assert.True(disabled.Fuses.ResetDisabled);
        disabled.Cpu.WriteData(DDRC, 0x40);
        disabled.Cpu.WriteData(PORTC, 0x40);
        Assert.Equal(0x40, disabled.Cpu.ReadData(DDRC) & 0x40);
        Assert.Equal(PinState.High, disabled.Port('C').GetPinState(6));
        disabled.HoldResetPin(true);
        Assert.False(disabled.HeldInReset);
    }

    [Fact(DisplayName = "Clock source: a reserved fuse setting holds the chip in reset, as what the chip does is undefined")]
    public void ReservedSetting()
    {
        var chip = Chip(0xE1);
        Assert.True(chip.ReservedClock);
        chip.RunCycles(10_000_000);
        Assert.True(chip.HeldInReset);
    }

    [Fact(DisplayName = "Clock source: the 128 kHz oscillator runs the CPU at 128 kHz")]
    public void Oscillator128kHz()
    {
        var chip = Chip(0xC3);
        Assert.Equal(128_000, chip.CpuFrequencyHz);
        Assert.Equal(128_000, chip.Clock.Frequency);
    }

    [Fact(DisplayName = "Clock source: CKOUT drives CLKO (PB0) from its port and reports the system clock after CLKPR, and nothing in power-down")]
    public void ClockOutput()
    {
        var chip = Chip(0xA2); // the internal 8 MHz oscillator, CKOUT programmed
        Assert.NotNull(chip.ClockOutputPin);
        Assert.Equal("D8", chip.ClockOutputPin!.Name);
        Assert.Equal(8e6, chip.ClockOutputHz);
        Assert.Equal(PinState.High, chip.Port('B').GetPinState(0)); // an output whatever DDRB holds
        int changes = 0;
        chip.ClockOutputChanged += () => ++changes;
        chip.Cpu.WriteData(CLKPR, 0x80);
        chip.Cpu.WriteData(CLKPR, 0x01); // divide by 2
        Assert.Equal(4e6, chip.ClockOutputHz);
        Assert.True(0 < changes);
        chip.Cpu.SleepMode = AvrPowerManagement.PowerDown;
        chip.Cpu.Sleeping = true;
        Assert.Equal(0, chip.ClockOutputHz);

        Assert.Null(Chip(0xE2).ClockOutputPin); // CKOUT unprogrammed
    }

    [Theory(DisplayName = "ATmega2560 clock source: the ATmega328P's sources with 14 CK, and the 128 kHz oscillator's 4 ms and 64 ms")]
    // low fuse, kind, power-down start-up CK, reset delay ms
    [InlineData(0xFF, AvrClockSourceKind.Crystal, 16 * 1024, 65)] // the Mega's fuses
    [InlineData(0xE2, AvrClockSourceKind.CalibratedRc, 6, 65)]
    [InlineData(0xD3, AvrClockSourceKind.Rc128kHz, 6, 4)]
    [InlineData(0xE3, AvrClockSourceKind.Rc128kHz, 6, 64)]
    [InlineData(0xE4, AvrClockSourceKind.LowFrequencyCrystal, 1024, 65)]
    [InlineData(0xE1, AvrClockSourceKind.Reserved, 0, 0)]
    public void Atmega2560Decoding(int low, AvrClockSourceKind kind, long powerDownClocks, double delayMs)
    {
        var source = AvrClockSource.Atmega2560((byte)low);
        Assert.Equal(kind, source.Kind);
        if (AvrClockSourceKind.Reserved == kind)
        {
            return;
        }
        Assert.Equal(powerDownClocks, source.PowerDownStartupClocks);
        Assert.Equal(14, source.ResetClocks);
        Assert.Equal(delayMs / 1000, source.ResetDelaySeconds, 9);
    }

    [Fact(DisplayName = "ATmega2560 clock source: the Mega's crystal fuses give a reset time-out of 14 CK + 65 ms and a 16K CK wake-up from power-down, and leave Timer2's TOSC pins alone")]
    public void Mega2560Crystal()
    {
        var mega = new ArduinoMega2560();
        Assert.Equal(AvrClockSourceKind.Crystal, mega.ClockSource!.Kind);
        Assert.Equal(16_000_000, mega.CpuFrequencyHz);
        Assert.Equal(14 + (long)Math.Round(65e-3 * 16e6), mega.ResetTimeout);
        Assert.Equal(16 * 1024, mega.PowerManagement.PowerDownStartupCycles);
        Assert.Null(mega.ClockOutputPin);
        Assert.DoesNotContain(mega.Timers, timer => timer.OscillatorPinsHeld);
    }

    [Fact(DisplayName = "Clock source: after CLKPR divides the clock, the EEPROM's programming time, the baud, SPI, and SCL rates, and the wake-up from power-down follow the new CPU clock")]
    public void PeripheralsFollowClkpr()
    {
        var chip = Chip(0xFF); // a 16 MHz crystal
        long eepromCycles = chip.Eeprom.ProgrammingCycles(0);
        chip.Cpu.WriteData(0xC4, 103); // UBRR0L: 9600 baud at 16 MHz
        long baud = chip.Usarts[0].BaudRate;
        double spi = chip.Spi!.SpiFrequency, scl = chip.Twi!.SclFrequency;
        Assert.Equal(16 * 1024, chip.PowerManagement.PowerDownStartupCycles);
        chip.Cpu.WriteData(CLKPR, 0x80);
        chip.Cpu.WriteData(CLKPR, 0x02); // divide by 4
        Assert.Equal(4e6, chip.Clock.Frequency);
        Assert.Equal(eepromCycles / 4.0, chip.Eeprom.ProgrammingCycles(0), 0);
        Assert.Equal(baud / 4, chip.Usarts[0].BaudRate);
        Assert.Equal(spi / 4, chip.Spi.SpiFrequency);
        Assert.Equal(scl / 4, chip.Twi.SclFrequency);
        Assert.Equal(16 * 1024 / 4, chip.PowerManagement.PowerDownStartupCycles); // 16K CK of the crystal
    }

    [Fact(DisplayName = "debugWIRE: with DWEN programmed, RESET is the debugWIRE line: it does not reset the chip and is not a port pin")]
    public void DebugWireEnabled()
    {
        var chip = Chip(0xFF, high: 0x9F); // DWEN (bit 6) programmed
        Assert.True(chip.Fuses.DebugWireEnabled);
        chip.HoldResetPin(true);
        Assert.False(chip.HeldInReset);
        chip.Cpu.WriteData(DDRC, 0x40);
        Assert.Equal(0, chip.Cpu.ReadData(DDRC) & 0x40);
        var tiny = new AttinyX313Chip(AvrChipConfigs.Attiny2313, 8_000_000,
            AvrChipConfigs.Attiny2313.DefaultFuses with { High = 0x5F }); // DWEN is bit 7 on the ATtiny2313A
        Assert.True(tiny.Fuses.DebugWireEnabled);
        Assert.False(Chip(0xFF, high: 0x1F).Fuses.DebugWireEnabled); // RSTDISBL makes RESET a port pin instead
    }

    [Fact(DisplayName = "OCDR on the ATmega2560: a write sets IDRD, which reads as bit 7 with OCDR's 7 low bits until a reset")]
    public void Ocdr()
    {
        var mega = new ArduinoMega2560();
        Assert.Equal(0x00, mega.Cpu.ReadData(0x51));
        mega.Cpu.WriteData(0x51, 0x55);
        Assert.Equal(0xD5, mega.Cpu.ReadData(0x51));
        mega.Cpu.WriteData(0x51, 0xAA);
        Assert.Equal(0xAA, mega.Cpu.ReadData(0x51));
        mega.PowerOn();
        Assert.Equal(0x00, mega.Cpu.ReadData(0x51));
    }
}
