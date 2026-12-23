// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A) and ATmega640/1280/1281/
// 2560/2561 datasheet (Atmel document 2549Q), sections "Resetting the AVR", "Register Summary", and "Sleep Modes".

using UBoardSim.Components;
using UBoardSim.Avr;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>A header pin of a board: its name, and the port letter and bit of the microcontroller pin.</summary>
public readonly record struct AvrHeaderPin(string Name, char Port, int Bit);

/// <summary>
/// A board built on an AVR microcontroller: the chip with all of its simulated peripherals connected, the board's
/// header pins, the power-on reset and brown-out detector, and a run loop. Parts connect through <see cref="IBoard"/>:
/// the header pins, the SPI bus, the I2C bus, and the RESET line. The program starts at address 0, or at the boot
/// loader section with BOOTRST programmed; no boot loader is included, but one loaded into the boot loader section runs
/// and can program the flash with SPM. Header pins are numbered as the Arduino core numbers them; the analog pins
/// A0, A1, and so on are the ADC inputs of the same number.
/// </summary>
public abstract class AvrBoard : IBoard, IAvrDebugTarget
{
    // MCUSR reset flags
    private const byte PORF = 0x01, EXTRF = 0x02, BORF = 0x04;

    // Brown-out characteristics (datasheet "Electrical Characteristics"; the same on both parts)
    private const double BrownOutHysteresisVolts = 0.05;
    private const double BrownOutMinimumSeconds = 2e-6;

    // Reset values that are not 0
    private const byte UCSRC_RESET = 0x06, TWAR_RESET = 0xFE;

    /// <summary>The microcontroller.</summary>
    public AvrChipConfig Chip { get; }

    /// <summary>The CPU clock frequency in hertz after a reset: the clock source's, divided by 8 when CKDIV8 is
    /// programmed.</summary>
    public long CpuFrequencyHz { get; private set; }

    /// <summary>Serial programming (ISP) through RESET, MOSI, MISO, and SCK; null where it is not simulated.</summary>
    public AvrSerialProgramming? SerialProgramming { get; }

    /// <summary>A debugger's control of execution: breakpoints, steps, watchpoints, and halting.</summary>
    public UBoardSim.Debug.CoreExecutionControl Execution { get; }

    /// <summary>The CPU clock frequency now, after CLKPR: what the peripherals time themselves by.</summary>
    private double CurrentClockHz() => Clock.Frequency;

    /// <summary>
    /// The CPU clock as the EEPROM's write timer counts it: the calibrated RC oscillator times EEPROM writes, so on a
    /// chip whose OSCCAL curve was measured, an OSCCAL away from the calibration byte changes a write's time by the
    /// oscillator's change, and not by the CPU clock's. An ATtiny2313A took the same CPU cycles for a write with OSCCAL
    /// 0x20 below its calibration byte (tools/measurements/t2313_audit).
    /// </summary>
    private double EepromClockHz()
    {
        if (Chip.OscillatorCalibration is not { } calibration)
        {
            return Clock.Frequency;
        }
        double nominalHz = ClockSource is { Kind: AvrClockSourceKind.CalibratedRc, OscillatorHz: { } rcHz } ? rcHz : 8e6;
        if (!calibration.Measured(nominalHz))
        {
            return Clock.Frequency;
        }
        return Clock.Frequency * nominalHz / calibration.FrequencyHz(Io[calibration.OSCCAL].Value, Fuses, nominalHz);
    }

    /// <summary>The frequency of the clock source (the oscillator, crystal, or external clock), in hertz.</summary>
    public long SourceFrequencyHz { get; private set; }

    /// <summary>The clock source that the fuses select, or null for a chip whose fuses do not choose its clock.</summary>
    public AvrClockSource? ClockSource { get; private set; }

    /// <summary>
    /// The reset time-out, the cycles the chip stays in reset after the reset source ends (a power-on, the reset
    /// button, a watchdog reset, or the supply rising past the power-on or brown-out threshold): 19 CK + 65 ms with
    /// the fuses of the ATmega328P boards (CKSEL3:0 = 1111, SUT1:0 = 11).
    /// </summary>
    public long ResetTimeout { get; private set; }

    public AvrCpu Cpu { get; }

    /// <summary>The chip's data space: its I/O registers and SRAM.</summary>
    public AvrDataSpace Io { get; }

    /// <summary>The GPIO ports, in the order of <see cref="AvrChipConfig.PortLetters"/>.</summary>
    public IReadOnlyList<AvrIoPort> Ports { get; }

    /// <summary>The timer/counters, Timer/Counter0 first.</summary>
    public IReadOnlyList<AvrTimer> Timers { get; }

    /// <summary>The USARTs, USART0 first.</summary>
    public IReadOnlyList<AvrUsart> Usarts { get; }

    /// <summary>The SPI and the TWI, or null on a chip without them (the ATtiny25/45/85).</summary>
    public AvrSpi? Spi { get; }
    public AvrTwi? Twi { get; }

    /// <summary>The ATtiny parts' Universal Serial Interface, or null for a chip without one.</summary>
    public AvrUsi? Usi { get; }

    /// <summary>The ADC, or null on a chip without one (the ATtiny2313A/4313).</summary>
    public AvrAdc? Adc { get; }
    public AvrAnalogComparator Comparator { get; }
    public AvrPowerManagement PowerManagement { get; }
    public AvrMcuControl McuControl { get; }

    /// <summary>Self-programming (SPM), or null where it is not simulated (the ATtiny25/45/85).</summary>
    public AvrSelfProgramming? SelfProgramming { get; }

    /// <summary>The ATtiny25/45/85's Timer/Counter1, or null on other chips.</summary>
    public AvrTinyTimer1? TinyTimer1 { get; }

    /// <summary>GTCCR's prescaler resets (PSRSYNC, PSRASY, PSR10, PSR0) and TSM.</summary>
    public AvrPrescalerReset PrescalerReset { get; }

    /// <summary>The external memory interface (the ATmega2560's), or null for a chip without one. Its
    /// <see cref="AvrExternalMemory.Memory"/> is the memory on the bus.</summary>
    public AvrExternalMemory? ExternalMemory { get; }

    /// <summary>The fuses and lock bits the chip runs with: its own, then what serial programming wrote, from the
    /// moment the chip left serial programming.</summary>
    public AvrFuses Fuses { get; private set; }

