// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// References: Arduino's ABX00083 (Nano ESP32) datasheet and full pinout; the arduino-esp32 core's variant files for
// the board (variants/arduino_nano_nora: pins_arduino.h, io_pin_remap.cpp, variant.cpp) and its boards.txt entry
// (nano_nora); Arduino's schematic for the board (ABX00083-schematics.pdf, V0.3); u-blox's NORA-W10 data sheet (UBX-21036702) for the module's PSRAM.

using System.Text;
using UBoardSim.Components;
using UBoardSim.Esp32.Network;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// The Arduino Nano ESP32 (ABX00083): an ESP32-S3 in a u-blox NORA-W106-10B module (the ESP32-S3R8, with 8 MB of
/// octal PSRAM inside), 16 MB of quad SPI flash beside it, the Nano's two rows of 15 header pins, the USB-C port to the
/// chip's USB-OTG controller (TinyUSB, Arduino's default USB mode for the board), LED_BUILTIN on GPIO48 (D13), an RGB LED
/// whose red, green, and blue cathodes are on GPIO46, GPIO0, and GPIO45 (common anode: a low pin lights its color), and
/// a RESET button. The B1 header pin is GPIO0, which grounding at reset selects the bootloader; B0 is GPIO46.
/// <para>
/// A sketch built with the Arduino core's default pin numbering ("By Arduino pin") turns D0 to D13 and A0 to A7 into
/// GPIO numbers in its own code (io_pin_remap.cpp), so the chip sees only GPIO numbers: <see cref="ArduinoPins"/> is
/// that table, and the header's labels come from it.
/// </para>
/// </summary>
public sealed class ArduinoNanoEsp32
{
    public const int FlashSize = 16 << 20, PsramSize = 8 << 20;

    /// <summary>LED_BUILTIN (D13, also SCK), and the RGB LED's cathodes LED_RED (also B0), LED_GREEN (also B1), and
    /// LED_BLUE.</summary>
    public const int LedBuiltin = 48, LedRed = 46, LedGreen = 0, LedBlue = 45;

    /// <summary>The B0 and B1 header pins (GPIO46 and GPIO0); grounding B1 at reset enters the bootloader.</summary>
    public const int BootPin0 = 46, BootPin1 = 0;

    /// <summary>VIN with the board powered from USB: 5 V less the drop of the Schottky diode between VBUS and VIN (a
    /// PMEG6020AELR; about 0.3 V).</summary>
    public const double UsbPoweredVin = 4.7;

    /// <summary>TX (D1) and RX (D0): UART0's pins.</summary>
    public const int SerialTx = 43, SerialRx = 44;

    /// <summary>
    /// The GPIO of each Arduino pin number, as the core's io_pin_remap.cpp gives them (TO_GPIO_NUMBER): D0 to D13, then
    /// LED_RED, LED_GREEN, LED_BLUE, then A0 to A7.
    /// </summary>
    public static readonly IReadOnlyList<(string Name, int Gpio)> ArduinoPins =
    [
        ("D0", 44), ("D1", 43), ("D2", 5), ("D3", 6), ("D4", 7), ("D5", 8), ("D6", 9), ("D7", 10), ("D8", 17),
        ("D9", 18), ("D10", 21), ("D11", 38), ("D12", 47), ("D13", 48), ("LED_RED", 46), ("LED_GREEN", 0),
        ("LED_BLUE", 45), ("A0", 1), ("A1", 2), ("A2", 3), ("A3", 4), ("A4", 11), ("A5", 12), ("A6", 13), ("A7", 14),
    ];

    /// <summary>A header pin: its label on the board and its GPIO, or -1 for a power or reset pin.</summary>
    public sealed record HeaderPin(string Label, int Gpio)
    {
        /// <summary>The label with its GPIO, as the board view shows it: "D13 (GPIO48)".</summary>
        public string Text => 0 <= Gpio ? $"{Label} (GPIO{Gpio})" : Label;
    }

    /// <summary>The analog header (JP1 in Arduino's datasheet), pin 1 first, at the USB connector's end.</summary>
    public static readonly IReadOnlyList<HeaderPin> AnalogHeader =
    [
        new("D13", 48), new("3V3", -1), new("B0", 46), new("A0", 1), new("A1", 2), new("A2", 3), new("A3", 4),
        new("A4", 11), new("A5", 12), new("A6", 13), new("A7", 14), new("VBUS", -1), new("B1", 0), new("GND", -1),
        new("VIN", -1),
    ];

    /// <summary>The digital header (JP2 in Arduino's datasheet), pin 1 first, at the USB connector's end.</summary>
    public static readonly IReadOnlyList<HeaderPin> DigitalHeader =
    [
        new("D12", 47), new("D11", 38), new("D10", 21), new("D9", 18), new("D8", 17), new("D7", 10), new("D6", 9),
        new("D5", 8), new("D4", 7), new("D3", 6), new("D2", 5), new("GND", -1), new("RST", -1), new("D0", 44),
        new("D1", 43),
    ];

