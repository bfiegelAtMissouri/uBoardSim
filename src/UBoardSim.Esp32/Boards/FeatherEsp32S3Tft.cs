// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// The Adafruit Feather ESP32-S3 TFT: an ESP32-S3 with 4 MB of flash and 2 MB of PSRAM, a 1.14 inch 240 x 135 TFT
/// (an ST7789 on SPI with CS on GPIO7, DC on GPIO39, and RST on GPIO40), a NeoPixel on GPIO33, and the USB port of the
/// chip's USB-OTG controller, which a <see cref="UsbSerialHost"/> can be plugged into. The backlight (GPIO45) is taken
/// to be on.
/// </summary>
public sealed class FeatherEsp32S3Tft
{
    public const int ScreenWidth = 240, ScreenHeight = 135;
    public const int FlashSize = 4 << 20, PsramSize = 2 << 20;
    public const int TftChipSelect = 7, TftDataCommand = 39, TftReset = 40, NeoPixelData = 33;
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
        var peripherals = Chip.Bus.Peripherals;
        peripherals.Gpio.OutputChanged = (pin, level) =>
        {
            pins[pin]?.Raise();
            if (TftReset == pin) tftReset.Drive(level);
        };
        foreach (var host in peripherals.GpSpi) host.Device = spi.Transfer;
        Display = new St7789Display(spi, GetPin(TftChipSelect), GetPin(TftDataCommand), tftReset, 240, 320);
    }

    /// <summary>The pin a part wires to, by GPIO number.</summary>
    public IDigitalPin GetPin(int number) => pins[number] ??= new Pin(this, number);

    public ISpiBus Spi => spi;

    /// <summary>Writes a flash image (bootloader, partition table and application, or a full image) at
    /// <paramref name="offset"/>.</summary>
    public void LoadFlash(uint offset, byte[] image) => Chip.LoadFlash(offset, image);

    public void PlugIn(UsbHostPort host) => Chip.Bus.Peripherals.UsbOtg.Attach(host);

    public void RunSeconds(double seconds)
    {
        Chip.RunSeconds(seconds);
        TakeRmtFrames();
    }

    void TakeRmtFrames()
    {
        var rmt = Chip.Bus.Peripherals.Rmt;
        uint signal = Chip.Bus.Peripherals.Gpio.FunctionOutSelect[NeoPixelData] & 0x1FF;
        foreach (var (channel, bits) in rmt.Frames)
        {
            if (RmtSignal0 + (uint)channel != signal || 24 > bits.Length) continue;
            int grb = 0;
            for (int i = 0; 24 > i; ++i) grb = grb << 1 | (bits[i] ? 1 : 0);
            NeoPixel = (grb >> 8 & 0xFF) << 16 | (grb >> 16 & 0xFF) << 8 | (grb & 0xFF);
        }
        rmt.Frames.Clear();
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