    /// <summary>The crystal's or external clock's frequency, in hertz, for a clock source that is not an internal
    /// oscillator.</summary>
    private readonly long externalClockHz;
    public AvrEeprom Eeprom { get; }
    public IEepromBackend EepromBackend { get; }
    public AvrClock Clock { get; }
    public AvrWatchdog Watchdog { get; }

    /// <summary>The SPI peripheral as a bus for SPI devices, or null on a chip without one.</summary>
    public AvrSpiBus? SpiBus { get; }

    /// <summary>The TWI peripheral as a bus for I2C devices, or null on a chip without one.</summary>
    public AvrI2cBus? I2cBus { get; }

    public abstract string Name { get; }

    /// <summary>The supply and logic voltage: 5 V on an Uno, a Nano, and a Mega, 3.3 V on a Fio.</summary>
    public double LogicVolts { get; }

    public IReadOnlyList<string> PinNames { get; }

    public DigitalSignal ResetLine { get; } = new(true);

    ISpiBus IBoard.Spi => (ISpiBus?)SpiBus ?? UnconnectedBus.Instance;

    II2cBus IBoard.I2c => (II2cBus?)I2cBus ?? UnconnectedBus.Instance;

    /// <summary>The bus of a chip without the peripheral: a device added to it never takes part in a transfer.</summary>
    private sealed class UnconnectedBus : ISpiBus, II2cBus
    {
        public static readonly UnconnectedBus Instance = new();

        public void AddDevice(ISpiDevice device)
        {
        }

        public void RemoveDevice(ISpiDevice device)
        {
        }

        public void AddDevice(II2cDevice device)
        {
        }

        public void RemoveDevice(II2cDevice device)
        {
        }
    }

    /// <summary>The number of header pins.</summary>
    public int HeaderPinCount => pins.Length;

    /// <summary>The Arduino pin number of A0; the analog pins follow it.</summary>
    public int AnalogPinBase { get; }

    /// <summary>The number of analog inputs, A0 and up, one for each ADC input: on a board, the header pins that are
    /// also digital pins, then the analog-only inputs (A6 and A7 on a Nano or a Fio).</summary>
    public int AnalogPinCount { get; }

    /// <summary>The analog inputs that are not header pins: A6 and A7 on a Nano, A0 (ADC0, on the RESET pin) on an
    /// ATtiny85.</summary>
    public IReadOnlyList<string> AnalogOnlyInputs { get; }

    /// <summary>The number of analog pins that are also digital pins (A0 to A5 on a Nano).</summary>
    public int DigitalAnalogPinCount { get; }

    private readonly AvrHeaderPin[] headerPins;
    private readonly AvrDigitalPin[] pins;
    private readonly Dictionary<string, AvrDigitalPin> pinsByName;
    // The header pin of each ADC input, or null for an analog-only input.
    private readonly AvrDigitalPin?[] channelPins;
    // The header pins of AIN0 and AIN1, or null for one that is not on a header (AIN0, PE2, on the Mega).
    private readonly string? ain0PinName;
    private readonly string? ain1PinName;

