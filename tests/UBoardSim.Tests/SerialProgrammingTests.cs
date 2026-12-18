// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// Serial programming (ISP) with RESET held low. Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip
/// document DS40002061A), section "Memory Programming", "Serial Downloading" (the serial programming instruction set,
/// "Serial Programming Algorithm", and Table "Minimum Wait Delay"), and "Fuse High Byte" (EESAVE); ATtiny25/45/85
/// datasheet (Atmel document 2586Q), "Serial Programming Pin Mapping".
/// </summary>
public class SerialProgrammingTests
{
    /// <summary>A programmer's pins on the chip: MOSI, MISO, and SCK, as port letters and bits.</summary>
    private sealed record IspPins(char MosiPort, int Mosi, char MisoPort, int Miso, char SckPort, int Sck);

    private static readonly IspPins Atmega = new('B', 3, 'B', 4, 'B', 5);

    /// <summary>Shifts one byte with SCK periods of <paramref name="halfPeriod"/> cycles: MOSI set, then SCK high (the
    /// chip samples MOSI, the programmer samples MISO), then SCK low (the chip changes MISO).</summary>
    private static byte Transfer(AvrBoard chip, IspPins pins, byte value, int halfPeriod = 8)
    {
        int result = 0;
        for (int bit = 7; 0 <= bit; --bit)
        {
            chip.Port(pins.MosiPort).SetPin(pins.Mosi, 0 != (value & (1 << bit)));
            chip.RunCycles(halfPeriod);
            result = (result << 1) | (PinState.High == chip.Port(pins.MisoPort).GetPinState(pins.Miso) ? 1 : 0);
            chip.Port(pins.SckPort).SetPin(pins.Sck, true);
            chip.RunCycles(halfPeriod);
            chip.Port(pins.SckPort).SetPin(pins.Sck, false);
        }
        return (byte)result;
    }

    /// <summary>Sends a four-byte instruction and returns the four bytes the chip shifted out.</summary>
    private static byte[] Instruction(AvrBoard chip, IspPins pins, byte a, byte b, byte c, byte d) =>
        [Transfer(chip, pins, a), Transfer(chip, pins, b), Transfer(chip, pins, c), Transfer(chip, pins, d)];

    private static void WaitReady(AvrBoard chip, IspPins pins)
    {
        for (int poll = 0; 1000 > poll && 0 != (Instruction(chip, pins, 0xF0, 0, 0, 0)[3] & 1); ++poll)
        {
            chip.RunCycles(1000);
        }
    }

    /// <summary>An ATmega328P at 16 MHz with RESET held low and programming enabled.</summary>
    private static Atmega328pChip Enter(AvrFuses? fuses = null)
    {
        var chip = new Atmega328pChip(16_000_000, fuses: fuses);
        chip.Port('B').SetPin(5, false); // SCK low before RESET goes low
        chip.HoldResetPin(true);
        chip.RunCycles(20 * 16_000); // the datasheet's 20 ms
        Assert.Equal(0x53, Instruction(chip, Atmega, 0xAC, 0x53, 0x00, 0x00)[2]);
        Assert.True(chip.SerialProgramming!.Enabled);
        return chip;
    }

    [Fact(DisplayName = "Serial programming: Programming Enable echoes 0x53 in the third byte; the signature, calibration, fuse, and lock bytes read back")]
    public void EnableAndRead()
    {
        var chip = Enter();
        Assert.Equal(0x1E, Instruction(chip, Atmega, 0x30, 0, 0, 0)[3]);
        Assert.Equal(0x95, Instruction(chip, Atmega, 0x30, 0, 1, 0)[3]);
        Assert.Equal(0x0F, Instruction(chip, Atmega, 0x30, 0, 2, 0)[3]);
        Assert.Equal(chip.Fuses.Calibration, Instruction(chip, Atmega, 0x38, 0, 0, 0)[3]);
        Assert.Equal(chip.Fuses.Low, Instruction(chip, Atmega, 0x50, 0x00, 0, 0)[3]);
        Assert.Equal(chip.Fuses.High, Instruction(chip, Atmega, 0x58, 0x08, 0, 0)[3]);
        Assert.Equal(chip.Fuses.Extended, Instruction(chip, Atmega, 0x50, 0x08, 0, 0)[3]);
        Assert.Equal(0xFF, Instruction(chip, Atmega, 0x58, 0x00, 0, 0)[3]);
        // Each byte out is the byte received before it.
        Assert.Equal(new byte[] { 0x00, 0x30, 0x00, 0x1E }, Instruction(chip, Atmega, 0x30, 0, 0, 0));
    }

