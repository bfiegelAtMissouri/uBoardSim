// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A) and ATmega640/1280/1281/
// 2560/2561 datasheet (Atmel document 2549Q): memory sizes, "System and Reset Characteristics", and the register
// summaries.

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>A microcontroller: its memory sizes, its peripherals' configurations, and its reset characteristics.</summary>
public sealed record AvrChipConfig
{
    /// <summary>The part name, such as "ATmega328P".</summary>
    public required string Name { get; init; }

    public required int FlashBytes { get; init; }
    public required int SramBytes { get; init; }

    /// <summary>The data-space bytes below SRAM (see <see cref="Cpu.AvrCpu.RegisterSpace"/>).</summary>
    public required int RegisterSpace { get; init; }

    /// <summary>The GPIO ports, and the letter of each (the same order).</summary>
    public required IReadOnlyList<AvrPortConfig> Ports { get; init; }
    public required string PortLetters { get; init; }

    /// <summary>The timer/counters, Timer/Counter0 first.</summary>
    public required IReadOnlyList<AvrTimerConfig> Timers { get; init; }

    /// <summary>The index in <see cref="Timers"/> of the timer whose input capture unit the analog comparator feeds
    /// (Timer/Counter1).</summary>
    public int ComparatorCaptureTimer { get; init; } = 1;

    /// <summary>The USARTs, USART0 first.</summary>
    public required IReadOnlyList<AvrUsartConfig> Usarts { get; init; }

    public required AvrSpiConfig Spi { get; init; }
    public required AvrTwiConfig Twi { get; init; }
    public required AvrAdcConfig Adc { get; init; }
    public required AvrAnalogComparatorConfig Comparator { get; init; }
    public required AvrEepromConfig Eeprom { get; init; }
    public required AvrWatchdogConfig Watchdog { get; init; }
    public required AvrPowerManagementConfig PowerManagement { get; init; }
    public required AvrMcuControlConfig McuControl { get; init; }
    public required AvrSelfProgrammingConfig SelfProgramming { get; init; }

    /// <summary>The external memory interface, or null for a chip without one.</summary>
    public AvrExternalMemoryConfig? ExternalMemory { get; init; }

    /// <summary>The fuses a board uses when none are given.</summary>
    public required AvrFuses DefaultFuses { get; init; }

    /// <summary>The MCUSR address (the reset flags).</summary>
    public int MCUSR { get; init; } = 0x54;

    /// <summary>The typical power-on reset thresholds VPOT, rising and falling, in volts.</summary>
    public required double PowerOnRisingVolts { get; init; }
    public required double PowerOnFallingVolts { get; init; }
}

/// <summary>The supported microcontrollers.</summary>
public static class AvrChipConfigs
{
    /// <summary>The ATmega328P: 32 KB of flash, 2 KB of SRAM, 1 KB of EEPROM, ports B, C, and D.</summary>
    public static readonly AvrChipConfig Atmega328P = new()
    {
        Name = "ATmega328P",
        FlashBytes = 32 * 1024,
        SramBytes = 2 * 1024,
        RegisterSpace = 0x100,
        Ports = [AvrPortConfigs.PortB, AvrPortConfigs.PortC, AvrPortConfigs.PortD],
        PortLetters = "BCD",
        Timers = [AvrTimerConfigs.Timer0, AvrTimerConfigs.Timer1, AvrTimerConfigs.Timer2],
        Usarts = [AvrUsartConfigs.Usart0],
        Spi = AvrSpiConfigs.Spi0,
        Twi = AvrTwiConfigs.Twi,
        Adc = AvrAdcConfigs.Adc,
        Comparator = AvrAnalogComparatorConfigs.Comparator,
        Eeprom = AvrEepromConfigs.Eeprom,
        Watchdog = AvrWatchdogConfigs.Watchdog,
        PowerManagement = AvrPowerManagementConfigs.PowerManagement,
        McuControl = AvrMcuControlConfigs.Atmega328,
        SelfProgramming = AvrSelfProgrammingConfigs.SelfProgramming,
        DefaultFuses = new AvrFuses(),
        PowerOnRisingVolts = 1.5,
        PowerOnFallingVolts = 1.0,
    };

    /// <summary>
    /// The ATmega2560: 256 KB of flash, 8 KB of SRAM from 0x200, 4 KB of EEPROM, ports A to L. The power-on reset
    /// thresholds are those of the enhanced power-on reset (revision F and later: 1.4 V rising and 1.3 V falling).
    /// </summary>
    public static readonly AvrChipConfig Atmega2560 = new()
    {
        Name = "ATmega2560",
        FlashBytes = 256 * 1024,
        SramBytes = 8 * 1024,
        RegisterSpace = 0x200,
        Ports = Atmega2560Configs.Ports,
        PortLetters = "ABCDEFGHJKL",
        Timers = Atmega2560Configs.Timers,
        Usarts = Atmega2560Configs.Usarts,
        Spi = Atmega2560Configs.Spi,
        Twi = Atmega2560Configs.Twi,
        Adc = Atmega2560Configs.Adc,
        Comparator = Atmega2560Configs.Comparator,
        Eeprom = Atmega2560Configs.Eeprom,
        Watchdog = Atmega2560Configs.Watchdog,
        PowerManagement = Atmega2560Configs.PowerManagement,
        McuControl = AvrMcuControlConfigs.Atmega2560,
        SelfProgramming = Atmega2560Configs.SelfProgramming,
        ExternalMemory = Atmega2560Configs.ExternalMemory,
        DefaultFuses = AvrFuses.Atmega2560,
        PowerOnRisingVolts = 1.4,
        PowerOnFallingVolts = 1.3,
    };
}
