// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "PM - Power
// Management and Sleep Modes".

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The power management registers, the peripheral each power reduction bit stops, and the oscillator
/// start-up times.</summary>
public sealed record AvrPowerManagementConfig
{
    /// <summary>The register with the sleep enable and sleep mode bits: SMCR, or MCUCR on the ATtiny25/45/85.</summary>
    public required int SMCR { get; init; }

    /// <summary>The sleep enable bit (SE), and the sleep mode bits (SM2:0 or SM1:0, SM0 lowest) in
    /// <see cref="SMCR"/>: SM1 (bit 6) and SM0 (bit 4) are apart on the ATtiny2313A/4313.</summary>
    public byte SleepEnableMask { get; init; } = 0x01;
    public byte SleepModeBits { get; init; } = 0x0E;

    /// <summary>
    /// For a part whose sleep mode bits are not the ATmega328P's SM2:0, the mode that each value selects, in the
    /// ATmega328P's numbering (<see cref="AvrPowerManagement.Idle"/> and the others), or -1 for a reserved value, which
    /// stops no clocks: SM1:0 = 11 is reserved on the ATtiny25/45/85 and standby on the ATtiny24/44/84. Null for the
    /// ATmega328P's numbering.
    /// </summary>
    public IReadOnlyList<int>? SleepModes { get; init; }

    /// <summary>The power reduction registers: PRR on the ATmega328P, PRR0 and PRR1 on the ATmega2560.</summary>
    public required IReadOnlyList<int> PowerReductionRegisters { get; init; }

    /// <summary>The peripheral that each power reduction bit stops: the register address, the bit number, and the
    /// peripheral's clock domain.</summary>
    public required IReadOnlyList<(int Register, int Bit, ClockDomain Domain)> PowerReductionBits { get; init; }

    /// <summary>
    /// The cycles the oscillator takes to start when the CPU wakes from power-down or power-save: set by the CKSEL and
    /// SUT fuses. An Uno's fuses (CKSEL3:0 = 1111, SUT1:0 = 11, a low power crystal oscillator) give 16K (16,384) CK.
    /// </summary>
    public long PowerDownStartupCycles { get; init; } = 16 * 1024;

    /// <summary>The cycles to wake from standby and extended standby, where the oscillator keeps running: 6.</summary>
    public long StandbyStartupCycles { get; init; } = 6;

    /// <summary>The wake-up time after a sleep with the BOD disabled (BODS), in seconds: about 60 µs.</summary>
    public double BodWakeUpSeconds { get; init; } = 60e-6;
}

/// <summary>The ATmega328P's power management.</summary>
public static class AvrPowerManagementConfigs
{
    private const int PRR = 0x64;

    public static readonly AvrPowerManagementConfig PowerManagement = new()
    {
        SMCR = 0x53,
        PowerReductionRegisters = [PRR],
        PowerReductionBits =
        [
            (PRR, 7, ClockDomain.Twi), (PRR, 6, ClockDomain.Timer2), (PRR, 5, ClockDomain.Timer0),
            (PRR, 3, ClockDomain.Timer1), (PRR, 2, ClockDomain.Spi), (PRR, 1, ClockDomain.Usart),
            (PRR, 0, ClockDomain.Adc),
        ],
    };
}

/// <summary>
/// The sleep modes and the power reduction registers. At a SLEEP instruction, SMCR SM2:0 selects which clocks stop:
/// none in idle; the I/O clocks in ADC noise reduction (the ADC and the watchdog run); every clock but the
/// watchdog's in power-down, power-save, standby, and extended standby. A peripheral whose clock is stopped does not
/// count or shift, and its clock events wait. In every mode but idle, the external interrupts that need the I/O clock
/// detect only a low level, so pin change interrupts, those external interrupts at a low level, the asynchronous
/// external interrupts (INT3:0 on the ATmega2560) at any sense setting, and the watchdog wake the CPU, and in ADC
/// noise reduction mode also the ADC. Waking from power-down or power-save takes the oscillator start-up time first,
/// and from standby and extended standby 6 cycles. Entering idle or ADC noise reduction mode with the ADC ready starts
/// a conversion. Each power reduction bit (PRR, or PRR0 and PRR1) stops one peripheral's clock: its registers read 0
/// and ignore writes, and its state is kept until the bit is cleared. On parts that have it, MCUCR BODS
/// (<see cref="AvrMcuControl"/>) turns the brown-out detector off for a sleep that starts while it is set.
/// Timer/Counter2 counting asynchronously from TOSC1 (<see cref="AsynchronousTimer"/>) keeps running in ADC noise
/// reduction, power-save, and extended standby.
/// </summary>
public sealed class AvrPowerManagement
{
    // SM2:0 values
    public const int Idle = 0, AdcNoiseReduction = 1, PowerDown = 2, PowerSave = 3, Standby = 6, ExtendedStandby = 7;

    private static readonly int IoClockDomains = Mask(ClockDomain.Io, ClockDomain.Timer0, ClockDomain.Timer1,
        ClockDomain.Timer2, ClockDomain.Timer3, ClockDomain.Timer4, ClockDomain.Timer5, ClockDomain.Spi,
        ClockDomain.Usart, ClockDomain.Usart1, ClockDomain.Usart2, ClockDomain.Usart3, ClockDomain.Twi, ClockDomain.Usi);

    private readonly AvrCpu cpu;
    private readonly AvrPowerManagementConfig config;
    private readonly AvrAdc? adc;

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly AvrMcuControl? mcuControl;

