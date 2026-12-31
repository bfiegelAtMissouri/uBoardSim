// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A) and ATmega640/1280/1281/
// 2560/2561 datasheet (Atmel document 2549Q): memory sizes, "System and Reset Characteristics", and the register
// summaries; ATtiny25/45/85 datasheet (Atmel document 2586Q), the same sections.

using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>A microcontroller: its memory sizes, its peripherals' configurations, and its reset characteristics.</summary>
public sealed record AvrChipConfig
{
    /// <summary>Assembles <paramref name="source"/> for this chip: its flash size, its instructions, and the names
    /// #include &lt;avr/io.h&gt; gives. <paramref name="readFile"/> gives the files that the program includes.</summary>
    public AssemblyResult Assemble(string source, Func<string, string?>? readFile = null) =>
        AvrAssembler.Assemble(source, FlashBytes, Instructions, Name, DeviceNames, readFile);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, AvrDeviceNames?> KnownNames = new();

    /// <summary>The names of the chip's registers, bits, and vectors (Devices/*.names, from avr-libc); null if they are
    /// not kept.</summary>
    public AvrDeviceNames? DeviceNames => NamesOf(Name);

    /// <summary>The names of the registers, bits, and vectors of the chip with this name; null if they are not kept.</summary>
    internal static AvrDeviceNames? NamesOf(string chip) => KnownNames.GetOrAdd(chip, static name =>
    {
        using var stream = typeof(AvrChipConfig).Assembly.GetManifestResourceStream(name.ToLowerInvariant() + ".names");
        if (null == stream)
        {
            return null;
        }
        using var reader = new StreamReader(stream);
        return new AvrDeviceNames(reader.ReadToEnd());
    });

    /// <summary>The part name, such as "ATmega328P".</summary>
    public required string Name { get; init; }

    public required int FlashBytes { get; init; }
    public required int SramBytes { get; init; }

    /// <summary>The data-space bytes below SRAM (see <see cref="Cpu.AvrCpu.RegisterSpace"/>).</summary>
    public required int RegisterSpace { get; init; }

    /// <summary>The I/O registers that do not store all of their bits, by data address.</summary>
    public required IReadOnlyDictionary<int, AvrRegisterBits> RegisterBits { get; init; }

    /// <summary>True where the RESET pin's DDRx and PORTx bits store what is written though the pin is no port pin, as an
    /// ATmega328P measured (tools/measurements/m328_audit) against the datasheet, which has them read 0.</summary>
    public bool StoresResetPinBits { get; init; }

    /// <summary>The GPIO ports, and the letter of each (the same order).</summary>
    public required IReadOnlyList<AvrPortConfig> Ports { get; init; }
    public required string PortLetters { get; init; }

    /// <summary>The timer/counters, Timer/Counter0 first.</summary>
    public required IReadOnlyList<AvrTimerConfig> Timers { get; init; }

    /// <summary>The index in <see cref="Timers"/> of the timer whose input capture unit the analog comparator feeds
    /// (Timer/Counter1), or null for none.</summary>
    public int? ComparatorCaptureTimer { get; init; } = 1;

    /// <summary>GTCCR's prescaler reset bits, and which timers each prescaler clocks.</summary>
    public AvrPrescalerResetConfig PrescalerReset { get; init; } = AvrPrescalerResetConfigs.Atmega328;

    /// <summary>The ATtiny25/45/85's Timer/Counter1, which is not like the other timers; null for other parts.</summary>
    public AvrTinyTimer1Config? TinyTimer1 { get; init; }

    /// <summary>The USARTs, USART0 first; none on the ATtiny25/45/85.</summary>
    public required IReadOnlyList<AvrUsartConfig> Usarts { get; init; }

