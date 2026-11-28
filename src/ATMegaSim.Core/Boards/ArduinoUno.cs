// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "Resetting the
// AVR", "Register Summary", and "Sleep Modes"; Arduino Uno Rev3 pin mapping.

using ATMegaSim.Core.Cpu;
using ATMegaSim.Core.Loading;
using ATMegaSim.Core.Peripherals;

namespace ATMegaSim.Core.Boards;

/// <summary>
/// An Arduino Uno R3: an ATmega328P at 16 MHz with all of its simulated peripherals connected, the Uno's pin
/// numbering, and a run loop. The program starts at address 0; the Optiboot bootloader is not simulated.
/// </summary>
public sealed class ArduinoUno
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
    private const byte PORF = 0x01, EXTRF = 0x02;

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
    public AvrEeprom Eeprom { get; }
    public IEepromBackend EepromBackend { get; }
    public AvrClock Clock { get; }
    public AvrWatchdog Watchdog { get; }

    /// <param name="eepromBackend">The EEPROM contents; null for a new, erased EEPROM.</param>
    public ArduinoUno(IEepromBackend? eepromBackend = null)
    {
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
        EepromBackend = eepromBackend ?? new EepromMemoryBackend(EepromBytes);
        Eeprom = new AvrEeprom(Cpu, EepromBackend, AvrEepromConfigs.Eeprom, FrequencyHz);
        Clock = new AvrClock(Cpu, FrequencyHz);
        Watchdog = new AvrWatchdog(Cpu, AvrWatchdogConfigs.Watchdog, Clock) { OnSystemReset = ResetPeripherals };
        PowerOn();
    }

    /// <summary>Loads an Intel HEX file into flash. Returns the number of bytes loaded.</summary>
    public int LoadHex(string hexText) => IntelHex.Load(hexText, Cpu);

    /// <summary>Loads a binary image into flash at byte address 0.</summary>
    public void LoadProgram(ReadOnlySpan<byte> image) => Cpu.LoadProgramBytes(image);

    /// <summary>A power-on reset: every reset flag but PORF clear, and the cycle counter at 0.</summary>
    public void PowerOn()
    {
        Cpu.Cycles = 0;
        Cpu.Data[MCUSR] = 0;
        ResetPeripherals();
        Cpu.Data[MCUSR] = PORF;
    }

    /// <summary>A reset from the RESET pin (the Uno's reset button): sets EXTRF in MCUSR.</summary>
    public void PressReset()
    {
        ResetPeripherals();
        Cpu.Data[MCUSR] |= EXTRF;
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
            if (Cpu.Sleeping && null == Cpu.NextClockEventCycles)
            {
                // Asleep with nothing scheduled: only an input pin change can wake the CPU, so skip ahead.
                Cpu.Cycles = end;
                Cpu.Tick();
                break;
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
    }
}