    /// <summary>The GPIO of an Arduino pin name (D0 to D13, A0 to A7, LED_RED, LED_GREEN, LED_BLUE, or LED_BUILTIN), or
    /// -1.</summary>
    public static int GpioOf(string name)
    {
        if ("LED_BUILTIN" == name) return LedBuiltin;
        foreach (var (pinName, gpio) in ArduinoPins)
            if (pinName == name) return gpio;
        return -1;
    }

    /// <summary>The Arduino pin number of a GPIO as the core's gpioNumberToDigitalPin gives it, or -1 if no Arduino pin
    /// uses it.</summary>
    public static int ArduinoPinOf(int gpio)
    {
        for (int pin = 0; ArduinoPins.Count > pin; ++pin)
            if (gpio == ArduinoPins[pin].Gpio) return pin;
        return -1;
    }

    sealed class Pin(ArduinoNanoEsp32 board, int number) : IDigitalPin
    {
        public string Name { get; } = PinName(number);

        public PinDrive Drive
        {
            get
            {
                var gpio = board.Chip.Bus.Peripherals.Gpio;
                ulong bit = 1ul << number;
                if (0 == (gpio.Enable & bit)) return PinDrive.Input;
                return 0 != (gpio.Output & bit) ? PinDrive.High : PinDrive.Low;
            }
        }

        public event Action<IDigitalPin>? DriveChanged;

        public void Raise() => DriveChanged?.Invoke(this);

        public void Apply(bool high)
        {
            board.Chip.Bus.Peripherals.Gpio.SetInput(number, high);
            board.Chip.Bus.InterruptsDirty = true;
        }

        static string PinName(int gpio)
        {
            foreach (var header in new[] { AnalogHeader, DigitalHeader })
                foreach (var pin in header)
                    if (gpio == pin.Gpio) return pin.Label;
            return $"GPIO{gpio}";
        }
    }

    readonly Pin?[] pins = new Pin?[Peripherals.Gpio.Pins];
    readonly List<II2cDevice> i2cDevices = [];
    readonly Dictionary<int, double> pinVolts = [];
    Func<byte[], int, byte[]>? spiDevice;

    public Esp32S3 Chip { get; }

    /// <summary>The board's Wi-Fi and Bluetooth.</summary>
    public BoardRadio Radio { get; }

    /// <param name="romElf">The ESP32-S3 mask ROM (<see cref="Firmware.FirmwareStore.Esp32S3Rom"/>).</param>
    /// <param name="mac">The MAC address in eFuse; null for the chip's default.</param>
    public ArduinoNanoEsp32(byte[] romElf, byte[]? mac = null)
    {
        Chip = new Esp32S3(FlashSize, PsramSize, mac);
        Chip.LoadRom(romElf);
        Radio = new BoardRadio(RadioChip.Of(Chip));
        Connect();
        Chip.Rebooted += () =>
        {
            Connect();
            foreach (var pin in pins) pin?.Raise();
        };
    }

    /// <summary>Connects the board's parts to the chip's peripherals (again after a chip reset, when the peripherals
    /// are new).</summary>
    void Connect()
    {
        var peripherals = Chip.Bus.Peripherals;
        peripherals.Gpio.OutputChanged = (pin, _) => pins[pin]?.Raise();
        foreach (var controller in peripherals.I2c)
        {
            controller.Devices.Clear();
            controller.Devices.AddRange(i2cDevices);
        }
        foreach (var host in peripherals.GpSpi) host.Device = spiDevice;
        // 976 kΩ from each of the RGB LED's cathodes to 3.3 V, and from LED_BUILTIN's pin to ground.
        foreach (int cathode in new[] { LedRed, LedGreen, LedBlue }) peripherals.Gpio.SetWeakBoardPullUp(cathode);
        peripherals.Gpio.SetDrained(LedBuiltin);
        peripherals.Rtc.PinVolts = pin => pinVolts.TryGetValue(pin, out double volts) ? volts : 0;
    }

    /// <summary>The pin a part wires to, by GPIO number; its name is the header label (D2, A0, B1) where it has one.
    /// </summary>
    public IDigitalPin GetPin(int gpio) => pins[gpio] ??= new Pin(this, gpio);

    /// <summary>The pin a part wires to, by Arduino pin name (D2, A0, LED_BUILTIN).</summary>
    public IDigitalPin GetPin(string name) =>
        GpioOf(name) is var gpio and >= 0 ? GetPin(gpio) : throw new ArgumentException($"The Nano ESP32 has no pin {name}.", nameof(name));

    /// <summary>Connects a device to the I2C bus: either I2C controller reaches it, whatever pins the program routes it
    /// to (A4 SDA and A5 SCL by the core's pin map); the pins are not checked.</summary>
    public void AddI2cDevice(II2cDevice device)
    {
        i2cDevices.Add(device);
        foreach (var controller in Chip.Bus.Peripherals.I2c) controller.Devices.Add(device);
    }

