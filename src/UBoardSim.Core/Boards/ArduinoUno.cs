// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "Resetting the
// AVR", "Register Summary", and "Sleep Modes"; Arduino Uno Rev3 pin mapping.

using UBoardSim.Components;
using UBoardSim.Core.Cpu;
using UBoardSim.Core.Loading;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Boards;

/// <summary>
/// An Arduino Uno R3: an ATmega328P at 16 MHz with all of its simulated peripherals connected, the Uno's pin
/// numbering, and a run loop. Parts connect through <see cref="IBoard"/>: the header pins D0 to D13 and A0 to A5,
/// the SPI bus (D11 MOSI, D12 MISO, D13 SCK), the I2C bus (A4 SDA, A5 SCL), and the RESET line. The program starts
/// at address 0, or at the boot loader section with BOOTRST programmed; the Optiboot boot loader is not included,
/// but one loaded into the boot loader section runs and can program the flash with SPM.
/// </summary>
public sealed class ArduinoUno : IBoard
{
    public const long FrequencyHz = 16_000_000;
    public const int FlashBytes = 32 * 1024;
    public const int SramBytes = 2 * 1024;
    public const int EepromBytes = 1024;

    // Arduino analog pin numbers used as digital pins (A0 is digital pin 14).
    public const int A0 = 14, A1 = 15, A2 = 16, A3 = 17, A4 = 18, A5 = 19;

    /// <summary>The number of Arduino pins: D0 to D13 and A0 to A5.</summary>
    public const int PinCount = 20;

    // MCUSR reset flags
    private const int MCUSR = 0x54;
    private const byte PORF = 0x01, EXTRF = 0x02, BORF = 0x04;

    // Reset and brown-out characteristics (datasheet "Electrical Characteristics", typical values)
    private const double PowerOnRisingVolts = 1.5, PowerOnFallingVolts = 1.0;
    private const double BrownOutHysteresisVolts = 0.05;
    private const double BrownOutMinimumSeconds = 2e-6;

    /// <summary>
    /// The reset time-out after the supply rises past the power-on or brown-out threshold: 14 CK + 65 ms with the
    /// Uno's fuses (CKSEL3:0 = 1111, SUT1:0 = 11).
    /// </summary>
    public const long ResetTimeoutCycles = 14 + 65 * FrequencyHz / 1000;

    // I/O registers whose reset value is not 0
    private const int UCSR0C = 0xC2, TWAR = 0xBA;

    public AvrCpu Cpu { get; }
    public AvrIoPort PortB { get; }
    public AvrIoPort PortC { get; }
    public AvrIoPort PortD { get; }
    public AvrTimer Timer0 { get; }
    public AvrTimer Timer1 { get; }
    public AvrTimer Timer2 { get; }
    public AvrSpi Spi { get; }
    public AvrUsart Usart { get; }
    public AvrAdc Adc { get; }
    public AvrTwi Twi { get; }
    public AvrAnalogComparator Comparator { get; }
    public AvrPowerManagement PowerManagement { get; }
    public AvrMcuControl McuControl { get; }
    public AvrSelfProgramming SelfProgramming { get; }

    /// <summary>The fuses and lock bits.</summary>
    public AvrFuses Fuses { get; }
    public AvrEeprom Eeprom { get; }
    public IEepromBackend EepromBackend { get; }
    public AvrClock Clock { get; }
    public AvrWatchdog Watchdog { get; }

    /// <summary>The SPI peripheral as a bus for SPI devices.</summary>
    public AvrSpiBus SpiBus { get; }

    /// <summary>The TWI peripheral as a bus for I2C devices.</summary>
    public AvrI2cBus I2cBus { get; }

    public string Name => "Arduino Uno R3";

    public double LogicVolts => 5.0;

    public IReadOnlyList<string> PinNames { get; }

    public DigitalSignal ResetLine { get; } = new(true);

    ISpiBus IBoard.Spi => SpiBus;

    II2cBus IBoard.I2c => I2cBus;

    private readonly AvrDigitalPin[] pins;
    private readonly Dictionary<string, AvrDigitalPin> pinsByName;

