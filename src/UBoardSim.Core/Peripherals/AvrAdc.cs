// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/adc.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "ADC - Analog-to-
// digital Converter"; ATmega640/1280/1281/2560/2561 datasheet (Atmel document 2549Q), section "ADC - Analog to
// Digital Converter" (MUX5, the differential inputs, and DIDR2).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>An ADC voltage reference.</summary>
public enum AdcReference { Avcc, Aref, Internal1V1, Internal2V56, Reserved }

/// <summary>
/// The capacitor on a board's AREF pin (100 nF on the Arduino Uno and Mega), which an internal reference or AVCC
/// drives. When an internal reference below the capacitor's voltage is selected, the capacitor discharges toward 0 V
/// with time constant <paramref name="DischargeSeconds"/> (through the AREF input resistance) until it reaches the
/// reference, which then holds it; when AVCC is selected, it charges toward AVCC with time constant
/// <paramref name="ChargeSeconds"/>. An internal reference above the capacitor's voltage charges it with
/// <paramref name="ChargeSeconds"/> too, which was not measured.
/// </summary>
public sealed record ArefCapacitor(double DischargeSeconds, double ChargeSeconds);

/// <summary>What an ADC multiplexer setting connects to the converter.</summary>
public abstract record AdcMuxInput;

/// <summary>An analog input pin: ADC0 to ADC7, or to ADC15 on the ATmega2560.</summary>
public sealed record AdcSingleEndedInput(int Channel) : AdcMuxInput;

/// <summary>The difference of two input pins times a gain (the ATmega2560; not on the ATmega328P).</summary>
public sealed record AdcDifferentialInput(int PositiveChannel, int NegativeChannel, double Gain) : AdcMuxInput;

/// <summary>A fixed internal voltage, such as the 1.1 V bandgap or GND.</summary>
public sealed record AdcConstantInput(double Voltage) : AdcMuxInput;

/// <summary>The internal temperature sensor.</summary>
public sealed record AdcTemperatureInput : AdcMuxInput;

/// <summary>An ADC's register addresses, interrupt vector, multiplexer inputs, and voltage references.</summary>
public sealed record AvrAdcConfig
{
    public required int ADMUX { get; init; }
    public required int ADCSRA { get; init; }
    public required int ADCSRB { get; init; }
    public required int ADCL { get; init; }
    public required int ADCH { get; init; }
    public required int DIDR0 { get; init; }

    /// <summary>The PORTx address of the port whose pins are the ADC inputs with digital input buffers (0 for none).</summary>
    public int DigitalInputPort { get; init; }

    /// <summary>The number of ADC inputs, from ADC0, that are pins of <see cref="DigitalInputPort"/> and have a DIDR0 bit.</summary>
    public int DigitalInputPins { get; init; }

    /// <summary>DIDR2, the digital input disable bits of ADC8 to ADC15 (0 for none).</summary>
    public int DIDR2 { get; init; }

    /// <summary>The PORTx address of the port whose pins are ADC8 to ADC15 (0 for none).</summary>
    public int DigitalInputPort2 { get; init; }

    /// <summary>The ADC conversion complete interrupt vector (word address).</summary>
    public required byte AdcInterrupt { get; init; }

    public required int NumChannels { get; init; }

    /// <summary>The multiplexer bits used to select an input.</summary>
    public required byte MuxInputMask { get; init; }

    /// <summary>The input for each multiplexer value; values not listed read 0 V.</summary>
    public required IReadOnlyDictionary<int, AdcMuxInput> MuxChannels { get; init; }

    /// <summary>The reference for each REFS value.</summary>
    public required IReadOnlyList<AdcReference> AdcReferences { get; init; }

    /// <summary>
    /// The auto trigger source for each ADTS value: the address and mask of the interrupt flag whose positive edge
    /// starts a conversion. An entry of (0, 0) is free running mode.
    /// </summary>
    public IReadOnlyList<(int FlagRegister, byte FlagMask)> AutoTriggerSources { get; init; } = [];

    /// <summary>
    /// The time the gain stage takes to settle after a new differential input is selected, or after the reference
    /// changes, in seconds: 125 µs on the ATmega2560 (0 for parts without differential inputs).
    /// </summary>
    public double DifferentialSettlingSeconds { get; init; }