    /// <summary>The device on SPI2 and SPI3 as masters (D13 SCK, D12 MISO, D11 MOSI, and D10 SS by the core's pin
    /// map): it receives the bytes a controller sends and the number it reads back, and returns those bytes. The pins
    /// and chip selects are not checked.</summary>
    public Func<byte[], int, byte[]>? SpiDevice
    {
        get => spiDevice;
        set
        {
            spiDevice = value;
            foreach (var host in Chip.Bus.Peripherals.GpSpi) host.Device = value;
        }
    }

    /// <summary>Applies a voltage to a GPIO for the ADC to read (0 to 3.3 V; A0 to A7 are GPIO1 to 4 and 11 to 14). The
    /// pin's digital level is not changed.</summary>
    public void SetVoltage(int gpio, double volts) => pinVolts[gpio] = volts;

    /// <summary>The PWM wave on a GPIO from the LED PWM controller, a motor control PWM unit, or the sigma-delta
    /// modulator (frequency in hertz, duty cycle 0 to 65535), or null if the pin is not driven by one.</summary>
    public (double Hz, int Duty)? PwmOutput(int gpio)
    {
        var peripherals = Chip.Bus.Peripherals;
        return peripherals.Ledc.Output(peripherals.Gpio, gpio) ?? peripherals.Mcpwm[0].Output(peripherals.Gpio, gpio)
            ?? peripherals.Mcpwm[1].Output(peripherals.Gpio, gpio) ?? peripherals.SigmaDelta.Output(peripherals.Gpio, gpio);
    }

    /// <summary>The level a GPIO drives (true high), or null if it is not an output.</summary>
    public bool? OutputLevel(int gpio) => GetPin(gpio).Drive switch
    {
        PinDrive.High => true,
        PinDrive.Low => false,
        _ => null,
    };

    /// <summary>The fraction of time a GPIO drives high, from 0 to 1: the duty cycle of its PWM, or 1 or 0 for a plain
    /// output; 0 when it is not an output.</summary>
    public double DutyCycle(int gpio) =>
        PwmOutput(gpio) is var (_, duty) ? duty / 65535.0 : OutputLevel(gpio) is true ? 1 : 0;

    /// <summary>LED_BUILTIN's brightness from 0 to 1: lit while GPIO48 drives high.</summary>
    public double BuiltinLed => DutyCycle(LedBuiltin);

    /// <summary>
    /// The RGB LED's red, green, and blue brightness, each from 0 to 1. The LED's common anode is on 3.3 V and each
    /// cathode on a GPIO, so a color lights while its pin is low, driven by the chip (by the fraction of time it is low
    /// under PWM) or by a wire on its header pin, and is dark while the pin is high.
    /// </summary>
    public (double Red, double Green, double Blue) RgbLed => (CathodeBrightness(LedRed), CathodeBrightness(LedGreen),
        CathodeBrightness(LedBlue));

    double CathodeBrightness(int gpio) =>
        PwmOutput(gpio) is var (_, duty) ? 1 - duty / 65535.0
            : OutputLevel(gpio) ?? Chip.Bus.Peripherals.Gpio.OutsideLevel(gpio) ?? true ? 0 : 1;

    /// <summary>Grounds (true) or frees the B1 header pin (GPIO0), as a wire from B1 to GND does.</summary>
    public void SetB1Grounded(bool grounded)
    {
        var gpio = Chip.Bus.Peripherals.Gpio;
        if (grounded) gpio.SetInput(BootPin1, false);
        else gpio.ReleaseInput(BootPin1);
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>Presses and releases the RESET button: a power-on reset of the chip.</summary>
    public void PressReset() => Chip.Reset();

    /// <summary>Plugs a computer into the USB-C port, which goes to the chip's USB-OTG controller.</summary>
    public void PlugIn(UsbHostPort host) => Chip.Bus.Peripherals.UsbOtg.Attach(host);

    /// <summary>What the board sends over USB, as it arrives, once <see cref="ConnectComputer"/> has plugged a computer in:
    /// from the program's USB serial device, and from the USB Serial/JTAG port, whichever it uses.</summary>
    public event Action<byte[]>? UsbWritten;

    UsbComputer? computer;

    /// <summary>Plugs a computer with its serial monitor open into the USB-C port.</summary>
    public void ConnectComputer()
    {
        computer = new UsbComputer { Received = bytes => UsbWritten?.Invoke(bytes) };
        Chip.UsbConsoleWritten += packet => UsbWritten?.Invoke(packet);
        PlugIn(computer);
    }

    /// <summary>Types text at the computer's serial monitor: to the program's USB serial device, and to the USB Serial/JTAG
    /// port, whichever the program reads.</summary>
    public void Type(string text)
    {
        computer?.Type(text);
        Chip.Bus.Peripherals.UsbSerialJtag.HostInput(Encoding.UTF8.GetBytes(text));
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>Writes a flash image (bootloader, partition table and application, or a full image) at
    /// <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] image) => Chip.LoadFlash(offset, image);

    public void RunSeconds(double seconds) => Chip.RunSeconds(seconds);
}
