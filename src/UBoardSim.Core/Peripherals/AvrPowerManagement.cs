// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "PM - Power
// Management and Sleep Modes".

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The power management registers and the oscillator start-up times.</summary>
public sealed record AvrPowerManagementConfig
{
    public required int SMCR { get; init; }
    public required int MCUCR { get; init; }
    public required int PRR { get; init; }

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
    public static readonly AvrPowerManagementConfig PowerManagement = new()
    {
        SMCR = 0x53,
        MCUCR = 0x55,
        PRR = 0x64,
    };
}

/// <summary>
/// The sleep modes and the Power Reduction Register. At a SLEEP instruction, SMCR SM2:0 selects which clocks stop:
/// none in idle; the I/O clocks in ADC noise reduction (the ADC and the watchdog run); every clock but the
/// watchdog's in power-down, power-save, standby, and extended standby. A peripheral whose clock is stopped does not
/// count or shift, and its clock events wait. In every mode but idle, the external interrupts detect only a low level,
/// so pin change interrupts, INT0 and INT1 at a low level, and the watchdog wake the CPU, and in ADC noise reduction
/// mode also the ADC. Waking from power-down or power-save takes the oscillator start-up time first, and from standby
/// and extended standby 6 cycles. Entering idle or ADC noise reduction mode with the ADC ready starts a conversion.
/// Each PRR bit stops one peripheral's clock: its registers read 0 and ignore writes, and its state is kept until
/// the bit is cleared. MCUCR BODS, set by the timed sequence with BODSE, turns the brown-out detector off for a sleep
/// that starts within 3 cycles. Timer/Counter2's asynchronous operation (which keeps it running in power-save and
/// extended standby) is not modeled: on an Uno, TOSC1 and TOSC2 carry the 16 MHz crystal.
/// </summary>
public sealed class AvrPowerManagement
{
    // SM2:0 values
    public const int Idle = 0, AdcNoiseReduction = 1, PowerDown = 2, PowerSave = 3, Standby = 6, ExtendedStandby = 7;

    // MCUCR bits
    private const byte BODS = 0x40; // BOD Sleep
    private const byte BODSE = 0x20; // BOD Sleep Enable

    /// <summary>The cycles after BODSE is set in which BODS can be set, and the cycles BODS stays set.</summary>
    private const int BodseWindowCycles = 4, BodsActiveCycles = 3;

    /// <summary>The peripheral each PRR bit stops, by bit number.</summary>
    private static readonly (int Bit, ClockDomain Domain)[] PrrBits =
    [
        (7, ClockDomain.Twi), (6, ClockDomain.Timer2), (5, ClockDomain.Timer0), (3, ClockDomain.Timer1),
        (2, ClockDomain.Spi), (1, ClockDomain.Usart), (0, ClockDomain.Adc),
    ];

    private static readonly int IoClockDomains = Mask(ClockDomain.Io, ClockDomain.Timer0, ClockDomain.Timer1,
        ClockDomain.Timer2, ClockDomain.Spi, ClockDomain.Usart, ClockDomain.Twi);

    private readonly AvrCpu cpu;
    private readonly AvrPowerManagementConfig config;
    private readonly AvrAdc? adc;
    private readonly long freqHz;

    private long bodseUntil = long.MinValue;
    private long bodsUntil = long.MinValue;

    /// <summary>True while the CPU sleeps with the brown-out detector turned off by BODS.</summary>
    public bool BodDisabledInSleep { get; private set; }

    public AvrPowerManagement(AvrCpu cpu, AvrPowerManagementConfig config, AvrAdc? adc, long freqHz)
    {
        this.cpu = cpu;
        this.config = config;
        this.adc = adc;
        this.freqHz = freqHz;
        cpu.WriteHooks[config.PRR] = (value, _, _, _) =>
        {
            cpu.Data[config.PRR] = value;
            UpdateClocks();
            return true;
        };
        cpu.WriteHooks[config.MCUCR] = (value, oldValue, _, _) =>
        {
            // BODS is set only by writing BODS and BODSE to 1, then, within 4 cycles, BODS to 1 and BODSE to 0.
            byte stored = (byte)(value & ~(BODS | BODSE));
            if (0 != (value & BODS) && 0 != (value & BODSE))
            {
                bodseUntil = cpu.Cycles + BodseWindowCycles;
                stored |= BODSE;
                cpu.AddClockEvent(() => cpu.Data[config.MCUCR] &= unchecked((byte)~BODSE), BodseWindowCycles);
            }
            else if (0 != (value & BODS) && cpu.Cycles < bodseUntil)
            {
                bodseUntil = long.MinValue;
                bodsUntil = cpu.Cycles + BodsActiveCycles;
                stored |= BODS;
                cpu.AddClockEvent(() => cpu.Data[config.MCUCR] &= unchecked((byte)~BODS), BodsActiveCycles);
            }
            else
            {
                stored |= (byte)(oldValue & BODS & (cpu.Cycles < bodsUntil ? 0xFF : 0));
            }
            cpu.Data[config.MCUCR] = stored;
            return true;
        };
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

    /// <summary>The clock domains that PRR stops.</summary>
    private int PrrMask
    {
        get
        {
            byte prr = cpu.Data[config.PRR];
            int mask = 0;
            foreach (var (bit, domain) in PrrBits)
            {
                if (0 != (prr & (1 << bit)))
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

    private void UpdateClocks()
    {
        int prr = PrrMask;
        cpu.RegisterBlockMask = prr;
        cpu.SetFrozenDomains(prr | (cpu.Sleeping ? SleepMask(cpu.SleepMode) : 0));
    }

    private void EnterSleep()
    {
        int mode = cpu.SleepMode;
        bool bodOffAllowed = PowerDown == mode || PowerSave == mode || Standby == mode || ExtendedStandby == mode;
        BodDisabledInSleep = bodOffAllowed && cpu.Cycles < bodsUntil;
        long startup = mode switch
        {
            PowerDown or PowerSave => config.PowerDownStartupCycles,
            Standby or ExtendedStandby => config.StandbyStartupCycles,
            _ => 0,
        };
        if (BodDisabledInSleep)
        {
            startup = Math.Max(startup, (long)Math.Round(config.BodWakeUpSeconds * freqHz));
        }
        cpu.SleepStartupCycles = startup;
        UpdateClocks();
        if (Idle == mode || AdcNoiseReduction == mode)
        {
            adc?.StartSleepConversion();
        }
    }

    /// <summary>Clears PRR and MCUCR's BOD bits after a reset; every clock runs.</summary>
    public void Reset()
    {
        cpu.Data[config.PRR] = 0;
        bodseUntil = long.MinValue;
        bodsUntil = long.MinValue;
        BodDisabledInSleep = false;
        UpdateClocks();
    }
}
