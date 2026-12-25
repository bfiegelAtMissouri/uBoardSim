// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32s3/src/periph.rs, esp-periph/src/mmio.rs), Copyright (c) 2026 Joakim Eriksson, Alice,
// and Mattia Fiumara, MIT License.

using System.Numerics;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32;

/// <summary>
/// The ESP32-S3's peripherals at 0x60000000 to 0x600CFFFF: one table says where each modeled device sits (address bits
/// 12 to 19 select its 4 KB block) and how its interrupt sources are numbered; it drives register dispatch, the source
/// status the interrupt matrix routes, and the clock ticks. A block with no model is register memory.
/// </summary>
public sealed class Esp32S3Peripherals
{
    public const uint Base = 0x6000_0000;
    public const uint End = 0x600D_0000;

    /// <summary>The reference clock that the chip's time counts: the CPU's at its fastest (SYSTEM's CpuHz is the present one).
    /// </summary>
    public const ulong CpuHz = 240_000_000;

    // Interrupt sources (ESP-IDF soc/interrupts.h).
    public const int SourceUhci0 = 14, SourceRtcCore = 39, SourceGpio = 16, SourceSpi2 = 21, SourceSpi3 = 22, SourceLcdCam = 24, SourceI2s0 = 25, SourceI2s1 = 26,
        SourceEfuse = 36, SourceUart0 = 27, SourceUart1 = 28, SourceUart2 = 29, SourceSdHost = 30, SourcePwm0 = 31, SourcePwm1 = 32, SourceLedc = 35, SourceTwai = 37,
        SourceUsbOtg = 38, SourceRmt = 40, SourcePcnt = 41, SourceI2c0 = 42, SourceI2c1 = 43, SourceTg0T0 = 50,
        SourceTg0T1 = 51, SourceTg0Wdt = 52, SourceTg1T0 = 53, SourceTg1T1 = 54, SourceTg1Wdt = 55,
        SourceSystimerT0 = 57, SourceAdc = 65, SourceDmaIn0 = 66, SourceDmaOut0 = 71, SourceRsa = 76, SourceAes = 77, SourceSha = 78,
        SourceFromCpu0 = 79, SourceUsbSerialJtag = 96, SourceCacheIllegal = 56, SourceCacheCore0 = 94;

    sealed record Entry(uint Block, string Name, EspDevice Device, int[] Sources, uint Low = 0, uint High = 0xFFF);

    /// <summary>UART0 to UART2, working on their lines in time.</summary>
    public readonly Uart[] Uart = [new() { Timed = true, Memory = (0x000, 0x200) }, new() { Timed = true, Memory = (0x080, 0x280) },
        new() { Timed = true, Memory = (0x100, 0x300) }];
    public readonly UsbSerialJtag UsbSerialJtag = new(CpuHz);
    public readonly Systimer Systimer = new();
    public readonly TimerGroup[] TimerGroup =
        [
            new() { TimerConfigMask = 0xFFFF_E600, WatchdogCrystalByConfig = false },
            new() { TimerConfigMask = 0xFFFF_E600, WatchdogCrystalByConfig = false, WatchdogResetCauses = (17, 8) },
        ];
    public readonly InterruptMatrix InterruptMatrix = new(date: 0x0201_2300);
    /// <summary>The GPIO matrix. A pin with no pull, no output, and nothing driving it reads low, as the Feather
    /// ESP32-S3 TFT's header pins did with INPUT (tools/measurements/s3_pads).</summary>
    public readonly Gpio Gpio = new()
    {
        FloatingHigh = false,
        // 45 ms: six pins of a Feather ESP32-S3 TFT held 7 to 114 ms (tools/measurements/floating_pins).
        FloatingHold = 6750,
        // GPIO0 and GPIO46 (datasheet v2.2, section 3): the ROM starts from the flash with GPIO0 high.
        StrapPins = [(0, 3), (46, 2)],
        PinFilterClocks = 1.5,
        ReadsInputEnable = true,
        PullDownWins = true,
        // Measured with no peripheral in use (tools/measurements/s3_pad_logic).
        Idle = new([0x1380_0000_001F_F7EF, 0xBF3F_C31F_FEE0_01E0, 0x0FFD_C000_F800_0010, 0x0400_0000_1FE0_0000],
            [0, 0x4080_3FC0_0000_0078, 0x0FFC_0000_0000_0000, 0x1FE0_001C]),
    };
    public readonly RtcControl Rtc;
    public readonly Efuse Efuse;
    public readonly SystemRegisters System = new();
    public readonly Extmem Extmem = new();
    /// <summary>The IO MUX: IO_MUX_GPIOn (0x04 + 4n) holds pin n's pull-up (FUN_WPU, bit 8), pull-down (FUN_WPD, bit 7),
    /// input enable (FUN_IE, bit 9), drive strength (FUN_DRV, bits 10 and 11; see <see cref="DriveMilliamps"/>), and
    /// function (MCU_SEL, bits 12 to 14); the rest is storage.</summary>
    public readonly RegRam IoMux = new();