    /// <summary>The SPI and the TWI, or null for a part without them (the ATtiny parts, which have the USI instead).</summary>
    public AvrSpiConfig? Spi { get; init; }
    public AvrTwiConfig? Twi { get; init; }
    /// <summary>The USI of the ATtiny parts, or null for none.</summary>
    public AvrUsiConfig? Usi { get; init; }
    /// <summary>The ADC, or null for a part without one (the ATtiny2313A/4313).</summary>
    public AvrAdcConfig? Adc { get; init; }
    public required AvrAnalogComparatorConfig Comparator { get; init; }
    public required AvrEepromConfig Eeprom { get; init; }
    public required AvrWatchdogConfig Watchdog { get; init; }
    public required AvrPowerManagementConfig PowerManagement { get; init; }
    public required AvrMcuControlConfig McuControl { get; init; }
    /// <summary>Self-programming (SPM), or null where it is not simulated (the ATtiny25/45/85).</summary>
    public AvrSelfProgrammingConfig? SelfProgramming { get; init; }

    /// <summary>
    /// The clock source that the fuses select (CKSEL, SUT, CKDIV8, CKOUT), with its start-up times; null for a chip
    /// whose fuses do not choose its clock yet, which runs at the board's frequency.
    /// </summary>
    public Func<AvrFuses, AvrClockSource>? ClockSources { get; init; }

    /// <summary>The port pins of XTAL1 and XTAL2, and of CLKO; null for none.</summary>
    public AvrClockPins? ClockPins { get; init; }

    /// <summary>The port pin of RESET, which is a port pin only with RSTDISBL programmed; null for a chip whose RESET
    /// is not a port pin (the ATmega2560).</summary>
    public AvrPortPin? ResetPin { get; init; }

    /// <summary>True when CLKO outputs the clock during reset too (the ATmega328P family); false when it does not (the
    /// ATtiny25/45/85).</summary>
    public bool ClockOutputInReset { get; init; } = true;

    /// <summary>Serial programming (ISP) through RESET, MOSI, MISO, and SCK; null where it is not simulated.</summary>
    public AvrSerialProgrammingConfig? SerialProgramming { get; init; }

    /// <summary>OCDR's data address, on a part with JTAG on-chip debugging (the ATmega2560: 0x51); null for none.</summary>
    public int? Ocdr { get; init; }

    /// <summary>CLKPR, the clock prescaler register.</summary>
    public AvrClockConfig Clock { get; init; } = AvrClockConfigs.Clock;

    /// <summary>OSCCAL, which a reset loads with the calibration byte, and the calibrated RC oscillator's frequency at
    /// each value where it was measured; null where OSCCAL is not simulated (the ATtiny parts: plain storage).</summary>
    public AvrOscillatorCalibrationConfig? OscillatorCalibration { get; init; }

    /// <summary>The external memory interface, or null for a chip without one.</summary>
    public AvrExternalMemoryConfig? ExternalMemory { get; init; }

    /// <summary>The fuses a board uses when none are given.</summary>
    public required AvrFuses DefaultFuses { get; init; }

    /// <summary>The MCUSR address (the reset flags).</summary>
    public int MCUSR { get; init; } = 0x54;

    /// <summary>The delay of the reset time-out besides its 14 CK, in milliseconds: 65 with an Arduino board's fuses
    /// (a crystal or resonator, SUT1:0 = 11), 64 with the internal RC oscillator's default start-up time.</summary>
    public double ResetDelayMilliseconds { get; init; } = 65;

    /// <summary>True for one-word interrupt vectors with the ATmega328P's two-word vector addresses (the ATmega48PA and
    /// ATmega88PA); see <see cref="Cpu.AvrCpu.HalveVectorAddresses"/>.</summary>
    public bool HalveVectorAddresses { get; init; }

    /// <summary>What the chip does with reserved opcodes and the instructions of other cores, where it was measured (the
    /// ATmega328P and ATmega2560, and the ATtiny24/44/84 from an ATtiny84A); see <see cref="Cpu.AvrUndefinedOpcodes"/>.</summary>
    public AvrUndefinedOpcodes UndefinedOpcodes { get; init; }