    /// <param name="eepromBackend">The EEPROM contents; null for a new, erased EEPROM.</param>
    /// <param name="fuses">The fuses and lock bits; null for <see cref="AvrFuses"/>'s defaults (the Uno's fuses).</param>
    public ArduinoUno(IEepromBackend? eepromBackend = null, AvrFuses? fuses = null)
    {
        Fuses = fuses ?? new AvrFuses();
        Cpu = new AvrCpu(new ushort[FlashBytes / 2], SramBytes);
        PortB = new AvrIoPort(Cpu, AvrPortConfigs.PortB);
        PortC = new AvrIoPort(Cpu, AvrPortConfigs.PortC);
        PortD = new AvrIoPort(Cpu, AvrPortConfigs.PortD);
        Timer0 = new AvrTimer(Cpu, AvrTimerConfigs.Timer0);
        Timer1 = new AvrTimer(Cpu, AvrTimerConfigs.Timer1);
        Timer2 = new AvrTimer(Cpu, AvrTimerConfigs.Timer2);
        Spi = new AvrSpi(Cpu, AvrSpiConfigs.Spi0, FrequencyHz);
        Usart = new AvrUsart(Cpu, AvrUsartConfigs.Usart0, FrequencyHz);
        Adc = new AvrAdc(Cpu, AvrAdcConfigs.Adc);
        Twi = new AvrTwi(Cpu, AvrTwiConfigs.Twi, FrequencyHz);
        Comparator = new AvrAnalogComparator(Cpu, AvrAnalogComparatorConfigs.Comparator, Adc, Timer1);
        McuControl = new AvrMcuControl(Cpu, Fuses.BootStartWord);
        SelfProgramming = new AvrSelfProgramming(Cpu, Fuses, FrequencyHz);
        PowerManagement = new AvrPowerManagement(Cpu, AvrPowerManagementConfigs.PowerManagement, Adc, McuControl,
            FrequencyHz);
        EepromBackend = eepromBackend ?? new EepromMemoryBackend(EepromBytes);
        Eeprom = new AvrEeprom(Cpu, EepromBackend, AvrEepromConfigs.Eeprom, FrequencyHz);
        Clock = new AvrClock(Cpu, FrequencyHz);
        Watchdog = new AvrWatchdog(Cpu, AvrWatchdogConfigs.Watchdog, Clock) { OnSystemReset = ResetPeripherals };
        SpiBus = new AvrSpiBus(Spi);
        I2cBus = new AvrI2cBus(Cpu, Twi, FrequencyHz);
        pins = new AvrDigitalPin[PinCount];
        for (int pin = 0; PinCount > pin; ++pin)
        {
            var (port, bit) = PortPin(pin);
            pins[pin] = new AvrDigitalPin(PinName(pin), port, bit);
        }
        PinNames = pins.Select(pin => pin.Name).ToArray();
        pinsByName = pins.ToDictionary(pin => pin.Name);
        Cpu.SleepChanged += sleeping =>
        {
            if (!sleeping)
            {
                SupplyChanged(); // the BOD is on again after a sleep with BODS
            }
        };
        PowerOn();
    }

    private double supplyVolts = 5.0;
    private bool powered = true;
    private bool brownOut;
    private int brownOutCheckGeneration;

    /// <summary>
    /// True while the chip is held in reset: by the power-on reset while the supply is below the power-on threshold,
    /// or by the brown-out detector while it is below VBOT, and then for the reset time-out. The CPU runs no
    /// instructions and the pins are inputs.
    /// </summary>
    public bool HeldInReset { get; private set; }

    /// <summary>
    /// The supply voltage (VCC), 5 V from USB. Below 1.0 V the power-on reset holds the chip in reset; rising past
    /// 1.5 V sets PORF (clearing the other reset flags). With BODLEVEL2:0 enabling the brown-out detector, a supply
    /// below VBOT − 25 mV for more than 2 µs holds the chip in reset and sets BORF, until it rises past VBOT + 25 mV.
    /// The chip leaves reset <see cref="ResetTimeoutCycles"/> after the last of these. Typical threshold values are
    /// used. During a sleep with BODS, the brown-out detector is off.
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
        if (powered && PowerOnFallingVolts > volts)
        {
            powered = false;
            brownOut = false;
            EnterReset();
            return;
        }
        if (!powered)
        {
            if (PowerOnRisingVolts <= volts)
            {
                powered = true;
                Cpu.Data[MCUSR] = PORF;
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
            Cpu.AddClockEvent(() =>
            {
                if (generation == brownOutCheckGeneration && !brownOut && BrownOutDetectorOn
                    && level - BrownOutHysteresisVolts / 2 > supplyVolts)
                {
                    brownOut = true;
                    EnterReset();
                    Cpu.Data[MCUSR] |= BORF;
                }
            }, (long)Math.Round(BrownOutMinimumSeconds * FrequencyHz) + 1);
        }
        else if (brownOut && level + BrownOutHysteresisVolts / 2 < volts)
        {
            brownOut = false;
            StartResetTimeout();
        }
    }

