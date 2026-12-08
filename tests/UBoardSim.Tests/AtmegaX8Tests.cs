// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ATmega168PA, ATmega88PA, and ATmega48PA: the ATmega328P with less memory. Reference: ATmega48A/PA/88A/PA/168A/
/// PA/328/P datasheet (Microchip document DS40002061A): "AVR Memories", "Interrupts" (the vector tables of each part),
/// "Boot Loader Support" (boot size configuration), and "Memory Programming" (fuse bytes and signature bytes).
/// </summary>
public class AtmegaX8Tests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>Timer/Counter0's overflow interrupt with its vector at <paramref name="vectorByte"/>.</summary>
    private static string OverflowProgram(int vectorByte) => $"""
              rjmp start
              .org {vectorByte}
              rjmp overflow
              .org 0x80
        start:
              clr r20
              ldi r16, 0x01
              sts 0x6E, r16       ; TIMSK0: TOIE0
              out 0x25, r16       ; TCCR0B: no prescaling
              sei
        loop: rjmp loop
        overflow:
              inc r20
              reti
        """;

    private static Atmega328pChip Chip(AvrChipConfig config, string source = "loop: rjmp loop")
    {
        var chip = new Atmega328pChip(16_000_000, config);
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        return chip;
    }

    [Fact(DisplayName = "ATmega48: the original part has the signature 1E 92 05 and no BODS, so the brown-out detector stays on in sleep")]
    public void Atmega48Original()
    {
        const string Program = """
                  ldi r16, 0x05
                  out 0x33, r16       ; SMCR: power-down, SE
                  ldi r18, 0x60
                  ldi r19, 0x40
                  out 0x35, r18       ; MCUCR: BODS | BODSE (no such bits on the ATmega48)
                  out 0x35, r19       ; MCUCR: BODS
                  sleep
            idle: rjmp idle
            """;
        var config = AvrChipConfigs.Atmega48Original;
        Assert.Equal("ATmega48", config.Name);
        Assert.Equal([0x1E, 0x92, 0x05], config.DefaultFuses.Signature);
        var chip = Chip(config, Program);
        chip.RunCycles(100);
        Assert.True(chip.Cpu.Sleeping);
        Assert.Equal(0, chip.Cpu.Data[0x55] & 0x60);
        chip.SupplyVolts = 2.0; // below BODLEVEL 2.7 V
        chip.RunCycles(1000);
        Assert.True(chip.HeldInReset);

        // The ATmega48PA turns the brown-out detector off for the same sleep.
        var pa = Chip(AvrChipConfigs.Atmega48, Program);
        pa.RunCycles(100);
        pa.SupplyVolts = 2.0;
        pa.RunCycles(1000);
        Assert.False(pa.HeldInReset);
    }

    [Theory(DisplayName = "ATmega168PA/88PA/48PA: memory sizes, signatures, BODLEVEL in the high fuse, and the boot section from the extended fuse")]
    [InlineData("ATmega168PA", 16384, 1024, 512, 0x94, 0x0B, 1024, 64)]
    [InlineData("ATmega88PA", 8192, 1024, 512, 0x93, 0x0F, 1024, 32)]
    [InlineData("ATmega48PA", 4096, 512, 256, 0x92, 0x0A, 0, 32)]
    public void Memories(string name, int flashBytes, int sramBytes, int eepromBytes, byte signature1, byte signature2,
        int bootWords, int pageWords)
    {
        var config = new[] { AvrChipConfigs.Atmega168, AvrChipConfigs.Atmega88, AvrChipConfigs.Atmega48 }
            .Single(chip => name == chip.Name);
        var chip = Chip(config);
        Assert.Equal(name, chip.Name);
        Assert.Equal(flashBytes, chip.Cpu.ProgramBytesLength);
        Assert.Equal(0x100 + sramBytes, chip.Cpu.Data.Length);
        Assert.Equal(0xFF + sramBytes, chip.Cpu.SP);
        Assert.Equal(eepromBytes, chip.Chip.Eeprom.Size);
        Assert.Equal([0x1E, signature1, signature2], chip.Fuses.Signature);
        Assert.Equal(2.7, chip.Fuses.BrownOutVolts);
        Assert.Equal(bootWords, chip.Fuses.BootSizeWords);
        Assert.False(chip.Fuses.BootReset);
        Assert.Equal(pageWords, chip.Chip.SelfProgramming?.PageWords ?? 0);
        if (0 < bootWords)
        {
            // BOOTSZ1:0 = 11, the smallest section; BOOTRST programmed: the program starts in it.
            var fuses = chip.Fuses with { Extended = 0xFE };
            Assert.Equal(128, fuses.BootSizeWords);
            Assert.True(fuses.BootReset);
            Assert.Equal(flashBytes / 2 - 128, fuses.BootStartWord);
            Assert.Equal(flashBytes / 2 - 1024, chip.Chip.SelfProgramming!.NrwwStartWord);
        }
    }

    [Theory(DisplayName = "ATmega168PA/88PA/48PA: an interrupt jumps to its vector: two words each on the 168PA, one word on the 88PA and 48PA")]
    [InlineData("ATmega168PA", 0x40)] // vector 17, TIMER0 OVF: word 0x20
    [InlineData("ATmega88PA", 0x20)] // word 0x10
    [InlineData("ATmega48PA", 0x20)]
    public void Vectors(string name, int vectorByte)
    {
        var config = new[] { AvrChipConfigs.Atmega168, AvrChipConfigs.Atmega88, AvrChipConfigs.Atmega48 }
            .Single(chip => name == chip.Name);
        var chip = Chip(config, OverflowProgram(vectorByte));
        chip.RunCycles(10 * 256 + 100);
        Assert.Equal(10, chip.Cpu.Data[20]);
    }

    [Fact(DisplayName = "ATmega48PA: no boot loader section, so IVSEL stays clear; ATmega88PA: IVSEL moves the vectors to the boot section")]
    public void Ivsel()
    {
        var tiny = Chip(AvrChipConfigs.Atmega48);
        tiny.Cpu.WriteData(0x55, 0x01); // MCUCR: IVCE
        tiny.Cpu.WriteData(0x55, 0x02); // IVSEL
        Assert.Equal(0, tiny.Cpu.Data[0x55] & 0x02);
        Assert.Equal(0, tiny.Cpu.InterruptVectorBase);

        var chip = Chip(AvrChipConfigs.Atmega88);
        chip.Cpu.WriteData(0x55, 0x01);
        chip.Cpu.WriteData(0x55, 0x02);
        Assert.Equal(0x02, chip.Cpu.Data[0x55] & 0x02);
        Assert.Equal(4096 - 1024, chip.Cpu.InterruptVectorBase);
    }

    [Fact(DisplayName = "ATmega168PA chip: the ATmega328P's 28-pin DIP, and it runs on the breadboard")]
    public void OnTheBreadboard()
    {
        Assert.Equal(Library.Definition(BoardKinds.Atmega328p).Pins.Select(pin => (pin.Name, pin.X, pin.Y)),
            Library.Definition(BoardKinds.Atmega168).Pins.Select(pin => (pin.Name, pin.X, pin.Y)));
        Assert.Equal("ATMEGA48PA", Library.Definition(BoardKinds.Atmega48).Marking);

        // VCC (pin 7) f17, GND (pin 8) f18; PB5 (pin 19) e20.
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830" });
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "chip", Type = BoardKinds.Atmega168, X = 10, Y = 4 });
        project.Wires.Add(new Wire { From = "bb.j17", To = "uno.5V" });
        project.Wires.Add(new Wire { From = "bb.j18", To = "uno.GND1" });
        var simulation = new CircuitSimulation(project, Library);
        var chip = simulation.Boards["chip"];
        Assert.Equal("ATmega168PA", chip.Name);
        Assert.Equal(16_000_000, chip.CpuFrequencyHz);
        simulation.Board!.LoadProgram(AvrAssembler.Assemble("loop: rjmp loop").ToBinary());
        chip.LoadProgram(AvrAssembler.Assemble("""
                  sbi 0x04, 5         ; DDRB: PB5 an output
                  sbi 0x05, 5         ; PORTB: PB5 high
            loop: rjmp loop
            """).ToBinary());
        simulation.PowerOn();
        simulation.RunMilliseconds(70);
        Assert.Equal(5.0, simulation.Volts(new PinRef("chip", "PB5")), 1);
    }
}