    /// <summary>The period at which the data space repeats past its end, as measured (the ATtiny2313A: 0x100, the ATtiny84A and ATtiny85: 0x400), or 0
    /// where that was not measured; see <see cref="Cpu.AvrCpu.DataSpaceRepeat"/>.</summary>
    public int DataSpaceRepeat { get; init; }

    /// <summary>
    /// The data address of DWDR, the debugWIRE data register, on a chip where it was measured without a debugger (the
    /// ATmega328P, I/O 0x31): it reads 0xFF and ignores writes, as the datasheet's "can not be used as a general purpose
    /// register" implies and an Arduino Uno measured (tools/measurements/v2_timers); the ATtiny85, I/O 0x22, does the same
    /// (tools/measurements/t85_audit) and is taken for the ATtiny25 and 45, and the ATtiny84A, I/O 0x27, does the same
    /// (tools/measurements/g19_attiny) and is taken for the ATtiny24 and 44; 0 leaves it plain storage.
    /// </summary>
    public int DebugWireDataRegister { get; init; }

    /// <summary>The instructions the chip has beyond the core set: the ATmega328P's by default.</summary>
    public AvrInstructionGroups Instructions { get; init; } = AvrInstructionGroups.Avr5;

    /// <summary>False for a chip whose data space ends at or below 0xFF (the ATtiny25, ATtiny24, and ATtiny2313A): its
    /// stack pointer is SPL alone, and SPH, which does not exist, reads 0 and ignores writes.</summary>
    public bool HasSph => 0x100 < RegisterSpace + SramBytes;

    /// <summary>The typical power-on reset thresholds VPOT, rising and falling, in volts.</summary>
    public required double PowerOnRisingVolts { get; init; }
    public required double PowerOnFallingVolts { get; init; }
}

/// <summary>A port pin: the PORTx address of its port, and its bit.</summary>
public sealed record AvrPortPin(int Port, int Pin);