    /// <summary>REFS2, the third reference select bit, in ADMUX (0x10 on the ATtiny25/45/85; 0 for none).</summary>
    public byte Refs2Mask { get; init; }

    /// <summary>
    /// ADCSRB BIN (the ATtiny25/45/85 and ATtiny24/44/84): a differential conversion is unipolar (0 to 1023, a negative
    /// difference reading 0) unless BIN selects bipolar mode. Without it a differential conversion is bipolar.
    /// </summary>
    public bool HasBipolarSelect { get; init; }

    /// <summary>IPR, ADCSRB's input polarity reversal bit (0x20 on the ATtiny25/45/85; 0 for none).</summary>
    public byte IprMask { get; init; }

    /// <summary>The ADMUX bits that select the input: MUX4:0 (0x1F), or MUX5:0 (0x3F) on the ATtiny24/44/84.</summary>
    public byte AdmuxMuxMask { get; init; } = 0x1F;

    /// <summary>The register with ADLAR, and its mask: ADMUX bit 5, or ADCSRB bit 4 on the ATtiny24/44/84 (whose
    /// ADMUX has MUX5 there).</summary>
    public int AdlarRegister { get; init; }
    public byte AdlarMask { get; init; } = 0x20;

    /// <summary>The temperature sensor's typical output at +25 °C, in volts.</summary>
    public double TemperatureSensorVolts { get; init; } = AvrAdc.TemperatureSensorVoltageAt25C;
}

/// <summary>Why a conversion's result may be inaccurate, as the datasheet warns.</summary>
public enum AdcSettlingIssue
{
    /// <summary>The first conversion after the voltage reference changed (both parts: the user is advised to discard
    /// it).</summary>
    FirstAfterReferenceChange,

    /// <summary>A differential conversion started within the gain stage's settling time (125 µs on the ATmega2560)
    /// after a new differential input was selected or the reference changed.</summary>
    DifferentialNotSettled,

    /// <summary>An auto-triggered differential conversion that is not the first after ADEN was set: the datasheet says
    /// to switch the ADC off between auto-triggered differential conversions, as only the first gives a valid
    /// result.</summary>
    DifferentialAutoTriggered,
}

/// <summary>The ATmega328P's ADC.</summary>
public static class AvrAdcConfigs
{
    /// <summary>ADMUX MUX3:0 inputs (datasheet table "Input Channel Selections").</summary>
    public static readonly IReadOnlyDictionary<int, AdcMuxInput> Atmega328Channels = new Dictionary<int, AdcMuxInput>
    {
        [0] = new AdcSingleEndedInput(0),
        [1] = new AdcSingleEndedInput(1),
        [2] = new AdcSingleEndedInput(2),
        [3] = new AdcSingleEndedInput(3),
        [4] = new AdcSingleEndedInput(4),
        [5] = new AdcSingleEndedInput(5),
        [6] = new AdcSingleEndedInput(6),
        [7] = new AdcSingleEndedInput(7),
        [8] = new AdcTemperatureInput(),
        [14] = new AdcConstantInput(1.1),
        [15] = new AdcConstantInput(0),
    };

    public static readonly AvrAdcConfig Adc = new()
    {
        ADMUX = 0x7C,
        ADCSRA = 0x7A,
        ADCSRB = 0x7B,
        ADCL = 0x78,
        ADCH = 0x79,
        DIDR0 = 0x7E,
        DigitalInputPort = AvrPortConfigs.PortC.PORT, // ADC0 to ADC5 are PC0 to PC5; ADC6 and ADC7 are analog only
        DigitalInputPins = 6,
        AdcInterrupt = 0x2A,
        NumChannels = 8,
        MuxInputMask = 0x0F,
        MuxChannels = Atmega328Channels,
        // REFS1:0 (datasheet table "Voltage Reference Selections for ADC")
        AdcReferences = [AdcReference.Aref, AdcReference.Avcc, AdcReference.Reserved, AdcReference.Internal1V1],
        // ADTS2:0 (datasheet table "ADC Auto Trigger Source Selections")
        AutoTriggerSources =
        [
            (0, 0), // free running mode
            (0x50, 0x10), // analog comparator: ACSR.ACI
            (0x3C, 0x01), // external interrupt request 0: EIFR.INTF0
            (0x35, 0x02), // Timer/Counter0 compare match A: TIFR0.OCF0A
            (0x35, 0x01), // Timer/Counter0 overflow: TIFR0.TOV0
            (0x36, 0x04), // Timer/Counter1 compare match B: TIFR1.OCF1B
            (0x36, 0x01), // Timer/Counter1 overflow: TIFR1.TOV1
            (0x36, 0x20), // Timer/Counter1 capture event: TIFR1.ICF1
        ],
    };
}