    /// <param name="chip">The microcontroller.</param>
    /// <param name="frequencyHz">The CPU clock frequency.</param>
    /// <param name="headerPins">The header pins, by Arduino pin number: D0 and up, then A0 and up.</param>
    /// <param name="i2cPullUpResistors">True when the board has pull-up resistors on SDA and SCL.</param>
    /// <param name="eepromBackend">The EEPROM contents; null for a new, erased EEPROM.</param>
    /// <param name="fuses">The fuses and lock bits; null for the chip's <see cref="AvrChipConfig.DefaultFuses"/>.</param>
    /// <param name="logicVolts">The supply voltage, which is also the logic level, AVCC, and AREF.</param>
    /// <param name="analogOnlyInputs">The analog inputs after the analog header pins that are not digital pins (the
    /// ATmega328P's ADC6 and ADC7 on a Nano or a Fio).</param>
    /// <param name="analogChannelPins">For a chip whose analog inputs are not header pins named A0 and up: the header
    /// pin of each ADC input, from ADC0, or null for one that is not a header pin. Analog input An is then ADCn.</param>
    protected AvrBoard(AvrChipConfig chip, long frequencyHz, IReadOnlyList<AvrHeaderPin> headerPins,
        bool i2cPullUpResistors, IEepromBackend? eepromBackend, AvrFuses? fuses, double logicVolts = 5.0,
        int analogOnlyInputs = 0, IReadOnlyList<string?>? analogChannelPins = null)
    {
        LogicVolts = logicVolts;
        supplyVolts = logicVolts;
        Chip = chip;
        Fuses = fuses ?? chip.DefaultFuses;
        externalClockHz = frequencyHz;
        int initialPrescaler = SetClockSource();
        frequencyHz = CpuFrequencyHz;
        // The flash starts erased: every word 0xFFFF, as on a chip that holds only what has been programmed.
        var flash = new ushort[chip.FlashBytes / 2];
        Array.Fill(flash, (ushort)0xFFFF);
        Io = new AvrDataSpace(chip.SramBytes, chip.RegisterSpace) { Repeat = chip.DataSpaceRepeat };
        foreach (var (address, bits) in chip.RegisterBits)
        {
            Io[address].WritableBits = bits.Writable;
            if (0 != bits.FixedOnes)
            {
                Io[address].OnRead(() => bits.FixedOnes);
            }
        }
        Cpu = new AvrCpu(flash, Io)
        {
            HalveVectorAddresses = chip.HalveVectorAddresses,
            Instructions = chip.Instructions,
            UndefinedOpcodes = chip.UndefinedOpcodes,
            StackPointerMask = chip.HasSph ? 0xFFFF : 0xFF,
        };
        Execution = new UBoardSim.Debug.CoreExecutionControl(1, address => IAvrDebugTarget.BreakOpcode == Cpu.ProgramWord((int)(address >> 1)),
            resumesPastBreak: true);
        Cpu.Execution = Execution;
        if (chip.Ocdr is { } ocdr)
        {
            // OCDR: a write sets IDRD, which a debugger clears when it reads the byte; a read returns OCDR's 7 low bits
            // with IDRD as bit 7. With no debugger, IDRD stays set.
            var register = Io[ocdr];
            register.Written += _ => ocdrDirty = true;
            register.OnRead(() => (byte)((register.Value & 0x7F) | (ocdrDirty ? 0x80 : 0)));
        }
        Ports = chip.Ports.Select(config => new AvrIoPort(Cpu, config)).ToArray();
        Timers = chip.Timers.Select(config => new AvrTimer(Cpu, config)).ToArray();
        Spi = null == chip.Spi ? null : new AvrSpi(Cpu, chip.Spi, frequencyHz) { ClockHz = CurrentClockHz };
        Usarts = chip.Usarts.Select(config => new AvrUsart(Cpu, config, frequencyHz) { ClockHz = CurrentClockHz }).ToArray();
        Adc = null == chip.Adc
            ? null
            : new AvrAdc(Cpu, chip.Adc, frequencyHz) { Avcc = logicVolts, Aref = logicVolts, ClockHz = CurrentClockHz };
        Twi = null == chip.Twi ? null : new AvrTwi(Cpu, chip.Twi, frequencyHz) { ClockHz = CurrentClockHz };
        if (null != chip.Usi)
        {
            Usi = new AvrUsi(Cpu, chip.Usi, Cpu.GpioByPort[chip.Usi.Port]);
            Timers[0].CompareMatchA += Usi.TimerCompareMatch;
        }
        if (0 != chip.DebugWireDataRegister)
        {
            var dwdr = Io[chip.DebugWireDataRegister];
            dwdr.OnRead(() => 0xFF);
            dwdr.ReadOnly();
        }
        Comparator = new AvrAnalogComparator(Cpu, chip.Comparator, Adc,
            chip.ComparatorCaptureTimer is { } captureTimer ? Timers[captureTimer] : null)
        {
            ClockHz = CurrentClockHz,
        };
        McuControl = new AvrMcuControl(Cpu, Fuses.BootStartWord, chip.McuControl, Fuses.JtagEnabled);
        SelfProgramming = null == chip.SelfProgramming
            ? null
            : new AvrSelfProgramming(Cpu, Fuses, frequencyHz, chip.SelfProgramming) { ClockHz = CurrentClockHz };
        PowerManagement = new AvrPowerManagement(Cpu, chip.PowerManagement, Adc, McuControl, frequencyHz)
        {
            ClockHz = CurrentClockHz,
        };
        EepromBackend = eepromBackend ?? new EepromMemoryBackend(chip.Eeprom.Size);
        Eeprom = new AvrEeprom(Cpu, EepromBackend, chip.Eeprom, frequencyHz) { ClockHz = EepromClockHz };
        if (null != chip.SerialProgramming)
        {
            SerialProgramming = new AvrSerialProgramming(Cpu, chip.SerialProgramming, Cpu.GpioByPort, EepromBackend,
                chip.Eeprom.Size, Fuses) { ClockHz = CurrentClockHz };
            SerialProgramming.LockBitsWritten += lockBits => SelfProgramming?.SetLockBits(lockBits);
        }
        Clock = new AvrClock(Cpu, SourceFrequencyHz, chip.Clock)
        {
            InitialPrescaler = initialPrescaler,
            PrescalerDisabled = AvrClockSourceKind.Attiny15Compatibility == ClockSource?.Kind,
        };
        Clock.Reset();
        if (chip.OscillatorCalibration is { } calibration)
        {
            var osccal = Io[calibration.OSCCAL];
            osccal.OnWrite(value =>
            {
                osccal.Value = (byte)(value & calibration.WritableBits);
                TuneRcOscillator();
            });
        }
        if (null != ClockSource)
        {
            SetPowerDownStartup();
            Clock.FrequencyChanged += SetPowerDownStartup;
        }
        if (null != chip.TinyTimer1)
        {
            var tinyTimer1 = new AvrTinyTimer1(Cpu, chip.TinyTimer1, () => Clock.Frequency) { PllMode = PllUse() };
            Clock.FrequencyChanging += tinyTimer1.CpuFrequencyChanging;
            TinyTimer1 = tinyTimer1;
        }
        // After TinyTimer1, which also has bits in the ATtiny25/45/85's GTCCR.
        PrescalerReset = new AvrPrescalerReset(Cpu, chip.PrescalerReset, Timers, TinyTimer1);
        Watchdog = new AvrWatchdog(Cpu, chip.Watchdog, Clock)
        {
            OnSystemReset = WatchdogSystemReset, AlwaysOn = Fuses.WatchdogAlwaysOn,
        };
        if (null != chip.ExternalMemory)
        {
            ExternalMemory = new AvrExternalMemory(Cpu, chip.ExternalMemory);
            Io.External = ExternalMemory;
        }
        foreach (var timer in Timers.Where((_, index) => 0 != chip.Timers[index].ASSR))
        {
            timer.Clock = Clock;
            PowerManagement.AsynchronousTimer = timer;
        }
        HoldOscillatorPins();
        SpiBus = null == Spi ? null : new AvrSpiBus(Spi);
        I2cBus = null == Twi
            ? null
            : new AvrI2cBus(Cpu, Twi, frequencyHz, i2cPullUpResistors) { ClockHz = CurrentClockHz };

        this.headerPins = headerPins.ToArray();
        pins = this.headerPins.Select(pin => new AvrDigitalPin(pin.Name, Port(pin.Port), pin.Bit)).ToArray();
        PinNames = pins.Select(pin => pin.Name).ToArray();
        pinsByName = pins.ToDictionary(pin => pin.Name);
        AnalogPinBase = Array.FindIndex(this.headerPins, pin => "A0" == pin.Name);
        DigitalAnalogPinCount = 0 > AnalogPinBase ? 0 : this.headerPins.Length - AnalogPinBase;
        analogChannelPins ??= Enumerable.Range(0, DigitalAnalogPinCount).Select(channel => (string?)$"A{channel}")
            .Concat(Enumerable.Repeat((string?)null, analogOnlyInputs)).ToArray();
        channelPins = analogChannelPins.Select(name => null == name ? null : pinsByName[name]).ToArray();
        AnalogPinCount = channelPins.Length;
        AnalogOnlyInputs = Enumerable.Range(0, AnalogPinCount).Where(channel => null == channelPins[channel])
            .Select(channel => $"A{channel}").ToArray();
        ain0PinName = HeaderPinAt(chip.Comparator.Ain0Port, chip.Comparator.Ain0Pin);
        ain1PinName = HeaderPinAt(chip.Comparator.Ain1Port, chip.Comparator.Ain1Pin);
        ConnectDrivenAnalogInputs();
        if (null != Chip.ClockPins)
        {
            SetClockOutputPin();
            Clock.FrequencyChanged += () =>
            {
                if (null != ClockOutputPin)
                {
                    ClockOutputChanged?.Invoke();
                }
            };
            Cpu.SleepChanged += _ =>
            {
                if (null != ClockOutputPin)
                {
                    ClockOutputChanged?.Invoke();
                }
            };
        }

        Cpu.SleepChanged += sleeping =>
        {
            if (!sleeping)
            {
                SupplyChanged(); // the BOD is on again after a sleep with BODS
            }
        };
        PowerOn(false);
    }

