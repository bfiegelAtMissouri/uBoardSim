// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.Components.Storage;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Boards;

/// <summary>A button on a Feather that is not on its headers: its label, its GPIO, and the level it gives the pin while
/// pressed (a button to ground gives low; one to 3.3 V, high).</summary>
public sealed record FeatherButton(string Label, int Gpio, bool PressedHigh);

/// <summary>
/// Where a Feather ESP32-S3 board with a 1.14 inch TFT puts its parts: the TFT's chip select, data/command, and reset;
/// the power switch of the NeoPixel and of the TFT and STEMMA QT connector; the header's TX, RX, SCL, and SDA; and its
/// buttons. Both boards are in Adafruit's schematics and CircuitPython's board definitions.
/// </summary>
public sealed record FeatherLayout(string Name, int TftChipSelect, int TftDataCommand, int TftReset, int NeoPixelPower,
    int TftI2cPower, int SerialTx, int SerialRx, int Scl, int Sda, IReadOnlyList<FeatherButton> Buttons)
{
    /// <summary>The Adafruit Feather ESP32-S3 TFT (product 5483): the BOOT button on GPIO0.</summary>
    public static readonly FeatherLayout Tft = new("Feather ESP32-S3 TFT", 7, 39, 40, 34, 21, 1, 2, 41, 42,
        [new("BOOT", 0, false)]);

    /// <summary>The Adafruit Feather ESP32-S3 Reverse TFT (product 5691), its TFT on the side away from the headers:
    /// buttons D0 (GPIO0, BOOT) to ground, and D1 (GPIO1) and D2 (GPIO2) to 3.3 V with no resistor, so they read
    /// high when pressed only with the pin's pull-down on.</summary>
    public static readonly FeatherLayout ReverseTft = new("Feather ESP32-S3 Reverse TFT", 42, 40, 41, 21, 7, 39, 38, 4, 3,
        [new("D0", 0, false), new("D1", 1, true), new("D2", 2, true)]);

    /// <summary>The header pins that reach a GPIO, by their names on the board: the long header's A0 to A5, SCK, MOSI,
    /// MISO, RX, TX, and DB (TXD0, GPIO43), and the short header's D13 to D5, SCL, and SDA.</summary>
    public IReadOnlyList<(string Name, int Gpio)> HeaderPins =>
    [
        ("A0", 18), ("A1", 17), ("A2", 16), ("A3", 15), ("A4", 14), ("A5", 8), ("SCK", 36), ("MOSI", 35), ("MISO", 37),
        ("RX", SerialRx), ("TX", SerialTx), ("DB", 43), ("D13", 13), ("D12", 12), ("D11", 11), ("D10", 10), ("D9", 9),
        ("D6", 6), ("D5", 5), ("SCL", Scl), ("SDA", Sda),
    ];
}

/// <summary>
/// The Adafruit Feather ESP32-S3 TFT, or with <see cref="FeatherLayout.ReverseTft"/> the Feather ESP32-S3 Reverse TFT:
/// an ESP32-S3 with 4 MB of flash and 2 MB of PSRAM, a 1.14 inch 240 x 135 TFT (an ST7789 on SPI; on the TFT board CS
/// on GPIO7, DC on GPIO39, and RST on GPIO40), a NeoPixel on GPIO33, and the USB port of the chip's USB-OTG controller,
/// which a <see cref="UsbComputer"/> can be plugged into. The TFT backlight is on GPIO45 (<see cref="Backlight"/>).
/// The constants are the TFT board's; <see cref="Layout"/> gives the board's own.
/// </summary>
public sealed class FeatherEsp32S3Tft
{
    public const int ScreenWidth = 240, ScreenHeight = 135;
    public const int FlashSize = 4 << 20, PsramSize = 2 << 20;
    public const int TftChipSelect = 7, TftDataCommand = 39, TftReset = 40, TftBacklight = 45, NeoPixelData = 33,
        NeoPixelPower = 34, RedLed = 13, BootButton = 0, SerialTx = 1, SerialRx = 2;
    // The panel's window in the ST7789's 240 x 320 frame memory: CircuitPython sets MADCTL to 0x68 (row and column
    // exchange, column mirror, BGR) and draws at column offset 40 and row offset 53, on both boards.
    const int ScreenMemoryRow = 40, ScreenMemoryColumn = 239 - 53;
    // GPIO matrix output signal of RMT channel 0 (ESP-IDF soc/gpio_sig_map.h: RMT_SIG_OUT0_IDX).
    const uint RmtSignal0 = 81;

