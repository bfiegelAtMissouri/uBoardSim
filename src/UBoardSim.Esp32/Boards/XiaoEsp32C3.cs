// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Seeed Studio wiki, "Getting Started with Seeed Studio XIAO ESP32C3" (pin map, BOOT button, flash size).

using UBoardSim.Components;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// The Seeed Studio XIAO ESP32C3: an ESP32-C3 with 4 MB of flash, a USB-C port to the chip's USB Serial/JTAG controller
/// (<see cref="Esp32C3.UsbConsole"/>; Seeed's getting-started page does not say how the port is wired, and this is not
/// checked against the board's schematic), a BOOT button on GPIO9, and a RESET button. The header pins D0 to D10 are
/// GPIO2, 3, 4, 5, 6, 7, 21, 20, 8, 9, and 10 (D4 SDA, D5 SCL, D6 TX, D7 RX, D8 SCK, D9 MISO, D10 MOSI), and A0 to A2
/// are D0 to D2, as Seeed's pin map gives them. The board has no LED a program can drive. Parts reach the chip's I2C0,
/// SPI2, ADC, LEDC, and RMT through <see cref="AddI2cDevice"/>, <see cref="SpiDevice"/>, <see cref="SetVoltage"/>,
/// <see cref="PwmOutput"/>, and <see cref="RmtFrameSent"/>. Holding BOOT at a reset makes the ROM wait for a
/// download.
/// </summary>
public sealed class XiaoEsp32C3
{
    public const int FlashSize = 4 << 20;
    public const int BootButton = 9;

    /// <summary>The GPIO of each header pin D0 to D10.</summary>
    public static readonly int[] HeaderPins = [2, 3, 4, 5, 6, 7, 21, 20, 8, 9, 10];

    sealed class Pin(XiaoEsp32C3 board, int number, string name) : IDigitalPin
    {
        public string Name { get; } = name;

        public PinDrive Drive
        {
            get => board.Chip.Bus.Peripherals.Gpio.DrivenLevel(number) switch
            {
                true => PinDrive.High,
                false => PinDrive.Low,
                null => PinDrive.Input,
            };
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

    public Esp32C3 Chip { get; }

    /// <summary>The board's Wi-Fi and Bluetooth.</summary>
    public BoardRadio Radio { get; }

    /// <param name="romElf">The ESP32-C3 mask ROM (<see cref="Firmware.FirmwareStore.Esp32C3Rom"/>).</param>
    /// <param name="mac">The MAC address in eFuse; null for the chip's default.</param>
    public XiaoEsp32C3(byte[] romElf, byte[]? mac = null)
    {
        Chip = new Esp32C3(FlashSize, mac);
        Chip.LoadRom(romElf);
        Radio = new BoardRadio(Network.RadioChip.Of(Chip));
        pins = HeaderPins.Select((gpio, index) => new Pin(this, gpio, $"D{index}")).ToArray();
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
        peripherals.Gpio.OutputChanged = (gpio, level) =>
        {
            int index = Array.IndexOf(HeaderPins, gpio);
            if (0 <= index) pins[index].Raise();
        };
        peripherals.I2c.Devices.Clear();
        peripherals.I2c.Devices.AddRange(i2cDevices);
        peripherals.Spi2.Device = spiDevice;
        var pinLevel = peripherals.Adc.PinVolts;
        peripherals.Adc.PinVolts = gpio => pinVolts.TryGetValue(gpio, out double volts) ? volts : pinLevel(gpio);
        peripherals.Rmt.Model.FrameSent = (channel, bits) => RmtFrameSent?.Invoke(channel, bits);
    }

    readonly List<II2cDevice> i2cDevices = [];
    readonly Dictionary<int, double> pinVolts = [];
    Func<byte[], int, byte[]>? spiDevice;

    /// <summary>Connects a device to the I2C bus. I2C0 reaches it whichever pins the program routes it to (D4 SDA and
    /// D5 SCL on the XIAO's pin map); the pins are not checked.</summary>
    public void AddI2cDevice(II2cDevice device)
    {
        i2cDevices.Add(device);
        Chip.Bus.Peripherals.I2c.Devices.Add(device);
    }

    /// <summary>The device on SPI2 as a master (D8 SCK, D9 MISO, and D10 MOSI on the XIAO's pin map): it receives the
    /// bytes the controller sends and the number it reads back, and returns those bytes. The pins and chip selects are
    /// not checked.</summary>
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

    /// <summary>Applies a voltage to a GPIO for the ADC to read (A0 to A2 are GPIO2 to GPIO4). The pin's digital level
    /// is not changed.</summary>
    public void SetVoltage(int gpio, double volts) => pinVolts[gpio] = volts;

    /// <summary>The PWM wave the LED PWM controller drives on a GPIO (frequency in hertz, duty cycle 0 to 65535), or
    /// null if the pin is not an enabled output of a running LEDC channel.</summary>
    public (double Hz, int Duty)? PwmOutput(int gpio) => Chip.Bus.Peripherals.Ledc.Output(Chip.Bus.Peripherals.Gpio, gpio)
        ?? Chip.Bus.Peripherals.SigmaDelta.Output(Chip.Bus.Peripherals.Gpio, gpio);

    /// <summary>Header pin D<paramref name="number"/> (0 to 10).</summary>
    public IDigitalPin GetPin(int number) => pins[number];

    /// <summary>The level header pin D<paramref name="number"/> drives (true high), or null if it is not an output.
    /// </summary>
    public bool? OutputLevel(int number) => pins[number].Drive switch
    {
        PinDrive.High => true,
        PinDrive.Low => false,
        _ => null,
    };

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
