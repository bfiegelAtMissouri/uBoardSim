// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "AC - Analog
// Comparator".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>The analog comparator's register addresses, interrupt vector, and pins.</summary>
public sealed record AvrAnalogComparatorConfig
{
    public required int ACSR { get; init; }
    public required int ADCSRA { get; init; }
    public required int ADCSRB { get; init; }
    public required int ADMUX { get; init; }
    /// <summary>The register with AIN1D and AIN0D (bits 1 and 0); 0 when the ADC's DIDR0 holds them (the
    /// ATtiny25/45/85), whose hook then disables the pins' inputs.</summary>
    public required int DIDR1 { get; init; }

    /// <summary>The analog comparator interrupt vector (word address).</summary>
    public required byte ComparatorInterrupt { get; init; }

    // AIN0 and AIN1: the PORTx address of the port, and the pin number.
    public required int Ain0Port { get; init; }
    public required int Ain0Pin { get; init; }
    public required int Ain1Port { get; init; }
    public required int Ain1Pin { get; init; }

    /// <summary>The bandgap reference that ACBG selects as the positive input, in volts.</summary>
    public double BandgapVolts { get; init; } = 1.1;

    /// <summary>ADCSRB MUX5 selects ADC8 to ADC15 as the multiplexed negative input (the ATmega2560).</summary>
    public bool HasMux5 { get; init; }

    /// <summary>The ADMUX bits that select the multiplexed negative input: MUX2:0 (0x07), or MUX1:0 (0x03) on the
    /// ATtiny25/45/85.</summary>
    public byte NegativeMuxMask { get; init; } = 0x07;
}

/// <summary>The ATmega328P's analog comparator.</summary>
public static class AvrAnalogComparatorConfigs
{
    /// <summary>AIN0 is PD6 (D6 on an Uno) and AIN1 is PD7 (D7).</summary>
    public static readonly AvrAnalogComparatorConfig Comparator = new()
    {
        ACSR = 0x50,
        ADCSRA = 0x7A,
        ADCSRB = 0x7B,
        ADMUX = 0x7C,
        DIDR1 = 0x7F,
        ComparatorInterrupt = 0x2E,
        Ain0Port = AvrPortConfigs.PortD.PORT,
        Ain0Pin = 6,
        Ain1Port = AvrPortConfigs.PortD.PORT,
        Ain1Pin = 7,
    };
}

/// <summary>
/// The analog comparator. It compares the positive input, AIN0 or (with ACBG set) the 1.1 V bandgap, with the
/// negative input, AIN1 or (with ACME set and the ADC disabled) the ADC input that MUX2:0 selects (with MUX5, ADC8
/// to ADC15 on the ATmega2560). ACO is 1 while the positive input is higher. A change of ACO sets ACI as ACIS1:0
/// selects (toggle, falling edge, or rising edge), and goes to the Timer/Counter1 input capture unit, which uses it
/// with ACIC set. ACO follows the comparison through a synchronizer, two cycles after an input changes. While
/// ACD is set the comparator is off and ACO reads 0; setting ACD while ACO is 1 is a falling output edge, and clearing
/// it while the inputs give 1 a rising one, which set ACI as ACIS1:0 selects. Changing ACIS1:0 sets no flag. The
/// datasheet only warns that changing ACD or ACIS1:0 can set ACI; this behavior was measured on an ATmega2560
/// (tests/Sketches/HardwareProbe).
/// </summary>
public sealed class AvrAnalogComparator
{
    // ACSR bits
    private const byte ACD = 0x80; // Analog Comparator Disable
    private const byte ACBG = 0x40; // Analog Comparator Bandgap Select
    private const byte ACO = 0x20; // Analog Comparator Output (read only)

    /// <summary>
    /// The output synchronizer: the comparison is sampled at the next system clock after it changes, and ACO changes a
    /// cycle later, two cycles in all (the datasheet gives 1 to 2).
    /// </summary>
    private const int SynchronizerCycles = 2;

    /// <summary>
    /// The analog propagation delay before the synchronizer, in nanoseconds, for the output rising (positive input
    /// above the negative) and falling, as an Arduino Uno and Mega measured it at 16 MHz and 5 V with the bandgap against
    /// AIN1 driven from 5 V to 0 V and back (tools/measurements/v2_timers): ACO changed 6 and 4 cycles after the AIN1
    /// write, against 2 for the synchronizer alone (the Uno once took 7 for the rise). The datasheet's electrical
    /// characteristics give a propagation delay but not by direction; the delay also depends on how far apart the inputs
    /// are, which this model ignores.
    /// </summary>
    private const double RisingPropagationNs = 250, FallingPropagationNs = 125;