    [Fact(DisplayName = "Serial programming: before Programming Enable, the chip ignores other instructions and shifts out only their echo")]
    public void IgnoredBeforeEnable()
    {
        var chip = new Atmega328pChip(16_000_000);
        chip.HoldResetPin(true);
        chip.RunCycles(320_000);
        var reply = Instruction(chip, Atmega, 0x30, 0, 0, 0);
        Assert.Equal(0x00, reply[3]); // the third byte's echo, not the signature
        Assert.False(chip.SerialProgramming!.Enabled);
    }

    [Fact(DisplayName = "Serial programming: a flash page loaded and written reads back, RDY/BSY reads busy for tWD_FLASH, and the EEPROM writes a byte")]
    public void WriteFlashAndEeprom()
    {
        var chip = Enter();
        Instruction(chip, Atmega, 0x40, 0, 0, 0x0C);
        Instruction(chip, Atmega, 0x48, 0, 0, 0x94);
        Instruction(chip, Atmega, 0x40, 0, 1, 0x34);
        Instruction(chip, Atmega, 0x48, 0, 1, 0x12);
        Instruction(chip, Atmega, 0x4C, 0, 0, 0);
        Assert.True(chip.SerialProgramming!.Busy);
        Assert.Equal(1, Instruction(chip, Atmega, 0xF0, 0, 0, 0)[3] & 1);
        chip.RunCycles((long)(4.5e-3 * 16e6));
        Assert.Equal(0, Instruction(chip, Atmega, 0xF0, 0, 0, 0)[3] & 1);
        Assert.Equal(0x940C, chip.Cpu.ProgramMemory[0]);
        Assert.Equal(0x1234, chip.Cpu.ProgramMemory[1]);
        Assert.Equal(0x0C, Instruction(chip, Atmega, 0x20, 0, 0, 0)[3]);
        Assert.Equal(0x12, Instruction(chip, Atmega, 0x28, 0, 1, 0)[3]);

        Instruction(chip, Atmega, 0xC0, 0, 5, 0xA5);
        WaitReady(chip, Atmega);
        Assert.Equal(0xA5, chip.EepromBackend.ReadMemory(5));
        Assert.Equal(0xA5, Instruction(chip, Atmega, 0xA0, 0, 5, 0)[3]);
    }

    [Fact(DisplayName = "Serial programming: chip erase clears the flash, the EEPROM (kept with EESAVE programmed), and the lock bits")]
    public void ChipErase()
    {
        var chip = Enter();
        chip.Cpu.ProgramMemory[3] = 0x1234;
        chip.EepromBackend.WriteMemory(0, 0x00);
        Instruction(chip, Atmega, 0xAC, 0xE0, 0, 0xFC); // LB1 and LB2 programmed
        WaitReady(chip, Atmega);
        Assert.Equal(0xFC, Instruction(chip, Atmega, 0x58, 0, 0, 0)[3]);
        Instruction(chip, Atmega, 0xAC, 0x80, 0, 0);
        WaitReady(chip, Atmega);
        Assert.Equal(0xFFFF, chip.Cpu.ProgramMemory[3]);
        Assert.Equal(0xFF, chip.EepromBackend.ReadMemory(0));
        Assert.Equal(0xFF, Instruction(chip, Atmega, 0x58, 0, 0, 0)[3]);

        var saved = Enter(new AvrFuses { High = 0xD7 }); // EESAVE programmed
        saved.EepromBackend.WriteMemory(0, 0x00);
        Instruction(saved, Atmega, 0xAC, 0x80, 0, 0);
        WaitReady(saved, Atmega);
        Assert.Equal(0x00, saved.EepromBackend.ReadMemory(0));
    }