    /// <summary>
    /// Makes the ADC and the analog comparator read a pin that is an output at its output level (0 V, or the supply
    /// when high), and compare again whenever a port with one of those pins changes.
    /// </summary>
    private void ConnectDrivenAnalogInputs()
    {
        Adc?.DrivenChannelVolts = channel => channelPins.Length > channel && channelPins[channel] is { } pin
            ? DrivenVolts(pin.Port, pin.Bit)
            : null;
        var ain0Port = Cpu.GpioByPort.GetValueOrDefault(Chip.Comparator.Ain0Port);
        var ain1Port = Cpu.GpioByPort.GetValueOrDefault(Chip.Comparator.Ain1Port);
        Comparator.DrivenAin0Volts = () => null == ain0Port ? null : DrivenVolts(ain0Port, Chip.Comparator.Ain0Pin);
        Comparator.DrivenAin1Volts = () => null == ain1Port ? null : DrivenVolts(ain1Port, Chip.Comparator.Ain1Pin);
        var analogPorts = channelPins.OfType<AvrDigitalPin>().Select(pin => pin.Port)
            .Append(ain0Port).Append(ain1Port).OfType<AvrIoPort>().Distinct();
        foreach (var port in analogPorts)
        {
            port.AddListener((_, _) => Comparator.Update());
        }
    }

    /// <summary>The voltage the chip drives on a port pin: 0 V when it is an output driving low, the supply when it
    /// is an output driving high, or null when it is an input.</summary>
    private double? DrivenVolts(AvrIoPort port, int bit) => port.GetPinState(bit) switch
    {
        PinState.Low => 0.0,
        PinState.High => supplyVolts,
        _ => null,
    };

    /// <summary>The name of the header pin on port pin <paramref name="bit"/> of the port at
    /// <paramref name="portAddress"/>, or null if no header pin is connected to it.</summary>
    private string? HeaderPinAt(int portAddress, int bit) => pins
        .FirstOrDefault(pin => portAddress == pin.Port.PortConfig.PORT && bit == pin.Bit)?.Name;

    /// <summary>The GPIO port with the letter <paramref name="letter"/>, such as 'B'.</summary>
    public AvrIoPort Port(char letter)
    {
        int index = Chip.PortLetters.IndexOf(char.ToUpperInvariant(letter));
        return 0 <= index
            ? Ports[index]
            : throw new ArgumentException($"The {Chip.Name} has no port {letter}; its ports are {string.Join(", ", Chip.PortLetters.ToCharArray())}.", nameof(letter));
    }

    private double supplyVolts;
    private bool powered = true;
    private bool brownOut;
    private int brownOutCheckGeneration;

    /// <summary>
    /// True while the chip is held in reset: by the power-on reset while the supply is below the power-on threshold,
    /// or by the brown-out detector while it is below VBOT, and then for the reset time-out; and for the reset
    /// time-out after <see cref="PowerOn"/>, <see cref="PressReset"/>, and a watchdog reset. The CPU runs no
    /// instructions and the pins are inputs.
    /// </summary>
    public bool HeldInReset
    {
        get => heldInReset;
        private set
        {
            if (value != heldInReset)
            {
                heldInReset = value;
                if (!Chip.ClockOutputInReset)
                {
                    ClockOutputChanged?.Invoke(); // CLKO stops in reset
                }
            }
        }
    }

    private bool heldInReset;

    /// <summary>
    /// The supply voltage (VCC): <see cref="LogicVolts"/> at the start (5 V from USB on an Uno). Below the falling power-on threshold the power-on reset holds the chip in
    /// reset; rising past the rising threshold sets PORF (clearing the other reset flags). With BODLEVEL2:0 enabling
    /// the brown-out detector, a supply below VBOT − 25 mV for more than 2 µs holds the chip in reset and sets BORF,
    /// until it rises past VBOT + 25 mV. The chip leaves reset <see cref="ResetTimeout"/> cycles after the last of
    /// these. Typical threshold values are used (<see cref="AvrChipConfig.PowerOnRisingVolts"/>). During a sleep with
    /// BODS, the brown-out detector is off.
    /// </summary>
    public double SupplyVolts
    {
        get => supplyVolts;
        set
        {
            supplyVolts = value;
            SupplyChanged();
        }
    }

    private bool BrownOutDetectorOn =>
        null != Fuses.BrownOutVolts && !(Cpu.Sleeping && PowerManagement.BodDisabledInSleep);

    private void SupplyChanged()
    {
        double volts = supplyVolts;
        if (powered && Chip.PowerOnFallingVolts > volts)
        {
            powered = false;
            brownOut = false;
            EnterReset();
            return;
        }
        if (!powered)
        {
            if (Chip.PowerOnRisingVolts <= volts)
            {
                powered = true;
                Io[Chip.MCUSR].Value = PORF;
                StartResetTimeout();
                SupplyChanged(); // the brown-out detector may hold the reset
            }
            return;
        }
        if (!BrownOutDetectorOn)
        {
            return;
        }
        double level = Fuses.BrownOutVolts!.Value;
        if (!brownOut && level - BrownOutHysteresisVolts / 2 > volts)
        {
            // The BOD responds to a supply that stays below its level for longer than tBOD.
            int generation = ++brownOutCheckGeneration;
            Cpu.Events.Add(() =>
            {
                if (generation == brownOutCheckGeneration && !brownOut && BrownOutDetectorOn
                    && level - BrownOutHysteresisVolts / 2 > supplyVolts)
                {
                    brownOut = true;
                    EnterReset();
                    Io[Chip.MCUSR].Set(BORF);
                }
            }, (long)Math.Round(BrownOutMinimumSeconds * Clock.Frequency) + 1);
        }
        else if (brownOut && level + BrownOutHysteresisVolts / 2 < volts)
        {
            brownOut = false;
            StartResetTimeout();
        }
    }

    /// <summary>Puts the chip in reset and holds it there, with the RESET line low. The reset clears every clock
    /// event, a pending release too.</summary>
    private void EnterReset()
    {
        ResetLine.Drive(false);
        HoldInReset();
    }

    /// <summary>Holds the chip in reset with every peripheral in its reset state; the watchdog does not count.</summary>
    private void HoldInReset()
    {
        HeldInReset = true;
        Watchdog.HeldInReset = true;
        ResetPeripherals();
    }

