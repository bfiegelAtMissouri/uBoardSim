// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, section 9.2.2 (boot mode strapping).

using UBoardSim.Components;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Network;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// What the ESP32-C6 boards share: an <see cref="Esp32C6"/> with the mask ROM loaded, header pins that are the chip's
/// GPIOs, a BOOT button on GPIO9, a RESET button (a power-on reset of the chip), and a USB-C port to the chip's USB
/// Serial/JTAG controller (<see cref="Esp32C6.UsbConsole"/>). Parts reach the chip's I2C0, SPI2, ADC, LEDC, and RMT
/// through <see cref="AddI2cDevice"/>, <see cref="SpiDevice"/>, <see cref="SetVoltage"/>, <see cref="PwmOutput"/>, and
/// <see cref="RmtFrameSent"/>. Holding BOOT at a reset makes the ROM wait for a download.
/// </summary>
public abstract class Esp32C6Board
{
    /// <summary>GPIO9, the boot-mode strapping pin (TRM Table 9.2-2), which the BOOT button pulls low.</summary>
    public const int BootButton = 9;

    sealed class Pin(Esp32C6Board board, int number, string name) : IDigitalPin
    {
        public string Name { get; } = name;

        public int Gpio { get; } = number;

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
    }

    readonly Pin[] pins;

    public Esp32C6 Chip { get; }

    /// <summary>The board's Wi-Fi and Bluetooth, once a program's symbol table has put them in place.</summary>
    public BoardRadio Radio { get; }

    /// <param name="romElf">The ESP32-C6 mask ROM (esp32c6_rev0_rom.elf from espressif/esp-rom-elfs).</param>
    /// <param name="flashSize">The size of the board's flash in bytes.</param>
    /// <param name="headerPins">The header pins, in order: each pin's name and GPIO.</param>
    /// <param name="mac">The MAC address in eFuse; null for the chip's default.</param>
    protected Esp32C6Board(byte[] romElf, int flashSize, IEnumerable<(string Name, int Gpio)> headerPins, byte[]? mac)
    {
        Chip = new Esp32C6(flashSize, mac);
        Chip.LoadRom(romElf);
        Radio = new BoardRadio(RadioChip.Of(Chip));
        pins = headerPins.Select(pin => new Pin(this, pin.Gpio, pin.Name)).ToArray();
        Connect();
        Chip.Rebooted += () =>
        {
            Connect();
            foreach (var pin in pins) pin.Raise();
        };
    }

    /// <summary>Connects the header pins to the chip's GPIO (again after a chip reset, when the peripherals are new).
    /// </summary>
    void Connect()
    {
        var peripherals = Chip.Bus.Peripherals;
        // The boards pull GPIO8 up, one of the pins that the ROM looks at: an ESP32-C6 board's ROM printed boot:0x6c.
        peripherals.Gpio.SetBoardPullUp(8, true);
        peripherals.Gpio.OutputChanged = (gpio, level) =>
        {
            foreach (var pin in pins)
                if (gpio == pin.Gpio) pin.Raise();
        };
        peripherals.I2c.Devices.Clear();
        peripherals.I2c.Devices.AddRange(i2cDevices);
        peripherals.Spi2.Device = spiDevice;
        var pinLevel = peripherals.Adc.PinVolts;
        peripherals.Adc.PinVolts = gpio => pinVolts.TryGetValue(gpio, out double volts) ? volts : pinLevel(gpio);
        peripherals.Rmt.Model.FrameSent = (channel, bits) =>
        {
            OnRmtFrame(channel, bits);
            RmtFrameSent?.Invoke(channel, bits);
        };
    }

    readonly List<II2cDevice> i2cDevices = [];
    readonly Dictionary<int, double> pinVolts = [];
    Func<byte[], int, byte[]>? spiDevice;

    /// <summary>Connects a device to the I2C bus. I2C0 reaches it whichever pins the program routes it to; the pins are
    /// not checked.</summary>
    public void AddI2cDevice(II2cDevice device)
    {
        i2cDevices.Add(device);
        Chip.Bus.Peripherals.I2c.Devices.Add(device);
    }

    /// <summary>The device on SPI2 as a master: it receives the bytes the controller sends and the number it reads
    /// back, and returns those bytes. The pins and chip selects are not checked.</summary>
    public Func<byte[], int, byte[]>? SpiDevice
    {
        get => spiDevice;
        set
        {
            spiDevice = value;
            Chip.Bus.Peripherals.Spi2.Device = value;
        }
    }

    /// <summary>Called with each frame an RMT transmit channel finishes: the channel and its bits as a WS2812 reads
    /// them (see <see cref="Rmt"/>).</summary>
    public event Action<int, bool[]>? RmtFrameSent;

    /// <summary>A board part's view of an RMT frame, before <see cref="RmtFrameSent"/>.</summary>
    protected virtual void OnRmtFrame(int channel, bool[] bits)
    {
    }

    /// <summary>Applies a voltage to a GPIO for the ADC to read (ADC1 channels 0 to 6 are GPIO0 to GPIO6). The pin's
    /// digital level is not changed.</summary>
    public void SetVoltage(int gpio, double volts) => pinVolts[gpio] = volts;

    /// <summary>The PWM wave the LED PWM controller drives on a GPIO (frequency in hertz, duty cycle 0 to 65535), or
    /// null if the pin is not an enabled output of a running LEDC channel.</summary>
    public (double Hz, int Duty)? PwmOutput(int gpio) => Chip.Bus.Peripherals.Ledc.Output(Chip.Bus.Peripherals.Gpio, gpio)
        ?? Chip.Bus.Peripherals.SigmaDelta.Output(Chip.Bus.Peripherals.Gpio, gpio);

    /// <summary>The header pins, in the order the board's documentation lists them.</summary>
    public IReadOnlyList<IDigitalPin> Pins => pins;

    /// <summary>The header pin named <paramref name="name"/>.</summary>
    public IDigitalPin GetPin(string name) => pins.First(pin => name == pin.Name);

    /// <summary>The level GPIO <paramref name="gpio"/> drives (true high), or null if it is not an output.</summary>
    public bool? OutputLevel(int gpio)
    {
        var peripherals = Chip.Bus.Peripherals.Gpio;
        ulong bit = 1ul << gpio;
        if (0 == (peripherals.Enable & bit)) return null;
        return 0 != (peripherals.Output & bit);
    }

    /// <summary>Presses (true) or releases the BOOT button on GPIO9, which pulls the pin low while pressed.</summary>
    public void SetBootButton(bool pressed)
    {
        var gpio = Chip.Bus.Peripherals.Gpio;
        if (pressed) gpio.SetInput(BootButton, false);
        else gpio.ReleaseInput(BootButton);
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>Presses and releases the RESET button: a power-on reset of the chip.</summary>
    public void PressReset() => Chip.Reset();

    /// <summary>Bytes from the computer on the USB port, to the USB Serial/JTAG controller.</summary>
    public void SendUsbSerial(ReadOnlySpan<byte> data)
    {
        Chip.Bus.Peripherals.UsbSerialJtag.HostInput(data);
        Chip.Bus.InterruptsDirty = true;
    }

    /// <summary>Writes a flash image (bootloader, partition table and application, or a full image) at
    /// <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] image) => Chip.LoadFlash(offset, image);
}