    /// <summary>
    /// IO_MUX_GPIO0 to IO_MUX_GPIO48 as a Feather ESP32-S3 TFT read them at the start of an Arduino sketch's setup()
    /// (tools/measurements/s3_pads), with function 0 and the datasheet's settings (v2.2, Table 2-1) on the pins the
    /// Arduino core had already made GPIOs (GPIO0, 13, 21, 33, 34, 38, 47, and 48): drive strength 2 (20 mA), the SPI
    /// flash pins GPIO27 to 32 at 1 as the bootloader leaves them and the USB pins GPIO19 and 20 at 3; the pull-up on
    /// GPIO0, the flash pins GPIO26 to 32, and U0TXD and U0RXD (GPIO43 and 44); the pull-down on GPIO45 and 46; input
    /// enabled except on GPIO4 to 8, 15, 16, 19, 20, and 21. The datasheet's 10 mA for GPIO17 and 18 and the pull-up on
    /// MTCK (GPIO39) were not on the board. GPIO22 to 25 do not exist.
    /// </summary>
    public static readonly uint[] IoMuxAtStart =
    [
        0x0B00, 0x0A00, 0x0A00, 0x0A00, 0x0800, 0x0800, 0x0800, 0x0800, 0x0800, 0x0A00, // GPIO0 to 9
        0x0A00, 0x0A00, 0x0A00, 0x0A00, 0x0A00, 0x0800, 0x0800, 0x0A00, 0x0A00, 0x0C00, // GPIO10 to 19
        0x0C00, 0x0800, 0x0000, 0x0000, 0x0000, 0x0000, 0x0B00, 0x0700, 0x0700, 0x0700, // GPIO20 to 29
        0x0700, 0x0700, 0x0700, 0x0A00, 0x0A00, 0x0A00, 0x0A00, 0x0A00, 0x0A00, 0x0A00, // GPIO30 to 39
        0x0A00, 0x0A00, 0x0A00, 0x0B00, 0x0B00, 0x0A80, 0x0A80, 0x0A00, 0x0A00,         // GPIO40 to 48
    ];

    /// <summary>The current a pad's output is rated for at FUN_DRV 0 to 3: about 5, 10, 20, and 40 mA (ESP32-S3
    /// datasheet, DC characteristics: 40 mA at PAD_DRIVER 3).</summary>
    public int DriveMilliamps(int pin) => 5 << (int)((IoMux.Read(0x04 + 4 * (uint)pin) >> 10) & 3);

    /// <summary>A pin's IO MUX function: MCU_SEL, bits 12 to 14 of IO_MUX_GPIOn.</summary>
    public uint MuxFunction(int pin) => (IoMux.Read(0x04 + 4 * (uint)pin) >> 12) & 7;

    /// <summary>GPIO matrix signals of UART0 to UART2's TXD and RXD (ESP-IDF soc/gpio_sig_map.h: UnTXD_OUT_IDX and
    /// UnRXD_IN_IDX share a number).</summary>
    public static readonly uint[] UartSignals = [12, 15, 18];

    /// <summary>GPIO matrix signals of I2C0's and I2C1's SCL and SDA (ESP-IDF soc/gpio_sig_map.h: I2CEXTn_SCL_OUT_IDX
    /// and I2CEXTn_SDA_OUT_IDX; the inputs have the same numbers).</summary>
    public static readonly (uint Scl, uint Sda)[] I2cSignals = [(89, 90), (91, 92)];

    /// <summary>U0TXD's and U0RXD's pins, whose IO MUX function 0 is UART0.</summary>
    public const int Uart0TxPin = 43, Uart0RxPin = 44;

    public readonly SpiMemory Spi0 = new(false, FlashChip.FeatherEsp32S3) { Missing = Esp32S3ResetValues.MissingInSpi0 };
    public readonly SpiMemory Spi1 = new(true, FlashChip.FeatherEsp32S3) { Missing = Esp32S3ResetValues.MissingInSpi1 };
    public readonly Sha Sha = new() { BlockTime = Esp32S3EngineTimes.Sha, DmaTime = Esp32S3EngineTimes.ShaByDma };
    public readonly I2cMaster I2cMaster;
    public readonly Wdev Wdev = new();
    public readonly WifiMac WifiMac = new();
    public readonly FrontEnd FrontEnd = new();
    public readonly Rmt Rmt = new() { EndsFramesAfterEdges = true };
    public readonly GpSpi[] GpSpi = [new() { Timed = true }, new() { Timed = true }];

    /// <summary>The GPIO matrix's signals of SPI2 (FSPI) and SPI3 (ESP-IDF soc/esp32s3/include/soc/gpio_sig_map.h).</summary>
    static readonly SpiSignals[] SpiSignals =
        [new(101, 102, 103, [110, 111, 112, 113, 114, 115], 104, 105), new(66, 67, 68, [71, 72, 127], 69, 70)];