    /// <summary>Releases the reset after the time-out, unless it is held again before then. The watchdog starts
    /// counting at the release, and the RESET line is high.</summary>
    private void StartResetTimeout() => Cpu.Events.Add(() =>
    {
        if (resetPinLow || ReservedClock)
        {
            return; // the RESET pin still holds the chip in reset, or its clock does not start
        }
        HeldInReset = false;
        Watchdog.ReleaseReset();
        PrescalerReset.ReleaseReset();
        ResetLine.Drive(true);
    }, ResetTimeout);

    /// <summary>
    /// Takes the pins that the fuses give to other functions from their ports: XTAL1 and XTAL2 for a crystal (XTAL1
    /// alone for an external clock), which read 0, and RESET unless RSTDISBL is programmed, whose PINx bit
    /// reads 0, and its DDRx and PORTx bits too unless the chip stores them
    /// (<see cref="AvrChipConfig.StoresResetPinBits"/>).
    /// </summary>
    private void ApplyFusePins()
    {
        if (null != ClockSource && Chip.ClockPins is { } clockPins)
        {
            SetPortFunction(clockPins.Xtal1, ClockSource.UsesXtal1);
            SetPortFunction(clockPins.Xtal2, ClockSource.UsesXtal2);
        }
        if (null != ClockOutputPin)
        {
            ClockOutputPin.Port.PeripheralOverridePin(ClockOutputPin.Bit, true, true);
        }
        if (Chip.ResetPin is { } resetPin && Cpu.GpioByPort.TryGetValue(resetPin.Port, out var resetPort))
        {
            resetPort.SetPinUnavailable(resetPin.Pin, !Fuses.ResetDisabled, Chip.StoresResetPinBits);
        }
    }

    private void SetPortFunction(AvrPortPin? pin, bool oscillator)
    {
        if (null != pin && Cpu.GpioByPort.TryGetValue(pin.Port, out var port))
        {
            port.SetPortFunctionOverride(pin.Pin, oscillator ? PortFunctionOverride.Disconnected : PortFunctionOverride.None);
        }
    }

    /// <summary>
    /// The pin on CLKO when the CKOUT fuse is programmed, which outputs the system clock (after the prescaler) from
    /// reset on, taking the pin from its port; null otherwise. Its edges, two in every CPU cycle, are finer than the
    /// simulator's step of one CPU cycle, so the pin drives high and reports the clock's frequency
    /// (<see cref="ClockOutputHz"/>) to what reads it.
    /// </summary>
    public AvrDigitalPin? ClockOutputPin { get; private set; }

    /// <summary>The frequency on CLKO, in hertz: the system clock, or 0 with CKOUT unprogrammed and in every
    /// sleep mode but idle and ADC noise reduction. In standby and extended standby the oscillator runs, but an ATmega328P put
    /// out no clock (tools/measurements/v3_clko).</summary>
    public double ClockOutputHz => null == ClockOutputPin
        || PowerManagement.SleepKind is not (null or AvrPowerManagement.Idle or AvrPowerManagement.AdcNoiseReduction)
        || (HeldInReset && !Chip.ClockOutputInReset)
        ? 0
        : Clock.Frequency;

    /// <summary>Raised when <see cref="ClockOutputHz"/> may have changed: CLKPR, a reset, or a sleep.</summary>
    public event Action? ClockOutputChanged;

    /// <summary>True when the chip's clock source is a reserved fuse setting: the simulator holds it in reset, as what
    /// the chip does is undefined.</summary>
    public bool ReservedClock => AvrClockSourceKind.Reserved == ClockSource?.Kind;

    /// <summary>A watchdog system reset: the chip stays in reset for the time-out. The RESET line does not change.</summary>
    private void WatchdogSystemReset()
    {
        HoldInReset();
        StartResetTimeout();
    }

    /// <summary>Loads an Intel HEX file into flash. Returns the number of bytes loaded.</summary>
    public int LoadHex(string hexText) => IntelHex.Load(hexText, Cpu);

    /// <summary>Loads a binary image into flash at byte address 0.</summary>
    public void LoadProgram(ReadOnlySpan<byte> image) => Cpu.LoadProgramBytes(image);

    /// <summary>
    /// A power-on reset: every reset flag but PORF clear, and the cycle counter at 0. The RESET line pulses low, and
    /// the chip stays in reset for <see cref="ResetTimeout"/> cycles, so the program starts at that cycle. A new board
    /// starts at the end of its power-on reset instead: the program starts at cycle 0.
    /// </summary>
    public void PowerOn() => PowerOn(true);

    private void PowerOn(bool resetTimeout)
    {
        ResetLine.Drive(false);
        Cpu.Cycles = 0;
        Io[Chip.MCUSR].Value = 0;
        HoldInReset();
        Clock.RestartTime();
        Io[Chip.MCUSR].Value = PORF;
        ResetLine.Drive(true);
        if (!resetTimeout && !ReservedClock)
        {
            HeldInReset = false;
            Watchdog.ReleaseReset();
        }
        else if (powered && !brownOut)
        {
            StartResetTimeout();
        }
    }

    /// <summary>A press and release of the reset button (a reset from the RESET pin): sets EXTRF in MCUSR. The RESET
    /// line pulses low, and the chip stays in reset for <see cref="ResetTimeout"/> cycles after the release.</summary>
    public void PressReset()
    {
        if (Fuses.ResetDisabled)
        {
            return; // RSTDISBL: the RESET pin is a port pin
        }
        ResetLine.Drive(false);
        HoldInReset();
        Io[Chip.MCUSR].Set(EXTRF);
        ResetLine.Drive(true);
        if (powered && !brownOut)
        {
            StartResetTimeout();
        }
    }

    /// <summary>
    /// The RESET pin held low (true) or released (false) from outside, as a circuit's wire does: held low, the chip
    /// stays in reset with the RESET line low; released, it sets EXTRF in MCUSR and leaves reset after
    /// <see cref="ResetTimeout"/> cycles.
    /// </summary>
    public void HoldResetPin(bool low)
    {
        if (Fuses.ResetDisabled || Fuses.DebugWireEnabled)
        {
            return; // RSTDISBL: a port pin; DWEN: the debugWIRE line. External reset does not work.
        }
        if (low == resetPinLow)
        {
            return;
        }
        resetPinLow = low;
        if (low)
        {
            ResetLine.Drive(false);
            HoldInReset();
            Io[Chip.MCUSR].Set(EXTRF);
            if (!ReservedClock)
            {
                SerialProgramming?.ResetPinChanged(true); // RESET low: serial programming listens
            }
            return;
        }
        SerialProgramming?.ResetPinChanged(false);
        if (SerialProgramming is { } isp && !SameFuseBytes(isp.Fuses, Fuses))
        {
            ApplyFuses(isp.Fuses); // the chip latches the fuses as it leaves programming mode
        }
        ResetLine.Drive(true);
        if (powered && !brownOut)
        {
            StartResetTimeout();
        }
    }

