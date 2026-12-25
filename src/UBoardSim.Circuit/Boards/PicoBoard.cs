// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Core.Debugging;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;
using UBoardSim.Rp2350;

namespace UBoardSim.Circuit.Boards;

/// <summary>The two Raspberry Pi boards the Pico window shows.</summary>
public enum PicoModel
{
    /// <summary>The Raspberry Pi Pico: an RP2040 with 2 MB of flash.</summary>
    Pico,

    /// <summary>The Raspberry Pi Pico 2: an RP2350A with 4 MB of flash, running its Arm cores.</summary>
    Pico2,
}

/// <summary>
/// A Raspberry Pi Pico or Pico 2 board around its chip: the LED on GP25, the BOOTSEL button, the USB connector (to a
/// computer that opens the board's USB serial port), UART0 as a serial console, VBUS sensed on GP24 and VSYS / 3 on
/// ADC3 (GP29), and GPIO pins that can be driven from outside. Driven pins and the BOOTSEL button keep their state
/// through chip resets. The serial console also reads GP0 as 115200 baud serial while a PIO block drives it.
/// </summary>
public sealed class PicoBoard
{
    /// <summary>The GPIO that drives the board's LED.</summary>
    public const int LedPin = 25;

    /// <summary>The GPIO that senses VBUS (high while the USB cable powers the board).</summary>
    public const int VbusSensePin = 24;

    /// <summary>The GPIO pins of the chip (the RP2040, and the RP2350A in its 60-pin package, have 30).</summary>
    public const int GpioPins = 30;

    /// <summary>The RP2040's boot ROM size in bytes.</summary>
    public const int Rp2040RomSize = 16 << 10;

    /// <summary>VSYS with the board powered from USB: 5 V less the drop of the Schottky diode between VBUS and VSYS
    /// (about 0.3 V).</summary>
    public const double UsbPoweredVsys = 4.7;

    /// <summary>The RP2040's boot ROM as an ELF file, release b2 of pico-bootrom-rp2040 (the version in the B2 chips).</summary>
    public static readonly FirmwareFile Rp2040Rom = new(
        "rp2040_rom_b2.elf",
        "the RP2040 boot ROM (Raspberry Pi pico-bootrom-rp2040 b2)",
        new Uri("https://github.com/raspberrypi/pico-bootrom-rp2040/releases/download/b2/b2.elf"),
        null,
        "3a3c4c617d83bc9b910a6fa7bfdffa11ce26ff89370271d861507be821cc49aa");

    /// <summary>The RP2350's boot ROM, release A4 of pico-bootrom-rp2350 (the version in the A4 chips).</summary>
    public static readonly FirmwareFile Rp2350Rom = new(
        "rp2350_rom_a4.bin",
        "the RP2350 boot ROM (Raspberry Pi pico-bootrom-rp2350 A4)",
        new Uri("https://github.com/raspberrypi/pico-bootrom-rp2350/releases/download/A4/bootrom-combined.bin"),
        null,
        "c5f9c48c6539f043c423344a53ceaea3774dd1e4c337af49da741a5d259c84bc");

    /// <summary>The name under which the firmware folder keeps an RP2040 boot ROM chosen by the user.</summary>
    public const string Rp2040RomName = "rp2040_rom.bin";

    /// <summary>The published boot ROM of a board's chip.</summary>
    public static FirmwareFile RomFile(PicoModel model) => PicoModel.Pico == model ? Rp2040Rom : Rp2350Rom;

    /// <summary>The ROM's contents from its published file: the RP2040's is an ELF file with one segment at address 0.</summary>
    public static byte[] RomImage(PicoModel model, byte[] file) =>
        PicoModel.Pico == model ? ElfImage.Parse(file).Segments.First(segment => 0 == segment.PhysicalAddress && 0 < segment.Data.Length).Data : file;

    public PicoModel Model { get; }

    readonly Rp2040Chip? rp2040;
    readonly Rp2350Chip? rp2350;
    readonly bool?[] driven = new bool?[GpioPins];
    readonly Queue<byte> typed = new();
    readonly UartPinDecoder gp0Decoder = new(115200);
    bool bootsel;
    int resetsSeen;

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? UartWritten;

    /// <summary>Called with the bytes the board sends to the computer over its USB serial port.</summary>
    public event Action<byte[]>? UsbWritten;

    /// <summary>Called with each byte read from GP0 while a PIO block drives it (a PIO UART on the console's pin).
    /// </summary>
    public event Action<byte>? Gp0Decoded;