    /// <summary>The cycles the oscillator takes to start after power-down or power-save: the configuration's, or what
    /// the board's fuses select.</summary>
    public long PowerDownStartupCycles { get; set; }

    /// <summary>True while the CPU sleeps with the brown-out detector turned off by BODS.</summary>
    public bool BodDisabledInSleep { get; private set; }

    /// <param name="mcuControl">MCUCR, whose BODS bit turns the brown-out detector off for a sleep; null for none.</param>
    public AvrPowerManagement(AvrCpu cpu, AvrPowerManagementConfig config, AvrAdc? adc, AvrMcuControl? mcuControl,
        long freqHz)
    {
        this.cpu = cpu;
        this.mcuControl = mcuControl;
        this.config = config;
        this.adc = adc;
        ClockHz = () => freqHz;
        PowerDownStartupCycles = config.PowerDownStartupCycles;
        cpu.SleepControl = new SleepControlBits(config.SMCR, config.SleepEnableMask, config.SleepModeBits);
        foreach (int register in config.PowerReductionRegisters)
        {
            cpu.WriteHooks[register] = (value, _, _, _) =>
            {
                cpu.Data[register] = value;
                UpdateClocks();
                return true;
            };
        }
        cpu.SleepChanged += sleeping =>
        {
            if (sleeping)
            {
                EnterSleep();
            }
            else
            {
                BodDisabledInSleep = false;
                UpdateClocks();
            }
        };
    }

    private static int Mask(params ClockDomain[] domains) => domains.Aggregate(0, (mask, domain) => mask | (1 << (int)domain));

    /// <summary>The sleep mode of the current sleep, or null while the CPU runs.</summary>
    public int? SleepMode => cpu.Sleeping ? cpu.SleepMode : null;

    /// <summary>The kind of the current sleep (<see cref="PowerDown"/>, <see cref="PowerSave"/>, and the others),
    /// whatever the chip's SM bits for it, or null while the CPU runs.</summary>
    public int? SleepKind => cpu.Sleeping ? CurrentMode : null;

    /// <summary>The clock domains that the power reduction registers stop.</summary>
    private int PrrMask
    {
        get
        {
            int mask = 0;
            foreach (var (register, bit, domain) in config.PowerReductionBits)
            {
                if (0 != (cpu.Data[register] & (1 << bit)))
                {
                    mask |= 1 << (int)domain;
                }
            }
            return mask;
        }
    }

    /// <summary>The clock domains that sleep mode <paramref name="mode"/> stops (the reserved modes stop none).</summary>
    public static int SleepMask(int mode) => mode switch
    {
        AdcNoiseReduction => IoClockDomains,
        PowerDown or PowerSave or Standby or ExtendedStandby => IoClockDomains | Mask(ClockDomain.Adc),
        _ => 0,
    };

    /// <summary>
    /// Timer/Counter2, which counts the TOSC1 clock with ASSR AS2 set: it then runs in idle, ADC noise reduction,
    /// power-save, and extended standby, and stops in power-down and standby (and with PRTIM2). Null for none.
    /// </summary>
    public AvrTimer? AsynchronousTimer
    {
        get => asynchronousTimer;
        set
        {
            asynchronousTimer = value;
            if (null != value)
            {
                value.AsynchronousChanged += UpdateClocks;
            }
            UpdateClocks();
        }
    }

    private AvrTimer? asynchronousTimer;

    /// <summary>The clock domains that the current sleep mode stops.</summary>
    private int CurrentSleepMask
    {
        get
        {
            int mode = CurrentMode;
            int mask = SleepMask(mode);
            if (true == asynchronousTimer?.Asynchronous && (AdcNoiseReduction == mode || PowerSave == mode
                || ExtendedStandby == mode))
            {
                mask &= ~Mask(asynchronousTimer.Domain);
            }
            return mask;
        }
    }

    private void UpdateClocks()
    {
        int prr = PrrMask;
        cpu.RegisterBlockMask = prr;
        cpu.SetFrozenDomains(prr | (cpu.Sleeping ? CurrentSleepMask : 0));
    }

    /// <summary>The current sleep mode, or -1 for a reserved one.</summary>
    private int CurrentMode => null == config.SleepModes ? cpu.SleepMode
        : cpu.SleepMode < config.SleepModes.Count ? config.SleepModes[cpu.SleepMode] : -1;

    private void EnterSleep()
    {
        int mode = CurrentMode;
        bool bodOffAllowed = PowerDown == mode || PowerSave == mode || Standby == mode || ExtendedStandby == mode;
        BodDisabledInSleep = bodOffAllowed && (mcuControl?.BodsActive ?? false);
        long startup = mode switch
        {
            PowerDown or PowerSave => PowerDownStartupCycles,
            Standby or ExtendedStandby => config.StandbyStartupCycles,
            _ => 0,
        };
        if (BodDisabledInSleep)
        {
            startup = Math.Max(startup, (long)Math.Round(config.BodWakeUpSeconds * ClockHz()));
        }
        cpu.SleepStartupCycles = startup;
        UpdateClocks();
        if (Idle == mode || AdcNoiseReduction == mode)
        {
            adc?.StartSleepConversion();
        }
    }

    /// <summary>Clears the power reduction registers after a reset; every clock runs.</summary>
    public void Reset()
    {
        foreach (int register in config.PowerReductionRegisters)
        {
            cpu.Data[register] = 0;
        }
        BodDisabledInSleep = false;
        UpdateClocks();
    }
}
