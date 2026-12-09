// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, section 9.2.2 (boot mode strapping).

using UBoardSim.Components;
using UBoardSim.Esp32.C6;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// What the ESP32-C6 boards share: an <see cref="Esp32C6"/> with the mask ROM loaded, header pins that are the chip's
/// GPIOs, a BOOT button on GPIO9, a RESET button (a power-on reset of the chip), and a USB-C port to the chip's USB
/// Serial/JTAG controller (<see cref="Esp32C6.UsbConsole"/>). Holding BOOT at a reset does not select the download boot
/// mode here: the chip's strapping register keeps the SPI boot value.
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

    /// <param name="romElf">The ESP32-C6 mask ROM (esp32c6_rev0_rom.elf from espressif/esp-rom-elfs).</param>
    /// <param name="flashSize">The size of the board's flash in bytes.</param>
    /// <param name="headerPins">The header pins, in order: each pin's name and GPIO.</param>
    /// <param name="mac">The MAC address in eFuse; null for the chip's default.</param>
    protected Esp32C6Board(byte[] romElf, int flashSize, IEnumerable<(string Name, int Gpio)> headerPins, byte[]? mac)
    {
        Chip = new Esp32C6(flashSize, mac);
        Chip.LoadRom(romElf);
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
        Chip.Bus.Peripherals.Gpio.OutputChanged = (gpio, level) =>
        {
            foreach (var pin in pins)
                if (gpio == pin.Gpio) pin.Raise();
        };
    }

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