    /// <summary>Called when the level of a pin in <see cref="WatchedPins"/> changes, with the pin and its level.
    /// </summary>
    public event Action<int, bool>? PinChanged;

    /// <summary>Called when the pad of a pin in <see cref="WatchedPins"/> starts or stops driving it and its level stays.</summary>
    public event Action<int>? PadChanged;

    ulong watchedPins;

    /// <summary>The pins (bit n for GPn) whose level changes <see cref="PinChanged"/> reports.</summary>
    public ulong WatchedPins
    {
        get => watchedPins;
        set
        {
            watchedPins = value;
            Restore();
        }
    }

    /// <param name="model">The board.</param>
    /// <param name="rom">The chip's boot ROM image.</param>
    /// <param name="bareFlashBytes">For a bare chip without a board, its flash chip's size; null for a board.</param>
    public PicoBoard(PicoModel model, byte[] rom, int? bareFlashBytes = null)
    {
        Model = model;
        if (PicoModel.Pico == model)
        {
            rp2040 = new Rp2040Chip(bareFlashBytes ?? 2 << 20);
            rp2040.LoadRom(rom);
            rp2040.ConsoleWritten += value => UartWritten?.Invoke(value);
        }
        else
        {
            rp2350 = new Rp2350Chip(bareFlashBytes ?? 4 << 20);
            rp2350.LoadRom(rom);
            rp2350.ConsoleWritten += value => UartWritten?.Invoke(value);
        }
        if (null == bareFlashBytes)
        {
            Connections.AdcVoltages[3] = UsbPoweredVsys / 3;
            driven[VbusSensePin] = true;
        }
        Connections.UsbHost.SerialReceived = data => UsbWritten?.Invoke(data);
        // The console on UART0, as a serial adapter on its pins.
        Connections.SerialTerminals[0] = SerialTerminal.AtFreePin;
        gp0Decoder.Received = value => Gp0Decoded?.Invoke(value);
        Restore();
    }

    /// <summary>The RP2040, or null on a Pico 2.</summary>
    public Rp2040Chip? Rp2040 => rp2040;

    /// <summary>The RP2350, or null on a Pico.</summary>
    public Rp2350Chip? Rp2350 => rp2350;

    /// <summary>The flash chip on the QSPI pins.</summary>
    public QspiFlash FlashChip => null != rp2040 ? rp2040.Flash : rp2350!.Flash;

    /// <summary>The devices and voltages connected to the chip's peripherals, and the computer on the USB cable.
    /// </summary>
    public PeripheralConnections Connections => null != rp2040 ? rp2040.Connections : rp2350!.Connections;

    /// <summary>The chip's PWM, ADC, SPI, I2C, DMA, PIO, and USB.</summary>
    public PeripheralSet Peripherals => null != rp2040 ? rp2040.Peripherals : rp2350!.Peripherals;

    IPinBank Pins => null != rp2040 ? rp2040.Gpio : rp2350!.Gpio;

    public ulong SystemHz => null != rp2040 ? rp2040.Clocks.SysHz : rp2350!.Clocks.SystemHz;

    /// <summary>Emulated time since power-on, in seconds.</summary>
    public double Seconds => (null != rp2040 ? rp2040.TimePicoseconds : rp2350!.TimePicoseconds) / 1e12;

    /// <summary>The number of chip resets, including those the program or the watchdog makes.</summary>
    public int ResetCount => null != rp2040 ? rp2040.ResetCount : rp2350!.ResetCount;

    /// <summary>Writes a UF2 file's blocks for this chip into the flash. Returns the number of blocks written; 0 means
    /// the file holds nothing for this chip.</summary>
    public int LoadUf2(byte[] file) => null != rp2040 ? rp2040.LoadUf2(file) : rp2350!.LoadUf2(file);

    /// <summary>The flash chip's contents.</summary>
    public byte[] Flash => FlashChip.Data;

    /// <summary>Resets the chip, as the RUN pin does. The flash keeps its program.</summary>
    public void Reset()
    {
        if (null != rp2040) rp2040.Reset();
        else rp2350!.Reset();
        Restore();
    }

    /// <summary>The chip, as a debugger sees it.</summary>
    public IArmDebugTarget DebugTarget => null != rp2040 ? rp2040 : rp2350!;