    private bool resetPinLow;

    private static bool SameFuseBytes(AvrFuses first, AvrFuses second) =>
        first.Low == second.Low && first.High == second.High && first.Extended == second.Extended;

    /// <summary>
    /// The clock source the fuses select, and from it the source's frequency (an internal oscillator's, or the crystal's
    /// or external clock's), the CPU frequency after a reset, and the reset time-out. Returns the prescaler's division
    /// after a reset: 8 with CKDIV8 programmed, otherwise 1.
    /// </summary>
    private int SetClockSource()
    {
        ClockSource = Chip.ClockSources?.Invoke(Fuses);
        SourceFrequencyHz = ClockSource?.OscillatorHz is { } oscillatorHz ? (long)oscillatorHz : externalClockHz;
        int initialPrescaler = true == ClockSource?.DivideBy8 ? 8 : 1;
        CpuFrequencyHz = SourceFrequencyHz / initialPrescaler;
        ResetTimeout = null == ClockSource
            ? 14 + (long)Math.Round(Chip.ResetDelayMilliseconds * CpuFrequencyHz / 1000)
            : (long)Math.Round((ClockSource.ResetClocks / (double)SourceFrequencyHz + ClockSource.ResetDelaySeconds)
                * CpuFrequencyHz);
        return initialPrescaler;
    }

    /// <summary>
    /// Sets the calibrated RC oscillator's frequency from OSCCAL, on a chip whose OSCCAL frequencies were measured and
    /// whose fuses select that oscillator: the measured curve, scaled so that the calibration byte gives the
    /// oscillator's nominal frequency. The CPU clock follows at once.
    /// </summary>
    private void TuneRcOscillator()
    {
        if (Chip.OscillatorCalibration is not { } calibration
            || ClockSource is not { Kind: AvrClockSourceKind.CalibratedRc, OscillatorHz: { } nominalHz }
            || !calibration.Measured(nominalHz))
        {
            return;
        }
        long hz = (long)Math.Round(calibration.FrequencyHz(Io[calibration.OSCCAL].Value, Fuses, nominalHz));
        if (hz != SourceFrequencyHz)
        {
            SourceFrequencyHz = hz;
            Clock.SetSourceFrequency(hz);
        }
    }

    /// <summary>The oscillator's start-up after power-down or power-save, in CPU cycles: its clocks divided by CLKPR's
    /// division, and its delay at the CPU clock.</summary>
    private void SetPowerDownStartup()
    {
        if (ClockSource is { } source)
        {
            PowerManagement.PowerDownStartupCycles = (long)Math.Ceiling(
                source.PowerDownStartupClocks / (double)Clock.Prescaler + source.PowerDownStartupSeconds * Clock.Frequency);
        }
    }

    /// <summary>What the ATtiny25/45/85's PLL drives, as the clock fuses choose.</summary>
    private AvrTinyTimer1.PllUse PllUse() => ClockSource?.Kind switch
    {
        AvrClockSourceKind.PllClock => AvrTinyTimer1.PllUse.SystemClock,
        AvrClockSourceKind.Attiny15Compatibility => AvrTinyTimer1.PllUse.Attiny15Compatibility,
        _ => AvrTinyTimer1.PllUse.Peripheral,
    };

    /// <summary>TOSC1 and TOSC2 are XTAL1 and XTAL2 where those are port pins (the ATmega328P family): a crystal on
    /// them holds them from the asynchronous timer.</summary>
    private void HoldOscillatorPins()
    {
        foreach (var timer in Timers.Where((_, index) => 0 != Chip.Timers[index].ASSR))
        {
            timer.OscillatorPinsHeld = true == ClockSource?.UsesXtal1 && null != Chip.ClockPins?.Xtal1;
        }
    }

    /// <summary>The pin on CLKO while CKOUT is programmed; null otherwise. A pin CKOUT no longer takes is given back
    /// to its port.</summary>
    private void SetClockOutputPin()
    {
        var previous = ClockOutputPin;
        ClockOutputPin = true == ClockSource?.ClockOutput && Chip.ClockPins is { } outputPins
            ? pins.FirstOrDefault(pin => outputPins.ClockOutput.Port == pin.Port.PortConfig.PORT
                && outputPins.ClockOutput.Pin == pin.Bit)
            : null;
        if (null != previous && previous != ClockOutputPin)
        {
            previous.Port.PeripheralOverridePin(previous.Bit, null, null);
        }
    }

    /// <summary>
    /// Takes new fuses, as the chip does when it leaves serial programming with fuse bytes a programmer wrote: the
    /// clock source and its frequency, CKDIV8, CKOUT, the boot loader section and BOOTRST, JTAGEN, WDTON, RSTDISBL,
    /// DWEN, and the brown-out level. The chip is still in reset; it starts with the new fuses after the reset time-out.
    /// The lock bits stay as serial programming set them.
    /// </summary>
    private void ApplyFuses(AvrFuses fuses)
    {
        Fuses = fuses;
        int initialPrescaler = SetClockSource();
        Clock.SetSourceFrequency(SourceFrequencyHz);
        Clock.InitialPrescaler = initialPrescaler;
        Clock.PrescalerDisabled = AvrClockSourceKind.Attiny15Compatibility == ClockSource?.Kind;
        SetPowerDownStartup();
        if (null != TinyTimer1)
        {
            TinyTimer1.PllMode = PllUse();
        }
        HoldOscillatorPins();
        SetClockOutputPin();
        if (null != Chip.ClockPins)
        {
            ClockOutputChanged?.Invoke();
        }
        McuControl.SetFuses(Fuses.BootStartWord, Fuses.JtagEnabled);
        SelfProgramming?.SetFuses(Fuses);
        Watchdog.AlwaysOn = Fuses.WatchdogAlwaysOn;
        ResetPeripherals();
        SupplyChanged(); // the brown-out level
    }

    /// <summary>OCDR's IDRD: set by a write to OCDR, cleared by a reset.</summary>
    private bool ocdrDirty;

