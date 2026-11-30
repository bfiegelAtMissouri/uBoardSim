// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Storage;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// The Adafruit Feather ESP32-S3 TFT: an ESP32-S3 with 4 MB of flash and 2 MB of PSRAM, a 1.14 inch 240 x 135 TFT
/// (an ST7789 on SPI with CS on GPIO7, DC on GPIO39, and RST on GPIO40), a NeoPixel on GPIO33, and the USB port of the
/// chip's USB-OTG controller, which a <see cref="UsbComputer"/> can be plugged into. The TFT backlight is on GPIO45
/// (<see cref="Backlight"/>).
/// </summary>
public sealed class FeatherEsp32S3Tft
{
    public const int ScreenWidth = 240, ScreenHeight = 135;
    public const int FlashSize = 4 << 20, PsramSize = 2 << 20;
    public const int TftChipSelect = 7, TftDataCommand = 39, TftReset = 40, TftBacklight = 45, NeoPixelData = 33;
    // The panel's window in the ST7789's 240 x 320 frame memory: CircuitPython sets MADCTL to 0x68 (row and column
    // exchange, column mirror, BGR) and draws at column offset 40 and row offset 53.
    const int ScreenMemoryRow = 40, ScreenMemoryColumn = 239 - 53;
    // GPIO matrix output signal of RMT channel 0 (ESP-IDF soc/gpio_sig_map.h: RMT_SIG_OUT0_IDX).
    const uint RmtSignal0 = 81;

    sealed class Pin(FeatherEsp32S3Tft board, int number) : IDigitalPin
    {
        public string Name { get; } = $"GPIO{number}";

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

        public void Apply(bool high) => board.Chip.Bus.Peripherals.Gpio.SetInput(number, high);
    }

    /// <summary>The devices on the SPI bus: every byte a general-purpose SPI controller sends reaches each of them,
    /// and each watches its own chip select.</summary>
    sealed class SpiBus : ISpiBus
    {
        readonly List<ISpiDevice> devices = [];

        public void AddDevice(ISpiDevice device) => devices.Add(device);

        public void RemoveDevice(ISpiDevice device) => devices.Remove(device);

        public byte[] Transfer(byte[] tx, int rxLength)
        {
            var miso = new byte[tx.Length];
            for (int i = 0; tx.Length > i; ++i)
            {
                byte? reply = null;
                foreach (var device in devices)
                {
                    byte? answer = device.Transfer(tx[i]);
                    reply ??= answer;
                }
                miso[i] = reply ?? 0xFF;
            }
            // The MISO phase is the end of the transaction.
            return rxLength <= miso.Length ? miso[^rxLength..] : [];
        }
    }

    readonly Pin?[] pins = new Pin?[Peripherals.Gpio.Pins];
    readonly SpiBus spi = new();
    readonly DigitalSignal tftReset = new(true);

    public Esp32S3 Chip { get; }

    public St7789Display Display { get; }

    /// <summary>The NeoPixel's color as 0xRRGGBB, from the last frame the RMT sent to its pin.</summary>
    public int NeoPixel { get; private set; }

    public FeatherEsp32S3Tft(byte[] romElf, byte[]? mac = null)
    {
        Chip = new Esp32S3(FlashSize, PsramSize, mac);
        Chip.LoadRom(romElf);
        Connect();
        Chip.Rebooted += () =>
        {
            Connect();
            foreach (var pin in pins) pin?.Raise();
        };
        Display = new St7789Display(spi, GetPin(TftChipSelect), GetPin(TftDataCommand), tftReset, 240, 320);
    }

    /// <summary>Connects the board's parts to the chip's peripherals (again after a chip reset).</summary>
    void Connect()
    {
        var peripherals = Chip.Bus.Peripherals;
        peripherals.Gpio.OutputChanged = (pin, level) =>
        {
            pins[pin]?.Raise();
            if (TftReset == pin) tftReset.Drive(level);
        };
        foreach (var host in peripherals.GpSpi) host.Device = spi.Transfer;
        peripherals.Rmt.FrameSent = RmtFrameSent;
        peripherals.Rtc.PinVolts = pin => pinVolts.TryGetValue(pin, out double volts) ? volts : 0;
        peripherals.Rtc.DieTemperature = dieTemperature;
        foreach (var controller in peripherals.I2c)
        {
            controller.Devices.Clear();
            controller.Devices.AddRange(i2cDevices);
        }
    }

    readonly List<II2cDevice> i2cDevices = [];
    readonly Dictionary<int, double> pinVolts = [];
    double dieTemperature = 30;

    /// <summary>Applies a voltage to a GPIO for the ADC to read (0 to 3.3 V; A0 to A5 are GPIO18, 17, 16, 15, 14, and
    /// 8). The pin's digital level is not changed.</summary>
    public void SetVoltage(int pin, double volts) => pinVolts[pin] = volts;