    /// <summary>GDB's protocol for the chip: for a Pico 2, of the architecture it runs when a debugger attaches.</summary>
    public IGdbStub NewGdbStub() => null != rp2040 ? new ArmGdbStub(rp2040)
        : new SelectedGdbStub(() => rp2350!.IsRiscV(0) ? new RiscVGdbStub(rp2350, RiscVGdbStub.Hazard3CsrNames) : new ArmGdbStub(rp2350));

    /// <summary>True while a debugger holds the cores halted: <see cref="Run"/> runs neither core, while time and the
    /// peripherals go on.</summary>
    public bool Halted => DebugTarget.Execution.Halted;

    /// <summary>The cycles of clk_sys since power-on, as of the last round.</summary>
    public ulong SystemCycles => null != rp2040 ? rp2040.SystemCycles : rp2350!.SystemCycles;

    /// <summary>The cycle of clk_sys that the pin change under way belongs to.</summary>
    public ulong PinChangeCycle => Pins.CycleCount;

    /// <summary>Emulated time since power-on, in picoseconds.</summary>
    public ulong Picoseconds => null != rp2040 ? rp2040.TimePicoseconds : rp2350!.TimePicoseconds;

    /// <summary>The time, in picoseconds since power-on, by which a round in which every core sleeps must end; null for
    /// none.</summary>
    public ulong? OutsideDeadlinePicoseconds
    {
        get => null != rp2040 ? rp2040.OutsideDeadlinePicoseconds : rp2350!.OutsideDeadlinePicoseconds;
        set
        {
            if (null != rp2040) rp2040.OutsideDeadlinePicoseconds = value;
            else rp2350!.OutsideDeadlinePicoseconds = value;
        }
    }

    /// <summary>The picoseconds for which the chip sleeps on, unless a pin's level wakes it; 0 while it works.</summary>
    public ulong SleepPicoseconds => 0 < typed.Count || ResetCount != resetsSeen ? 0 : rp2040?.SleepPicoseconds ?? rp2350!.SleepPicoseconds;

    /// <summary>Runs one round of the chip (each core for a turn of up to <c>Quantum</c> cycles, or every core asleep
    /// until its next event, <see cref="OutsideDeadlinePicoseconds"/> at the latest).</summary>
    public void RunRound()
    {
        if (ResetCount != resetsSeen) Restore();
        if (0 < typed.Count) Feed();
        if (null != rp2040) rp2040.RunRound();
        else rp2350!.RunRound();
        if (ResetCount != resetsSeen) Restore();
        gp0Decoder.Advance(null != rp2040 ? rp2040.SystemCycles : rp2350!.SystemCycles, SystemHz);
    }

    /// <summary>Runs at least <paramref name="seconds"/> of emulated time.</summary>
    public void Run(double seconds)
    {
        if (ResetCount != resetsSeen) Restore();
        ulong stop = (ulong)(Seconds * 1e12 + seconds * 1e12);
        while ((null != rp2040 ? rp2040.TimePicoseconds : rp2350!.TimePicoseconds) < stop)
        {
            if (0 < typed.Count) Feed();
            if (null != rp2040) rp2040.RunRound();
            else rp2350!.RunRound();
            if (ResetCount != resetsSeen) Restore();
        }
        gp0Decoder.Advance(null != rp2040 ? rp2040.SystemCycles : rp2350!.SystemCycles, SystemHz);
    }