    /// <summary>
    /// Puts the CPU and every peripheral in its reset state: PC = 0, SP at the end of SRAM, SREG and the I/O
    /// registers at their reset values, no pending interrupts or clock events. The registers r0 to r31, SRAM, flash,
    /// EEPROM, and MCUSR keep their contents; the datasheet leaves registers and SRAM undefined after reset.
    /// </summary>
    private void ResetPeripherals()
    {
        byte mcusr = Io[Chip.MCUSR].Value;
        Cpu.Reset();
        Cpu.Data.Clear(0x20, Io.SramStart - 0x20);
        Io[Chip.MCUSR].Value = mcusr;
        foreach (var (address, bits) in Chip.RegisterBits)
        {
            Io[address].Value = bits.AtReset;
        }
        Cpu.SP = Cpu.Data.Length - 1;
        Cpu.PC = Fuses.BootReset ? Fuses.BootStartWord : 0; // BOOTRST: reset to the boot loader section
        McuControl.Reset();
        SelfProgramming?.Reset();
        PowerManagement.Reset();
        foreach (var port in Ports)
        {
            port.Reset();
        }
        McuControl.ApplyJtagPins(); // the JTAG pins' pull-ups stay on through a reset
        SerialProgramming?.ReapplyPins(); // MISO stays serial programming's while RESET is low
        ocdrDirty = false;
        ApplyFusePins();
        ExternalMemory?.Reset();
        foreach (var timer in Timers)
        {
            timer.Reset();
        }
        TinyTimer1?.Reset();
        PrescalerReset.Reset();
        Spi?.Reset();
        Usi?.Reset();
        foreach (var usart in Usarts)
        {
            usart.Reset();
        }
        foreach (var config in Chip.Usarts)
        {
            Io[config.UCSRC].Value = UCSRC_RESET;
        }
        Adc?.Reset();
        Comparator.Reset();
        if (null != Twi)
        {
            Twi.Reset();
            Io[Chip.Twi!.TWAR].Value = TWAR_RESET;
        }
        Eeprom.Reset();
        if (Chip.OscillatorCalibration is { } calibration)
        {
            Io[calibration.OSCCAL].Value = (byte)(Fuses.Calibration & calibration.WritableBits);
            TuneRcOscillator();
        }
        Clock.Reset();
        Watchdog.Reset();
    }

    /// <summary>
    /// Runs one instruction, or, while the CPU sleeps, is held in reset, or is stopped at an instruction the chip does
    /// not have (<see cref="AvrCpu.Unsupported"/>), advances to the next clock event; then runs a due clock event and
    /// takes a pending interrupt (<see cref="AvrCpu.Tick"/>).
    /// </summary>
    public void Step()
    {
        if (HeldInReset || Cpu.Cycles < Cpu.StalledUntil || null != Cpu.Unsupported)
        {
            long? due = Cpu.Events.NextCycles;
            Cpu.Cycles = null == due ? Cpu.Cycles + 1 : Math.Max(Cpu.Cycles + 1, due.Value);
            Cpu.Tick();
            return;
        }
        if (Cpu.Sleeping)
        {
            long? next = Cpu.Events.NextCycles;
            Cpu.Cycles = null == next ? Cpu.Cycles + 1 : Math.Max(Cpu.Cycles, next.Value);
        }
        else
        {
            if (Execution.HaltBefore(0, 2 * (uint)Cpu.PC))
            {
                return; // halted for a debugger: no instruction, no time
            }
            AvrInstruction.Execute(Cpu);
            Execution.AfterStep(0);
        }
        Cpu.Tick();
    }

    AvrCpu IAvrDebugTarget.DebugCpu => Cpu;

    void IAvrDebugTarget.DebugReset() => PowerOn();

    byte? IAvrDebugTarget.DebugRead(uint address)
    {
        if (IAvrDebugTarget.DataBase > address)
        {
            return Cpu.ProgramBytesLength > address ? Cpu.ReadProgramByte((int)address) : null;
        }
        if (IAvrDebugTarget.EepromBase > address)
        {
            uint data = address - IAvrDebugTarget.DataBase;
            return Cpu.Data.Length > data ? Cpu.Peek((int)data) : null;
        }
        uint eeprom = address - IAvrDebugTarget.EepromBase;
        return Chip.Eeprom.Size > eeprom ? EepromBackend.ReadMemory((int)eeprom) : null;
    }

    bool IAvrDebugTarget.DebugWrite(uint address, byte value)
    {
        if (IAvrDebugTarget.DataBase > address)
        {
            if (Cpu.ProgramBytesLength <= address)
            {
                return false;
            }
            Cpu.WriteProgramByte((int)address, value);
            return true;
        }
        if (IAvrDebugTarget.EepromBase > address)
        {
            uint data = address - IAvrDebugTarget.DataBase;
            if (Cpu.Data.Length <= data)
            {
                return false;
            }
            Cpu.Poke((int)data, value);
            return true;
        }
        uint eeprom = address - IAvrDebugTarget.EepromBase;
        if (Chip.Eeprom.Size <= eeprom)
        {
            return false;
        }
        EepromBackend.EraseMemory((int)eeprom);
        EepromBackend.WriteMemory((int)eeprom, value);
        return true;
    }

    /// <summary>Runs until <paramref name="cycles"/> more CPU cycles have passed (the last instruction may overrun).</summary>
    public void RunCycles(long cycles)
    {
        long end = Cpu.Cycles + cycles;
        while (Cpu.Cycles < end)
        {
            if (Execution.Halted)
            {
                return; // halted for a debugger: time stands still
            }
            if ((HeldInReset || Cpu.Cycles < Cpu.StalledUntil || null != Cpu.Unsupported)
                && (null == Cpu.Events.NextCycles || end < Cpu.Events.NextCycles.Value))
            {
                Cpu.Cycles = end;
                Cpu.Tick();
                break;
            }
            if (Cpu.Sleeping)
            {
                long? next = Cpu.Events.NextCycles;
                bool wakeToStart = Cpu.InterruptsEnabled && 0 <= Cpu.Interrupts.Next && !Cpu.WakingUp
                    && Cpu.InterruptsAllowed;
                if ((null == next || end < next.Value) && !wakeToStart)
                {
                    // Asleep with nothing due before the end: skip ahead, without going past the end.
                    Cpu.Cycles = end;
                    Cpu.Tick();
                    break;
                }
            }
            Step();
        }
    }

    /// <summary>Runs for <paramref name="milliseconds"/> of simulated time.</summary>
    public void RunMilliseconds(double milliseconds) => RunCycles((long)Math.Round(milliseconds * Clock.Frequency / 1000));

