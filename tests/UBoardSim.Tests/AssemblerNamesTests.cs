// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>The names #include &lt;avr/io.h&gt; gives an assembly program, and the messages about the preprocessor's
/// directives (the bytes are compared with avr-gcc's in <see cref="AssemblerGoldenTests"/>).</summary>
public class AssemblerNamesTests
{
    private static string Error(string source)
    {
        var error = Assert.Single(AvrChipConfigs.Atmega328P.Assemble(source).Errors);
        return error.ToString();
    }

    [Fact(DisplayName = "Assembler names: PORTB without <avr/io.h> says what to add, on its line")]
    public void MissingInclude() =>
        Assert.Equal("Line 2: PORTB is not defined: put #include <avr/io.h> at the top of the program", Error("  nop\n  out PORTB, r16\n"));

    [Fact(DisplayName = "Assembler names: a missing #endif, an #else alone, #error, and a file that cannot be included are errors on their lines")]
    public void DirectiveErrors()
    {
        Assert.Equal("Line 2: this #if has no #endif", Error("  nop\n#ifdef X\n  nop\n"));
        Assert.Equal("Line 1: #else without #if", Error("#else\n"));
        Assert.Equal("Line 3: #error wrong chip", Error("#ifndef __AVR_ATmega2560__\n  nop\n#error wrong chip\n#endif\n"));
        Assert.StartsWith("Line 1: delay.S cannot be included: it is looked for in the folder of the program", Error("#include \"delay.S\"\n"));
    }

    [Fact(DisplayName = "Assembler names: another line that starts with # stays a comment, and lines keep their numbers after a continued #define")]
    public void Comments()
    {
        var result = AvrChipConfigs.Atmega328P.Assemble("# a comment\n#define TWO \\\n  2\n  ldi r16, TWO\n  .equ TWO1, TWO+1\n");
        Assert.Empty(result.Errors);
        Assert.Equal(4, Assert.Single(result.Listing, line => 0 < line.Bytes.Length).Line);
        Assert.Equal("  ldi r16, TWO", result.Listing[3].Source);
        Assert.Equal(3, result.Symbols["TWO1"]);
    }

    [Fact(DisplayName = "Assembler names: every AVR chip has its registers with their data addresses, sizes, and bits, and a program for it uses them")]
    public void Registers()
    {
        AvrChipConfig[] chips =
        [
            AvrChipConfigs.Atmega328P, AvrChipConfigs.Atmega2560, .. typeof(AvrChipConfigs).GetProperties()
                .Concat<System.Reflection.MemberInfo>(typeof(AvrChipConfigs).GetFields())
                .Select(member => member is System.Reflection.PropertyInfo property ? property.GetValue(null) : ((System.Reflection.FieldInfo)member).GetValue(null))
                .OfType<AvrChipConfig>(),
        ];
        Assert.True(14 <= chips.Select(chip => chip.Name).Distinct().Count());
        foreach (var chip in chips.DistinctBy(chip => chip.Name))
        {
            var names = chip.DeviceNames;
            Assert.True(null != names, chip.Name);
            var status = Assert.Single(names.Registers, register => "SREG" == register.Name);
            Assert.Equal((0x5F, 1), (status.Address, status.Size));
            Assert.Empty(chip.Assemble("#include <avr/io.h>\n  sbi _SFR_IO_ADDR(PORTB), PORTB0\n  ldi r16, lo8(RAMEND)\n").Errors);
        }
        var registers = AvrChipConfigs.Atmega328P.DeviceNames!.Registers;
        var control = registers.Single(register => "TCCR1B" == register.Name);
        Assert.Equal(0x81, control.Address);
        Assert.Equal(["CS10:0", "CS11:1", "CS12:2", "WGM12:3", "WGM13:4", "ICES1:6", "ICNC1:7"],
            control.Bits.OrderBy(bit => bit.Bit).Select(bit => $"{bit.Name}:{bit.Bit}"));
        Assert.Equal((0x84, 2), registers.Where(register => "TCNT1" == register.Name).Select(register => (register.Address, register.Size)).Single());
    }