    /// <summary>Which Feather this is.</summary>
    public FeatherLayout Layout { get; }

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

    int neoPixel;

    /// <summary>The NeoPixel's color as 0xRRGGBB, from the last frame the RMT sent to its pin; 0 (off) while
    /// NEOPIXEL_POWER (GPIO34; GPIO21 on the Reverse TFT) does not drive high.</summary>
    public int NeoPixel => OutputLevel(Layout.NeoPixelPower) is true ? neoPixel : 0;

    /// <summary>The MAX17048 battery fuel gauge on the I2C bus at 0x36.</summary>
    public Max17048 Battery { get; } = new();

    /// <summary>Called with each byte a UART sends on a pin the GPIO matrix routes its TXD to (the pin, the byte):
    /// TX is GPIO1 (GPIO39 on the Reverse TFT).</summary>
    public event Action<int, byte>? SerialTransmitted;

    /// <param name="layout">Which Feather; null for <see cref="FeatherLayout.Tft"/>.</param>
    public FeatherEsp32S3Tft(byte[] romElf, byte[]? mac = null, FeatherLayout? layout = null)
    {
        Layout = layout ?? FeatherLayout.Tft;
        Chip = new Esp32S3(FlashSize, PsramSize, mac);
        Chip.LoadRom(romElf);
        Connect();
        Chip.Rebooted += () =>
        {
            Connect();
            foreach (var pin in pins) pin?.Raise();
        };
        Display = new St7789Display(spi, GetPin(Layout.TftChipSelect), GetPin(Layout.TftDataCommand), tftReset, 240, 320);
        AddI2cDevice(Battery);
    }

    /// <summary>Connects the board's parts to the chip's peripherals (again after a chip reset).</summary>
    void Connect()
    {
        var peripherals = Chip.Bus.Peripherals;
        peripherals.Gpio.OutputChanged = (pin, level) =>
        {
            pins[pin]?.Raise();
            if (Layout.TftReset == pin) tftReset.Drive(level);
            // TFT_I2C_POWER powers the board's 10 kΩ pull-ups on SCL and SDA (Adafruit's schematics): with it on, the
            // lines read high even with the pads' pull-downs, as on a Feather ESP32-S3 TFT (tools/measurements/s3_pads).
            if (Layout.TftI2cPower == pin)
            {
                peripherals.Gpio.SetBoardPullUp(Layout.Scl, level);
                peripherals.Gpio.SetBoardPullUp(Layout.Sda, level);
            }
        };
        peripherals.Gpio.SetDrained(RedLed);
        foreach (var host in peripherals.GpSpi) host.Device = spi.Transfer;
        peripherals.Rmt.FrameSent = RmtFrameSent;
        peripherals.Rtc.PinVolts = pin => pinVolts.TryGetValue(pin, out double volts) ? volts : 0;
        peripherals.Rtc.DieTemperature = dieTemperature;
        peripherals.Rtc.TouchReading = pad => UntouchedReading(pad) + (touched.Contains(pad) ? TouchIncrease : 0);
        ConnectAudio(peripherals);
        peripherals.Twai.FrameSent = frame => CanFrameSent?.Invoke(frame);
        peripherals.Twai.Acknowledged = () => CanNodes;
        peripherals.LcdCam.Transaction = (command, data) => LcdTransaction?.Invoke(command, data);
        peripherals.LcdCam.FrameSent = (frame, width, height) => LcdFrameSent?.Invoke(frame, width, height);
        for (int slot = 0; sdCards.Length > slot; ++slot) peripherals.SdHost.Cards[slot] = sdCards[slot];
        foreach (var controller in peripherals.I2c)
        {
            controller.Devices.Clear();
            controller.Devices.AddRange(i2cDevices);
        }
        for (int n = 0; peripherals.Uart.Length > n; ++n)
        {
            int unit = n;
            var console = peripherals.Uart[n].Transmit;
            peripherals.Uart[n].Transmit = b =>
            {
                console?.Invoke(b);
                if (null == SerialTransmitted) return;
                var gpio = Chip.Bus.Peripherals.Gpio;
                for (int pin = 0; Peripherals.Gpio.Pins > pin; ++pin)
                    if (UartTxSignals[unit] == (gpio.FunctionOutSelect[pin] & 0x1FF) && 0 != (gpio.Enable & (1ul << pin)))
                        SerialTransmitted(pin, b);
            };
        }
    }

