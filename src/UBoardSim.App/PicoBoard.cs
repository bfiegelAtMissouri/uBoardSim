// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Firmware;
using UBoardSim.Rp2040;
using UBoardSim.Rp2350;

namespace UBoardSim.App;

/// <summary>The two Raspberry Pi boards the Pico window shows.</summary>
public enum PicoModel
{
    /// <summary>The Raspberry Pi Pico: an RP2040 with 2 MB of flash.</summary>
    Pico,

    /// <summary>The Raspberry Pi Pico 2: an RP2350A with 4 MB of flash, running its Arm cores.</summary>
    Pico2,
}

/// <summary>
/// A Raspberry Pi Pico or Pico 2 board around its chip: the LED on GP25, the BOOTSEL button, UART0 as the serial
/// console, and GPIO pins that can be driven from outside. Driven pins and the BOOTSEL button keep their state through
/// chip resets.
/// </summary>
public sealed class PicoBoard
{
    /// <summary>The GPIO that drives the board's LED.</summary>
    public const int LedPin = 25;

    /// <summary>The GPIO pins of the chip (the RP2040, and the RP2350A in its 60-pin package, have 30).</summary>
    public const int GpioPins = 30;

    /// <summary>The RP2040's boot ROM size in bytes.</summary>
    public const int Rp2040RomSize = 16 << 10;

    /// <summary>The RP2350's boot ROM, release A4 of pico-bootrom-rp2350 (the version in the A4 chips).</summary>
    public static readonly FirmwareFile Rp2350Rom = new(
        "rp2350_rom_a4.bin",
        "the RP2350 boot ROM (Raspberry Pi pico-bootrom-rp2350 A4)",
        new Uri("https://github.com/raspberrypi/pico-bootrom-rp2350/releases/download/A4/bootrom-combined.bin"),
        null,
        "c5f9c48c6539f043c423344a53ceaea3774dd1e4c337af49da741a5d259c84bc");

    /// <summary>The name under which the firmware folder keeps an RP2040 boot ROM chosen by the user.</summary>
    public const string Rp2040RomName = "rp2040_rom.bin";

    public PicoModel Model { get; }

    readonly Rp2040Chip? rp2040;
    readonly Rp2350Chip? rp2350;
    readonly bool?[] driven = new bool?[GpioPins];
    readonly Queue<byte> typed = new();
    bool bootsel;
    int resetsSeen;

    /// <summary>Called with each byte UART0 sends.</summary>
    public event Action<byte>? UartWritten;

    /// <param name="model">The board.</param>
    /// <param name="rom">The chip's boot ROM image.</param>
    public PicoBoard(PicoModel model, byte[] rom)
    {
        Model = model;
        if (PicoModel.Pico == model)
        {
            rp2040 = new Rp2040Chip(2 << 20);
            rp2040.LoadRom(rom);
            rp2040.ConsoleWritten += value => UartWritten?.Invoke(value);
        }
        else
        {
            rp2350 = new Rp2350Chip(4 << 20);
            rp2350.LoadRom(rom);
            rp2350.ConsoleWritten += value => UartWritten?.Invoke(value);
        }
        Restore();
    }

    /// <summary>Emulated time since power-on, in seconds.</summary>
    public double Seconds => (null != rp2040 ? rp2040.TimePicoseconds : rp2350!.TimePicoseconds) / 1e12;

    /// <summary>The number of chip resets, including those the program or the watchdog makes.</summary>
    public int ResetCount => null != rp2040 ? rp2040.ResetCount : rp2350!.ResetCount;

    /// <summary>Writes a UF2 file's blocks for this chip into the flash. Returns the number of blocks written; 0 means
    /// the file holds nothing for this chip.</summary>
    public int LoadUf2(byte[] file) => null != rp2040 ? rp2040.LoadUf2(file) : rp2350!.LoadUf2(file);

    /// <summary>Resets the chip, as the RUN pin does. The flash keeps its program.</summary>
    public void Reset()
    {
        if (null != rp2040) rp2040.Reset();
        else rp2350!.Reset();
        Restore();
    }

    /// <summary>Runs at least <paramref name="seconds"/> of emulated time.</summary>
    public void Run(double seconds)
    {
        ulong stop = (ulong)(Seconds * 1e12 + seconds * 1e12);
        while ((null != rp2040 ? rp2040.TimePicoseconds : rp2350!.TimePicoseconds) < stop)
        {
            if (0 < typed.Count) Feed();
            if (null != rp2040) rp2040.RunRound();
            else rp2350!.RunRound();
            if (ResetCount != resetsSeen) Restore();
        }
    }

    /// <summary>Sends text to UART0's receiver, a byte at a time as the receive FIFO empties.</summary>
    public void Type(string text)
    {
        foreach (byte value in System.Text.Encoding.UTF8.GetBytes(text)) typed.Enqueue(value);
    }

    void Feed()
    {
        var uart = null != rp2040 ? rp2040.Uart[0] : rp2350!.Uart[0];
        // UARTFR.RXFE: the receive FIFO is empty.
        if (0 != (uart.Read(0x18) & 0x10)) uart.Receive(typed.Dequeue());
    }

    /// <summary>The pin's level: what the chip drives, else what is driven from outside, else its pull.</summary>
    public bool Level(int pin) => null != rp2040 ? rp2040.Gpio.Level(pin) : rp2350!.Gpio.Level(pin);

    /// <summary>Whether the chip drives the pin.</summary>
    public bool IsOutput(int pin) => null != rp2040 ? rp2040.Gpio.PadOutput(pin).Enable : rp2350!.Gpio.PadOutput(pin).Enable;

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

    /// <summary>Applies the outside drives and the button to the chip's peripherals, which a reset rebuilds.</summary>
    void Restore()
    {
        resetsSeen = ResetCount;
        for (int pin = 0; GpioPins > pin; ++pin)
            if (driven[pin] is bool level) Drive(pin, level);
        Bootsel = bootsel;
    }
}
