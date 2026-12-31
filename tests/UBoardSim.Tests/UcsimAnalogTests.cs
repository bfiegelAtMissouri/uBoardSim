// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>Voltages on the analog pins of uCSim's processors, and the cycles in their step explanations.</summary>
public class UcsimAnalogTests
{
    private const string Convert = """
        #include <avr/io.h>
         .global main
        main: ldi r16, 0x41        ; AVCC, ADC1
         sts ADMUX, r16
         ldi r16, 0xC7             ; on, start, clk/128
         sts ADCSRA, r16
        wait: lds r16, ADCSRA
         sbrc r16, 6
         rjmp wait
         lds r24, ADCL
         lds r25, ADCH
         in r20, _SFR_IO_ADDR(PINC)
        done: rjmp done
        """;

    private const string Compare = """
        #include <avr/io.h>
         .global main
        main: ldi r16, 20         ; longer than the comparator's delay
        wait: dec r16
         brne wait
         in r24, _SFR_IO_ADDR(ACSR)
        done: rjmp done
        """;

    private const string ConvertOnRp2040 = """
        #include "hardware/regs/addressmap.h"
        #include "hardware/regs/adc.h"
         .syntax unified
         .global main
         .thumb_func
        main: ldr r0, =ADC_BASE
         movs r1, #1               // on
         str r1, [r0, #ADC_CS_OFFSET]
        ready: ldr r2, [r0, #ADC_CS_OFFSET]
         lsrs r2, r2, #9
         bcc ready
         ldr r1, =(1 << ADC_CS_AINSEL_LSB) | 5
         str r1, [r0, #ADC_CS_OFFSET]
        wait: ldr r2, [r0, #ADC_CS_OFFSET]
         lsrs r2, r2, #9
         bcc wait
         ldr r4, [r0, #ADC_RESULT_OFFSET]
        done: b done
        """;

    private const string ConvertOnEsp32C3 = """
        #include "soc/apb_saradc_reg.h"
        #include "soc/system_reg.h"
         .global main
        main: li t0, SYSTEM_PERIP_CLK_EN0_REG
         lw t1, 0(t0)
         li t2, 1 << 28            # the A/D converter's clock
         or t1, t1, t2
         sw t1, 0(t0)
         li t0, APB_SARADC_APB_ADC_CLKM_CONF_REG
         li t1, 0x0030000F          # on, the APB clock, divided by 16
         sw t1, 0(t0)
         li t0, APB_SARADC_ONETIME_SAMPLE_REG
         li t1, 0x83800000          # ADC1, channel 1, attenuation 3
         sw t1, 0(t0)
         li t1, 0xA3800000          # start
         sw t1, 0(t0)
         li t0, APB_SARADC_INT_RAW_REG
        wait: lw t1, 0(t0)
         bgez t1, wait              # bit 31: ADC1 is done
         li t0, APB_SARADC_1_DATA_STATUS_REG
         lw a0, 0(t0)
         slli a0, a0, 20
         srli a0, a0, 20
        done: j done
        """;

    private static IProcessor Load(string source, string chip = "avr")
    {
        var processor = ProcessorCatalog.Create(chip)!;
        processor.PeripheralsRunOn = false;
        var program = processor.Assemble(source);
        Assert.True(program.Success, string.Join("; ", program.Messages.Select(message => message.Text)));
        processor.Load(program);
        return processor;
    }