    /// <summary>Puts the chip in reset and holds it there. The reset clears every clock event, a pending release too.</summary>
    private void EnterReset()
    {
        HeldInReset = true;
        ResetLine.Drive(false);
        ResetPeripherals();
    }

    /// <summary>Releases the reset after the time-out, unless it is held again before then.</summary>
    private void StartResetTimeout() => Cpu.AddClockEvent(() =>
    {
        HeldInReset = false;
        ResetLine.Drive(true);
    }, ResetTimeoutCycles);

    /// <summary>Loads an Intel HEX file into flash. Returns the number of bytes loaded.</summary>
    public int LoadHex(string hexText) => IntelHex.Load(hexText, Cpu);

    /// <summary>Loads a binary image into flash at byte address 0.</summary>
    public void LoadProgram(ReadOnlySpan<byte> image) => Cpu.LoadProgramBytes(image);

    /// <summary>A power-on reset: every reset flag but PORF clear, and the cycle counter at 0. The RESET line pulses
    /// low.</summary>
    public void PowerOn()
    {
        ResetLine.Drive(false);
        Cpu.Cycles = 0;
        Cpu.Data[MCUSR] = 0;
        ResetPeripherals();
        Clock.RestartTime();
        Cpu.Data[MCUSR] = PORF;
        ResetLine.Drive(true);
    }

    /// <summary>A reset from the RESET pin (the Uno's reset button): sets EXTRF in MCUSR. The RESET line pulses
    /// low.</summary>
    public void PressReset()
    {
        ResetLine.Drive(false);
        ResetPeripherals();
        Cpu.Data[MCUSR] |= EXTRF;
        ResetLine.Drive(true);
    }

    /// <summary>
    /// Puts the CPU and every peripheral in its reset state: PC = 0, SP at the end of SRAM, SREG and the I/O
    /// registers at their reset values, no pending interrupts or clock events. The registers r0 to r31, SRAM, flash,
    /// EEPROM, and MCUSR keep their contents; the datasheet leaves registers and SRAM undefined after reset.
    /// </summary>
    private void ResetPeripherals()
    {
        byte mcusr = Cpu.Data[MCUSR];
        Cpu.Reset();
        Array.Clear(Cpu.Data, 0x20, AvrCpu.RegisterSpace - 0x20);
        Cpu.Data[MCUSR] = mcusr;
        Cpu.SP = Cpu.Data.Length - 1;
        Cpu.PC = Fuses.BootReset ? Fuses.BootStartWord : 0; // BOOTRST: reset to the boot loader section
        McuControl.Reset();
        SelfProgramming.Reset();
        PowerManagement.Reset();
        foreach (var port in new[] { PortB, PortC, PortD })
        {
            port.Reset();
        }
        Timer0.Reset();
        Timer1.Reset();
        Timer2.Reset();
        Spi.Reset();
        Usart.Reset();
        Cpu.Data[UCSR0C] = 0x06;
        Adc.Reset();
        Comparator.Reset();
        Twi.Reset();
        Cpu.Data[TWAR] = 0xFE;
        Eeprom.Reset();
        Clock.Reset();
        Watchdog.Reset();
    }

    /// <summary>
    /// Runs one instruction, or, while the CPU sleeps, advances to the next clock event; then runs a due clock event
    /// and takes a pending interrupt (<see cref="AvrCpu.Tick"/>).
    /// </summary>
    public void Step()
    {
        if (HeldInReset || Cpu.Cycles < Cpu.StalledUntil)
        {
            long? due = Cpu.NextClockEventCycles;
            Cpu.Cycles = null == due ? Cpu.Cycles + 1 : Math.Max(Cpu.Cycles + 1, due.Value);
            Cpu.Tick();
            return;
        }
        if (Cpu.Sleeping)
        {
            long? next = Cpu.NextClockEventCycles;
            Cpu.Cycles = null == next ? Cpu.Cycles + 1 : Math.Max(Cpu.Cycles, next.Value);
        }
        else
        {
            AvrInstruction.Execute(Cpu);
        }
        Cpu.Tick();
    }