    /// <summary>The output signal of a pin's IO MUX function (soc/io_mux_reg.h), or null where the pin carries what the GPIO matrix
    /// gives it: function 1, and function 0 of the pins that have GPIO there too.</summary>
    uint? FunctionSignal(int pin) => (pin, MuxFunction(pin)) switch
    {
        (_, 1) or (< 26, 0) or ( > 32 and < 39, 0) or (45 or 46, 0) => null,
        (43, 0) => UartSignals[0],
        (15, 2) => UartSignals[0] + 1,
        (17, 2) => UartSignals[1],
        (19, 2) => UartSignals[1] + 1,
        (9, 4) or (33, 2) => 104,
        (10, 4) or (34, 2) => 110,
        (11, 4) or (35, 2) => 103,
        (12, 4) or (36, 2) => 101,
        (13, 4) or (37, 2) => 102,
        (14, 4) or (38, 2) => 105,
        (>= 10 and <= 13, 2) => (uint)(106 + pin - 10), // FSPIIO4 to 7
        (14, 2) => 126, // FSPIDQS
        (12 or 36, 3) => 119, // SUBSPICLK
        (13 or 37, 3) => 120, // SUBSPIQ
        (11 or 35, 3) => 121, // SUBSPID
        (9 or 33, 3) => 122, // SUBSPIHD
        (14 or 38, 3) => 123, // SUBSPIWP
        (10 or 34, 3) => 124, // SUBSPICS0
        (8 or 39, 3) => 125, // SUBSPICS1
        ( >= 33 and <= 36, 4) => (uint)(7 + pin - 33), // SPIIO4 to 7
        (37, 4) => 11, // SPIDQS
        _ => Gpio.NoSignal,
    };
    public readonly Gdma Gdma = new();
    /// <summary>I2C0 and I2C1, driving SCL and SDA bit by bit.</summary>
    public readonly I2c[] I2c = [new() { OnLines = true }, new() { OnLines = true }];
    public readonly Ledc Ledc = new();
    public readonly Pcnt Pcnt = new();
    public readonly I2s[] I2s = [new(), new()];

    // soc/gpio_sig_map.h: I2SnO_BCK, I2SnO_WS, I2SnO_SD, I2SnI_BCK, I2SnI_WS, and I2SnI_SD.
    static readonly I2sSignals[] I2sSignals = [new(22, 24, 25, 26, 27, 25, 23, 128), new(28, 29, 30, 31, 32, 30, 21)];
    /// <summary>The sigma-delta modulator, whose channels are GPIO_SD0_OUT_IDX (93) and on.</summary>
    public readonly SigmaDelta SigmaDelta = new(93, 8, Esp32S3ResetValues.SigmaDelta);
    public readonly Mcpwm[] Mcpwm = [new(0), new(1)];
    public readonly Aes Aes = new() { BlockTime = Esp32S3EngineTimes.Aes, DmaTime = Esp32S3EngineTimes.AesByDma };
    public readonly Rsa Rsa = new()
    {
        ProductTime = Esp32S3EngineTimes.RsaProduct, ModularProductTime = Esp32S3EngineTimes.RsaModularProduct, PowerTime = Esp32S3EngineTimes.RsaPower,
    };
    public readonly Hmac Hmac;
    public readonly DigitalSignature DigitalSignature;
    public readonly Twai Twai = new();
    public readonly LcdCam LcdCam = new();
    public readonly DigitalAdc DigitalAdc = new();
    public readonly SdHost SdHost = new();
    public readonly Uhci Uhci = new();
    public readonly UsbOtg UsbOtg;

    readonly Entry[] entries;
    readonly Entry?[][] byBlock = new Entry?[256][];
    readonly Dictionary<uint, RegRam> generic = [];
    // The devices each clock drives, and the devices with interrupt sources.
    EspDevice[][] clocked = [];
    Entry[] sources = [];
    // Devices whose registers the program has not reached yet, which do nothing and are asked for nothing until it does.
    readonly HashSet<EspDevice> unused;
    readonly uint[] status = new uint[4];

    // The USB controllers count reference cycles (the domain Cpu): their clock is their own.
    static readonly ClockDomain[] Clocks = [ClockDomain.Systimer, ClockDomain.Apb, ClockDomain.RtcSlow, ClockDomain.Cpu];
    readonly ulong[] pendingCycles = new ulong[Clocks.Length];