/// <summary>
/// The ADC in single conversion mode. Writing ADSC with ADEN set starts a conversion: <see cref="OnAdcRead"/>
/// receives the selected input, and <see cref="CompleteAdcRead"/> ends the conversion with the 10-bit result.
/// Setting a DIDR0 bit disables the digital input buffer of that ADC pin, so its PINx bit reads 0. With ADATE set, a
/// positive edge of the interrupt flag that ADTS2:0 selects starts a conversion, unless one is in progress; in free
/// running mode (ADTS2:0 = 0), writing ADSC starts the first conversion and each conversion starts the next as it
/// completes. Clearing ADEN ends a conversion in progress without a result. On the ATmega2560, ADCSRB MUX5 selects
/// ADC8 to ADC15 and their differential pairs, DIDR2 disables their digital inputs, and a differential input gives a
/// signed result in two's complement. The extra settling time of the gain stages is not modeled.
/// </summary>
public sealed class AvrAdc
{
    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.AddClockEvent(callback, cycles, ClockDomain.Adc);

    // ADCSRA bits
    private const byte ADEN = 0x80; // ADC Enable
    private const byte ADSC = 0x40; // ADC Start Conversion
    private const byte ADATE = 0x20; // ADC Auto Trigger Enable
    private const byte ADIF = 0x10; // ADC Interrupt Flag (cleared by writing 1)
    private const byte ADIE = 0x08; // ADC Interrupt Enable
    private const byte ADPS_MASK = 0x07; // ADC Prescaler Select

    // ADMUX bits
    private const byte REFS_MASK = 0x03;
    private const int REFS_SHIFT = 6;

    // ADCSRB bits
    private const byte MUX5 = 0x08; // on parts with more than 32 inputs
    private const byte BIN = 0x80; // bipolar input mode, on parts with it
    private const byte ADTS_MASK = 0x07; // ADC Auto Trigger Source

    /// <summary>
    /// ADC clock cycles for the first conversion after the ADC is enabled, and for each one after that (datasheet
    /// table "ADC Conversion Time"), in half cycles: an auto-triggered conversion takes 13.5.
    /// </summary>
    private const int FirstConversionHalfClocks = 50, ConversionHalfClocks = 26, AutoTriggeredHalfClocks = 27,
        DifferentialFreeRunningHalfClocks = 28;

    /// <summary>The temperature sensor's typical output at +25 °C (datasheet table "Temperature vs. Sensor Output Voltage").</summary>
    public const double TemperatureSensorVoltageAt25C = 0.314;

    private static readonly AdcMuxInput FallbackMuxInput = new AdcConstantInput(0);

    private readonly AvrCpu cpu;
    private readonly AvrAdcConfig config;
    private readonly AvrInterruptConfig adcInterrupt;

    private bool converting;
    private bool firstConversion = true;
    private int conversionHalfClocks = FirstConversionHalfClocks;

    /// <summary>Counts conversions, so the completion of one that was ended by clearing ADEN does nothing.</summary>
    private int conversionGeneration;

    /// <summary>The voltage applied to each analog input pin from outside, read by the default
    /// <see cref="OnAdcRead"/> unless <see cref="DrivenChannelVolts"/> gives the pin's own output level.</summary>
    public double[] ChannelValues { get; }