    [Fact(DisplayName = "Serial programming: lock bit mode 2 still reads the flash and EEPROM; mode 3 reads them as 0xFF until a chip erase, as an ATmega328P measured")]
    public void LockModeReads()
    {
        var chip = Enter();
        chip.Cpu.ProgramMemory[3] = 0x1234;
        chip.EepromBackend.WriteMemory(5, 0xA5);
        Instruction(chip, Atmega, 0xAC, 0xE0, 0, 0xFE); // mode 2
        WaitReady(chip, Atmega);
        Assert.Equal(0x34, Instruction(chip, Atmega, 0x20, 0, 3, 0)[3]);
        Assert.Equal(0x12, Instruction(chip, Atmega, 0x28, 0, 3, 0)[3]);
        Assert.Equal(0xA5, Instruction(chip, Atmega, 0xA0, 0, 5, 0)[3]);

        Instruction(chip, Atmega, 0xAC, 0xE0, 0, 0xFC); // mode 3
        WaitReady(chip, Atmega);
        Assert.Equal(0xFF, Instruction(chip, Atmega, 0x20, 0, 3, 0)[3]);
        Assert.Equal(0xFF, Instruction(chip, Atmega, 0x28, 0, 3, 0)[3]);
        Assert.Equal(0xFF, Instruction(chip, Atmega, 0xA0, 0, 5, 0)[3]);
        Assert.Equal(0x1234, chip.Cpu.ProgramMemory[3]); // the memories keep their contents
        Assert.Equal(0xA5, chip.EepromBackend.ReadMemory(5));
        Assert.Equal(0x1E, Instruction(chip, Atmega, 0x30, 0, 0, 0)[3]); // the signature still reads

        Instruction(chip, Atmega, 0xAC, 0x80, 0, 0); // chip erase
        WaitReady(chip, Atmega);
        chip.Cpu.ProgramMemory[3] = 0x1234;
        Assert.Equal(0x34, Instruction(chip, Atmega, 0x20, 0, 3, 0)[3]);
    }

    [Fact(DisplayName = "Serial programming: a fuse write reads back and raises FusesWritten while the chip keeps its fuses until programming ends; lock bit mode 2 stops writes")]
    public void FusesAndLocks()
    {
        var chip = Enter();
        int written = 0;
        chip.SerialProgramming!.FusesWritten += () => ++written;
        Instruction(chip, Atmega, 0xAC, 0xA0, 0, 0xE2);
        WaitReady(chip, Atmega);
        Assert.Equal(0xE2, Instruction(chip, Atmega, 0x50, 0, 0, 0)[3]);
        Assert.Equal(0xE2, chip.SerialProgramming.Fuses.Low);
        Assert.Equal(0xFF, chip.Fuses.Low);
        Assert.Equal(1, written);

        Instruction(chip, Atmega, 0xAC, 0xE0, 0, 0xFE); // LB1: further programming disabled
        WaitReady(chip, Atmega);
        Instruction(chip, Atmega, 0xC0, 0, 0, 0x11);
        WaitReady(chip, Atmega);
        Assert.Equal(0xFF, chip.EepromBackend.ReadMemory(0));
        Instruction(chip, Atmega, 0xAC, 0xA0, 0, 0x62);
        WaitReady(chip, Atmega);
        Assert.Equal(0xE2, chip.SerialProgramming.Fuses.Low);
    }