    /// <summary>The comparison that ACO is changing to, or shows.</summary>
    private bool pendingOutput;

    /// <summary>Counts comparison changes, so a change that a later one overtook does nothing: a comparison undone
    /// before it reaches ACO is not seen.</summary>
    private int changeGeneration;

    /// <summary>
    /// The system clock frequency, in hertz, which converts the propagation delay to cycles; null leaves the delay out
    /// (the synchronizer's 2 cycles only). A board sets it.
    /// </summary>
    public Func<double>? ClockHz { get; set; }

    private const byte ACI = 0x10; // Analog Comparator Interrupt Flag (cleared by writing 1)
    private const byte ACIE = 0x08; // Analog Comparator Interrupt Enable
    private const byte ACIC = 0x04; // Analog Comparator Input Capture Enable
    private const byte ACIS_MASK = 0x03; // Analog Comparator Interrupt Mode Select

    private const byte ADEN = 0x80; // ADCSRA: ADC Enable
    private const byte ACME = 0x40; // ADCSRB: Analog Comparator Multiplexer Enable
    private const byte MUX5 = 0x08; // ADCSRB: with MUX2:0, selects ADC8 to ADC15 on parts that have it
    private const byte AIN0D = 0x01, AIN1D = 0x02; // DIDR1

    private readonly AvrCpu cpu;
    private readonly AvrRegister ACSR;
    private readonly AvrRegister? DIDR1;
    private readonly AvrRegister ADCSRA;
    private readonly AvrRegister ADCSRB;
    private readonly AvrRegister ADMUX;
    private readonly AvrAnalogComparatorConfig config;
    private readonly AvrAdc? adc;
    private readonly AvrTimer? captureTimer;
    private readonly AvrInterruptConfig comparatorInterrupt;

    /// <summary>The voltage on AIN0 (PD6 on the ATmega328P), in volts.</summary>
    public double Ain0Volts { get; private set; }

    /// <summary>The voltage on AIN1 (PD7 on the ATmega328P), in volts.</summary>
    public double Ain1Volts { get; private set; }

    /// <summary>
    /// The voltage that the chip itself drives on AIN0 and on AIN1, or null when the pin is an input: a board sets
    /// them so a pin that is an output compares as its output level. Null by default.
    /// </summary>
    public Func<double?>? DrivenAin0Volts { get; set; }

    /// <inheritdoc cref="DrivenAin0Volts"/>
    public Func<double?>? DrivenAin1Volts { get; set; }

    /// <param name="adc">The ADC, whose multiplexer and input voltages the negative input can use, or null for a part
    /// without one (the ATtiny2313A/4313), whose negative input is always AIN1.</param>
    /// <param name="captureTimer">The timer whose input capture unit ACIC connects the output to, or null.</param>
    public AvrAnalogComparator(AvrCpu cpu, AvrAnalogComparatorConfig config, AvrAdc? adc, AvrTimer? captureTimer)
    {
        this.cpu = cpu;
        this.config = config;
        var io = cpu.Io;
        ACSR = io[config.ACSR];
        DIDR1 = io.Find(config.DIDR1);
        ADCSRA = io[config.ADCSRA];
        ADCSRB = io[config.ADCSRB];
        ADMUX = io[config.ADMUX];
        this.adc = adc;
        this.captureTimer = captureTimer;
        comparatorInterrupt = new AvrInterruptConfig
        {
            Address = config.ComparatorInterrupt, FlagRegister = (ushort)config.ACSR, FlagMask = ACI,
            EnableRegister = (ushort)config.ACSR, EnableMask = ACIE,
        };

        ACSR.OnWrite(value =>
        {
            byte oldValue = ACSR.Value;
            // ACO is read only; ACI is cleared by writing 1 to it.
            // ACIC exists only with an input capture unit to connect to (bit 2 is reserved on the ATtiny25/45/85).
            byte writable = (byte)~(ACO | ACI | (null == captureTimer ? ACIC : 0));
            byte stored = (byte)((value & writable) | (oldValue & ACO) | (oldValue & ACI & ~value));
            ACSR.Value = stored;
            cpu.ClearInterruptByFlag(comparatorInterrupt, value);
            cpu.UpdateInterruptEnable(comparatorInterrupt, stored);
            captureTimer?.SetCaptureSource(0 != (stored & ACIC));
            Update();
        });
        if (null != DIDR1)
        {
            DIDR1.OnWrite(value =>
            {
                DIDR1.Value = value;
                Port(config.Ain0Port)?.SetDigitalInputDisabled(config.Ain0Pin, 0 != (value & AIN0D));
                Port(config.Ain1Port)?.SetDigitalInputDisabled(config.Ain1Pin, 0 != (value & AIN1D));
            });
        }
        if (null != adc)
        {
            ADCSRA.Written += _ => Update();
            ADCSRB.Written += _ => Update();
            ADMUX.Written += _ => Update();
        }
        cpu.Events.Resumed += (domain, _) =>
        {
            if (ClockDomain.Io == domain || ClockDomain.Adc == domain)
            {
                Update();
            }
        };
    }