    /// <summary>Sends text to UART0's receiver, a byte at a time as the receive FIFO empties, and to the board's USB
    /// serial port.</summary>
    public void Type(string text)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        foreach (byte value in bytes) typed.Enqueue(value);
        if (Connections.UsbHost.SerialOpen) Connections.UsbHost.SendSerial(bytes);
    }

    void Feed()
    {
        var uart = null != rp2040 ? rp2040.Uart[0] : rp2350!.Uart[0];
        // UARTFR.RXFE: the receive FIFO is empty.
        if (0 != (uart.Read(0x18) & 0x10)) uart.Receive(typed.Dequeue());
    }

    /// <summary>The pin's level: what the chip drives, else what is driven from outside, else its pull.</summary>
    public bool Level(int pin) => Pins.Level(pin);

    /// <summary>How a pad drives its pin: its output and output enable (after the overrides, the pad's output disable,
    /// and on the RP2350 its isolation latch), its pull-up and pull-down, and its drive strength in mA.</summary>
    public readonly record struct PadDrive(bool Enable, bool Output, bool PullUp, bool PullDown, int Milliamps);

    /// <summary>How pad <paramref name="pin"/> drives its pin.</summary>
    public PadDrive Pad(int pin)
    {
        var (output, enable) = null != rp2040 ? rp2040.Gpio.PadOutput(pin) : rp2350!.Gpio.PadOutput(pin);
        uint pad = null != rp2040 ? rp2040.Gpio.Pad[pin] : rp2350!.Gpio.Pad[pin];
        // PADS_BANK0 GPIO DRIVE (bits 5:4): 2, 4, 8, or 12 mA.
        int milliamps = ((pad >> 4) & 3) switch { 0 => 2, 1 => 4, 2 => 8, _ => 12 };
        return new PadDrive(enable, output, 0 != (pad & 8), 0 != (pad & 4), milliamps);
    }

    /// <summary>Whether the chip drives the pin.</summary>
    public bool IsOutput(int pin) => null != rp2040 ? rp2040.Gpio.PadOutput(pin).Enable : rp2350!.Gpio.PadOutput(pin).Enable;

    /// <summary>The LED's brightness from 0 to 1: the duty cycle while PWM drives GP25, else its level.</summary>
    public double LedBrightness
    {
        get
        {
            if (Pwm.Function == Pins.Function(LedPin) && IsOutput(LedPin))
                return Peripherals.Pwm.DutyCycle(Pwm.SliceOf(LedPin), LedPin & 1);
            return Level(LedPin) ? 1 : 0;
        }
    }

    /// <summary>The level driven onto the pin from outside, or null for none.</summary>
    public bool? Driven(int pin) => driven[pin];

    /// <summary>Drives the pin from outside: high, low, or (null) not at all.</summary>
    public void Drive(int pin, bool? level)
    {
        driven[pin] = level;
        if (null != rp2040) rp2040.Gpio.Drive(pin, level);
        else rp2350!.Gpio.Drive(pin, level);
    }

    /// <summary>Whether the BOOTSEL button is held. The boot ROM reads it at reset; programs can read it too.</summary>
    public bool Bootsel
    {
        get => bootsel;
        set
        {
            bootsel = value;
            if (null != rp2040) rp2040.IoQspi.BootselPressed = value;
            else rp2350!.QspiPins.BootselPressed = value;
        }
    }

    /// <summary>The voltage on ADC input <paramref name="channel"/> (0 to 2 are GP26 to GP28 on the header).</summary>
    public double? AdcVoltage(int channel) => Connections.AdcVoltages[channel];

    /// <summary>Applies a voltage to ADC input <paramref name="channel"/>; null leaves the pin's digital level.</summary>
    public void SetAdcVoltage(int channel, double? volts)
    {
        Connections.AdcVoltages[channel] = volts;
    }

    /// <summary>The chip's temperature, which its temperature sensor reads.</summary>
    public double TemperatureCelsius
    {
        get => Connections.TemperatureCelsius;
        set
        {
            Connections.TemperatureCelsius = value;
            Peripherals.Adc.TemperatureCelsius = value;
        }
    }

    /// <summary>Applies the outside drives, the button, and the GP0 reader to the chip's GPIOs and peripherals, which a
    /// reset rebuilds.</summary>
    void Restore()
    {
        resetsSeen = ResetCount;
        for (int pin = 0; GpioPins > pin; ++pin)
            if (driven[pin] is bool level) Drive(pin, level);
        Bootsel = bootsel;
        Peripherals.Adc.TemperatureCelsius = Connections.TemperatureCelsius;
        Action<int, bool> watch = (pin, level) =>
        {
            if (0 != (watchedPins & (1UL << pin))) PinChanged?.Invoke(pin, level);
            if (0 != pin) return;
            uint function = Pins.Function(0);
            if (6 <= function && 8 >= function) gp0Decoder.Level(level, Pins.CycleCount, SystemHz);
        };
        Action<int> pad = pin =>
        {
            if (0 != (watchedPins & (1UL << pin))) PadChanged?.Invoke(pin);
        };
        if (null != rp2040)
        {
            rp2040.Gpio.PinWatchMask = 1 | watchedPins;
            rp2040.Gpio.PinChanged = watch;
            rp2040.Gpio.PadChanged = pad;
        }
        else
        {
            rp2350!.Gpio.PinWatchMask = 1 | watchedPins;
            rp2350.Gpio.PinChanged = watch;
            rp2350.Gpio.PadChanged = pad;
        }
    }
}