    [Fact(DisplayName = "Serial programming: the chip takes the fuses a programmer wrote when RESET rises: the clock source, CKDIV8, and BOOTRST")]
    public void FusesTakeEffectWhenProgrammingEnds()
    {
        var chip = Enter();
        Assert.Equal(16_000_000, chip.SourceFrequencyHz);
        long oldTimeout = chip.ResetTimeout;
        Instruction(chip, Atmega, 0xAC, 0xA0, 0, 0x62); // the 8 MHz RC oscillator, CKDIV8 programmed
        WaitReady(chip, Atmega);
        Instruction(chip, Atmega, 0xAC, 0xA8, 0, 0xDE); // BOOTRST programmed
        WaitReady(chip, Atmega);
        Assert.Equal(0xFF, chip.Fuses.Low); // still the old fuses while programming
        chip.HoldResetPin(false);
        Assert.Equal(0x62, chip.Fuses.Low);
        Assert.Equal(0xDE, chip.Fuses.High);
        Assert.Equal(8_000_000, chip.SourceFrequencyHz);
        Assert.Equal(1_000_000, chip.CpuFrequencyHz);
        Assert.Equal(1_000_000, chip.Clock.Frequency);
        Assert.NotEqual(oldTimeout, chip.ResetTimeout);
        Assert.Equal(chip.Fuses.BootStartWord, chip.Cpu.PC);
        chip.RunCycles(chip.ResetTimeout + 10);
        Assert.False(chip.HeldInReset);
    }

    [Fact(DisplayName = "Serial programming: SCK periods of 2 CPU cycles are too short and the chip misses the edges; RESET high ends programming")]
    public void SckTooFastAndExit()
    {
        var chip = new Atmega328pChip(16_000_000);
        chip.HoldResetPin(true);
        chip.RunCycles(320_000);
        Transfer(chip, Atmega, 0xAC, 2);
        Transfer(chip, Atmega, 0x53, 2);
        Transfer(chip, Atmega, 0x00, 2);
        Transfer(chip, Atmega, 0x00, 2);
        Assert.False(chip.SerialProgramming!.Enabled);

        var enabled = Enter();
        enabled.HoldResetPin(false);
        Assert.False(enabled.SerialProgramming!.Active);
        Assert.False(enabled.SerialProgramming.Enabled);
    }

    [Fact(DisplayName = "Serial programming: the ATtiny85 answers on PB0 (MOSI), PB1 (MISO), and PB2 (SCK) with its signature")]
    public void Attiny85()
    {
        var pins = new IspPins('B', 0, 'B', 1, 'B', 2);
        var chip = new AttinyX5Chip();
        chip.HoldResetPin(true);
        chip.RunCycles(20 * 8_000);
        Assert.Equal(0x53, Instruction(chip, pins, 0xAC, 0x53, 0, 0)[2]);
        Assert.Equal(0x93, Instruction(chip, pins, 0x30, 0, 1, 0)[3]);
        Assert.Equal(0x0B, Instruction(chip, pins, 0x30, 0, 2, 0)[3]);
    }

    [Fact(DisplayName = "Serial programming: the flags say whether the flash and fuses were written, and the programmed flash writes back as Intel HEX of its non-erased lines")]
    public void WrittenFlashAsHex()
    {
        var chip = Enter();
        Assert.False(chip.SerialProgramming!.FlashWritten);
        Assert.False(chip.SerialProgramming.FusesChanged);
        Instruction(chip, Atmega, 0xAC, 0x80, 0, 0); // chip erase
        WaitReady(chip, Atmega);
        Instruction(chip, Atmega, 0x40, 0, 0, 0x0C);
        Instruction(chip, Atmega, 0x48, 0, 0, 0x94);
        Instruction(chip, Atmega, 0x4C, 0, 0, 0);
        WaitReady(chip, Atmega);
        Assert.True(chip.SerialProgramming.FlashWritten);
        Assert.True(chip.SerialProgramming.FusesChanged); // chip erase cleared the lock bits
        string hex = UBoardSim.Core.Loading.IntelHex.WriteFlash(chip.Cpu.ProgramMemory);
        Assert.Equal(":100000000C94FFFFFFFFFFFFFFFFFFFFFFFFFFFF5E\n:00000001FF\n", hex);
        Assert.Equal(":00000001FF\n", UBoardSim.Core.Loading.IntelHex.WriteFlash(new ushort[64].Select(_ => (ushort)0xFFFF).ToArray()));
    }
}