/// <summary>The port pins of XTAL1 and XTAL2, which the crystal oscillator or an external clock takes from their ports,
/// and of CLKO, the clock output.</summary>
public sealed record AvrClockPins(AvrPortPin? Xtal1, AvrPortPin? Xtal2, AvrPortPin ClockOutput);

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
        RegisterBits = AvrRegisterBitsConfigs.Atmega328P,
        StoresResetPinBits = true,
        Ports = [AvrPortConfigs.PortB, AvrPortConfigs.PortC, AvrPortConfigs.PortD],
        PortLetters = "BCD",
        Timers = [AvrTimerConfigs.Timer0, AvrTimerConfigs.Timer1, AvrTimerConfigs.Timer2],
        ClockSources = fuses => AvrClockSource.AtmegaX8(fuses.Low, fuses.ResetDisabled),
        ClockPins = new(new(AvrPortConfigs.PortB.PORT, 6), new(AvrPortConfigs.PortB.PORT, 7),
            new(AvrPortConfigs.PortB.PORT, 0)),
        ResetPin = new(AvrPortConfigs.PortC.PORT, 6),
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
        SerialProgramming = new()
        {
            Mosi = new(AvrPortConfigs.PortB.PORT, 3), Miso = new(AvrPortConfigs.PortB.PORT, 4),
            Sck = new(AvrPortConfigs.PortB.PORT, 5), FlashPageWords = 64,
        },
        OscillatorCalibration = AvrOscillatorCalibrationConfigs.Atmega328P,
        // The calibration byte of the ATmega328P that measured OSCCAL (tools/measurements/g6_osccal).
        DefaultFuses = new AvrFuses { Calibration = 0xB5 },
        UndefinedOpcodes = AvrUndefinedOpcodes.AsAtmega,
        DebugWireDataRegister = 0x51,
        PowerOnRisingVolts = 1.5,
        PowerOnFallingVolts = 1.0,
    };

    /// <summary>The ATmega168PA: 16 KB of flash, 1 KB of SRAM, 512 bytes of EEPROM, and the ATmega328P's peripherals;
    /// 64-word pages and a 1024-word no-read-while-write section.</summary>
    public static readonly AvrChipConfig Atmega168 = AtmegaX8("ATmega168PA", 16 * 1024, 1024, 512, 64);

    /// <summary>The ATmega88PA: 8 KB of flash, 1 KB of SRAM, 512 bytes of EEPROM, one-word interrupt vectors, 32-word
    /// pages.</summary>
    public static readonly AvrChipConfig Atmega88 = AtmegaX8("ATmega88PA", 8 * 1024, 1024, 512, 32);

    /// <summary>The ATmega48PA: 4 KB of flash, 512 bytes of SRAM, 256 bytes of EEPROM, one-word interrupt vectors, and
    /// no boot loader section (so no IVSEL). Its self-programming (SPM from anywhere, with SELFPRGEN) is not
    /// simulated.</summary>
    public static readonly AvrChipConfig Atmega48 = AtmegaX8("ATmega48PA", 4 * 1024, 512, 256, 32);

    /// <summary>
    /// The original ATmega48 (without the PA suffix): the ATmega48PA without BODS and BODSE in MCUCR, so the brown-out
    /// detector cannot be turned off for a sleep, and with the signature 0x1E 0x92 0x05. Its stronger low-frequency
    /// crystal driver (Atmel application note AVR512) makes no difference to the simulation.
    /// </summary>
    public static readonly AvrChipConfig Atmega48Original = Atmega48 with
    {
        Name = "ATmega48",
        McuControl = Atmega48.McuControl with { HasBods = false },
        DefaultFuses = Atmega48.DefaultFuses with { Signature = [0x1E, 0x92, 0x05] },
    };

    /// <summary>
    /// An ATmega48PA, ATmega88PA, or ATmega168PA: the ATmega328P with less memory, BODLEVEL in the high fuse, BOOTSZ and
    /// BOOTRST in the extended fuse, and on the ATmega48PA and ATmega88PA one-word interrupt vectors.
    /// </summary>
    private static AvrChipConfig AtmegaX8(string name, int flashBytes, int sramBytes, int eepromBytes, int pageWords)
    {
        bool tiny = 4096 == flashBytes;
        return Atmega328P with
        {
            Name = name,
            FlashBytes = flashBytes,
            SramBytes = sramBytes,
            Eeprom = AvrEepromConfigs.Eeprom with { Size = eepromBytes },
            HalveVectorAddresses = 16 * 1024 > flashBytes,
            UndefinedOpcodes = AvrUndefinedOpcodes.Unmeasured, // measured on the ATmega328P only
            DebugWireDataRegister = 0,
            OscillatorCalibration = AvrOscillatorCalibrationConfigs.Unmeasured,
            Instructions = 16 * 1024 > flashBytes ? AvrInstructionGroups.Avr4 : AvrInstructionGroups.Avr5,
            McuControl = tiny ? AvrMcuControlConfigs.Atmega328 with { HasIvsel = false } : AvrMcuControlConfigs.Atmega328,
            // The ATmega48PA has no boot loader section: SPM runs from anywhere and halts the CPU.
            SelfProgramming = AvrSelfProgrammingConfigs.SelfProgramming with
            {
                PageWords = pageWords,
                NrwwStartWord = tiny ? 0 : flashBytes / 2 - 1024,
                HasBootSection = !tiny,
                RequiresSelfprgen = tiny,
                ClearsBuffer = !tiny,
                LockBitsWritable = !tiny,
            },
            SerialProgramming = Atmega328P.SerialProgramming! with { FlashPageWords = pageWords },
            DefaultFuses = AvrFuses.AtmegaX8(flashBytes),
        };
    }

    /// <summary>
    /// The ATmega2560: 256 KB of flash, 8 KB of SRAM from 0x200, 4 KB of EEPROM, ports A to L. The fuses choose the
    /// clock (<see cref="AvrClockSource.Atmega2560"/>); XTAL1 and XTAL2 are not port pins, and CLKO is PE7. The power-on reset
    /// thresholds are those of the enhanced power-on reset (revision F and later: 1.4 V rising and 1.3 V falling).
    /// </summary>
    public static readonly AvrChipConfig Atmega2560 = new()
    {
        Name = "ATmega2560",
        FlashBytes = 256 * 1024,
        SramBytes = 8 * 1024,
        RegisterSpace = 0x200,
        RegisterBits = AvrRegisterBitsConfigs.Atmega2560,
        Ports = Atmega2560Configs.Ports,
        PortLetters = "ABCDEFGHJKL",
        Timers = Atmega2560Configs.Timers,
        PrescalerReset = AvrPrescalerResetConfigs.Atmega2560,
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
        ClockSources = fuses => AvrClockSource.Atmega2560(fuses.Low),
        Ocdr = 0x51,
        OscillatorCalibration = AvrOscillatorCalibrationConfigs.Unmeasured,
        // The 100-pin package's serial programming pins: PDI is PB2, PDO PB3, and SCK PB1.
        SerialProgramming = new()
        {
            Mosi = new(Atmega2560Configs.PortB.PORT, 2), Miso = new(Atmega2560Configs.PortB.PORT, 3),
            Sck = new(Atmega2560Configs.PortB.PORT, 1), FlashPageWords = 128, EepromPageBytes = 8,
            EepromSeconds = 9.0e-3,
        },
        ClockPins = new(null, null, new(Atmega2560Configs.PortE.PORT, 7)),
        DefaultFuses = AvrFuses.Atmega2560,
        Instructions = AvrInstructionGroups.Avr6,
        UndefinedOpcodes = AvrUndefinedOpcodes.AsAtmega,
        PowerOnRisingVolts = 1.4,
        PowerOnFallingVolts = 1.3,
    };

    /// <summary>The ATtiny85: 8 KB of flash, 512 bytes of SRAM, 512 bytes of EEPROM, port B (PB0 to PB5).</summary>
    public static readonly AvrChipConfig Attiny85 = AttinyX5("ATtiny85", 8 * 1024, 512, [0x1E, 0x93, 0x0B]);

    /// <summary>The ATtiny45: 4 KB of flash, 256 bytes of SRAM, 256 bytes of EEPROM.</summary>
    public static readonly AvrChipConfig Attiny45 = AttinyX5("ATtiny45", 4 * 1024, 256, [0x1E, 0x92, 0x06]);

    /// <summary>The ATtiny25: 2 KB of flash, 128 bytes of SRAM, 128 bytes of EEPROM.</summary>
    public static readonly AvrChipConfig Attiny25 = AttinyX5("ATtiny25", 2 * 1024, 128, [0x1E, 0x91, 0x08]);

    /// <summary>
    /// An ATtiny25, ATtiny45, or ATtiny85, which differ only in their memory sizes. SRAM starts at 0x60. The fuses
    /// choose the clock (<see cref="AvrClockSource.AttinyX5"/>): XTAL1 is PB3, and XTAL2 and CLKO are PB4. The power-on
    /// reset thresholds are the typical values of the enhanced power-on reset (1.4 V rising, 1.3 V falling). DWDR, the
    /// registers' bits, and the data space's repeating are as an ATtiny85 measured them (tools/measurements/t85_audit), and so is SPM with RFLB, which writes the lock bits
    /// (tools/measurements/g11_lockbits).
    /// </summary>
    private static AvrChipConfig AttinyX5(string name, int flashBytes, int sramAndEepromBytes, IReadOnlyList<byte> signature) => new()
    {
        Name = name,
        Instructions = AvrInstructionGroups.None,
        DebugWireDataRegister = 0x42, // I/O 0x22
        FlashBytes = flashBytes,
        SramBytes = sramAndEepromBytes,
        RegisterSpace = 0x60,
        RegisterBits = AvrRegisterBitsConfigs.AttinyX5,
        DataSpaceRepeat = (int)System.Numerics.BitOperations.RoundUpToPowerOf2(0x60 + (uint)sramAndEepromBytes),
        Ports = [AttinyX5Configs.PortB],
        PortLetters = "B",
        Timers = [AttinyX5Configs.Timer0],
        PrescalerReset = AvrPrescalerResetConfigs.AttinyX5,
        ComparatorCaptureTimer = null,
        TinyTimer1 = AvrTinyTimer1Configs.Attiny85,
        Usarts = [],
        Usi = AttinyX5Configs.Usi,
        Adc = AttinyX5Configs.Adc,
        Comparator = AttinyX5Configs.Comparator,
        Eeprom = AttinyX5Configs.Eeprom(sramAndEepromBytes),
        Watchdog = AttinyX5Configs.Watchdog,
        PowerManagement = AttinyX5Configs.PowerManagement,
        McuControl = AvrMcuControlConfigs.Attiny85,
        Clock = AttinyX5Configs.Clock,
        ClockSources = fuses => AvrClockSource.AttinyX5(fuses.Low, fuses.ResetDisabled),
        ClockPins = new(new(AttinyX5Configs.PortB.PORT, 3), new(AttinyX5Configs.PortB.PORT, 4),
            new(AttinyX5Configs.PortB.PORT, 4)),
        ResetPin = new(AttinyX5Configs.PortB.PORT, 5),
        SelfProgramming = AvrSelfProgrammingConfigs.Attiny(2048 == flashBytes ? 16 : 32, secondCalibration: true) with
        {
            LockBitsWritable = true,
            LpmReadsLb2WithLb1 = true,
            StoresBit7 = true,
        },
        SerialProgramming = new()
        {
            Mosi = new(AttinyX5Configs.PortB.PORT, 0), Miso = new(AttinyX5Configs.PortB.PORT, 1),
            Sck = new(AttinyX5Configs.PortB.PORT, 2), FlashPageWords = 2048 == flashBytes ? 16 : 32,
            EepromSeconds = 4.0e-3,
        },
        ClockOutputInReset = false,
        DefaultFuses = AvrFuses.Attiny(flashBytes, signature),
        ResetDelayMilliseconds = 64,
        PowerOnRisingVolts = 1.4,
        PowerOnFallingVolts = 1.3,
    };

    /// <summary>The ATtiny84: 8 KB of flash, 512 bytes of SRAM, 512 bytes of EEPROM, ports A (PA0 to PA7) and B (PB0
    /// to PB3).</summary>
    public static readonly AvrChipConfig Attiny84 = AttinyX4("ATtiny84", 8 * 1024, 512, [0x1E, 0x93, 0x0C]);

    /// <summary>The ATtiny44: 4 KB of flash, 256 bytes of SRAM, 256 bytes of EEPROM.</summary>
    public static readonly AvrChipConfig Attiny44 = AttinyX4("ATtiny44", 4 * 1024, 256, [0x1E, 0x92, 0x07]);

    /// <summary>The ATtiny24: 2 KB of flash, 128 bytes of SRAM, 128 bytes of EEPROM.</summary>
    public static readonly AvrChipConfig Attiny24 = AttinyX4("ATtiny24", 2 * 1024, 128, [0x1E, 0x91, 0x0B]);

    /// <summary>
    /// An ATtiny24, ATtiny44, or ATtiny84 (or an A version, with the same registers), which differ only in their memory
    /// sizes. SRAM starts at 0x60. The fuses choose the clock (<see cref="AvrClockSource.AttinyX4"/>): XTAL1 is PB0,
    /// XTAL2 PB1, and CLKO PB2. The power-on reset thresholds are the typical values of the ATtiny24A/44A/84A's
    /// (1.4 V rising, 1.3 V falling). The undefined opcodes and DWDR are as an ATtiny84A measured them
    /// (tools/measurements/g19_attiny), and the registers' bits and the data space's repeating (tools/measurements/t84_audit):
    /// the three share a core and differ only in memory.
    /// </summary>
    private static AvrChipConfig AttinyX4(string name, int flashBytes, int sramAndEepromBytes,
        IReadOnlyList<byte> signature) => new()
    {
        Name = name,
        Instructions = AvrInstructionGroups.None,
        UndefinedOpcodes = AvrUndefinedOpcodes.AsAttiny,
        DebugWireDataRegister = 0x47, // I/O 0x27
        FlashBytes = flashBytes,
        SramBytes = sramAndEepromBytes,
        RegisterSpace = 0x60,
        RegisterBits = AvrRegisterBitsConfigs.AttinyX4,
        DataSpaceRepeat = (int)System.Numerics.BitOperations.RoundUpToPowerOf2(0x60 + (uint)sramAndEepromBytes),
        Ports = [AttinyX4Configs.PortA, AttinyX4Configs.PortB],
        PortLetters = "AB",
        Timers = [AttinyX4Configs.Timer0, AttinyX4Configs.Timer1],
        PrescalerReset = AvrPrescalerResetConfigs.AttinyX4,
        Usarts = [],
        Usi = AttinyX4Configs.Usi,
        Adc = AttinyX4Configs.Adc,
        Comparator = AttinyX4Configs.Comparator,
        Eeprom = AttinyX4Configs.Eeprom(sramAndEepromBytes),
        Watchdog = AttinyX4Configs.Watchdog,
        PowerManagement = AttinyX4Configs.PowerManagement,
        McuControl = AvrMcuControlConfigs.Attiny85,
        Clock = AttinyX5Configs.Clock,
        ClockSources = fuses => AvrClockSource.AttinyX4(fuses.Low, fuses.ResetDisabled),
        ClockPins = new(new(AttinyX4Configs.PortB.PORT, 0), new(AttinyX4Configs.PortB.PORT, 1),
            new(AttinyX4Configs.PortB.PORT, 2)),
        ResetPin = new(AttinyX4Configs.PortB.PORT, 3),
        SelfProgramming = AvrSelfProgrammingConfigs.Attiny(2048 == flashBytes ? 16 : 32) with { StoresBit7 = true },
        SerialProgramming = new()
        {
            Mosi = new(AttinyX4Configs.PortA.PORT, 6), Miso = new(AttinyX4Configs.PortA.PORT, 5),
            Sck = new(AttinyX4Configs.PortA.PORT, 4), FlashPageWords = 2048 == flashBytes ? 16 : 32,
            EepromSeconds = 4.0e-3,
        },
        ClockOutputInReset = false,
        DefaultFuses = AvrFuses.Attiny(flashBytes, signature),
        ResetDelayMilliseconds = 64,
        PowerOnRisingVolts = 1.4,
        PowerOnFallingVolts = 1.3,
    };

    /// <summary>The ATtiny4313: 4 KB of flash, 256 bytes of SRAM, 256 bytes of EEPROM, ports A (PA0 to PA2), B (PB0 to
    /// PB7), and D (PD0 to PD6).</summary>
    public static readonly AvrChipConfig Attiny4313 = AttinyX313("ATtiny4313", 4 * 1024, 256, [0x1E, 0x92, 0x0D]);

    /// <summary>The ATtiny2313A: 2 KB of flash, 128 bytes of SRAM, 128 bytes of EEPROM. Past the data space's end
    /// (0xDF), 0xE0 to 0xFF repeat SRAM from 0x60, and the whole 256 bytes repeat from 0x100, as an ATtiny2313A
    /// measured (tools/measurements/t2313_audit).</summary>
    public static readonly AvrChipConfig Attiny2313 = AttinyX313("ATtiny2313A", 2 * 1024, 128, [0x1E, 0x91, 0x0A]) with
    {
        DataSpaceRepeat = 0x100,
    };

    /// <summary>
    /// An ATtiny2313A or ATtiny4313, which differ only in their memory sizes. SRAM starts at 0x60. The fuses choose the
    /// clock (<see cref="AvrClockSource.AttinyX313"/>): XTAL1 is PA0, XTAL2 PA1, and CLKO PD2. The power-on reset
    /// thresholds are taken as the other ATtiny chips' typical values (1.4 V rising, 1.3 V falling). Undefined opcodes
    /// and DWDR, which the datasheet gives no address, are as an ATtiny2313A measured them
    /// (tools/measurements/g19_attiny2313a), and so are OSCCAL, the calibration bytes (that chip's), the EEPROM and
    /// SPM programming times, and SPM with RFLB, which writes the lock bits (tools/measurements/t2313_audit).
    /// </summary>
    private static AvrChipConfig AttinyX313(string name, int flashBytes, int sramAndEepromBytes,
        IReadOnlyList<byte> signature) => new()
    {
        Name = name,
        Instructions = AvrInstructionGroups.None,
        UndefinedOpcodes = AvrUndefinedOpcodes.AsAttiny,
        DebugWireDataRegister = 0x47, // I/O 0x27
        FlashBytes = flashBytes,
        SramBytes = sramAndEepromBytes,
        RegisterSpace = 0x60,
        RegisterBits = AvrRegisterBitsConfigs.AttinyX313,
        Ports = [AttinyX313Configs.PortA, AttinyX313Configs.PortB, AttinyX313Configs.PortD],
        PortLetters = "ABD",
        Timers = [AttinyX313Configs.Timer0, AttinyX313Configs.Timer1],
        PrescalerReset = AvrPrescalerResetConfigs.AttinyX313,
        Usarts = [AttinyX313Configs.Usart],
        Usi = AttinyX313Configs.Usi,
        Comparator = AttinyX313Configs.Comparator,
        Eeprom = AttinyX313Configs.Eeprom(sramAndEepromBytes),
        Watchdog = AttinyX313Configs.Watchdog,
        PowerManagement = AttinyX313Configs.PowerManagement,
        McuControl = AttinyX313Configs.McuControl,
        Clock = AttinyX5Configs.Clock,
        ClockSources = fuses => AvrClockSource.AttinyX313(fuses.Low, fuses.ResetDisabled),
        ClockPins = new(new(AttinyX313Configs.PortA.PORT, 0), new(AttinyX313Configs.PortA.PORT, 1),
            new(AttinyX313Configs.PortD.PORT, 2)),
        ResetPin = new(AttinyX313Configs.PortA.PORT, 2),
        OscillatorCalibration = AvrOscillatorCalibrationConfigs.AttinyX313,
        SelfProgramming = AvrSelfProgrammingConfigs.Attiny(2048 == flashBytes ? 16 : 32, secondCalibration: true) with
        {
            ProgrammingSeconds = 4.271e-3, // 34168 cycles of the 8 MHz oscillator
            LockBitsWritable = true,
            LpmReadsLb2WithLb1 = true,
            StoresBit7 = true,
        },
        SerialProgramming = new()
        {
            Mosi = new(AttinyX313Configs.PortB.PORT, 5), Miso = new(AttinyX313Configs.PortB.PORT, 6),
            Sck = new(AttinyX313Configs.PortB.PORT, 7), FlashPageWords = 2048 == flashBytes ? 16 : 32,
            EepromSeconds = 4.0e-3, EesaveBit = 6,
        },
        ClockOutputInReset = false,
        DefaultFuses = AvrFuses.Attiny(flashBytes, signature, 0xE4, 1, 0, 7) with
        {
            Calibration = 0x61,
            SecondCalibration = 0x64,
        },
        ResetDelayMilliseconds = 64,
        PowerOnRisingVolts = 1.4,
        PowerOnFallingVolts = 1.3,
    };
}