    ulong Divider(int clock) => Clocks[clock] switch
    {
        ClockDomain.Systimer => 15,
        ClockDomain.RtcSlow => Rtc.SlowClockDivider(CpuHz),
        ClockDomain.Cpu => 1,
        _ => CpuHz / System.ApbHz,
    };

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    /// <param name="mac">The MAC address in eFuse.</param>
    /// <param name="usbOtg">The USB-OTG controller to keep across a chip reset, so that the host on its cable stays
    /// plugged in; null for a new one.</param>
    /// <param name="rtc">The RTC controller to keep across a reset that does not reset the RTC domain; null for a new
    /// one.</param>
    /// <param name="efuse">The eFuses to keep across a reset; null for new ones holding <paramref name="mac"/>.</param>
    public Esp32S3Peripherals(byte[] mac, UsbOtg? usbOtg = null, RtcControl? rtc = null, Efuse? efuse = null)
    {
        // eFuses keep what was burned across resets.
        Efuse = efuse ?? new Efuse(mac, EfuseResetValues.Esp32S3);
        if (null == efuse)
        {
            // As in a Feather's ESP32-S3FN4R2: WAFER_VERSION_MINOR 2, BLK_VERSION_MINOR 4, FLASH_CAP 2 (4 MB), FLASH_TEMP 1;
            // FLASH_VENDOR 1, PSRAM_CAP 2 (2 MB), PSRAM_TEMP 1, and PSRAM_VENDOR 1.
            Efuse.SetFactoryWord(1, 3, 0x5408_0000);
            Efuse.SetFactoryWord(1, 4, 0xB1);
        }
        Hmac = new Hmac(Efuse);
        DigitalSignature = new DigitalSignature(Hmac);
        UsbOtg = usbOtg ?? new UsbOtg();
        Rtc = rtc!;
        if (null == rtc)
        {
            Rtc = new RtcControl { ResetStateFlags = 0xF000, ResetValues = [.. Esp32S3ResetValues.Rtc, .. Esp32S3ResetValues.RtcI2c] };
            Rtc.ModuleReset();
            Rtc.ChipReset(RtcControl.ResetPowerOn);
        }
        Rtc.ConversionTime = (adc2, divider) => Esp32S3EngineTimes.Conversion(adc2, divider, System.ApbHz);
        I2cMaster = new I2cMaster { TransactionTicks = () => Esp32S3EngineTimes.AnalogBusTransaction(System.ApbHz) };
        foreach (var group in TimerGroup)
        {
            group.CalibratedHz = Rtc.CalibratedHz;
            group.ApbHz = () => System.ApbHz;
        }
        foreach (var (offset, value) in Esp32S3ResetValues.Syscon) Generic(0x26).Set(offset, value);
        // USB_WRAP's OTG_CONF and DATE.
        Generic(0x39).Set(0, 0x1C_0000);
        Generic(0x39).Set(0x3FC, 0x210_2010);
        for (int signal = 0; Gpio.FunctionInSelect.Length > signal; ++signal) Gpio.FunctionInSelect[signal] = Esp32S3ResetValues.InputSelect(signal);
        // GPIO_FUNC49_OUT_SEL_CFG to GPIO_FUNC53_OUT_SEL_CFG, of pins that the chip does not have, and GPIO_CLOCK_GATE.
        for (uint offset = 0x618; 0x628 >= offset; offset += 4) Gpio.Write(offset, Gpio.Matrix.SimpleOutput);
        Gpio.Write(0x62C, 1);
        InterruptMatrix.Write(0x19C, 1); // INTERRUPT_CORE0_CLOCK_GATE
        for (int pin = 0; IoMuxAtStart.Length > pin; ++pin)
        {
            IoMux.Set(0x04 + 4 * (uint)pin, IoMuxAtStart[pin]);
            Gpio.SetPad(pin, IoMuxAtStart[pin]);
        }
        // A pin the matrix routes an LEDC channel to carries the channel's wave, and a UART's TXD its frames, with RXD
        // read from its pin; U0TXD and U0RXD also reach GPIO43 and 44 through their IO MUX function 0.
        Ledc.Connect(Gpio);
        Ledc.TickHz = () => System.ApbHz;
        for (int n = 0; Uart.Length > n; ++n)
        {
            var uart = Uart[n];
            uint signal = UartSignals[n];
            Gpio.ConnectSignal(signal, () => uart.TxLevel);
            uart.ApbHz = () => System.ApbHz;
            uart.RxLine = () => Gpio.InputSignal(signal);
            uart.TxWatched = () => Gpio.Watched(signal);
            uart.TxChanged = age => Gpio.Report(signal, age);
            // CTS and RTS have the number after RXD's and TXD's.
            Gpio.ConnectSignal(signal + 1, () => uart.RtsLevel);
            uart.CtsLine = () => Gpio.InputSignal(signal + 1);
            uart.RtsChanged = () =>
            {
                if (Gpio.Watched(signal + 1)) Gpio.Report(signal + 1, 0);
            };
            // DTR has the next: an RS-485 driver's enable.
            Gpio.ConnectSignal(signal + 2, () => uart.DtrLevel);
            uart.DtrChanged = age =>
            {
                if (Gpio.Watched(signal + 2)) Gpio.Report(signal + 2, age);
            };
        }
        // The I2C controllers' lines, open drain when the program sets PAD_DRIVER, as ESP-IDF does.
        for (int n = 0; I2c.Length > n; ++n)
        {
            var i2c = I2c[n];
            var (scl, sda) = I2cSignals[n];
            Gpio.ConnectSignal(scl, () => i2c.SclOut);
            Gpio.ConnectSignal(sda, () => i2c.SdaOut);
            i2c.ApbHz = () => System.ApbHz;
            i2c.SclLine = () => Gpio.InputSignal(scl, i2c.SclOut);
            i2c.SdaLine = () => Gpio.InputSignal(sda, i2c.SdaOut);
            i2c.LinesChanged = age =>
            {
                if (Gpio.Watched(scl)) Gpio.Report(scl, age);
                if (Gpio.Watched(sda)) Gpio.Report(sda, age);
            };
        }
        Twai.Connect(Gpio, 116, 116, 117);
        LcdCam.Connect(Gpio);
        // The SD host's card detect and write protect inputs, for each slot.
        SdHost.SwitchLevel = (slot, protects) => Gpio.Signal((protects ? 196 : 194) + slot)?.Level;
        Gpio.DirectOutput = FunctionSignal;
        Gpio.DirectInput = signal => signal switch
            {
                12 => 0 == MuxFunction(Uart0RxPin) ? Uart0RxPin : null,
                13 => 2 == MuxFunction(16) ? 16 : null,
                15 => 2 == MuxFunction(18) ? 18 : null,
                16 => 2 == MuxFunction(20) ? 20 : null,
                101 => 4 == MuxFunction(12) ? 12 : 2 == MuxFunction(36) ? 36 : null,
                102 => 4 == MuxFunction(13) ? 13 : 2 == MuxFunction(37) ? 37 : null,
                103 => 4 == MuxFunction(11) ? 11 : 2 == MuxFunction(35) ? 35 : null,
                104 => 4 == MuxFunction(9) ? 9 : 2 == MuxFunction(33) ? 33 : null,
                105 => 4 == MuxFunction(14) ? 14 : 2 == MuxFunction(38) ? 38 : null,
                110 => 4 == MuxFunction(10) ? 10 : 2 == MuxFunction(34) ? 34 : null,
                _ => null,
            };
        // SPI's and the RMT's lines, whose edges come faster than the chip's rounds: each is reported with its age.
        for (int n = 0; GpSpi.Length > n; ++n) GpSpi[n].Connect(Gpio, SpiSignals[n], 80_000_000);
        // What counts and times edges: PCNT's pulse and control inputs, and MCPWM's capture and sync inputs.
        Gpio.ListenOn(Enumerable.Range(Peripherals.Pcnt.Signal0, 16));
        foreach (var unit in Mcpwm) unit.Connect(Gpio);
        SigmaDelta.Connect(Gpio);
        SigmaDelta.ApbHz = () => System.ApbHz;
        Gpio.ReferenceHz = () => CpuHz;
        Gpio.FilterClockTicks = () => (double)CpuHz / System.ApbHz;
        Gpio.FilterStarted = () => InputsMoved = true;
        for (int n = 0; I2s.Length > n; ++n) I2s[n].Connect(Gpio, I2sSignals[n]);
        Rmt.Connect(Gpio, UBoardSim.Esp32.Peripherals.Rmt.RxSignal0, 80_000_000, UBoardSim.Esp32.Peripherals.Rmt.TransmitChannels);
        entries =
        [
            new(0x00, "UART0", Uart[0], [SourceUart0]),
            new(0x10, "UART1", Uart[1], [SourceUart1]),
            new(0x2E, "UART2", Uart[2], [SourceUart2]),
            new(0x38, "USB_SERIAL_JTAG", UsbSerialJtag, [SourceUsbSerialJtag]),
            new(0x23, "SYSTIMER", Systimer, [SourceSystimerT0, SourceSystimerT0 + 1, SourceSystimerT0 + 2]),
            new(0x1F, "TIMG0", TimerGroup[0], [SourceTg0T0, SourceTg0T1, SourceTg0Wdt]),
            new(0x20, "TIMG1", TimerGroup[1], [SourceTg1T0, SourceTg1T1, SourceTg1Wdt]),
            new(0xC2, "INTERRUPT", InterruptMatrix, []),
            new(0x04, "GPIO_SD", SigmaDelta, [], 0xF00, 0xFFF),
            new(0x04, "GPIO", Gpio, [SourceGpio, SourceGpio + 1]),
            new(0x08, "RTC", Rtc, [SourceRtcCore]),
            new(0x07, "EFUSE", Efuse, [SourceEfuse]),
            new(0xC0, "SYSTEM", System, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0xC4, "EXTMEM", Extmem, [SourceCacheIllegal, SourceCacheCore0, SourceCacheCore0 + 1]),
            new(0x09, "IO_MUX", IoMux, []),
            new(0x02, "SPI1", Spi1, []),
            new(0x03, "SPI0", Spi0, []),
            new(0x3B, "SHA", Sha, [SourceSha]),
            new(0x0E, "I2C_MST", I2cMaster, []),
            new(0x35, "WDEV", Wdev, []),
            new(0x33, "WIFI_MAC", WifiMac.Page(0), []),
            new(0x34, "WIFI_MAC", WifiMac.Page(1), []),
            new(0x06, "FE", FrontEnd, [], 0x174, 0x177),
            new(0x16, "RMT", Rmt, [SourceRmt]),
            new(0x24, "SPI2", GpSpi[0], [SourceSpi2]),
            new(0x25, "SPI3", GpSpi[1], [SourceSpi3]),
            new(0x80, "USB_OTG", UsbOtg, [SourceUsbOtg]),
            .. Enumerable.Range(0, 7).Select(n => new Entry(0x81 + (uint)n, "USB_OTG", UsbOtg.Fifo(n), [])),
            new(0x19, "LEDC", Ledc, [SourceLedc]),
            new(0x17, "PCNT", Pcnt, [SourcePcnt]),
            new(0x0F, "I2S0", I2s[0], [SourceI2s0]),
            new(0x2D, "I2S1", I2s[1], [SourceI2s1]),
            new(0x1E, "MCPWM0", Mcpwm[0], [SourcePwm0]),
            new(0x2C, "MCPWM1", Mcpwm[1], [SourcePwm1]),
            new(0x3A, "AES", Aes, [SourceAes]),
            new(0x3C, "RSA", Rsa, [SourceRsa]),
            new(0x3E, "HMAC", Hmac, []),
            new(0x3D, "DS", DigitalSignature, []),
            new(0x2B, "TWAI", Twai, [SourceTwai]),
            new(0x41, "LCD_CAM", LcdCam, [SourceLcdCam]),
            new(0x40, "APB_SARADC", DigitalAdc, [SourceAdc]),
            new(0x28, "SDHOST", SdHost, [SourceSdHost]),
            new(0x14, "UHCI0", Uhci, [SourceUhci0]),
            new(0x13, "I2C0", I2c[0], [SourceI2c0]),
            new(0x27, "I2C1", I2c[1], [SourceI2c1]),
            new(0x3F, "GDMA", Gdma, [SourceDmaOut0, SourceDmaOut0 + 1, SourceDmaOut0 + 2, SourceDmaOut0 + 3,
                SourceDmaOut0 + 4, SourceDmaIn0, SourceDmaIn0 + 1, SourceDmaIn0 + 2, SourceDmaIn0 + 3, SourceDmaIn0 + 4]),
        ];
        foreach (var group in entries.GroupBy(e => e.Block)) byBlock[group.Key] = group.ToArray();
        Gpio.InputChanged = (pin, level) =>
        {
            if (Gpio.InputEnabled(pin))
            {
                InputsMoved = true;
                Pcnt.Edge(Gpio, pin);
                Rmt.Edge(Gpio, pin, level);
                foreach (var unit in Mcpwm) unit.Edge(Gpio, pin, level);
                foreach (var i2c in I2c) i2c.FollowLines(Gpio.EdgeAge);
                foreach (var spi in GpSpi) spi.FollowSlave(Gpio.EdgeAge);
                foreach (var i2s in I2s) i2s.PinChanged(Gpio, pin);
                Twai.FollowLine(Gpio.EdgeAge);
                LcdCam.PinChanged();
            }
            Rtc.PinChanged(pin, level);
        };
        Rtc.PinLevel = Gpio.Level;
        DigitalAdc.PinVolts = pin => Rtc.PinVolts(pin);
        Rtc.RtcGpioDrive = Gpio.SetRtcDrive;
        Rtc.ReapplyRtcGpio();
        Rtc.I2cDevices = () => I2c[0].Devices;
        Rtc.PinWakes = () => Gpio.Wakes;
        Rtc.UartWakeups = new Dictionary<uint, UartWakeup>
        {
            [RtcControl.WakeUart0] = new(Gpio, Uart[0], (int)UartSignals[0], RtcControl.WakeUart0, UartWakeup.ByThreshold(Uart[0])),
            [RtcControl.WakeUart1] = new(Gpio, Uart[1], (int)UartSignals[1], RtcControl.WakeUart1, UartWakeup.ByThreshold(Uart[1])),
        };
        foreach (var group in TimerGroup) group.ResetRequested = Rtc.RequestReset;
        // SYSTEM_PERIP_RST_EN0's bits.
        (int Bit, EspDevice Device)[] resettable =
        [
            (4, I2s[0]), (6, GpSpi[0]), (7, I2c[0]), (8, Uhci), (9, Rmt), (10, Pcnt), (11, Ledc), (16, GpSpi[1]), (17, Mcpwm[0]),
            (18, I2c[1]), (19, Twai), (20, Mcpwm[1]), (21, I2s[1]), (2, Uart[0]), (5, Uart[1]), (13, TimerGroup[0]), (15, TimerGroup[1]),
            (28, DigitalAdc), (29, Systimer),
        ];
        // SYSTEM_PERIP_RST_EN1's.
        (int Bit, EspDevice Device)[] resettable1 = [(6, Gdma), (8, LcdCam), (9, Uart[2])];
        (Ledc.ResetValues, Pcnt.ResetValues, Rmt.ResetValues) = (Esp32S3ResetValues.Ledc, Esp32S3ResetValues.Pcnt, Esp32S3ResetValues.Rmt);
        foreach (var i2c in I2c) i2c.ResetValues = Esp32S3ResetValues.I2c;
        foreach (var spi in GpSpi) spi.ResetValues = Esp32S3ResetValues.Spi;
        foreach (var i2s in I2s) i2s.ResetValues = Esp32S3ResetValues.I2s;
        foreach (var uart in Uart) uart.ResetValues = Esp32S3ResetValues.Uart;
        (DigitalAdc.ResetValues, LcdCam.ResetValues) = (Esp32S3ResetValues.DigitalAdc, Esp32S3ResetValues.LcdCam);
        (Spi0.ResetValues, Spi1.ResetValues) = (Esp32S3ResetValues.SpiMemory, Esp32S3ResetValues.SpiMemory);
        UsbSerialJtag.ResetValues = Esp32S3ResetValues.UsbSerialJtag;
        Gdma.ResetValues =
        [
            .. Enumerable.Range(0, Gdma.Channels).SelectMany(n => Esp32S3ResetValues.Gdma.Where(r => Gdma.ChannelStride > r.Offset)
                .Select(r => (r.Offset + Gdma.ChannelStride * (uint)n, r.Value))),
            .. Esp32S3ResetValues.Gdma.Where(r => Gdma.ChannelStride <= r.Offset),
        ];
        foreach (var (_, device) in resettable.Concat(resettable1)) device.ModuleReset();
        foreach (EspDevice device in new EspDevice[] { Spi0, Spi1, UsbSerialJtag }) device.ModuleReset();
        foreach (var (register, bit, device) in resettable.Select(r => (0, r.Bit, r.Device)).Concat(resettable1.Select(r => (1, r.Bit, r.Device)))
            .Concat([(1, 1, (EspDevice)Aes), (1, 2, Sha), (1, 3, Rsa), (1, 7, SdHost)]))
            foreach (var e in entries.Where(e => device == e.Device)) clockEnable[e.Block] = (register, 1u << bit);
        System.ClocksChanged = () =>
        {
            TimerGroup[0].Stopped = Unclocked(TimerGroup0Block);
            TimerGroup[1].Stopped = Unclocked(TimerGroup0Block + 1);
        };
        System.PeripheralReset0 = bits => Reset(resettable, bits);
        System.PeripheralReset1 = bits => Reset(resettable1, bits);
        unused = [.. I2s, .. Mcpwm, .. GpSpi, LcdCam, SdHost];
        ListUsed();
    }