    private static int Input(IProcessor processor, string name) =>
        processor.AnalogInputs.ToList().FindIndex(input => input.Name.StartsWith(name, StringComparison.Ordinal));

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1.25, 256, 0)]
    [InlineData(3.75, 768, 1)]
    [InlineData(5, 1023, 1)]
    public void Conversion(double volts, int expected, int level)
    {
        var processor = Load(Convert);
        processor.SetAnalogVoltage(Input(processor, "ADC1"), volts);
        processor.Run(1_000_000);
        Assert.InRange(processor.ReadRegister(24) | processor.ReadRegister(25) << 8, Math.Max(0, expected - 1), expected);
        Assert.Equal(level, processor.ReadRegister(20) >> 1 & 1);
    }

    [Fact]
    public void VoltageStaysOverResetAndStepBack()
    {
        var processor = Load(Convert);
        int input = Input(processor, "ADC1");
        processor.SetAnalogVoltage(input, 2.5);
        processor.Load(processor.Program!, isReset: true);
        Assert.Equal(2.5, processor.AnalogVoltage(input));
        processor.Run(1_000_000);
        Assert.InRange(processor.ReadRegister(24) | processor.ReadRegister(25) << 8, 511, 512);
        Assert.True(processor.StepBack());
        Assert.Equal(2.5, processor.AnalogVoltage(input));
        // Another click on the digital pin changes the one voltage the pin has.
        var pins = processor.Peripherals.SelectMany(peripheral => peripheral.Registers).Single(register => "PINC" == register.Name);
        processor.WritePeripheral(pins, 2);
        Assert.Equal(5, processor.AnalogVoltage(input));
    }

    [Theory]
    [InlineData(3, 2, 1)]
    [InlineData(2, 3, 0)]
    public void Comparator(double positive, double negative, int output)
    {
        var processor = Load(Compare);
        processor.SetAnalogVoltage(Input(processor, "AIN0"), positive);
        processor.SetAnalogVoltage(Input(processor, "AIN1"), negative);
        processor.Run(1_000);
        Assert.Equal(output, processor.ReadRegister(24) >> 5 & 1);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1.65, 2048)]
    [InlineData(3.3, 4095)]
    public void ConversionOnRp2040(double volts, int expected)
    {
        var processor = Load(ConvertOnRp2040, "cortex-m0plus");
        int input = Input(processor, "ADC1");
        processor.SetAnalogVoltage(input, volts);
        processor.Load(processor.Program!, isReset: true);
        processor.Run(1_000_000);
        Assert.Null(processor.LastError);
        Assert.InRange(processor.ReadRegister(4), expected - 40, expected + 40);
        Assert.Equal(volts, processor.AnalogVoltage(input));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1.026, 1340, 1360)]
    [InlineData(3.3, 4095, 4095)]
    public void ConversionOnEsp32C3(double volts, int least, int most)
    {
        var processor = Load(ConvertOnEsp32C3, "rv32imc");
        int input = Input(processor, "ADC1 1");
        processor.SetAnalogVoltage(input, volts);
        processor.Load(processor.Program!, isReset: true);
        processor.Run(1_000_000);
        Assert.Null(processor.LastError);
        Assert.InRange(processor.ReadRegister(10), least, most);
        Assert.Equal(volts, processor.AnalogVoltage(input));
    }

    [Fact]
    public void ExplainsCyclesOnEsp32C3()
    {
        var processor = Load(" .global main\nmain: li t0, 1\n li t1, 2\n j next\n nop\nnext: nop\ndone: j done\n", "rv32imc");
        processor.Step();
        processor.Step();
        Assert.EndsWith(" 1 cycle: the next instruction was fetched while this one executed.", processor.ExplainLastStep()!.Text);
        processor.Step();
        Assert.EndsWith(" cycles: the instructions after it, already fetched, were dropped, and others were fetched.", processor.ExplainLastStep()!.Text);
    }

    [Fact]
    public void EveryListedRegisterShows()
    {
        foreach (string chip in new[] { "avr", "cortex-m0plus", "rv32imc" })
        {
            var processor = ProcessorCatalog.Create(chip)!;
            foreach (var register in processor.Peripherals.SelectMany(peripheral => peripheral.Registers)) processor.ReadPeripheral(register);
            Assert.All(processor.AnalogInputs, input => Assert.Contains(processor.Peripherals, peripheral => input.Peripheral == peripheral.Name));
        }
    }

    [Fact]
    public void ExplainsCyclesOnRp2040()
    {
        var processor = Load(" .syntax unified\n .global main\n .thumb_func\nmain: movs r0, #9\nloop: subs r0, r0, #1\n bne loop\ndone: b done\n", "cortex-m0plus");
        processor.Step();
        Assert.EndsWith(" cycles: most of them went by waiting for flash, for the cache did not have what the CPU needed.", processor.ExplainLastStep()!.Text);
        // The loop's third time around, from the cache.
        for (int k = 0; 5 > k; ++k) processor.Step();
        Assert.EndsWith(" 1 cycle: the next instruction was fetched while this one executed.", processor.ExplainLastStep()!.Text);
        processor.Step();
        Assert.EndsWith(" 2 cycles: the instruction after it, already fetched, was dropped, and another was fetched.", processor.ExplainLastStep()!.Text);
    }

    [Fact]
    public void ExplainsCycles()
    {
        var processor = Load("#include <avr/io.h>\n .global main\nmain: ldi r16, 1\n lds r17, 0x0100\n rjmp next\n nop\nnext: nop\ndone: rjmp done\n");
        string Explain()
        {
            processor.Step();
            return processor.ExplainLastStep()!.Text;
        }
        Assert.EndsWith(" 1 cycle: the next instruction was fetched while this one executed.", Explain());
        processor.Poke(0x100, 1);
        Assert.EndsWith(" 2 cycles: the next instruction, already fetched, waited for this one to finish.", Explain());
        Assert.EndsWith(" 2 cycles: the instruction after it, already fetched, was dropped, and another was fetched.", Explain());
    }
}