    // GPIO matrix signals of the I2S controllers' serial data (ESP-IDF soc/gpio_sig_map.h: I2SnO_SD_OUT_IDX and
    // I2SnI_SD_IN_IDX).
    static readonly uint[] I2sDataOutSignals = [25, 30];
    static readonly int[] I2sDataInSignals = [25, 30];

    void ConnectAudio(Esp32S3Peripherals peripherals)
    {
        for (int n = 0; peripherals.I2s.Length > n; ++n)
        {
            var controller = peripherals.I2s[n];
            uint dataOut = I2sDataOutSignals[n];
            int dataIn = I2sDataInSignals[n];
            controller.FrameSent = frame =>
            {
                if (null == AudioFrameSent) return;
                var gpio = Chip.Bus.Peripherals.Gpio;
                for (int pin = 0; Peripherals.Gpio.Pins > pin; ++pin)
                    if (dataOut == (gpio.FunctionOutSelect[pin] & 0x1FF) && 0 != (gpio.Enable & (1ul << pin)))
                        AudioFrameSent(pin, frame);
            };
            controller.TakesSamples = () => null != AudioInput;
            controller.ReceiveSample = slot => null != AudioInput
                && Chip.Bus.Peripherals.Gpio.Signal(dataIn) is (int pin and >= 0, _) ? AudioInput(pin, slot) : 0;
        }
    }

    /// <summary>
    /// An external SPI master runs a full-duplex transaction with a general-purpose SPI controller in slave mode
    /// (<paramref name="controller"/> 0 is SPI2, 1 is SPI3): returns the bytes the chip sends for
    /// <paramref name="mosi"/>. The pins are not checked.
    /// </summary>
    public byte[] SpiSlaveExchange(int controller, ReadOnlySpan<byte> mosi)
    {
        var miso = Chip.Bus.Peripherals.GpSpi[controller].SlaveExchange(mosi);
        Chip.Bus.InterruptsDirty = true;
        return miso;
    }

    /// <summary>A frame the TWAI (CAN) controller sent and another node acknowledged.</summary>
    public event Action<TwaiFrame>? CanFrameSent;

    /// <summary>Whether other nodes are on the CAN bus to acknowledge frames (with a transceiver on the TWAI pins).
    /// </summary>
    public bool CanNodes { get; set; }

    /// <summary>A frame from another node on the CAN bus; returns whether the controller took it.</summary>
    public bool SendCanFrame(TwaiFrame frame)
    {
        bool taken = Chip.Bus.Peripherals.Twai.Receive(frame);
        Chip.Bus.InterruptsDirty = true;
        return taken;
    }

    /// <summary>An i80 transaction of the LCD controller: the command, or null, and the data.</summary>
    public event Action<uint?, byte[]>? LcdTransaction;

    /// <summary>A frame of the LCD controller in RGB mode: the bytes, width, and height.</summary>
    public event Action<byte[], int, int>? LcdFrameSent;