    private AvrIoPort? Port(int portAddress) => cpu.GpioByPort.GetValueOrDefault(portAddress);

    /// <summary>Sets the voltages on AIN0 and AIN1.</summary>
    public void SetInputVoltages(double ain0Volts, double ain1Volts)
    {
        Ain0Volts = ain0Volts;
        Ain1Volts = ain1Volts;
        Update();
    }

    /// <summary>
    /// Clears ACSR after a reset, except ACO, which shows the comparison of the inputs at once; that is not an output
    /// change, so ACI stays clear.
    /// </summary>
    public void Reset()
    {
        ACSR.Value = 0;
        cpu.ClearInterrupt(comparatorInterrupt);
        bool output = PositiveVolts > NegativeVolts;
        ACSR.Value = output ? ACO : (byte)0;
        pendingOutput = output;
        ++changeGeneration;
        captureTimer?.SetCaptureSource(false);
        captureTimer?.ComparatorOutputChanged(output);
    }

    /// <summary>The positive input: the bandgap with ACBG set, otherwise AIN0.</summary>
    public double PositiveVolts => ACSR.Has(ACBG)
        ? config.BandgapVolts
        : DrivenAin0Volts?.Invoke() ?? Ain0Volts;

    /// <summary>The negative input: the ADC input selected by MUX2:0 (MUX1:0) when ACME is set and ADEN is clear, otherwise AIN1.</summary>
    public double NegativeVolts
    {
        get
        {
            // The ADC multiplexer needs the ADC's clock: not with PRR.PRADC set.
            bool multiplexed = null != adc && ADCSRB.Has(ACME) && !ADCSRA.Has(ADEN)
                && !cpu.Events.IsFrozen(ClockDomain.Adc);
            if (!multiplexed)
            {
                return DrivenAin1Volts?.Invoke() ?? Ain1Volts;
            }
            int channel = ADMUX.Value & config.NegativeMuxMask;
            if (config.HasMux5 && ADCSRB.Has(MUX5))
            {
                channel += 8;
            }
            return adc!.ChannelVoltage(channel);
        }
    }

    /// <summary>The comparator output, ACO.</summary>
    public bool Output => ACSR.Has(ACO);

    /// <summary>
    /// Compares the inputs again; call after an input voltage changes (the board does so for AIN0, AIN1, and the ADC
    /// inputs). A change of ACO sets ACI if ACIS1:0 selects that edge, and goes to the input capture unit.
    /// </summary>
    public void Update()
    {
        if (cpu.Events.IsFrozen(ClockDomain.Io))
        {
            // The output synchronizer has no clock (every sleep mode but idle).
            return;
        }
        bool comparison = Comparison;
        if (comparison == pendingOutput)
        {
            return;
        }
        pendingOutput = comparison;
        int generation = ++changeGeneration;
        double hz = ClockHz?.Invoke() ?? 0;
        long propagationCycles =
            (long)Math.Ceiling((comparison ? RisingPropagationNs : FallingPropagationNs) * hz / 1e9 - 1e-9);
        // One event for the whole delay, scheduled from the change, so the time an instruction takes cannot add to it.
        cpu.Events.Add(() =>
        {
            if (generation == changeGeneration)
            {
                OutputChanged(comparison);
            }
        }, Math.Max(0, propagationCycles) + SynchronizerCycles, ClockDomain.Io);
    }

    /// <summary>The comparison now, before the synchronizer: 0 while ACD turns the comparator off.</summary>
    private bool Comparison => !ACSR.Has(ACD) && PositiveVolts > NegativeVolts;

    /// <summary>The synchronized output reaches ACO: a change sets ACI if ACIS1:0 selects that edge, and goes to the
    /// input capture unit.</summary>
    private void OutputChanged(bool output)
    {
        byte acsr = ACSR.Value;
        if (output == (0 != (acsr & ACO)))
        {
            return;
        }
        ACSR.Value = (byte)(output ? acsr | ACO : acsr & ~ACO);
        bool interrupt = (acsr & ACIS_MASK) switch
        {
            0 => true, // output toggle
            2 => !output, // falling output edge
            3 => output, // rising output edge
            _ => false, // reserved
        };
        if (interrupt)
        {
            cpu.SetInterruptFlag(comparatorInterrupt);
        }
        captureTimer?.ComparatorOutputChanged(output);
    }
}
