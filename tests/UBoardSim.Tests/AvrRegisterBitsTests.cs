// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The bits of the I/O registers, against what an ATmega328P, an ATtiny2313A, an ATtiny84A, an ATtiny85, and an ATmega2560 read back
/// (tools/measurements/m328_audit, t2313_audit, t84_audit, t85_audit, and m2560_audit): each register is written and read as those programs did, with two cycles for each ST and LD.
/// </summary>
public class AvrRegisterBitsTests
{
    private const byte ACO = 0x20;

    private readonly List<string> differences = [];
    private int compared;

    private static string[] Measured(string folder, string file) =>
        File.ReadAllLines(Path.Combine(Repository(), "tools", "measurements", folder, file));

    private static string Repository([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..");

    private static byte Hex(string text) => byte.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static void Pass(AvrBoard board, int cycles = 2)
    {
        board.Cpu.Cycles += cycles;
        board.Cpu.Tick();
    }

    private static byte Read(AvrBoard board, int address)
    {
        long cycles = 0;
        byte value = board.Io.Read8(address, ref cycles);
        Pass(board);
        return value;
    }

    private static void Write(AvrBoard board, int address, byte value)
    {
        long cycles = 0;
        board.Io.Write8(address, value, 0xFF, ref cycles);
        Pass(board);
    }

    private static byte WriteAndRead(AvrBoard board, int address, byte value)
    {
        Write(board, address, value);
        return Read(board, address);
    }

    /// <summary>Compares two readings with the chip's, in the bits of <paramref name="mask"/>.</summary>
    private void Compare(string name, (byte Ones, byte Zeros) chip, (byte Ones, byte Zeros) simulator, byte mask = 0xFF)
    {
        ++compared;
        if (0 != (((chip.Ones ^ simulator.Ones) | (chip.Zeros ^ simulator.Zeros)) & mask))
        {
            differences.Add($"{name}: chip {chip.Ones:X2} {chip.Zeros:X2}, simulator {simulator.Ones:X2} {simulator.Zeros:X2}");
        }
    }

    private void AssertAllCompared(int count)
    {
        Assert.Equal(count, compared);
        Assert.True(0 == differences.Count, string.Join('\n', differences));
    }

    /// <summary>The measured ATmega328P: its low fuse 0x22, with the power-on flag cleared as both programs do first.</summary>
    private static Atmega328pChip NewAtmega328P()
    {
        var board = new Atmega328pChip(1_000_000, AvrChipConfigs.Atmega328P, AvrChipConfigs.Atmega328P.DefaultFuses with { Low = 0x22 });
        Write(board, 0x54, 0);
        return board;
    }

    [Fact(DisplayName = "ATmega328P: every register reads back the bits a chip's did after a write of 0xFF and of 0")]
    public void Atmega328P()
    {
        var board = NewAtmega328P();
        foreach (string line in Measured("m328_audit", "measured_atmega328p.txt"))
        {
            var match = Regex.Match(line, @"^0x(\w\w) (\S+) +start \w\w  after 0xFF (\w\w)  after 0 (\w\w)");
            if (!match.Success)
            {
                continue;
            }
            int address = Hex(match.Groups[1].Value);
            // What m328_audit.c writes in place of 0xFF, and which registers it gives back their values.
            byte ones = address switch { 0x3F => 0x38, 0x4C => 0xBF, 0x57 => 0xFE, 0x60 => 0x67, 0x61 => 0x7F, _ => 0xFF };
            byte before = Read(board, address);
            var read = (WriteAndRead(board, address, ones), WriteAndRead(board, address, 0));
            if (0x61 != address && 0x68 > address)
            {
                Write(board, address, before);
            }
            // ACO is the level on AIN1's open pin. ASSR's low five bits, read only, show the writes to Timer/Counter2 before it.
            byte mask = address switch { 0x50 => 0xFF & ~ACO, 0xB6 => 0xE0, _ => 0xFF };
            Compare($"0x{address:X2} {match.Groups[2].Value}", (Hex(match.Groups[3].Value), Hex(match.Groups[4].Value)), read, mask);
        }
        AssertAllCompared(86);
    }

    [Fact(DisplayName = "ATmega2560: every register and reserved address reads back the bits a chip's did after a write of 1s and of 0")]
    public void Atmega2560()
    {
        var board = new ArduinoMega2560();
        Write(board, 0x54, 0); // MCUSR
        foreach (string line in Measured("m2560_audit", "measured_atmega2560.txt"))
        {
            var match = Regex.Match(line, @"^0x(\w{3}) (\S+) +\w\w (\w\w) (\w\w) (\w\w)$");
            if (!match.Success)
            {
                continue;
            }
            int address = int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte before = Read(board, address);
            var read = (WriteAndRead(board, address, Hex(match.Groups[3].Value)), WriteAndRead(board, address, 0));
            Write(board, address, before);
            // ACO is the level on AIN1's open pin. ASSR's low five bits, read only, show the writes to Timer/Counter2 before it. 0x52's
            // 0x80 is not simulated (GAPS.md, G24).
            byte mask = address switch { 0x50 => 0xFF & ~ACO, 0x52 => 0x7F, 0xB6 => 0xE0, _ => 0xFF };
            Compare($"0x{address:X3} {match.Groups[2].Value}", (Hex(match.Groups[4].Value), Hex(match.Groups[5].Value)), read, mask);
        }
        AssertAllCompared(438);
    }

    [Fact(DisplayName = "ATmega328P: RXB8, ASSR, BODS, GTCCR, TWWC, and SPMCSR read back as a chip's did, write by write")]
    public void Atmega328PDependentBits()
    {
        var board = NewAtmega328P();
        foreach (string line in Measured("m328_audit", "measured_bits.txt"))
        {
            var match = Regex.Match(line, @"^0x(\w\w) (\S+) +written (\w\w) reads (\w\w)");
            if (match.Success)
            {
                byte chip = Hex(match.Groups[4].Value);
                byte read = WriteAndRead(board, Hex(match.Groups[1].Value), Hex(match.Groups[3].Value));
                Pass(board, 100); // the program's wait between writes
                Compare(line, (chip, chip), (read, read));
            }
        }
        AssertAllCompared(42);
    }

    [Fact(DisplayName = "ATtiny2313A: every register reads back the bits a chip's did after a write of 1s and of 0")]
    public void Attiny2313A()
    {
        var board = new AttinyX313Chip(AvrChipConfigs.Attiny2313, 8_000_000);
        Write(board, 0x54, 0); // MCUSR
        var addresses = File.ReadAllLines(Path.Combine(Repository(), "src", "UBoardSim.Core", "Devices", "attiny2313a.names"))
            .Select(line => Regex.Match(line, @"^(\w+)\s+_SFR_IO8\s*\(0x(\w+)\)")).Where(match => match.Success)
            .GroupBy(match => match.Groups[1].Value).ToDictionary(group => group.Key, group => 0x20 + Hex(group.First().Groups[2].Value));
        addresses["(0x1F)"] = 0x3F;
        foreach (Match match in Measured("t2313_audit", "measured_attiny2313a.txt").Where(line => line.StartsWith("Writable bits"))
            .SelectMany(line => Regex.Matches(line, @"(\S+) after mask (\w\w), after 0 (\w\w)")))
        {
            string name = match.Groups[1].Value;
            int address = addresses[name];
            byte ones = address switch { 0x3C => 0x39, 0x46 => 0x7F, _ => 0xFF }; // EECR without EEPE and EEMPE; CLKPR without CLKPCE
            byte before = Read(board, address);
            var read = (WriteAndRead(board, address, ones), WriteAndRead(board, address, 0));
            Write(board, address, before);
            Compare($"0x{address:X2} {name}", (Hex(match.Groups[2].Value), Hex(match.Groups[3].Value)), read);
        }
        AssertAllCompared(42);
    }

    [Fact(DisplayName = "ATtiny85: every register reads back the bits a chip's did after a write of 1s and of 0")]
    public void Attiny85()
    {
        var board = new AttinyX5Chip(AvrChipConfigs.Attiny85, 8_000_000);
        Write(board, 0x46, 0x80); // CLKPR: as the program, 8 MHz
        Write(board, 0x46, 0);
        foreach (string line in Measured("t85_audit", "measured_bits.txt"))
        {
            var match = Regex.Match(line, @"^(\w\w): \w\w (\w\w) (\w\w)$");
            if (!match.Success)
            {
                continue;
            }
            int address = 0x20 + Hex(match.Groups[1].Value);
            byte ones = address switch { 0x3C => 0xF9, 0x46 => 0x7F, _ => 0xFF }; // EECR without EEPE and EEMPE; CLKPR without CLKPCE
            byte before = Read(board, address);
            var read = (WriteAndRead(board, address, ones), WriteAndRead(board, address, 0));
            Write(board, address, before);
            // ACO is the level on the comparator's open pins, the chip's reset flags in MCUSR were set, and BODSE is not in its revision.
            byte mask = address switch { 0x28 => 0xFF & ~ACO, 0x54 => 0xF0, 0x55 => 0xFB, _ => 0xFF };
            Compare($"0x{address:X2}", (Hex(match.Groups[2].Value), Hex(match.Groups[3].Value)), read, mask);
        }
        AssertAllCompared(56);
    }

    [Fact(DisplayName = "ATtiny84A: every register reads back the bits a chip's did after a write of 1s and of 0")]
    public void Attiny84A()
    {
        var board = new AttinyX4Chip(AvrChipConfigs.Attiny84, 8_000_000);
        Write(board, 0x46, 0x80); // CLKPR: as the program, 8 MHz
        Write(board, 0x46, 0);
        foreach (string line in Measured("t84_audit", "measured_attiny84a.txt"))
        {
            var match = Regex.Match(line, @"^(\w\w): \w\w (\w\w) (\w\w)$");
            if (!match.Success)
            {
                continue;
            }
            int address = 0x20 + Hex(match.Groups[1].Value);
            byte ones = address switch { 0x3C => 0xF9, 0x46 => 0x7F, _ => 0xFF }; // EECR without EEPE and EEMPE; CLKPR without CLKPCE
            byte before = Read(board, address);
            var read = (WriteAndRead(board, address, ones), WriteAndRead(board, address, 0));
            Write(board, address, before);
            // ACO is the level on the comparator's open pins.
            Compare($"0x{address:X2}", (Hex(match.Groups[2].Value), Hex(match.Groups[3].Value)), read, (byte)(0x28 == address ? ~ACO : 0xFF));
        }
        AssertAllCompared(53);
    }

    [Theory(DisplayName = "ATtiny24/44/84 data space past its end, as an ATtiny84A measured: SRAM repeats, and the whole space at the next power of 2")]
    [InlineData(0x25F, 0x400)]
    [InlineData(0x15F, 0x200)]
    [InlineData(0xDF, 0x100)]
    public void AttinyX4DataSpaceRepeats(int end, int period)
    {
        var config = 0x25F == end ? AvrChipConfigs.Attiny84 : 0x15F == end ? AvrChipConfigs.Attiny44 : AvrChipConfigs.Attiny24;
        var chip = new AttinyX4Chip(config, 8_000_000);
        chip.Cpu.WriteData(end - 6, 0xA2);
        Assert.Equal(0xA2, chip.Cpu.ReadData(end - 6 + period));
        Assert.Equal(0xA2, chip.Cpu.ReadData(end - 6 + 2 * period));
        chip.Cpu.WriteData(0x70, 0x0A);
        Assert.Equal(0x0A, chip.Cpu.ReadData(end + 0x11));
    }

    [Fact(DisplayName = "ATtiny85 data space past its end, as one measured: the whole space repeats every 0x400")]
    public void Attiny85DataSpaceRepeats()
    {
        var chip = new AttinyX5Chip(AvrChipConfigs.Attiny85, 8_000_000);
        chip.Cpu.WriteData(0x259, 0xA2);
        Assert.Equal(0xA2, chip.Cpu.ReadData(0x659));
        Assert.Equal(0xA2, chip.Cpu.ReadData(0xA59));
    }

    [Fact(DisplayName = "ATtiny2313A: WDE and WDP3:0 take a write without WDCE, WDE stays set without it, and USICLK is stored with USICS1")]
    public void Attiny2313ADependentBits()
    {
        var board = new AttinyX313Chip(AvrChipConfigs.Attiny2313, 8_000_000);
        const int WDTCR = 0x41, USICR = 0x2D, SPMCSR = 0x57, Reserved1F = 0x3F;
        Assert.Equal(0x01, Read(board, Reserved1F));
        Assert.Equal(0x00, WriteAndRead(board, Reserved1F, 0x00));
        Write(board, 0x54, 0); // MCUSR
        Assert.Equal(0x09, WriteAndRead(board, WDTCR, 0x09));
        Assert.Equal(0x09, WriteAndRead(board, WDTCR, 0x01));
        Write(board, WDTCR, 0x18); // WDCE and WDE, then within 4 cycles 0
        Assert.Equal(0x00, WriteAndRead(board, WDTCR, 0x00));
        Assert.Equal(0x00, WriteAndRead(board, USICR, 0x02));
        Assert.Equal(0x0A, WriteAndRead(board, USICR, 0x0A));
        Assert.Equal(0x80, WriteAndRead(board, SPMCSR, 0x80));
        Assert.Equal(0x00, WriteAndRead(board, SPMCSR, 0x00));
    }

    [Fact(DisplayName = "ATmega328P: OCR1AH written alone reads the old high byte until OCR1AL is written")]
    public void OutputCompareHighByte()
    {
        var board = NewAtmega328P();
        const int OCR1AL = 0x88, OCR1AH = 0x89;
        Write(board, OCR1AH, 0x12);
        Assert.Equal(0x00, Read(board, OCR1AH));
        Write(board, OCR1AL, 0x34);
        Assert.Equal(0x12, Read(board, OCR1AH));
        Assert.Equal(0x12, WriteAndRead(board, OCR1AH, 0x56));
        Assert.Equal(0x34, Read(board, OCR1AL));
        Write(board, OCR1AL, 0x78);
        Assert.Equal(0x56, Read(board, OCR1AH));
    }

    [Fact(DisplayName = "ATmega328P: DDRC6 and PORTC6 store a write while PC6 is RESET, and PINC6 reads 0")]
    public void ResetPinBits()
    {
        var board = NewAtmega328P();
        const int PINC = 0x26, DDRC = 0x27, PORTC = 0x28;
        Assert.Equal(0x40, WriteAndRead(board, DDRC, 0x40));
        Assert.Equal(0x40, WriteAndRead(board, PORTC, 0x40));
        Pass(board, 4);
        Assert.Equal(0, Read(board, PINC) & 0x40);
    }

    [Theory(DisplayName = "ATmega328P: CLKO runs in idle and ADC noise reduction and stops in every other sleep mode, as a chip's did")]
    [InlineData(0, true)]  // idle
    [InlineData(1, true)]  // ADC noise reduction
    [InlineData(2, false)] // power-down
    [InlineData(3, false)] // power-save
    [InlineData(6, false)] // standby
    [InlineData(7, false)] // extended standby
    public void ClockOutputInSleep(int mode, bool runs)
    {
        var board = NewAtmega328P();
        board.LoadHex(AvrChipConfigs.Atmega328P.Assemble($"""
              ldi r16, {(mode << 1) | 1}
              out 0x33, r16       ; SMCR
              sleep
            halt:
              rjmp halt
            """).ToIntelHex());
        double awake = board.ClockOutputHz;
        Assert.Equal(1_000_000, awake, 20_000.0);
        for (int step = 0; 10 > step && !board.Cpu.Sleeping; ++step)
        {
            board.Step();
        }
        Assert.True(board.Cpu.Sleeping);
        Assert.Equal(runs ? awake : 0, board.ClockOutputHz);
    }
}