    void ListUsed()
    {
        clocked = Clocks.Select(c => entries.Select(e => e.Device).Append(Rtc.Conversions).Where(device => c == device.Clock && !unused.Contains(device)).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length && !unused.Contains(e.Device)).ToArray();
    }

    void Use(EspDevice device)
    {
        if (0 < unused.Count && unused.Remove(device)) ListUsed();
    }

    const uint TimerGroup0Block = 0x1F, ShaBlock = 0x3B, RsaBlock = 0x3C;

    // The bit of SYSTEM_PERIP_CLK_EN0 or 1 that gives a block's peripheral its clock; a mask of 0 where no bit does.
    readonly (int Register, uint Mask)[] clockEnable = new (int, uint)[256];

    /// <summary>Whether the program has stopped the clock of a block's peripheral. Its registers then read what they held and take no
    /// writes, SHA's read 0, and the timer groups stand; LEDC's and the system timer's counters go on (tools/measurements/s3_clock_gates).
    /// </summary>
    bool Unclocked(uint block) => 256 > block && clockEnable[block] is (var register, > 0 and var mask) && 0 == (System.ClocksOn(register) & mask);

    /// <summary>Whether a register reads 0: SHA's without its clock, and RSA's memory (below 0x800) without its power.</summary>
    bool Unreadable(uint block, uint offset) => ShaBlock == block && Unclocked(block) || RsaBlock == block && 0x800 > offset && System.RsaPoweredDown;

