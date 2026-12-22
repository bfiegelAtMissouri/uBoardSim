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
        Assert.StartsWith("Line 1: #include \"delay.S\" is not supported", Error("#include \"delay.S\"\n"));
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
}