    /// <summary>The port and bit of Arduino pin <paramref name="pin"/>.</summary>
    public (AvrIoPort Port, int Bit) PortPin(int pin)
    {
        var digitalPin = pins[PinIndex(pin)];
        return (digitalPin.Port, digitalPin.Bit);
    }

    public IDigitalPin Pin(string name) => pinsByName.TryGetValue(name, out var pin)
        ? pin
        : throw new ArgumentException($"The {Name} has no pin \"{name}\"; its pins are {PinRangeText}{AnalogOnlyText}.",
            nameof(name));

    /// <summary>"; A6 and A7 are analog inputs only": the analog-only inputs, for messages.</summary>
    private string AnalogOnlyText => AnalogOnlyInputs.Count switch
    {
        0 => "",
        1 => $"; {AnalogOnlyInputs[0]} is an analog input only",
        _ => $"; {AnalogOnlyInputs[0]} to {AnalogOnlyInputs[^1]} are analog inputs only",
    };

    /// <summary>
    /// The analog input that header pin <paramref name="name"/> is, as <see cref="SetAnalogVoltage(string, double)"/>
    /// takes it: the pin's own name for a comparator input (AIN0 or AIN1, which may be an ADC input too), A1 for an
    /// ATtiny85's D2 (ADC1), the pin's own name for an analog pin, or null for a pin that is neither.
    /// </summary>
    public string? AnalogInputOf(string name)
    {
        if (ain0PinName == name || ain1PinName == name)
        {
            return name;
        }
        int channel = Array.FindIndex(channelPins, pin => name == pin?.Name);
        return 0 <= channel ? $"A{channel}" : null;
    }

    /// <summary>Arduino pin <paramref name="pin"/> by number (A0 is <see cref="AnalogPinBase"/>).</summary>
    public IDigitalPin Pin(int pin) => pins[PinIndex(pin)];

    /// <summary>"D0 to D13 and A0 to A5": the header pin names, for messages.</summary>
    private string PinRangeText => 0 < DigitalAnalogPinCount
        ? $"D0 to D{AnalogPinBase - 1} and A0 to A{DigitalAnalogPinCount - 1}"
        : $"D0 to D{HeaderPinCount - 1}";

    private int PinIndex(int pin) => 0 <= pin && HeaderPinCount > pin
        ? pin
        : throw new ArgumentOutOfRangeException(nameof(pin), pin,
            0 > AnalogPinBase
                ? $"An {Name} pin is 0 to {HeaderPinCount - 1}."
                : $"An {Name} pin is 0 to {HeaderPinCount - 1} (A0 to A{DigitalAnalogPinCount - 1} are {AnalogPinBase} to {HeaderPinCount - 1}).");

    /// <summary>Starts recording the levels of the pins named <paramref name="names"/> (all pins when none are named),
    /// for a timing view or a VCD file.</summary>
    public Debugging.PinRecorder RecordPins(params string[] names) =>
        new(Cpu, CpuFrequencyHz, (0 == names.Length ? PinNames : names).Select(name => (AvrDigitalPin)Pin(name)),
            () => Clock.TimeNanos);

    /// <summary>
    /// Sets the voltage on analog input <paramref name="name"/>: an analog pin (A0 and up, the ADC inputs), or the
    /// header pin of AIN0 or AIN1, the analog comparator inputs. An input that is not on a header is set with
    /// <see cref="AvrAnalogComparator.SetInputVoltages"/>.
    /// </summary>
    public void SetAnalogVoltage(string name, double volts)
    {
        if (ain0PinName == name || ain1PinName == name)
        {
            // A comparator input that is also an ADC input (the ATtiny24/44/84's PA1 and PA2) is both.
            int adcChannel = Array.FindIndex(channelPins, pin => name == pin?.Name);
            if (0 <= adcChannel)
            {
                Adc!.ChannelValues[adcChannel] = volts;
            }
            Comparator.SetInputVoltages(ain0PinName == name ? volts : Comparator.Ain0Volts,
                ain1PinName == name ? volts : Comparator.Ain1Volts);
            return;
        }
        if (2 > name.Length || 'A' != name[0] || !int.TryParse(name.AsSpan(1), out int channel)
            || 0 > channel || AnalogPinCount <= channel || name != $"A{channel}")
        {
            throw new ArgumentException(
                $"The {Name}'s analog inputs are A0 to A{AnalogPinCount - 1}, and {ComparatorPinsText}, not \"{name}\".",
                nameof(name));
        }
        SetAnalogVoltage(channel, volts);
    }

    /// <summary>"D6 and D7 (AIN0 and AIN1)": the comparator inputs on the headers, for messages.</summary>
    private string ComparatorPinsText => (ain0PinName, ain1PinName) switch
    {
        (not null, not null) => $"{ain0PinName} and {ain1PinName} (AIN0 and AIN1)",
        (not null, null) => $"{ain0PinName} (AIN0)",
        (null, not null) => $"{ain1PinName} (AIN1)",
        _ => "no comparator inputs",
    };

    /// <summary>Sets the voltage on analog input <paramref name="channel"/> (0 for A0).</summary>
    public void SetAnalogVoltage(int channel, double volts)
    {
        if (0 > channel || AnalogPinCount <= channel)
        {
            throw new ArgumentOutOfRangeException(nameof(channel), channel,
                $"An {Name} analog input is 0 to {AnalogPinCount - 1}.");
        }
        if (channelPins[channel] is { } pin && (ain0PinName == pin.Name || ain1PinName == pin.Name))
        {
            SetAnalogVoltage(pin.Name, volts); // a comparator input too
            return;
        }
        Adc!.ChannelValues[channel] = volts;
        Comparator.Update();
    }

    public double TimeSeconds => Clock.TimeNanos / 1e9;

    public void Schedule(double delaySeconds, Action action) =>
        Cpu.Events.Add(action, Math.Max(1, (long)Math.Round(delaySeconds * Clock.Frequency)));

    /// <summary>The state of Arduino pin <paramref name="pin"/>: an output level, or an input with or without pull-up.</summary>
    public PinState GetPinState(int pin)
    {
        var (port, bit) = PortPin(pin);
        return port.GetPinState(bit);
    }

    /// <summary>Sets the level applied to Arduino pin <paramref name="pin"/> from outside, as a button or another chip would.</summary>
    public void SetPin(int pin, bool high)
    {
        var (port, bit) = PortPin(pin);
        port.SetPin(bit, high);
    }
}
