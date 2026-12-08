// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The clock source, start-up times, and pins that an ATtiny's fuses select. References: ATtiny24A/44A/84A datasheet
/// (Atmel document 8183F) and ATtiny2313A/4313 datasheet (Atmel document 8246B), section "System Clock and Clock
/// Options"; ATtiny25/45/85
/// datasheet (Atmel document 2586Q), section "System Clock and Clock Options" (Table 6-1, the start-up time tables
/// 6-3 to 6-9, and "Clock Output Buffer"), "System Clock Prescaler" (disabled in the ATtiny15 compatibility mode), and
/// the PLLCSR description (PLLE always 1 with the PLL as the system clock, LSM not settable then; PLLE and PCKE always
/// set in the ATtiny15 compatibility mode).
/// </summary>
public class AttinyClockSourceTests
{
    private const int PINB = 0x36, CLKPR = 0x46, PLLCSR = 0x47;
    private const byte LSM = 0x80, PCKE = 0x04, PLLE = 0x02, PLOCK = 0x01;

    private static AttinyX5Chip Chip(byte low, byte high = 0xDF, long crystalHz = 16_000_000)
    {
        var chip = new AttinyX5Chip(AvrChipConfigs.Attiny85, crystalHz,
            AvrChipConfigs.Attiny85.DefaultFuses with { Low = low, High = high });
        var result = AvrAssembler.Assemble("loop: rjmp loop");
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    [Theory(DisplayName = "ATtiny85 clock source: CKSEL3:0 and SUT1:0 select the source, its frequency, and the start-up times")]
    // low fuse, kind, oscillator Hz (0: the crystal's), power-down start-up CK, power-down delay ms, reset delay ms
    [InlineData(0xE2, AvrClockSourceKind.CalibratedRc, 8e6, 6, 0, 64)]          // the default
    [InlineData(0xC2, AvrClockSourceKind.CalibratedRc, 8e6, 6, 0, 0)]
    [InlineData(0xF1, AvrClockSourceKind.PllClock, 16e6, 14 + 16 * 1024, 64, 4)] // SUT1:0 = 11
    [InlineData(0xC1, AvrClockSourceKind.PllClock, 16e6, 14 + 1024, 4, 4)]      // SUT1:0 = 00
    [InlineData(0xD1, AvrClockSourceKind.PllClock, 16e6, 14 + 16 * 1024, 4, 4)] // SUT1:0 = 01
    [InlineData(0xD0, AvrClockSourceKind.ExternalClock, 0, 6, 0, 4)]
    [InlineData(0xC4, AvrClockSourceKind.Rc128kHz, 128e3, 6, 0, 0)]
    [InlineData(0xC6, AvrClockSourceKind.LowFrequencyCrystal, 0, 1024, 0, 4)]
    [InlineData(0xD6, AvrClockSourceKind.LowFrequencyCrystal, 0, 1024, 0, 64)]
    [InlineData(0xE6, AvrClockSourceKind.LowFrequencyCrystal, 0, 32 * 1024, 0, 64)]
    [InlineData(0xFF, AvrClockSourceKind.Crystal, 0, 16 * 1024, 0, 64)]
    [InlineData(0xDF, AvrClockSourceKind.Crystal, 0, 16 * 1024, 0, 0)]
    [InlineData(0xC8, AvrClockSourceKind.Crystal, 0, 258, 0, 4)]
    [InlineData(0xC3, AvrClockSourceKind.Attiny15Compatibility, 1.6e6, 6, 0, 64)]
    [InlineData(0xE3, AvrClockSourceKind.Attiny15Compatibility, 1.6e6, 6, 0, 4)]
    [InlineData(0xF3, AvrClockSourceKind.Attiny15Compatibility, 1.6e6, 1, 0, 0)]
    [InlineData(0xE5, AvrClockSourceKind.Reserved, 0, 0, 0, 0)]                 // CKSEL3:0 = 0101
    [InlineData(0xE7, AvrClockSourceKind.Reserved, 0, 0, 0, 0)]                 // CKSEL3:0 = 0111
    [InlineData(0xF2, AvrClockSourceKind.Reserved, 0, 0, 0, 0)]                 // the internal RC oscillator, SUT1:0 = 11
    public void Decoding(int low, AvrClockSourceKind kind, double oscillatorHz, long powerDownClocks,
        double powerDownMs, double delayMs)
    {
        var source = AvrClockSource.AttinyX5((byte)low, false);
        Assert.Equal(kind, source.Kind);
        if (AvrClockSourceKind.Reserved == kind)
        {
            return;
        }
        Assert.Equal(0 == oscillatorHz ? null : oscillatorHz, source.OscillatorHz);
        Assert.Equal(powerDownClocks, source.PowerDownStartupClocks);
        Assert.Equal(powerDownMs / 1000, source.PowerDownStartupSeconds, 9);
        Assert.Equal(14, source.ResetClocks);
        Assert.Equal(delayMs / 1000, source.ResetDelaySeconds, 9);
    }

    [Fact(DisplayName = "ATtiny85 clock source: with RSTDISBL programmed, the shortest reset time-out of the internal oscillators waits 4 ms")]
    public void ResetDisabledStartUp()
    {
        Assert.Equal(4e-3, AvrClockSource.AttinyX5(0xC2, true).ResetDelaySeconds, 9);
        Assert.Equal(4e-3, AvrClockSource.AttinyX5(0xC4, true).ResetDelaySeconds, 9);
        Assert.Equal(4e-3, AvrClockSource.AttinyX5(0xF3, true).ResetDelaySeconds, 9); // the ATtiny15 mode's SUT1:0 = 11
        Assert.Equal(0, AvrClockSource.AttinyX5(0xC0, true).ResetDelaySeconds);      // not the external clock
    }

    [Fact(DisplayName = "ATtiny85 clock source: the default fuses run the RC oscillator at 8 MHz with a reset time-out of 14 CK + 64 ms, and CKDIV8 divides by 8")]
    public void InternalOscillator()
    {
        var chip = Chip(0xE2, crystalHz: 20_000_000);
        Assert.Equal(8_000_000, chip.CpuFrequencyHz);
        Assert.Equal(14 + (long)Math.Round(64e-3 * 8e6), chip.ResetTimeout);
        var divided = Chip(0x62);
        Assert.Equal(1_000_000, divided.CpuFrequencyHz);
        Assert.Equal(3, divided.Cpu.Data[CLKPR]);
    }

    [Fact(DisplayName = "ATtiny85 clock source: a design's clock without fuses picks them: 8 MHz the RC oscillator, 1 MHz with CKDIV8, 16 MHz the PLL, others a crystal")]
    public void LegacyClocks()
    {
        Assert.Equal(AvrClockSourceKind.CalibratedRc, new AttinyX5Chip(null, 8_000_000).ClockSource!.Kind);
        Assert.Equal(1_000_000, new AttinyX5Chip(null, 1_000_000).CpuFrequencyHz);
        var pll = new AttinyX5Chip(null, 16_000_000);
        Assert.Equal(AvrClockSourceKind.PllClock, pll.ClockSource!.Kind);
        Assert.Equal(16_000_000, pll.CpuFrequencyHz);
        var crystal = new AttinyX5Chip(null, 12_000_000);
        Assert.Equal(AvrClockSourceKind.Crystal, crystal.ClockSource!.Kind);
        Assert.Equal(12_000_000, crystal.CpuFrequencyHz);
    }

    [Fact(DisplayName = "ATtiny85 clock source: the PLL as system clock runs the CPU at 16 MHz; PLLE reads 1, the PLL is locked, and LSM cannot be set")]
    public void PllSystemClock()
    {
        var chip = Chip(0xF1);
        Assert.Equal(16_000_000, chip.CpuFrequencyHz);
        chip.RunCycles(chip.ResetTimeout + 1);
        Assert.Equal(PLLE | PLOCK, chip.Cpu.ReadData(PLLCSR));
        chip.Cpu.WriteData(PLLCSR, LSM);
        Assert.Equal(PLLE | PLOCK, chip.Cpu.ReadData(PLLCSR));
        chip.Cpu.WriteData(PLLCSR, PCKE);
        Assert.Equal(PCKE | PLLE | PLOCK, chip.Cpu.ReadData(PLLCSR));
        // From power-down: 14 CK + 16K CK + 64 ms.
        Assert.Equal((long)Math.Ceiling(14 + 16 * 1024 + 64e-3 * 16e6), chip.PowerManagement.PowerDownStartupCycles);
    }

    [Fact(DisplayName = "ATtiny85 clock source: the ATtiny15 compatibility mode runs the CPU at 1.6 MHz whatever CKDIV8 and CLKPR hold, with PLLE and PCKE set and Timer/Counter1 at 25.6 MHz")]
    public void Attiny15Compatibility()
    {
        var chip = Chip(0x63); // CKDIV8 programmed, which the disabled prescaler ignores
        Assert.Equal(1_600_000, chip.CpuFrequencyHz);
        Assert.Equal(1.6e6, chip.Clock.Frequency);
        Assert.Equal(AvrTinyTimer1.Attiny15PllHz, chip.TinyTimer1!.PeripheralClockHz);
        chip.RunCycles(chip.ResetTimeout + 1);
        Assert.Equal(PLLE | PCKE | PLOCK, chip.Cpu.ReadData(PLLCSR)); // locked 100 µs after the reset began
        chip.Cpu.WriteData(PLLCSR, 0);
        Assert.Equal(PLLE | PCKE | PLOCK, chip.Cpu.ReadData(PLLCSR));
        chip.Cpu.WriteData(CLKPR, 0x80);
        chip.Cpu.WriteData(CLKPR, 0x01);
        Assert.Equal(1.6e6, chip.Clock.Frequency);
    }

    [Fact(DisplayName = "ATtiny85 clock source: a crystal takes PB3 and PB4, which read 0; an external clock takes PB3 alone")]
    public void XtalPins()
    {
        foreach (var (low, pb3Port, pb4Port) in new (byte, bool, bool)[] { (0xFF, false, false), (0xE2, true, true), (0xE0, false, true) })
        {
            var chip = Chip(low);
            chip.Port('B').SetPin(3, true);
            chip.Port('B').SetPin(4, true);
            Assert.Equal((pb3Port ? 0x08 : 0) | (pb4Port ? 0x10 : 0), chip.Cpu.ReadData(PINB) & 0x18);
        }
    }

    [Fact(DisplayName = "ATtiny85 clock source: CKOUT outputs the clock on PB4, but not during reset, and not with a crystal, which uses PB4")]
    public void ClockOutput()
    {
        var chip = Chip(0xA2); // the internal RC oscillator, CKOUT programmed
        Assert.NotNull(chip.ClockOutputPin);
        Assert.Equal("D4", chip.ClockOutputPin!.Name);
        Assert.Equal(8e6, chip.ClockOutputHz); // a new board starts at the end of its power-on reset
        int changes = 0;
        chip.ClockOutputChanged += () => ++changes;
        chip.PowerOn();
        Assert.True(chip.HeldInReset);
        Assert.Equal(0, chip.ClockOutputHz);
        Assert.True(0 < changes);
        changes = 0;
        chip.RunCycles(chip.ResetTimeout + 1);
        Assert.False(chip.HeldInReset);
        Assert.Equal(8e6, chip.ClockOutputHz);
        Assert.True(0 < changes);

        Assert.Null(Chip(0xBF).ClockOutputPin); // a crystal with CKOUT programmed
    }

    [Theory(DisplayName = "ATtiny84 clock source: CKSEL3:0 and SUT1:0 select the source, its frequency, and the start-up times")]
    // low fuse, kind, oscillator Hz (0: the crystal's), power-down start-up CK, reset delay ms
    [InlineData(0xE2, AvrClockSourceKind.CalibratedRc, 8e6, 6, 64)]
    [InlineData(0xC4, AvrClockSourceKind.Rc128kHz, 128e3, 6, 0)]
    [InlineData(0xC6, AvrClockSourceKind.LowFrequencyCrystal, 0, 1024, 4)]
    [InlineData(0xD0, AvrClockSourceKind.ExternalClock, 0, 6, 4)]
    [InlineData(0xFF, AvrClockSourceKind.Crystal, 0, 16 * 1024, 64)]
    [InlineData(0xEE, AvrClockSourceKind.Crystal, 0, 1024, 0)]
    [InlineData(0xE1, AvrClockSourceKind.Reserved, 0, 0, 0)]
    [InlineData(0xE3, AvrClockSourceKind.Reserved, 0, 0, 0)]
    [InlineData(0xE5, AvrClockSourceKind.Reserved, 0, 0, 0)]
    [InlineData(0xE7, AvrClockSourceKind.Reserved, 0, 0, 0)]
    public void DecodingX4(int low, AvrClockSourceKind kind, double oscillatorHz, long powerDownClocks, double delayMs) =>
        AssertSource(AvrClockSource.AttinyX4((byte)low, false), kind, oscillatorHz, powerDownClocks, delayMs);

    [Theory(DisplayName = "ATtiny2313A clock source: CKSEL3:0 select the RC oscillator at 4 or 8 MHz, the 128 kHz oscillator, an external clock, or a crystal")]
    [InlineData(0xE2, AvrClockSourceKind.CalibratedRc, 4e6, 6, 64)]
    [InlineData(0xE4, AvrClockSourceKind.CalibratedRc, 8e6, 6, 64)]
    [InlineData(0xD6, AvrClockSourceKind.Rc128kHz, 128e3, 6, 4)]
    [InlineData(0xE0, AvrClockSourceKind.ExternalClock, 0, 6, 64)]
    [InlineData(0xFF, AvrClockSourceKind.Crystal, 0, 16 * 1024, 64)]
    [InlineData(0xE1, AvrClockSourceKind.Reserved, 0, 0, 0)]
    [InlineData(0xE3, AvrClockSourceKind.Reserved, 0, 0, 0)]
    [InlineData(0xE5, AvrClockSourceKind.Reserved, 0, 0, 0)]
    [InlineData(0xE7, AvrClockSourceKind.Reserved, 0, 0, 0)]
    public void DecodingX313(int low, AvrClockSourceKind kind, double oscillatorHz, long powerDownClocks, double delayMs) =>
        AssertSource(AvrClockSource.AttinyX313((byte)low, false), kind, oscillatorHz, powerDownClocks, delayMs);

    private static void AssertSource(AvrClockSource source, AvrClockSourceKind kind, double oscillatorHz,
        long powerDownClocks, double delayMs)
    {
        Assert.Equal(kind, source.Kind);
        if (AvrClockSourceKind.Reserved == kind)
        {
            return;
        }
        Assert.Equal(0 == oscillatorHz ? null : oscillatorHz, source.OscillatorHz);
        Assert.Equal(powerDownClocks, source.PowerDownStartupClocks);
        Assert.Equal(14, source.ResetClocks);
        Assert.Equal(delayMs / 1000, source.ResetDelaySeconds, 9);
    }

    [Fact(DisplayName = "ATtiny84 clock source: a crystal takes PB0 and PB1, which read 0, and CKOUT outputs its clock on PB2 (D8), but not during reset")]
    public void AttinyX4Pins()
    {
        var chip = new AttinyX4Chip(AvrChipConfigs.Attiny84, 12_000_000,
            AvrChipConfigs.Attiny84.DefaultFuses with { Low = 0xBF });
        Assert.Equal(12_000_000, chip.CpuFrequencyHz);
        chip.Port('B').SetPin(0, true);
        chip.Port('B').SetPin(1, true);
        Assert.Equal(0, chip.Cpu.ReadData(0x36) & 0x03); // PINB
        Assert.Equal("D8", chip.ClockOutputPin!.Name);
        Assert.Equal(12e6, chip.ClockOutputHz);
        chip.PowerOn();
        Assert.Equal(0, chip.ClockOutputHz);
        Assert.Equal(AvrClockSourceKind.CalibratedRc, new AttinyX4Chip(null, 8_000_000).ClockSource!.Kind);
        Assert.Equal(1_000_000, new AttinyX4Chip(null, 1_000_000).CpuFrequencyHz);
    }

    [Fact(DisplayName = "ATtiny2313A clock source: a crystal takes PA0 and PA1, which read 0; CKOUT outputs the clock on PD2 (D4); a design's 4 MHz clock is the 4 MHz RC oscillator")]
    public void AttinyX313Pins()
    {
        var chip = new AttinyX313Chip(AvrChipConfigs.Attiny2313, 10_000_000,
            AvrChipConfigs.Attiny2313.DefaultFuses with { Low = 0xFF });
        Assert.Equal(10_000_000, chip.CpuFrequencyHz);
        chip.Port('A').SetPin(0, true);
        chip.Port('A').SetPin(1, true);
        Assert.Equal(0, chip.Cpu.ReadData(0x39) & 0x03); // PINA
        var output = new AttinyX313Chip(AvrChipConfigs.Attiny2313, 8_000_000,
            AvrChipConfigs.Attiny2313.DefaultFuses with { Low = 0xA4 });
        Assert.Equal("D4", output.ClockOutputPin!.Name);
        Assert.Equal(8e6, output.ClockOutputHz);
        var fourMhz = new AttinyX313Chip(AvrChipConfigs.Attiny2313, 4_000_000);
        Assert.Equal(AvrClockSourceKind.CalibratedRc, fourMhz.ClockSource!.Kind);
        Assert.Equal(4_000_000, fourMhz.CpuFrequencyHz);
        Assert.Equal(1_000_000, new AttinyX313Chip(AvrChipConfigs.Attiny2313, 1_000_000).CpuFrequencyHz);
    }

    [Theory(DisplayName = "ATtiny reset pin: with RSTDISBL unprogrammed, RESET's DDR, PORT, and PIN bits read 0 and RESET low resets; programmed, it is a port pin and RESET does nothing")]
    // chip, the reset pin's port and bit, its PIN address, and the high fuse with RSTDISBL programmed
    [InlineData("ATtiny85", 'B', 5, 0x36, 0x5F)]
    [InlineData("ATtiny84", 'B', 3, 0x36, 0x5F)]
    [InlineData("ATtiny2313A", 'A', 2, 0x39, 0xDE)]
    public void ResetPin(string name, char port, int bit, int pin, int disabledHigh)
    {
        AvrBoard Make(byte? high)
        {
            AvrBoard board = name switch
            {
                "ATtiny85" => new AttinyX5Chip(AvrChipConfigs.Attiny85, 8_000_000, high is { } h85
                    ? AvrChipConfigs.Attiny85.DefaultFuses with { High = h85 } : null),
                "ATtiny84" => new AttinyX4Chip(AvrChipConfigs.Attiny84, 8_000_000, high is { } h84
                    ? AvrChipConfigs.Attiny84.DefaultFuses with { High = h84 } : null),
                _ => new AttinyX313Chip(AvrChipConfigs.Attiny2313, 8_000_000, high is { } h313
                    ? AvrChipConfigs.Attiny2313.DefaultFuses with { High = h313, Low = 0xE4 } : null),
            };
            return board;
        }
        int ddr = pin + 1, portRegister = pin + 2, mask = 1 << bit;

        var normal = Make(null);
        Assert.False(normal.Fuses.ResetDisabled);
        normal.Cpu.WriteData(ddr, (byte)mask);
        normal.Cpu.WriteData(portRegister, (byte)mask);
        normal.Port(port).SetPin(bit, true);
        Assert.Equal(0, normal.Cpu.ReadData(ddr) & mask);
        Assert.Equal(0, normal.Cpu.ReadData(portRegister) & mask);
        Assert.Equal(0, normal.Cpu.ReadData(pin) & mask);
        normal.HoldResetPin(true);
        Assert.True(normal.HeldInReset);

        var disabled = Make((byte)disabledHigh);
        Assert.True(disabled.Fuses.ResetDisabled);
        disabled.Cpu.WriteData(ddr, (byte)mask);
        disabled.Cpu.WriteData(portRegister, (byte)mask);
        Assert.Equal(mask, disabled.Cpu.ReadData(ddr) & mask);
        Assert.Equal(PinState.High, disabled.Port(port).GetPinState(bit));
        disabled.HoldResetPin(true);
        Assert.False(disabled.HeldInReset);
    }
}