    /// <summary>
    /// The voltage that the chip itself drives on an analog input pin, or null when the pin is an input: a board
    /// sets it so a pin that is an output converts as its output level. Null for every channel by default.
    /// </summary>
    public Func<int, double?>? DrivenChannelVolts { get; set; }

    /// <summary>The AVCC reference voltage.</summary>
    public double Avcc { get; set; } = 5;

    /// <summary>The AREF reference voltage.</summary>
    public double Aref { get; set; } = 5;

    /// <summary>
    /// The capacitor on the AREF pin, or null for an ideal reference. With it, a conversion uses the capacitor's
    /// voltage at the end of the conversion as its reference while an internal reference or AVCC is selected, so the
    /// conversions after a reference change read as they do on the board until the capacitor settles.
    /// </summary>
    public ArefCapacitor? ArefCapacitor { get; set; }

    // The AREF capacitor's voltage when the reference last changed, the cycle of that change, and the reference since.
    private double? arefStartVolts;
    private long arefSince;
    private AdcReference arefReference = AdcReference.Aref;

    /// <summary>The voltage on the AREF capacitor at CPU cycle <paramref name="cycle"/>.</summary>
    public double ArefVolts(long cycle)
    {
        if (null == ArefCapacitor || null == arefStartVolts || AdcReference.Aref == arefReference)
        {
            return VoltageOf(arefReference);
        }
        double start = arefStartVolts.Value;
        double target = VoltageOf(arefReference);
        double seconds = Math.Max(0, cycle - arefSince) / ClockHz();
        if (AdcReference.Avcc != arefReference && AdcReference.Reserved != arefReference && start > target)
        {
            return Math.Max(target, start * Math.Exp(-seconds / ArefCapacitor.DischargeSeconds));
        }
        return target + (start - target) * Math.Exp(-seconds / ArefCapacitor.ChargeSeconds);
    }

    /// <summary>The reference a conversion completing at cycle <paramref name="endCycle"/> uses.</summary>
    private double ConversionReference(long endCycle) =>
        null == ArefCapacitor ? ReferenceVoltage : ArefVolts(endCycle);

    /// <summary>
    /// Called when a conversion starts, with the selected input. It must call <see cref="CompleteAdcRead"/> after
    /// <see cref="SampleCycles"/> CPU cycles. The default converts the voltage of the input (from
    /// <see cref="ChannelValues"/> for an input pin) against <see cref="ReferenceVoltage"/>.
    /// </summary>
    public Action<AdcMuxInput> OnAdcRead { get; set; }