    static void Reset((int Bit, EspDevice Device)[] devices, uint bits)
    {
        foreach (var (bit, device) in devices)
            if (0 != (bits & (1u << bit))) device.ModuleReset();
    }

    // The version registers of the models that other chips share, by their address.
    static uint? Version(uint address) => address switch
    {
        0x6000_46FC => 0x0190_7040,              // GPIO
        0x6001_60CC => 0x0210_1181,              // RMT
        0x6002_30FC => 0x0201_2251,              // SYSTIMER
        0x6001_F0F8 or 0x6002_00F8 => 0x0200_3071, // timer groups
        0x6002_40F0 or 0x6002_50F0 => 0x0210_1190, // SPI2 and SPI3
        0x6003_F40C => 0x0210_1180,              // GDMA
        _ => null,
    };

    Entry? Find(uint block, uint offset)
    {
        if (256 <= block || byBlock[block] is not { } candidates) return null;
        foreach (var e in candidates)
            if (e.Low <= offset && e.High >= offset) return e;
        return null;
    }

    RegRam Generic(uint block)
    {
        if (!generic.TryGetValue(block, out var ram)) generic[block] = ram = new RegRam();
        return ram;
    }

    /// <summary>Whether the last access to a register left every interrupt and deadline as it was.</summary>
    public bool AccessWasQuiet { get; private set; }