    /// <summary>Runs until <paramref name="cycles"/> more CPU cycles have passed (the last instruction may overrun).</summary>
    public void RunCycles(long cycles)
    {
        long end = Cpu.Cycles + cycles;
        while (Cpu.Cycles < end)
        {
            if ((HeldInReset || Cpu.Cycles < Cpu.StalledUntil)
                && (null == Cpu.NextClockEventCycles || end < Cpu.NextClockEventCycles.Value))
            {
                Cpu.Cycles = end;
                Cpu.Tick();
                break;
            }
            if (Cpu.Sleeping)
            {
                long? next = Cpu.NextClockEventCycles;
                bool wakeToStart = Cpu.InterruptsEnabled && 0 <= Cpu.NextInterrupt && !Cpu.WakingUp;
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

    /// <summary>Runs for <paramref name="milliseconds"/> of simulated time at 16 MHz.</summary>
    public void RunMilliseconds(double milliseconds) => RunCycles((long)Math.Round(milliseconds * FrequencyHz / 1000));

    /// <summary>The port and bit of Arduino pin <paramref name="pin"/>: D0 to D7 are PD0 to PD7, D8 to D13 are PB0 to
    /// PB5, and A0 to A5 (14 to 19) are PC0 to PC5.</summary>
    public (AvrIoPort Port, int Bit) PortPin(int pin) => pin switch
    {
        >= 0 and <= 7 => (PortD, pin),
        >= 8 and <= 13 => (PortB, pin - 8),
        >= A0 and <= A5 => (PortC, pin - A0),
        _ => throw new ArgumentOutOfRangeException(nameof(pin), pin, "An Arduino Uno pin is 0 to 19 (A0 to A5 are 14 to 19)."),
    };

    /// <summary>The header name of Arduino pin <paramref name="pin"/>: "D0" to "D13", or "A0" to "A5" for 14 to 19.</summary>
    public static string PinName(int pin) => A0 <= pin ? $"A{pin - A0}" : $"D{pin}";

    public IDigitalPin Pin(string name) => pinsByName.TryGetValue(name, out var pin)
        ? pin
        : throw new ArgumentException($"The Arduino Uno has no pin \"{name}\"; its pins are D0 to D13 and A0 to A5.", nameof(name));

    /// <summary>Starts recording the levels of the pins named <paramref name="names"/> (all pins when none are named),
    /// for a timing view or a VCD file.</summary>
    public Debugging.PinRecorder RecordPins(params string[] names) =>
        new(Cpu, FrequencyHz, (0 == names.Length ? PinNames : names).Select(name => (AvrDigitalPin)Pin(name)));

    /// <summary>Arduino pin <paramref name="pin"/> by number (A0 to A5 are 14 to 19).</summary>
    public IDigitalPin Pin(int pin) => pins[PortPinIndex(pin)];

    /// <summary>
    /// Sets the voltage on analog input <paramref name="name"/>: A0 to A5 (the ADC inputs), or D6 and D7 (AIN0 and
    /// AIN1, the analog comparator inputs).
    /// </summary>
    public void SetAnalogVoltage(string name, double volts)
    {
        switch (name)
        {
            case "D6":
                Comparator.SetInputVoltages(volts, Comparator.Ain1Volts);
                return;
            case "D7":
                Comparator.SetInputVoltages(Comparator.Ain0Volts, volts);
                return;
        }
        if (2 != name.Length || 'A' != name[0] || '0' > name[1] || '5' < name[1])
        {
            throw new ArgumentException(
                $"The Arduino Uno's analog inputs are A0 to A5, and D6 and D7 (AIN0 and AIN1), not \"{name}\".", nameof(name));
        }
        SetAnalogVoltage(name[1] - '0', volts);
    }

    public double TimeSeconds => Clock.TimeNanos / 1e9;

    public void Schedule(double delaySeconds, Action action) =>
        Cpu.AddClockEvent(action, Math.Max(1, (long)Math.Round(delaySeconds * Clock.Frequency)));

    private static int PortPinIndex(int pin) => 0 <= pin && PinCount > pin
        ? pin
        : throw new ArgumentOutOfRangeException(nameof(pin), pin, "An Arduino Uno pin is 0 to 19 (A0 to A5 are 14 to 19).");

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

    /// <summary>Sets the voltage on analog input <paramref name="channel"/> (0 for A0 to 5 for A5).</summary>
    public void SetAnalogVoltage(int channel, double volts)
    {
        if (0 > channel || 5 < channel)
        {
            throw new ArgumentOutOfRangeException(nameof(channel), channel, "An Arduino Uno analog input is 0 to 5.");
        }
        Adc.ChannelValues[channel] = volts;
        Comparator.Update();
    }
}