    /// <summary>
    /// Raised when a conversion starts whose result the datasheet says may be inaccurate, for a program or a user
    /// interface to show. After a reference change, the result follows the AREF capacitor (<see cref="ArefCapacitor"/>)
    /// if the board has one, and is exact otherwise; an unsettled differential conversion gives the exact result, as
    /// a measured ATmega2560 did.
    /// </summary>
    public event Action<AdcSettlingIssue>? UnsettledConversion;


    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }


    // The reference of the last conversion, and whether the reference changed after it.
    private AdcReference lastConversionReference = AdcReference.Aref;
    private bool referenceChanged;
    private AdcReference selectedReference = AdcReference.Aref;
    private AdcMuxInput? selectedInput;

    /// <summary>The cycle on which the gain stage started settling: a new differential input or reference.</summary>
    private long settlingSince = long.MinValue / 2;

    /// <param name="freqHz">The CPU clock frequency, for the settling time.</param>
    public AvrAdc(AvrCpu cpu, AvrAdcConfig config, long freqHz = 16_000_000)
    {
        this.cpu = cpu;
        this.config = config;
        ClockHz = () => freqHz;
        ChannelValues = new double[config.NumChannels];
        adcInterrupt = new AvrInterruptConfig
        {
            Address = config.AdcInterrupt, FlagRegister = (ushort)config.ADCSRA, FlagMask = ADIF,
            EnableRegister = (ushort)config.ADCSRA, EnableMask = ADIE,
        };
        OnAdcRead = input =>
        {
            double voltage = input switch
            {
                AdcConstantInput constant => constant.Voltage,
                AdcSingleEndedInput single => ChannelVoltage(single.Channel),
                AdcDifferentialInput differential => differential.Gain *
                    (ChannelVoltage(differential.PositiveChannel) - ChannelVoltage(differential.NegativeChannel)),
                AdcTemperatureInput => config.TemperatureSensorVolts,
                _ => 0,
            };
            byte adcsrb = cpu.Data[config.ADCSRB];
            bool bipolar = !config.HasBipolarSelect || 0 != (adcsrb & BIN);
            if (input is AdcDifferentialInput && 0 != (adcsrb & config.IprMask))
            {
                voltage = -voltage;
            }
            // A single-ended or unipolar differential result is 1024 VIN / VREF, from 0 to 1023; a bipolar
            // differential result is 512 GAIN (VPOS - VNEG) / VREF in two's complement, from -512 (0x200) to 511
            // (0x1FF). The small
            // addition keeps a result that is a whole number (such as 1.0 V / 2.56 V * 512 = 200) from rounding down
            // because 2.56 has no exact binary representation.
            const double RoundingAllowance = 1e-9;
            double reference = ConversionReference(cpu.Cycles + SampleCycles);
            int result = input is AdcDifferentialInput && bipolar
                ? (int)Math.Min(Math.Max(Math.Floor(voltage / reference * 512 + RoundingAllowance), -512), 511)
                    & 0x3FF
                : (int)Math.Min(Math.Max(Math.Floor(voltage / reference * 1024 + RoundingAllowance), 0), 1023);
            int generation = conversionGeneration;
            AddClockEvent(() =>
            {
                if (generation == conversionGeneration)
                {
                    CompleteAdcRead(result);
                }
            }, SampleCycles);
        };
        cpu.InterruptFlagRaised += interrupt =>
        {
            byte adcsra = cpu.Data[config.ADCSRA];
            int adts = cpu.Data[config.ADCSRB] & ADTS_MASK;
            if (0 == (adcsra & ADEN) || 0 == (adcsra & ADATE) || converting || adts >= config.AutoTriggerSources.Count)
            {
                return;
            }
            var (flagRegister, flagMask) = config.AutoTriggerSources[adts];
            if (0 != flagMask && flagRegister == interrupt.FlagRegister && flagMask == interrupt.FlagMask)
            {
                cpu.Data[config.ADCSRA] |= ADSC;
                StartConversion(true);
            }
        };

        cpu.SetRegisterDomain(ClockDomain.Adc, config.ADMUX, config.ADCSRA, config.ADCSRB, config.ADCL, config.ADCH,
            config.DIDR0);
        cpu.AddWriteListener(config.ADMUX, SelectionChanged);
        cpu.AddWriteListener(0 == config.AdlarRegister ? config.ADMUX : config.AdlarRegister, PresentResult);
        cpu.ReadHooks[config.ADCL] = _ =>
        {
            dataLocked = true;
            return cpu.Data[config.ADCL];
        };
        cpu.ReadHooks[config.ADCH] = _ =>
        {
            dataLocked = false;
            return cpu.Data[config.ADCH];
        };
        // ADCL and ADCH are read only.
        cpu.WriteHooks[config.ADCL] = (_, _, _, _) => true;
        cpu.WriteHooks[config.ADCH] = (_, _, _, _) => true;
        cpu.AddWriteListener(config.ADCSRB, SelectionChanged);

        cpu.WriteHooks[config.DIDR0] = (value, _, _, _) =>
        {
            cpu.Data[config.DIDR0] = value;
            var port = cpu.GpioByPort.GetValueOrDefault(config.DigitalInputPort);
            for (int pin = 0; config.DigitalInputPins > pin; ++pin)
            {
                port?.SetDigitalInputDisabled(pin, 0 != (value & (1 << pin)));
            }
            return true;
        };
        if (0 != config.DIDR2)
        {
            cpu.SetRegisterDomain(ClockDomain.Adc, config.DIDR2);
            cpu.WriteHooks[config.DIDR2] = (value, _, _, _) =>
            {
                cpu.Data[config.DIDR2] = value;
                var port = cpu.GpioByPort.GetValueOrDefault(config.DigitalInputPort2);
                for (int pin = 0; 8 > pin; ++pin)
                {
                    port?.SetDigitalInputDisabled(pin, 0 != (value & (1 << pin)));
                }
                return true;
            };
        }

        cpu.WriteHooks[config.ADCSRA] = (value, oldValue, _, _) =>
        {
            if (0 != (value & ADEN) && 0 == (oldValue & ADEN))
            {
                firstConversion = true;
                adcClockOrigin = cpu.Cycles;
            }
            if (0 == (value & ADEN) && converting)
            {
                // Turning the ADC off ends the conversion in progress.
                converting = false;
                ++conversionGeneration;
            }
            // Writing 1 to ADIF clears it, and writing 0 leaves it; writing 0 to ADSC has no effect.
            byte stored = (byte)((value & ~ADIF) | (oldValue & ADIF & ~value));
            if (converting)
            {
                stored |= ADSC;
            }
            cpu.Data[config.ADCSRA] = stored;
            cpu.ClearInterruptByFlag(adcInterrupt, value);
            cpu.UpdateInterruptEnable(adcInterrupt, stored);
            if (!converting && 0 != (value & ADSC))
            {
                if (0 == (value & ADEN))
                {
                    // A conversion started while the ADC is disabled reads 0 (avr8js, verified on hardware).
                    AddClockEvent(() => CompleteAdcRead(0), SampleCycles);
                    return true;
                }
                StartConversion(false, enabling: 0 == (oldValue & ADEN));
            }
            return true;
        };
    }

    /// <summary>The input that ADMUX (and ADCSRB MUX5) selects.</summary>
    private AdcMuxInput SelectedInput
    {
        get
        {
            int channel = cpu.Data[config.ADMUX] & config.AdmuxMuxMask;
            if (0 != (cpu.Data[config.ADCSRB] & MUX5))
            {
                channel |= 0x20;
            }
            channel &= config.MuxInputMask;
            return config.MuxChannels.GetValueOrDefault(channel, FallbackMuxInput);
        }
    }

    /// <summary>Notes a change of reference, and a new differential input, for the settling checks.</summary>
    private void SelectionChanged()
    {
        var reference = ReferenceVoltageType;
        var input = SelectedInput;
        if (reference != arefReference)
        {
            arefStartVolts = ArefVolts(cpu.Cycles);
            arefSince = cpu.Cycles;
            arefReference = reference;
        }
        if (reference != selectedReference)
        {
            selectedReference = reference;
            referenceChanged = reference != lastConversionReference;
            settlingSince = cpu.Cycles;
        }
        if (input is AdcDifferentialInput && input != selectedInput)
        {
            settlingSince = cpu.Cycles;
        }
        selectedInput = input;
    }

    /// <summary>Raises <see cref="UnsettledConversion"/> for a conversion of <paramref name="input"/> starting now.</summary>
    private void CheckSettling(AdcMuxInput input)
    {
        if (referenceChanged)
        {
            referenceChanged = false;
            UnsettledConversion?.Invoke(AdcSettlingIssue.FirstAfterReferenceChange);
        }
        lastConversionReference = selectedReference;
        if (input is AdcDifferentialInput && 0 < config.DifferentialSettlingSeconds
            && cpu.Cycles - settlingSince < (long)Math.Round(config.DifferentialSettlingSeconds * ClockHz()))
        {
            UnsettledConversion?.Invoke(AdcSettlingIssue.DifferentialNotSettled);
        }
    }

    /// <summary>
    /// Starts a conversion of the input that ADMUX selects. It takes 25 ADC clocks if it is the first after ADEN was
    /// set, 13.5 if it was auto-triggered, and 13 otherwise; on parts with differential inputs, a differential
    /// conversion that free running mode starts after the previous one takes 14 (it waits for CKADC2, half the ADC
    /// clock, which is high then). The phase of CKADC2 for a conversion the program starts is not modeled: those take
    /// 13.
    /// </summary>
    /// <param name="enabling">The write that starts the conversion also sets ADEN: the wait for the ADC clock was
    /// measured only for a conversion started after ADEN, so it is not added.</param>
    private void StartConversion(bool autoTriggered, bool freeRunningRestart = false, bool enabling = false)
    {
        var muxInput = SelectedInput;
        CheckSettling(muxInput);
        bool differential = muxInput is AdcDifferentialInput && 0 < config.DifferentialSettlingSeconds;
        if (differential && autoTriggered && !firstConversion)
        {
            // With differential inputs, the ADC must be switched off between auto-triggered conversions: only the
            // extended (first) conversions give valid results.
            UnsettledConversion?.Invoke(AdcSettlingIssue.DifferentialAutoTriggered);
        }
        conversionHalfClocks = firstConversion ? FirstConversionHalfClocks
            : differential && freeRunningRestart ? DifferentialFreeRunningHalfClocks
            : autoTriggered ? AutoTriggeredHalfClocks : ConversionHalfClocks;
        startWaitCycles = autoTriggered || freeRunningRestart || enabling ? 0 : WaitForAdcClock();
        firstConversion = false;
        converting = true;
        ++conversionGeneration;
        OnAdcRead(muxInput);
    }

    /// <summary>
    /// Called when the CPU enters idle or ADC noise reduction mode: with the ADC enabled and idle, single conversion
    /// mode selected (ADATE clear), and the conversion complete interrupt enabled, a conversion starts once the CPU
    /// has halted (datasheet section "ADC Noise Canceler"). Returns true if it started one.
    /// </summary>
    public bool StartSleepConversion()
    {
        byte adcsra = cpu.Data[config.ADCSRA];
        if (0 == (adcsra & ADEN) || 0 != (adcsra & ADATE) || 0 == (adcsra & ADIE) || converting)
        {
            return false;
        }
        cpu.Data[config.ADCSRA] |= ADSC;
        StartConversion(false);
        return true;
    }

    /// <summary>True when ADATE is set and ADTS2:0 selects free running mode.</summary>
    private bool FreeRunning
    {
        get
        {
            int adts = cpu.Data[config.ADCSRB] & ADTS_MASK;
            return 0 != (cpu.Data[config.ADCSRA] & ADATE) && adts < config.AutoTriggerSources.Count
                && 0 == config.AutoTriggerSources[adts].FlagMask;
        }
    }

    /// <summary>Ends the conversion: stores the 10-bit <paramref name="value"/> in ADCH:ADCL (left adjusted when ADLAR
    /// is set), clears ADSC, and sets ADIF.</summary>
    public void CompleteAdcRead(int value)
    {
        converting = false;
        if (!dataLocked)
        {
            result = value & 0x3FF;
            PresentResult();
        }
        cpu.SetInterruptFlag(adcInterrupt);
        if (FreeRunning && 0 != (cpu.Data[config.ADCSRA] & ADEN))
        {
            // Free running: the next conversion starts at once, and ADSC stays set.
            StartConversion(false, true);
        }
        else
        {
            cpu.Data[config.ADCSRA] &= unchecked((byte)~ADSC);
        }
    }

    /// <summary>True while a conversion is in progress.</summary>
    public bool Converting => converting;

    /// <summary>The 10-bit result in ADCH:ADCL.</summary>
    private int result;

    /// <summary>
    /// True from a read of ADCL until ADCH is read: the ADC does not update ADCH:ADCL meanwhile, so a conversion that
    /// ends then is lost (datasheet "The ADC Data Register").
    /// </summary>
    private bool dataLocked;

    private bool LeftAdjusted =>
        0 != (cpu.Data[0 == config.AdlarRegister ? config.ADMUX : config.AdlarRegister] & config.AdlarMask);

    /// <summary>Puts the result in ADCH:ADCL as ADLAR presents it now; a change of ADLAR takes effect at once.</summary>
    private void PresentResult()
    {
        if (LeftAdjusted)
        {
            cpu.Data[config.ADCL] = (byte)((result << 6) & 0xFF);
            cpu.Data[config.ADCH] = (byte)(result >> 2);
        }
        else
        {
            cpu.Data[config.ADCL] = (byte)(result & 0xFF);
            cpu.Data[config.ADCH] = (byte)(result >> 8);
        }
    }

    /// <summary>Ends any conversion; the next one is a first conversion (25 ADC clocks).</summary>
    public void Reset()
    {
        converting = false;
        firstConversion = true;
        ++conversionGeneration;
        result = 0;
        dataLocked = false;
        lastConversionReference = AdcReference.Aref;
        selectedReference = AdcReference.Aref;
        arefReference = AdcReference.Aref; // REFS = 00: the AREF pin's own voltage
        arefStartVolts = null;
        referenceChanged = false;
        selectedInput = null;
        settlingSince = long.MinValue / 2;
    }

    /// <summary>The ADC clock prescaler from ADPS2:0 (ADPS = 0 and 1 both divide by 2).</summary>
    public int Prescaler => (cpu.Data[config.ADCSRA] & ADPS_MASK) switch
    {
        0 or 1 => 2,
        2 => 4,
        3 => 8,
        4 => 16,
        5 => 32,
        6 => 64,
        _ => 128,
    };

    /// <summary>The voltage reference selected by REFS.</summary>
    public AdcReference ReferenceVoltageType
    {
        get
        {
            int refs = (cpu.Data[config.ADMUX] >> REFS_SHIFT) & REFS_MASK;
            if (0 != (cpu.Data[config.ADMUX] & config.Refs2Mask))
            {
                refs |= 0x4;
            }
            return refs < config.AdcReferences.Count ? config.AdcReferences[refs] : AdcReference.Reserved;
        }
    }

    /// <summary>The reference voltage in volts; a reserved setting uses AVCC.</summary>
    public double ReferenceVoltage => VoltageOf(ReferenceVoltageType);

    private double VoltageOf(AdcReference reference) => reference switch
    {
        AdcReference.Aref => Aref,
        AdcReference.Internal1V1 => 1.1,
        AdcReference.Internal2V56 => 2.56,
        _ => Avcc,
    };

    /// <summary>
    /// CPU cycles from the start of a conversion to its result: of the conversion in progress, or else of the next one
    /// started by writing ADSC.
    /// </summary>
    public int SampleCycles =>
        (converting ? conversionHalfClocks : firstConversion ? FirstConversionHalfClocks : ConversionHalfClocks)
        * Prescaler / 2 + (converting ? startWaitCycles : 0);

    /// <summary>
    /// The CPU cycles from the write that starts a conversion to the ADC clock edge it starts on. The ADC prescaler
    /// starts when ADEN is set, and its clock's edges fall at <see cref="AdcClockEdgePhase"/> plus whole ADC clock
    /// periods from then; a conversion the program starts waits for the next edge, as an Arduino Uno and Mega
    /// measured (tools/measurements/m5_adc): the conversion's end moves in steps of one ADC clock as its start moves
    /// through the ADC clock's period.
    /// </summary>
    private int WaitForAdcClock()
    {
        int period = Prescaler;
        long sinceEdge = cpu.Cycles - adcClockOrigin - AdcClockEdgePhase(period);
        int wait = (int)(((-sinceEdge % period) + period) % period);
        return (0 == wait ? period : wait) - AdcClockWaitOffset;
    }

    /// <summary>Where the ADC clock's edges fall after ADEN is set, in CPU cycles (fitted to the measurement).</summary>
    private static int AdcClockEdgePhase(int period) => period / 2 + AdcClockPhaseOffset;

    /// <summary>The fitted offsets of the measured ADC clock edges and of the conversion's end.</summary>
    private const int AdcClockPhaseOffset = 1, AdcClockWaitOffset = -3;

    /// <summary>The cycle at which ADEN was last set: the ADC prescaler's start.</summary>
    private long adcClockOrigin;

    /// <summary>The wait for the ADC clock edge of the conversion in progress, in CPU cycles.</summary>
    private int startWaitCycles;

    /// <summary>The voltage on analog input <paramref name="channel"/>: the pin's output level while it is an output
    /// (<see cref="DrivenChannelVolts"/>), otherwise the voltage applied to it (<see cref="ChannelValues"/>).</summary>
    public double ChannelVoltage(int channel) =>
        0 <= channel && channel < ChannelValues.Length
            ? DrivenChannelVolts?.Invoke(channel) ?? ChannelValues[channel]
            : 0;
}