    /// <summary>A frame from a camera on the camera controller's pins; returns whether it was taken.</summary>
    public bool SendCameraFrame(byte[] frame)
    {
        bool taken = Chip.Bus.Peripherals.LcdCam.ReceiveCameraFrame(frame);
        Chip.Bus.InterruptsDirty = true;
        return taken;
    }

    readonly SdCard?[] sdCards = new SdCard?[2];

    /// <summary>Puts a card in a slot of the SD/MMC host controller (0 or 1), or takes it out (null).</summary>
    public void InsertSdCard(int slot, SdCard? card)
    {
        sdCards[slot] = card;
        Chip.Bus.Peripherals.SdHost.Cards[slot] = card;
    }

    /// <summary>Connects a microSD card in SPI mode to the SPI bus (SCK, MOSI, MISO), with its chip select on
    /// <paramref name="chipSelectPin"/>, as an SD breakout or FeatherWing does.</summary>
    public SdCard AttachSpiSdCard(byte[] image, int chipSelectPin) => new(image, spi, GetPin(chipSelectPin));

    /// <summary>A frame an I2S controller sent on a pin (its serial data output): one sample per slot, the left
    /// channel first in standard stereo mode.</summary>
    public event Action<int, int[]>? AudioFrameSent;

    /// <summary>The sample an I2S microphone on a pin gives for a slot; for a PDM microphone, the PCM sample the
    /// converter would produce. Null gives silence.</summary>
    public Func<int, int, int>? AudioInput { get; set; }

    // GPIO matrix signals of UART0 to UART2 (ESP-IDF soc/gpio_sig_map.h: UnTXD_OUT_IDX and UnRXD_IN_IDX).
    static readonly uint[] UartTxSignals = [12, 15, 18];
    static readonly int[] UartRxSignals = [12, 15, 18];

    /// <summary>Sends bytes to a pin as a serial device would: the UART whose RXD the GPIO matrix takes from that pin
    /// receives them (RX is GPIO2; GPIO38 on the Reverse TFT). Returns false if no UART listens on the pin.</summary>
    public bool SendSerial(int pin, ReadOnlySpan<byte> data)
    {
        var peripherals = Chip.Bus.Peripherals;
        for (int n = 0; peripherals.Uart.Length > n; ++n)
        {
            // GPIO_FUNCn_IN_SEL_CFG: the pin in bits 0 to 5, SIG_IN_SEL (bit 7) through the matrix.
            uint select = peripherals.Gpio.FunctionInSelect[UartRxSignals[n]];
            if (0 == (select & 0x80) || pin != (int)(select & 0x3F)) continue;
            peripherals.Uart[n].HostInput(data);
            Chip.Bus.InterruptsDirty = true;
            return true;
        }
        return false;
    }

    /// <summary>Presses (true) or releases the BOOT button on GPIO0, which pulls the pin low while pressed.</summary>
    public void SetBootButton(bool pressed) => SetButton(Layout.Buttons[0], pressed);

    /// <summary>Presses (true) or releases one of <see cref="FeatherLayout.Buttons"/>: while pressed it holds its pin
    /// at its level; released, the pin's pulls and output decide it again.</summary>
    public void SetButton(FeatherButton button, bool pressed)
    {
        if (pressed) pressedButtons.Add(button);
        else pressedButtons.Remove(button);
        if (pressed) Chip.Bus.Peripherals.Gpio.SetInput(button.Gpio, button.PressedHigh);
        else Chip.Bus.Peripherals.Gpio.ReleaseInput(button.Gpio);
        Chip.Bus.InterruptsDirty = true;
    }

    readonly HashSet<FeatherButton> pressedButtons = [];

    public bool IsPressed(FeatherButton button) => pressedButtons.Contains(button);

    /// <summary>The fraction of time a pin drives high, from 0 to 1: the duty cycle of its PWM, or 1 or 0 for a plain
    /// output; 0 when it is not an output. The red LED is GPIO13.</summary>
    public double DutyCycle(int pin) => PwmOutput(pin) is var (_, duty) ? duty / 65535.0 : OutputLevel(pin) is true ? 1 : 0;