    /// <summary>The chip's die temperature in °C, which its temperature sensor measures.</summary>
    public double DieTemperature
    {
        get => dieTemperature;
        set
        {
            dieTemperature = value;
            Chip.Bus.Peripherals.Rtc.DieTemperature = value;
        }
    }

    /// <summary>
    /// Connects a device to the I2C bus of the STEMMA QT connector (SCL GPIO41, SDA GPIO42; Qwiic on SparkFun parts).
    /// Either I2C controller reaches it, whichever pins the program routes it to.
    /// </summary>
    public void AddI2cDevice(II2cDevice device)
    {
        i2cDevices.Add(device);
        foreach (var controller in Chip.Bus.Peripherals.I2c) controller.Devices.Add(device);
    }

    /// <summary>The PWM wave on a GPIO from the LED PWM controller (frequency in hertz, duty cycle 0 to 65535), or
    /// null if the pin is not driven by it.</summary>
    public (double Hz, int Duty)? PwmOutput(int pin) => Chip.Bus.Peripherals.Ledc.Output(Chip.Bus.Peripherals.Gpio, pin);

    /// <summary>The level a GPIO drives (true high), or null if it is not an output.</summary>
    public bool? OutputLevel(int pin) => GetPin(pin).Drive switch
    {
        PinDrive.High => true,
        PinDrive.Low => false,
        _ => null,
    };

    /// <summary>
    /// The TFT backlight's brightness from 0 to 1: the duty cycle of the PWM on GPIO45, or 1 or 0 when the pin is a
    /// plain output; 0 when nothing drives it.
    /// </summary>
    public double Backlight => PwmOutput(TftBacklight) is var (_, duty) ? duty / 65535.0 : OutputLevel(TftBacklight) is true ? 1 : 0;

    /// <summary>Presses and releases the RESET button: a power-on reset of the chip.</summary>
    public void PressReset() => Chip.Reset();

    /// <summary>The pin a part wires to, by GPIO number.</summary>
    public IDigitalPin GetPin(int number) => pins[number] ??= new Pin(this, number);

    public ISpiBus Spi => spi;

    /// <summary>Writes a flash image (bootloader, partition table and application, or a full image) at
    /// <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] image) => Chip.LoadFlash(offset, image);

    /// <summary>
    /// The FAT file system in the flash's first FAT data partition (in the partition table at 0x8000), which is
    /// CircuitPython's CIRCUITPY drive; null if the table names none. Changes write straight to flash, so make them
    /// before running: the program keeps its own view of the drive once it has mounted it. A drive made with
    /// <see cref="FatVolume.Format"/> is taken as it is, without CircuitPython's default files (it writes
    /// boot_out.txt at every start).
    /// </summary>
    public FatVolume? OpenFatPartition()
    {
        byte[] flash = Chip.Bus.Flash;
        for (int at = 0x8000; 0x8C00 > at; at += 32)
        {
            // An entry: magic 0x50AA, type, subtype, offset, size (ESP-IDF esp_partition.h). Data type 1, FAT
            // subtype 0x81.
            if (0xAA != flash[at] || 0x50 != flash[at + 1]) break;
            if (1 != flash[at + 2] || 0x81 != flash[at + 3]) continue;
            int offset = BitConverter.ToInt32(flash, at + 4), size = BitConverter.ToInt32(flash, at + 8);
            if (0 > offset || 0 >= size || flash.Length < (long)offset + size) return null;
            return new FatVolume(flash, offset, size);
        }
        return null;
    }

    public void PlugIn(UsbHostPort host) => Chip.Bus.Peripherals.UsbOtg.Attach(host);

    public void RunSeconds(double seconds) => Chip.RunSeconds(seconds);

    void RmtFrameSent(int channel, bool[] bits)
    {
        uint signal = Chip.Bus.Peripherals.Gpio.FunctionOutSelect[NeoPixelData] & 0x1FF;
        if (RmtSignal0 + (uint)channel != signal || 24 > bits.Length) return;
        int grb = 0;
        for (int i = 0; 24 > i; ++i) grb = grb << 1 | (bits[i] ? 1 : 0);
        NeoPixel = (grb >> 8 & 0xFF) << 16 | (grb >> 16 & 0xFF) << 8 | (grb & 0xFF);
    }

    /// <summary>The screen pixel at (<paramref name="x"/>, <paramref name="y"/>) as 0xRRGGBB, in the coordinates of
    /// CircuitPython's display at rotation 0: black while the display is off.</summary>
    public int GetScreenPixel(int x, int y)
    {
        if (!Display.DisplayOn || Display.Sleeping) return 0;
        int color = Display.GetMemoryPixel(ScreenMemoryColumn - y, ScreenMemoryRow + x);
        return Display.Inverted == Display.PanelNeedsInversion ? color : color ^ 0xFFFFFF;
    }
}