    [Fact(DisplayName = "Assembler: variables in SRAM have their addresses and sizes, and a listing line says which section it is in")]
    public void Variables()
    {
        var result = AvrChipConfigs.Atmega328P.Assemble("""
            #include <avr/io.h>
                    .global __do_copy_data
                    .data
            count:  .word 5
            table:  .byte 1, 2, 3
                    .section .bss
            total:  .space 2
                    .comm buffer, 4
                    .text
                    .global main
            main:   lds r24, count
                    ret
            """);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.Equal([new("count", 0x100, 2, AvrSection.Data), new("table", 0x102, 3, AvrSection.Data),
            new("total", 0x106, 2, AvrSection.Bss), new("buffer", 0x108, 4, AvrSection.Bss)], result.Variables);
        Assert.Equal((0x100, AvrSection.Data, "0500"), (result.Listing[3].Address, result.Listing[3].Section, Convert.ToHexString(result.Listing[3].Bytes)));
        Assert.Equal((result.TextStart, AvrSection.Text), (result.Listing[10].Address, result.Listing[10].Section));
    }

    [Fact(DisplayName = "Assembler: .data that nothing copies, and an interrupt routine that is not .global, are warnings that say what to add")]
    public void LinkWarnings()
    {
        var result = AvrChipConfigs.Atmega328P.Assemble("""
            #include <avr/io.h>
                    .global main
                    .data
            count:  .byte 5
                    .text
            main:   ret
            TIMER0_OVF_vect:
                    reti
            """);
        Assert.Empty(result.Errors);
        Assert.Equal(["Line 4: nothing puts the values of .data into SRAM: add .global __do_copy_data",
            "Line 7: TIMER0_OVF_vect is not .global, so the interrupt does not run it: add .global TIMER0_OVF_vect"],
            result.Warnings.Select(warning => warning.ToString()));
    }

    [Fact(DisplayName = "Assembler: a program without a global main stays at address 0 with nothing around it; code outside .text, a value in .bss, and an unknown section are errors")]
    public void Sections()
    {
        var bare = AvrChipConfigs.Atmega328P.Assemble("main: rjmp main\n");
        Assert.False(bare.HasStartup);
        Assert.Equal("FFCF", Convert.ToHexString(bare.ToBinary()));
        Assert.Equal("Line 2: an instruction belongs in .text: put .text before the program's code", Error(" .data\n nop\n"));
        Assert.StartsWith("Line 2: a variable in .bss or .noinit has no value", Error(" .section .bss\nx: .byte 1\n"));
        Assert.Equal("Line 1: GNU as has no .bss for the AVR: write .section .bss", Error(" .bss\n"));
        Assert.StartsWith("Line 1: section .eeprom is not supported", Error(" .section .eeprom\n"));
    }

    [Fact(DisplayName = "Assembler: a program with variables and a timer interrupt, as avr-gcc links it, counts its overflows in SRAM")]
    public void Runs()
    {
        var uno = new ArduinoUno();
        var result = uno.Chip.Assemble("""
            #include <avr/io.h>
                    .global __do_copy_data
                    .data
            count:  .byte 5
                    .text
                    .global main
            main:   ldi  r16, _BV(CS00)
                    out  _SFR_IO_ADDR(TCCR0B), r16
                    ldi  r16, _BV(TOIE0)
                    sts  TIMSK0, r16
                    sei
            loop:   rjmp loop
                    .global TIMER0_OVF_vect
            TIMER0_OVF_vect:
                    lds  r24, count
                    inc  r24
                    sts  count, r24
                    reti
            """);
        Assert.Empty(result.Errors);
        uno.LoadProgram(result.ToBinary());
        for (int step = 0; 100_000 > step && 5 != uno.Cpu.Peek(0x100); ++step)
        {
            uno.Step();
        }
        Assert.Equal(5, uno.Cpu.Peek(0x100)); // the start-up code's copy from flash
        uno.RunCycles(256 * 10 + 100);
        Assert.Equal(15, uno.Cpu.Peek(0x100));
    }
}