    public uint Read32(uint address)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        AccessWasQuiet = false;
        if (Unreadable(block, offset)) return 0;
        if (0xC2 == block) InterruptMatrix.Status = (uint[])SourceStatus().Clone();
        if (Version(address) is uint version) return version;
        if (Find(block, offset) is not { } e) return Generic(block).Read(offset);
        Use(e.Device);
        AccessWasQuiet = e.Device.IsQuiet(offset, false);
        return e.Device.Read(offset);
    }

    public void Write32(uint address, uint value)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        AccessWasQuiet = false;
        if (Unclocked(block) || RsaBlock == block && System.RsaPoweredDown) return;
        if (Find(block, offset) is { } e)
        {
            Use(e.Device);
            AccessWasQuiet = e.Device.IsQuiet(offset, true);
            if (0 != (e.Device.Write(offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
        if (0x6000_9004 <= address && 0x6000_90C4 >= address) Gpio.SetPad((int)((address - 0x6000_9004) / 4), value);
        // RTC_CNTL_PAD_HOLD (GPIO0 to 21) and RTC_CNTL_DIG_PAD_HOLD (GPIO21 to 48).
        else if (0x6000_80D8 == address || 0x6000_80DC == address)
            Gpio.SetHold(Rtc.Read(0xD8) & 0x3F_FFFF | (ulong)Rtc.Read(0xDC) << 21);
        if (0x6000_8120 == address || 0x6003_9000 == address) RouteUsbPhy();
        else if (0x600C_0020 == address) UsbOtg.SetReset(0 != (value & (1u << 23)));
    }

    /// <summary>
    /// Gives the internal USB PHY to the controller that owns it: RTC_CNTL_USB_CONF.SW_HW_USB_PHY_SEL (bit 20) hands
    /// the choice to SW_USB_PHY_SEL (bit 19), otherwise the eFuse USB_PHY_SEL bit (EFUSE_RD_REPEAT_DATA1 bit 25)
    /// makes it. The OTG core reaches the cable when it has the PHY and USB_WRAP_OTG_CONF.PHY_SEL (bit 2) does not
    /// pick an external PHY.
    /// </summary>
    internal void RouteUsbPhy()
    {
        uint conf = Rtc.Ram.Read(0x120);
        bool otg = 0 != (conf & (1u << 20)) ? 0 != (conf & (1u << 19)) : 0 != (Efuse.Read(0x34) & (1u << 25));
        UsbOtg.SetPhy(otg && 0 == (Generic(0x39).Read(0) & (1u << 2)));
    }

    /// <summary>The interrupt sources asserted now, one bit per source number.</summary>
    public uint[] SourceStatus()
    {
        Array.Clear(status);
        foreach (var e in sources)
        {
            ulong bits = e.Device.InterruptSources;
            for (int b = 0; 0 != bits && e.Sources.Length > b; ++b, bits >>= 1)
                if (0 != (bits & 1)) status[e.Sources[b] / 32] |= 1u << (e.Sources[b] % 32);
        }
        return status;
    }

    /// <summary>The CPU interrupt lines of each core: each asserted source routed through the interrupt matrix.</summary>
    public (uint Core0, uint Core1) CpuLines()
    {
        uint[] status = SourceStatus();
        uint line0 = 0, line1 = 0;
        for (int word = 0; 4 > word; ++word)
        {
            for (uint bits = status[word]; 0 != bits; bits &= bits - 1)
            {
                int source = word * 32 + BitOperations.TrailingZeroCount(bits);
                if (InterruptMatrix.Sources <= source) break;
                uint n0 = InterruptMatrix.Map[0][source], n1 = InterruptMatrix.Map[1][source];
                if (32 > n0) line0 |= 1u << (int)n0;
                if (32 > n1) line1 |= 1u << (int)n1;
            }
        }
        return (line0, line1);
    }

    /// <summary>Advances device time by <paramref name="cycles"/> CPU cycles: each clocked device receives the ticks
    /// its clock gained.</summary>
    public void Tick(ulong cycles)
    {
        Gpio.PassTime(cycles);
        Gpio.Collect();
        for (int d = 0; Clocks.Length > d; ++d)
        {
            ulong divider = Divider(d);
            pendingCycles[d] += cycles;
            ulong ticks = pendingCycles[d] / divider;
            if (0 == ticks) continue;
            pendingCycles[d] -= ticks * divider;
            // In sleep only the RTC slow clock runs, and LEDC on the fast RC oscillator while that is kept on.
            if (Rtc.Sleeping && ClockDomain.RtcSlow != Clocks[d])
            {
                if (ClockDomain.Apb == Clocks[d] && Rtc.RcFastInSleep && Ledc.CountsRcFast) Ledc.Tick(ticks);
                continue;
            }
            foreach (var device in clocked[d]) device.Tick(ticks);
        }
        Gpio.Deliver();
        foreach (var i2s in I2s) i2s.Settle();
        Pcnt.PassFiltered(Gpio);
        Rmt.EndIdleFrames();
    }

    /// <summary>Whether every device that had a deadline at the last <see cref="CyclesUntilDeadline"/> keeps it.</summary>
    public bool KeepsDeadlines { get; private set; }

    /// <summary>Whether a pin's level has changed since this was cleared; a device that follows the pin may have raised an interrupt or
    /// got a deadline from it.</summary>
    public bool InputsMoved { get; set; }

    /// <summary>Whether a serial port is at work, which the computer or a pin can set to work at any time.</summary>
    public bool WorksFromOutside
    {
        get
        {
            foreach (var uart in Uart)
                if (null != uart.NextDeadline) return true;
            return 0 != UsbSerialJtag.InterruptSources || null != UsbSerialJtag.NextDeadline;
        }
    }

    /// <summary>CPU cycles until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = Gpio.FilterDeadline;
        KeepsDeadlines = true;
        for (int d = 0; Clocks.Length > d; ++d)
        {
            bool stands = Rtc.Sleeping && ClockDomain.RtcSlow != Clocks[d];
            if (stands && (ClockDomain.Apb != Clocks[d] || !Rtc.RcFastInSleep || !Ledc.CountsRcFast)) continue;
            ulong divider = Divider(d);
            foreach (var device in stands ? [Ledc] : clocked[d])
            {
                if (device.NextDeadline is not ulong ticks) continue;
                if (!device.KeepsDeadline) KeepsDeadlines = false;
                ulong cycles = ulong.MaxValue / divider <= ticks ? ulong.MaxValue : 0 < ticks ? ticks * divider - pendingCycles[d] : 0;
                best = null == best ? cycles : Math.Min(best.Value, cycles);
            }
        }
        return best;
    }
}
