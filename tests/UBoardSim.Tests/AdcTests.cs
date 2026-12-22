// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/adc.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

public class AdcTests
{
    private const int R16 = 16;
    private const int R17 = 17;

    private const int ADMUX = 0x7C;
    private const byte REFS0 = 1 << 6;
    private const byte REFS1 = 1 << 7;
    private const byte ADLAR = 1 << 5;

    private const int ADCSRA = 0x7A;
    private const byte ADEN = 1 << 7;
    private const byte ADSC = 1 << 6;
    private const byte ADIF = 1 << 4;
    private const byte ADPS0 = 1 << 0;
    private const byte ADPS1 = 1 << 1;
    private const byte ADPS2 = 1 << 2;

    private const int ADCH = 0x79;
    private const int ADCL = 0x78;

    /// <summary>Records each input passed to the ADC's OnAdcRead, like a vitest spy, and keeps the default behavior.</summary>
    private static List<AdcMuxInput> SpyOnAdcRead(AvrAdc adc)
    {
        var calls = new List<AdcMuxInput>();
        var original = adc.OnAdcRead;
        adc.OnAdcRead = input =>
        {
            calls.Add(input);
            original(input);
        };
        return calls;
    }

    [Fact(DisplayName = "ADC: should successfuly perform an ADC conversion")]
    public void Conversion()
    {
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE ADMUX, {ADMUX}
            _REPLACE ADCSRA, {ADCSRA}
            _REPLACE ADCH, {ADCH}
            _REPLACE ADCL, {ADCL}

            ; Configure mux - channel 0, reference: AVCC with external capacitor at AREF pin
            ldi r24, {REFS0}
            sts ADMUX, r24

            ; Start conversion with 128 prescaler
            ldi r24, {ADEN | ADSC | ADPS0 | ADPS1 | ADPS2}
            sts ADCSRA, r24

            ; Wait until conversion is complete
          waitComplete:
            lds r24, {ADCSRA}
            andi r24, {ADSC}
            brne waitComplete

            ; Read the result
            lds r16, {ADCL}
            lds r17, {ADCH}

            break
          """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        var runner = new TestProgramRunner(cpu);

        var adcReads = SpyOnAdcRead(adc);
        adc.ChannelValues[0] = 2.56; // should result in 2.56/5*1024 = 524

        // Setup
        runner.RunInstructions(4);
        Assert.Equal([new AdcSingleEndedInput(0)], adcReads);

        // Run the "waitComplete" loop for a few cycles
        runner.RunInstructions(12);

        cpu.Cycles += 128 * 25; // skip to the end of the conversion
        cpu.Tick();

        // Now read the result
        runner.RunInstructions(5);

        int low = cpu.Data[R16];
        int high = cpu.Data[R17];
        Assert.Equal(524, (high << 8) | low); // 2.56 volts - see above
    }

    [Fact(DisplayName = "ADC: should read 0 when the ADC peripheral is not enabled")]
    public void NotEnabledReadsZero()
    {
        // avr8js verified this behavior on real hardware.
        var (program, _, _, _) = TestUtilities.AsmProgram($"""
            ; register addresses
            _REPLACE ADMUX, {ADMUX}
            _REPLACE ADCSRA, {ADCSRA}
            _REPLACE ADCH, {ADCH}
            _REPLACE ADCL, {ADCL}

            ; Load some initial value into r16/r17 to make sure we actually read 0 later
            ldi r16, 0xff
            ldi r17, 0xff

            ; Configure mux - channel 0, reference: AVCC with external capacitor at AREF pin
            ldi r24, {REFS0}
            sts ADMUX, r24

            ; Start conversion with 128 prescaler, but without enabling the ADC
            ldi r24, {ADSC | ADPS0 | ADPS1 | ADPS2}
            sts ADCSRA, r24

            ; Wait until conversion is complete
          waitComplete:
            lds r24, {ADCSRA}
            andi r24, {ADSC}
            brne waitComplete

            ; Read the result
            lds r16, {ADCL}
            lds r17, {ADCH}

            break
          """);
        var cpu = new AvrCpu(program, new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        var runner = new TestProgramRunner(cpu, _ => { });

        var adcReads = SpyOnAdcRead(adc);
        adc.ChannelValues[0] = 2.56;

        // Setup
        runner.RunInstructions(6);
        Assert.Empty(adcReads);

        // Run the "waitComplete" loop for a few cycles
        runner.RunInstructions(12);

        cpu.Cycles += 128 * 25; // skip to the end of the conversion
        cpu.Tick();

        // Now read the result
        runner.RunToBreak();

        int low = cpu.Data[R16];
        int high = cpu.Data[R17];
        Assert.Equal(0, (high << 8) | low); // We should read 0 since the ADC hasn't been enabled
    }

    // Tests of datasheet behavior, including where uBoardSim differs from avr8js.

    /// <summary>Starts a conversion with the 128 prescaler and runs it to its end.</summary>
    private static void Convert(AvrCpu cpu, AvrAdc adc)
    {
        cpu.WriteData(ADCSRA, ADEN | ADSC | ADPS0 | ADPS1 | ADPS2);
        cpu.Cycles += adc.SampleCycles;
        cpu.Tick();
    }

    [Fact(DisplayName = "ADC (datasheet): ADIF is set at the end of a conversion and cleared by writing 1 to it")]
    public void AdifWriteOneToClear()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        cpu.WriteData(ADMUX, REFS0);
        Convert(cpu, adc);
        Assert.Equal(ADIF, cpu.Data[ADCSRA] & ADIF);

        // Writing 0 to ADIF leaves it set.
        cpu.WriteData(ADCSRA, ADEN);
        Assert.Equal(ADIF, cpu.Data[ADCSRA] & ADIF);

        // Writing 1 to ADIF clears it.
        cpu.WriteData(ADCSRA, ADEN | ADIF);
        Assert.Equal(0, cpu.Data[ADCSRA] & ADIF);
    }

    [Fact(DisplayName = "ADC (datasheet): writing 0 to ADSC during a conversion has no effect")]
    public void AdscWriteZeroIgnored()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        cpu.WriteData(ADMUX, REFS0);
        cpu.WriteData(ADCSRA, ADEN | ADSC | ADPS0 | ADPS1 | ADPS2);
        cpu.WriteData(ADCSRA, ADEN | ADPS0 | ADPS1 | ADPS2);
        Assert.Equal(ADSC, cpu.Data[ADCSRA] & ADSC);
        Assert.True(adc.Converting);
        cpu.Cycles += adc.SampleCycles;
        cpu.Tick();
        Assert.Equal(0, cpu.Data[ADCSRA] & ADSC);
    }

    [Fact(DisplayName = "ADC (datasheet): the first conversion takes 25 ADC clocks and later ones 13")]
    public void ConversionClocks()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        cpu.WriteData(ADCSRA, ADPS0 | ADPS1 | ADPS2);
        Assert.Equal(25 * 128, adc.SampleCycles);
        Convert(cpu, adc);
        Assert.Equal(13 * 128, adc.SampleCycles);
    }

    [Fact(DisplayName = "ADC (datasheet): ADLAR left adjusts the result")]
    public void LeftAdjust()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        adc.ChannelValues[1] = 2.56; // 524 = 0b10_0000_1100
        cpu.WriteData(ADMUX, REFS0 | ADLAR | 1);
        Convert(cpu, adc);
        Assert.Equal(0b1000_0011, cpu.Data[ADCH]);
        Assert.Equal(0b0000_0000, cpu.Data[ADCL]);
    }

    [Fact(DisplayName = "ADC (datasheet): reading ADCL locks ADCH:ADCL until ADCH is read, so a conversion that ends between the reads is lost")]
    public void DataRegisterLock()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        adc.ChannelValues[1] = 2.56; // 524
        cpu.WriteData(ADMUX, REFS0 | 1);
        Convert(cpu, adc);
        Assert.Equal(524 & 0xFF, cpu.ReadData(ADCL));
        adc.ChannelValues[1] = 1.0; // 204
        Convert(cpu, adc);
        Assert.Equal(ADIF, cpu.Data[ADCSRA] & ADIF); // the conversion ends and sets ADIF
        Assert.Equal(524 >> 8, cpu.ReadData(ADCH)); // but the registers keep the first result
        Assert.Equal(524 & 0xFF, cpu.ReadData(ADCL));
        Assert.Equal(524 >> 8, cpu.ReadData(ADCH));

        // With ADCH read, the next conversion updates both.
        Convert(cpu, adc);
        Assert.Equal(204, cpu.ReadData(ADCL));
        Assert.Equal(0, cpu.ReadData(ADCH));
    }

    [Fact(DisplayName = "ADC (datasheet): reading ADCH alone does not lock the registers")]
    public void AdchAloneDoesNotLock()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        adc.ChannelValues[1] = 2.56; // 524
        cpu.WriteData(ADMUX, REFS0 | ADLAR | 1);
        Convert(cpu, adc);
        Assert.Equal(524 >> 2, cpu.ReadData(ADCH));
        adc.ChannelValues[1] = 1.0; // 204
        Convert(cpu, adc);
        Assert.Equal(204 >> 2, cpu.ReadData(ADCH));
    }

    [Fact(DisplayName = "ADC (datasheet): changing ADLAR changes ADCH:ADCL at once, and ADCH and ADCL are read only")]
    public void AdlarChangeAndReadOnly()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        adc.ChannelValues[1] = 2.56; // 524 = 0b10_0000_1100
        cpu.WriteData(ADMUX, REFS0 | 1);
        Convert(cpu, adc);
        Assert.Equal(0b10, cpu.Data[ADCH]);
        cpu.WriteData(ADMUX, REFS0 | ADLAR | 1);
        Assert.Equal(0b1000_0011, cpu.Data[ADCH]);
        Assert.Equal(0b0000_0000, cpu.Data[ADCL]);
        cpu.WriteData(ADCH, 0x55);
        cpu.WriteData(ADCL, 0x55);
        Assert.Equal(0b1000_0011, cpu.Data[ADCH]);
        Assert.Equal(0b0000_0000, cpu.Data[ADCL]);
    }

    [Fact(DisplayName = "ADC (datasheet): the temperature sensor reads its typical +25 °C output, 314 mV, against 1.1 V")]
    public void TemperatureSensor()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc);
        cpu.WriteData(ADMUX, REFS1 | REFS0 | 8);
        Assert.Equal(AdcReference.Internal1V1, adc.ReferenceVoltageType);
        Convert(cpu, adc);

        // floor(0.314 / 1.1 * 1024) = 292
        Assert.Equal(292, cpu.Data[ADCL] | (cpu.Data[ADCH] << 8));
    }

    [Fact(DisplayName = "ADC: the 1.1 V bandgap input reads 1.1 V, and REFS = 0 uses AREF")]
    public void BandgapAgainstAref()
    {
        var cpu = new AvrCpu(new ushort[1024], new AvrDataSpace());
        var adc = new AvrAdc(cpu, AvrAdcConfigs.Adc) { Aref = 2.2 };
        cpu.WriteData(ADMUX, 14);
        Assert.Equal(AdcReference.Aref, adc.ReferenceVoltageType);
        Convert(cpu, adc);
        Assert.Equal(512, cpu.Data[ADCL] | (cpu.Data[ADCH] << 8));
    }
}