    readonly List<II2cDevice> i2cDevices = [];
    readonly Dictionary<int, double> pinVolts = [];
    double dieTemperature = 30;

    /// <summary>Applies a voltage to a GPIO for the ADC to read (0 to 3.3 V; A0 to A5 are GPIO18, 17, 16, 15, 14, and
    /// 8). The pin's digital level is not changed.</summary>
    public void SetVoltage(int pin, double volts) => pinVolts[pin] = volts;

    readonly HashSet<int> touched = [];

    /// <summary>A header pin's untouched reading, as measured on a Feather ESP32-S3 TFT with nothing wired to it
    /// (tools/measurements/s3_touch).</summary>
    static uint UntouchedReading(int pad) =>
        pad switch { 5 => 15_380, 6 => 15_920, 8 => 14_090, 9 => 16_750, 10 => 16_890, 11 => 16_450, 12 => 15_320, _ => RtcControl.TouchUntouched };

    /// <summary>How much a finger raises a touch pad's reading here; what it does on the board was not measured.</summary>
    public const uint TouchIncrease = 5000;

    /// <summary>Touches (true) or lets go of a pin used as a touch pad (GPIO1 to GPIO14; on the Feather, TX, RX, A4,
    /// A5, D5, D6, and D9 to D12).</summary>
    public void SetTouch(int pin, bool touching)
    {
        if (touching) touched.Add(pin);
        else touched.Remove(pin);
    }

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
    /// Connects a device to the I2C bus of the STEMMA QT connector (SCL GPIO41, SDA GPIO42; SCL GPIO4, SDA GPIO3 on the
    /// Reverse TFT; Qwiic on SparkFun parts).
    /// Either I2C controller reaches it, whichever pins the program routes it to.
    /// </summary>
    public void AddI2cDevice(II2cDevice device)
    {
        i2cDevices.Add(device);
        foreach (var controller in Chip.Bus.Peripherals.I2c) controller.Devices.Add(device);
    }

    /// <summary>The PWM wave on a GPIO from the LED PWM controller, a motor control PWM unit, or the sigma-delta
    /// modulator (frequency in hertz, duty cycle 0 to 65535; for the modulator, its clock and density), or null if the
    /// pin is not driven by one.</summary>
    public (double Hz, int Duty)? PwmOutput(int pin)
    {
        var peripherals = Chip.Bus.Peripherals;
        return peripherals.Ledc.Output(peripherals.Gpio, pin) ?? peripherals.Mcpwm[0].Output(peripherals.Gpio, pin)
            ?? peripherals.Mcpwm[1].Output(peripherals.Gpio, pin) ?? peripherals.SigmaDelta.Output(peripherals.Gpio, pin);
    }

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
    public double Backlight => DutyCycle(TftBacklight);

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
    public FatVolume? OpenFatPartition() =>
        FatPartition() is var (offset, size) ? new FatVolume(Chip.Bus.Flash, offset, size) : null;

    /// <summary>Where the partition table puts the FAT partition (data type 1, subtype 0x81) in flash, or null.
    /// </summary>
    public (int Offset, int Size)? FatPartition()
    {
        byte[] flash = Chip.Bus.Flash;
        for (int at = 0x8000; 0x8C00 > at; at += 32)
        {
            // An entry: magic 0x50AA, type, subtype, offset, size (ESP-IDF esp_partition.h).
            if (0xAA != flash[at] || 0x50 != flash[at + 1]) break;
            if (1 != flash[at + 2] || 0x81 != flash[at + 3]) continue;
            int offset = BitConverter.ToInt32(flash, at + 4), size = BitConverter.ToInt32(flash, at + 8);
            if (0 > offset || 0 >= size || flash.Length < (long)offset + size) return null;
            return (offset, size);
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
        neoPixel = (grb >> 8 & 0xFF) << 16 | (grb >> 16 & 0xFF) << 8 | (grb & 0xFF);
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
