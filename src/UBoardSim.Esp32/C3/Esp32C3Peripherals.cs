// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4: chapter 3 (System and Memory, Table 3.3-3), chapter 6
// (Reset and Clock: CPU_CLK and APB_CLK), and chapter 8 (Interrupt Matrix, Table 8.3-1). Register offsets from ESP-IDF
// components/soc/esp32c3/register/soc (reg_base.h, interrupt_core0_reg.h, rtc_cntl_reg.h, and the block headers).

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The ESP32-C3's peripherals at 0x60000000 to 0x600D0FFF: one table says where each modeled device sits (address bits
/// 12 to 19 select its 4 KB block, and a device can take part of a block) and how its interrupt sources are numbered
/// (the order of the interrupt matrix's map registers). The blocks whose registers match the ESP32-S3's are the S3's
/// models: the UARTs, the USB Serial/JTAG controller, the system timer, the timer groups (one timer each), GPIO (the
/// first 22 of its pins, with the C3's GPIO matrix fields), the SPI memory controllers, the eFuse controller, the
/// analog register master, SHA, and RTC_CNTL, which the C3 lays out differently from offset 0x70 on and reaches through
/// an offset map. LEDC (six channels), I2C0, SPI2, and the GDMA (three channels, which move SPI2's data) are the S3's
/// models with the C3's layouts; the RMT (<see cref="CompactRmt"/>) maps the S3's model; and the ADC controller is
/// <see cref="SarAdcController"/>. A block with no model is register memory.
/// <para>
/// The eFuse controller is at 0x60008800, in the second half of the Low-Power Management block, where the mask ROM and
/// ESP-IDF reach it. The manual's Table 3.3-3 gives 0x6001A000 instead; that address is register memory here, and
/// whether it also reaches the controller on silicon is not verified.
/// </para>
/// <para>
/// Time is counted in ticks of a 160 MHz reference clock. The CPU clock (TRM chapter 6) is the PLL's 80 or 160 MHz
/// (SYSTEM_CPU_PER_CONF CPUPERIOD_SEL 0 or 1) when SYSTEM_SYSCLK_CONF SOC_CLK_SEL is 1, with an 80 MHz APB clock;
/// otherwise the 40 MHz crystal (SOC_CLK_SEL 0) or the 17.5 MHz fast RC oscillator (2) divided by PRE_DIV_CNT + 1,
/// which the APB clock equals. The system timer counts at 16 MHz from the crystal whatever the CPU clock. The RTC slow
/// clock is the slow RC oscillator at its nominal 136 kHz (ESP-IDF's SOC_CLK_RC_SLOW_FREQ_APPROX). A clock that does
/// not divide 160 MHz evenly is approximated by the nearest whole divider below. The USB Serial/JTAG controller's
/// start-of-frame interrupt comes every 40,000 CPU cycles (1/4000 s at 160 MHz), so less often while the CPU runs
/// slower.
/// </para>
/// </summary>
public sealed class Esp32C3Peripherals
{
    public const uint Base = 0x6000_0000;
    public const uint End = 0x600D_1000;

    /// <summary>The reference clock time is counted in.</summary>
    public const ulong ReferenceHz = 160_000_000;

    /// <summary>The RTC slow clock's nominal frequency.</summary>
    public const ulong RtcSlowHz = 136_000;

    // Interrupt sources, numbered by the order of the INTERRUPT_CORE0 map registers (Table 8.3-1).
    public const int SourceUhci0 = 15, SourceGpio = 16, SourceSpi2 = 19, SourceUart0 = 21, SourceUart1 = 22, SourceLedc = 23,
        SourceI2s = 20, SourceEfuse = 24, SourceTwai = 25, SourceUsbSerialJtag = 26, SourceRtcCore = 27, SourceRmt = 28, SourceI2c0 = 29, SourceTg0T0 = 32, SourceTg0Wdt = 33,
        SourceTg1T0 = 34, SourceTg1Wdt = 35, SourceSystimerT0 = 37, SourceAdc = 43, SourceDma0 = 44, SourceRsa = 47, SourceAes = 48, SourceSha = 49,
        SourceFromCpu0 = 50;

    // GPIO matrix signals (ESP-IDF components/soc/esp32c3/include/soc/gpio_sig_map.h).

    /// <summary>RMT_SIG_IN0_IDX and RMT_SIG_OUT0_IDX: receive channel 2's input and transmit channel 0's output.
    /// </summary>
    public const int RmtSignal0 = 51;

    /// <summary>U0TXD_OUT_IDX and U1TXD_OUT_IDX; U0RXD_IN_IDX and U1RXD_IN_IDX have the same numbers.</summary>
    public const uint Uart0Signal = 6, Uart1Signal = 9;

    /// <summary>GPIO20 and GPIO21: their IO MUX function 0 (MCU_SEL, bits 12 to 14) is U0RXD and U0TXD, function 1
    /// GPIO.</summary>
    public const int Uart0RxPin = 20, Uart0TxPin = 21;

    /// <summary>I2CEXT0_SCL_OUT_IDX and I2CEXT0_SDA_OUT_IDX (the inputs have the same numbers).</summary>
    public const uint I2cSclSignal = 53, I2cSdaSignal = 54;

    /// <summary>TWAI_RX_IDX and TWAI_TX_IDX; TWAI_BUS_OFF_ON_IDX follows.</summary>
    public const uint TwaiSignal = 74;

    /// <summary>The GPIO matrix's output signal of the sigma-delta modulator's channel 0.</summary>
    public const uint SigmaDeltaSignal0 = 55;

    /// <summary>FSPICLK_OUT_IDX, FSPIQ_IN_IDX (MISO), and FSPID_OUT_IDX (MOSI) of SPI2.</summary>
    public const uint SpiClockSignal = 63, SpiMisoSignal = 64, SpiMosiSignal = 65, SpiHoldSignal = 66, SpiProtectSignal = 67;

    /// <summary>FSPICS0_OUT_IDX; the other five chip selects follow.</summary>
    public const uint SpiSelectSignal = 68;

    /// <summary>The block that holds RTC_CNTL (0x60008000) and, from offset 0x800, the eFuse controller.</summary>
    const uint LowPowerBlock = 0x08;

    sealed record Entry(uint Block, string Name, EspDevice Device, int[] Sources, uint Low = 0, uint High = 0xFFF);

    /// <summary>UART0 and UART1, working on their lines in time, with RXFIFO_FULL_THRHD and TXFIFO_EMPTY_THRHD 9 bits
    /// wide (ESP-IDF soc/esp32c3/register/soc/uart_reg.h).</summary>
    public readonly Uart[] Uart = [new() { Timed = true, ReceiveThresholdMask = 0x1FF }, new() { Timed = true, ReceiveThresholdMask = 0x1FF }];
    public readonly UsbSerialJtag UsbSerialJtag = new(160_000_000);
    public readonly Systimer Systimer = new();
    public readonly TimerGroup[] TimerGroup =
        [new() { Timers = 1 }, new() { Timers = 1, WatchdogResetCauses = (17, 8) }];
    public readonly Esp32C3InterruptController Interrupts = new();
    /// <summary>The GPIO matrix, with GPIO_STRAP as a XIAO ESP32C3 read it after a normal boot from flash (0x08;
    /// tools/measurements/c3_audit). A floating pin reads low, as the XIAO's free pins did with no pull
    /// (tools/measurements/c3_pads).</summary>
    public readonly Gpio Gpio = new(GpioMatrixLayout.Esp32C3) { StrapPins = [(9, 3), (8, 2)], FloatingHigh = false,
        // 22 ms: six pins of a XIAO ESP32C3 held 7 to 240 ms (tools/measurements/floating_pins).
        FloatingHold = 3000, PinFilterClocks = 1.5, ReadsInputEnable = true, PullDownWins = true };
    public readonly RtcControl Rtc;
    public readonly Efuse Efuse;
    public readonly Esp32C3SystemRegisters System = new();
    public readonly Esp32C3Extmem Extmem = new();
    public readonly Esp32C3Syscon Syscon = new();
    /// <summary>IO_MUX_GPIOn (at 0x04 + 4n): FUN_WPD (bit 7) and FUN_WPU (bit 8) reach the pins' pulls, FUN_DRV (bits
    /// 10 and 11) gives the drive strength (<see cref="DriveMilliamps"/>), and a pin with FUN_IE (bit 9) clear reads 0; the rest is storage.</summary>
    public readonly RegRam IoMux = new();

    /// <summary>IO_MUX_GPIO0 to IO_MUX_GPIO21 as a XIAO ESP32C3 read them at the start of an Arduino sketch's setup()
    /// (tools/measurements/c3_pads): GPIO9, the SPI flash pins GPIO12 to 17, and GPIO20 and 21 pulled up, the USB
    /// pins GPIO18 and 19 at drive strength 3, the others at 2 with no pull.</summary>
    public static readonly uint[] IoMuxAtStart =
    [
        0x0802, 0x0802, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0B02, 0x0A02,
        0x0802, 0x0702, 0x0702, 0x0700, 0x0702, 0x0702, 0x0702, 0x0C02, 0x0C02, 0x0B00, 0x0B00,
    ];

    /// <summary>The current a pad's output is rated for at FUN_DRV 0 to 3: about 5, 10, 20, and 40 mA (ESP32-C3
    /// datasheet, DC characteristics).</summary>
    public int DriveMilliamps(int pin) => 5 << (int)((IoMux.Read(0x04 + 4 * (uint)pin) >> 10) & 3);

    /// <summary>A pin's IO MUX function: MCU_SEL, bits 12 to 14 of IO_MUX_GPIOn.</summary>
    public uint MuxFunction(int pin) => (IoMux.Read(0x04 + 4 * (uint)pin) >> 12) & 7;

    public readonly SpiMemory Spi0 = new(false, FlashChip.XiaoEsp32C3);
    public readonly SpiMemory Spi1 = new(true, FlashChip.XiaoEsp32C3);
    public readonly I2cMaster I2cMaster;
    public readonly WifiMac WifiMac = new();
    public readonly FrontEnd FrontEnd = new();
    public readonly Sha Sha = new() { BlockTime = Esp32C3EngineTimes.Sha, DmaTime = Esp32C3EngineTimes.ShaByDma };
    public readonly Aes Aes = new() { BlockTime = Esp32C3EngineTimes.Aes, DmaTime = Esp32C3EngineTimes.AesByDma };
    public readonly Rsa Rsa = new()
    {
        QueryReadsIdle = true, ClearingTime = (110, 10),
        ProductTime = Esp32C3EngineTimes.RsaProduct, ModularProductTime = Esp32C3EngineTimes.RsaModularProduct, PowerTime = Esp32C3EngineTimes.RsaPower,
    };
    public readonly Hmac Hmac;
    public readonly DigitalSignature DigitalSignature;
    public readonly Ledc Ledc = new(LedcLayout.Esp32C3);
    public readonly I2c I2c = new() { OnLines = true, Clearing = I2c.BusClearing.PulsesAtUpdate };
    public readonly GpSpi Spi2 = new() { RawWritable = true, Timed = true, RepeatsWholeByte = true, LeastBitFirst = (1u << 26, 1u << 25), LinesSwapped = (0, 0) };
    public readonly Twai Twai = new(TwaiLayout.Esp32C3);
    public readonly Gdma Gdma = new(GdmaLayout.Esp32C3);
    /// <summary>What the GDMA moves data for.</summary>
    public readonly Uhci Uhci = new() { NoSetRegister = true };
    public readonly GdmaClients GdmaClients;
    public readonly I2s I2s = new() { DateValue = 0x0200_7220 };
    public readonly SigmaDelta SigmaDelta = new(SigmaDeltaSignal0, 4, Esp32C3ResetValues.SigmaDelta);
    public readonly CompactRmt Rmt = new(RmtSignal0);

    /// <summary>The ADC controller: ADC1 channels 0 to 4 are GPIO0 to GPIO4, and ADC2 channel 0 is GPIO5.</summary>
    public readonly SarAdcController Adc;

    readonly Entry?[][] byBlock = new Entry?[256][];
    readonly Dictionary<uint, RegRam> generic = [];
    readonly EspDevice[][] clocked;
    readonly Entry[] sources;
    readonly ModuleGates gates;
    readonly uint[] status = new uint[2];

    static readonly ClockDomain[] Clocks = [ClockDomain.Systimer, ClockDomain.Apb, ClockDomain.RtcSlow, ClockDomain.Cpu];
    readonly ulong[] pendingTicks = new ulong[Clocks.Length];

    /// <summary>SYSTEM_SYSCLK_CONF SOC_CLK_SEL (bits 10 and 11): 0 the crystal, 1 the PLL, 2 the fast RC oscillator.
    /// </summary>
    uint ClockSource => (System.Ram.Read(0x58) >> 10) & 3;

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => 1 == ClockSource
        ? 0 == (System.Ram.Read(0x08) & 3) ? 80_000_000ul : 160_000_000ul
        : (2 == ClockSource ? 17_500_000ul : 40_000_000ul) / ((System.Ram.Read(0x58) & 0x3FF) + 1);

    /// <summary>The APB clock's frequency.</summary>
    public ulong ApbHz => 1 == ClockSource ? 80_000_000 : CpuHz;

    ulong Divider(int clock) => Clocks[clock] switch
    {
        ClockDomain.Systimer => ReferenceHz / 16_000_000,
        ClockDomain.RtcSlow => Rtc.SlowClockDivider(ReferenceHz),
        ClockDomain.Cpu => Math.Max(1, ReferenceHz / CpuHz),
        _ => Math.Max(1, ReferenceHz / ApbHz),
    };

    // APB_SARADC_CLKM_CONF: DIV_NUM (bits 0 to 7), DIV_B (8 to 13), DIV_A (14 to 19), and CLK_SEL (21 and 22), 1 for a clock that a XIAO
    // ESP32C3 showed to run at 240 MHz, 2 for APB.
    double AdcClockPeriod()
    {
        uint conf = Adc.Read(0x54), b = conf >> 8 & 0x3F, a = conf >> 14 & 0x3F;
        return ((conf & 0xFF) + 1 + (0 == a ? 0 : (double)b / a)) / (1 == (conf >> 21 & 3) ? 3 : 1);
    }

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    /// <summary>
    /// The RTC_CNTL registers at the ESP32-S3's offsets, which the shared model uses: the C3's registers up to
    /// CPU_PERIOD_CONF (0x6C) sit where the S3's do; CLK_CONF to BIAS_CONF (0x70 to 0x7C) one word lower; PWC (0x84)
    /// one word lower; DIG_PWC to DIG_PAD_HOLD (0x88 to 0xD4), among them the RTC watchdog, two words lower;
    /// BROWN_OUT to XTAL32K_CONF (0xD8 to 0xE8) four words lower; USB_CONF (0xEC) at the S3's 0x120; and INT_ENA_W1TS
    /// and W1TC (0x100 and 0x104) at the S3's 0x138 and 0x13C. The C3's other registers are memory, so the S3's touch
    /// sensor, ULP coprocessors, RTC GPIO, and SENS registers are not reached.
    /// </summary>
    static uint? RtcOffset(uint offset) => offset switch
    {
        <= 0x6C => offset,
        >= 0x70 and <= 0x7C => offset + 4,
        0x84 => 0x88,
        >= 0x88 and <= 0xD4 => offset + 8,
        >= 0xD8 and <= 0xE8 => offset + 0x10,
        0xEC => 0x120,
        // SLP_REJECT_CAUSE and SLP_WAKEUP_CAUSE (the S3's 0x128 and 0x130).
        0xF0 => 0x128,
        0xF8 => 0x130,
        0x100 => 0x138,
        0x104 => 0x13C,
        0x110 => RtcControl.DeepSleepPins,
        _ => null,
    };

    /// <param name="mac">The MAC address in eFuse.</param>
    /// <param name="rtc">The RTC controller to keep across a reset that does not reset the RTC domain; null for a new
    /// one.</param>
    /// <param name="efuse">The eFuses to keep across a reset; null for new ones holding <paramref name="mac"/>.</param>
    public Esp32C3Peripherals(byte[] mac, RtcControl? rtc = null, Efuse? efuse = null)
    {
        Efuse = efuse ?? NewEfuse(mac);
        Hmac = new Hmac(Efuse);
        DigitalSignature = new DigitalSignature(Hmac);
        GdmaClients = new(Spi2, Sha, Aes, Uhci, Uart, Esp32C3EngineTimes.Copy);
        Rtc = rtc ?? new RtcControl { RcSlowHz = RtcSlowHz };
        I2cMaster = new() { TransactionTicks = () => Esp32C3EngineTimes.AnalogBusTransaction(ApbHz) };
        Adc = new(AdcStreamLayout.Esp32C3, AdcCalibration.Esp32C3, (unit, channel) => 1 == unit ? (5 > channel ? channel : -1) : (0 == channel ? 5 : -1))
        {
            ClockPeriod = AdcClockPeriod, FixedTime = Esp32C3EngineTimes.Conversion, TemperatureDac = () => I2cMaster.AnalogRegister(0x69, 6),
            ResetValues = Esp32C3ResetValues.Adc, PinVolts = gpio => Gpio.Level(gpio) ? 3.3 : 0,
        };
        Adc.ModuleReset();
        foreach (var group in TimerGroup)
        {
            group.CalibratedHz = Rtc.CalibratedHz;
            group.ApbHz = () => ApbHz;
        }
        for (int pin = 0; IoMuxAtStart.Length > pin; ++pin)
        {
            IoMux.Set(0x04 + 4 * (uint)pin, IoMuxAtStart[pin]);
            Gpio.SetPad(pin, IoMuxAtStart[pin]);
        }
        // GPIO_IN reads the LEDC channels' waves on the pins the matrix routes them to, as a XIAO ESP32C3 read its
        // own LEDC output back (tools/measurements/c3_audit).
        Ledc.Connect(Gpio);
        Ledc.TickHz = () => ApbHz;
        // The UARTs' lines: TX through the matrix, or UART0's through GPIO21's IO MUX function 0; RX through the matrix,
        // or UART0's from GPIO20's IO MUX function 0 when U0RXD does not come through the matrix.
        Gpio.ConnectSignal(Uart0Signal, () => Uart[0].TxLevel);
        Gpio.ConnectSignal(Uart1Signal, () => Uart[1].TxLevel);
        foreach (var (uart, signal) in new[] { (Uart[0], Uart0Signal), (Uart[1], Uart1Signal) })
        {
            uart.ApbHz = () => ApbHz;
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
        Uart[0].RxLine = () => Gpio.InputSignal(Uart0Signal);
        Uart[1].RxLine = () => Gpio.InputSignal(Uart1Signal);
        Gpio.DirectOutput = FunctionSignal;
        Gpio.DirectInput = signal => Uart0Signal == signal && 0 == MuxFunction(Uart0RxPin) ? Uart0RxPin
            : signal switch { SpiMisoSignal => (int?)2, SpiMosiSignal => 7, SpiHoldSignal => 4, SpiProtectSignal => 5, SpiClockSignal => 6, SpiSelectSignal => 10, _ => null } is int pin && 2 == MuxFunction(pin) ? pin : null;
        // SPI's and the RMT's lines, whose edges come faster than the chip's rounds: each is reported with its age.
        Spi2.Connect(Gpio, new(SpiClockSignal, SpiMisoSignal, SpiMosiSignal, [SpiSelectSignal, 69, 70, 71, 72, 73], SpiHoldSignal, SpiProtectSignal), 80_000_000);
        Rmt.Model.Connect(Gpio, RmtSignal0, 80_000_000, 2);
        // The I2C controller's lines, through the matrix (open drain when the program sets PAD_DRIVER, as the Arduino
        // core and ESP-IDF do).
        Gpio.ConnectSignal(I2cSclSignal, () => I2c.SclOut);
        Gpio.ConnectSignal(I2cSdaSignal, () => I2c.SdaOut);
        I2c.SclLine = () => Gpio.InputSignal(I2cSclSignal, I2c.SclOut);
        I2c.SdaLine = () => Gpio.InputSignal(I2cSdaSignal, I2c.SdaOut);
        I2c.ApbHz = () => ApbHz;
        I2c.LinesChanged = age =>
        {
            if (Gpio.Watched(I2cSclSignal)) Gpio.Report(I2cSclSignal, age);
            if (Gpio.Watched(I2cSdaSignal)) Gpio.Report(I2cSdaSignal, age);
        };
        Twai.Connect(Gpio, TwaiSignal, TwaiSignal, TwaiSignal + 1);
        I2s.Connect(Gpio, new(13, 14, 15, 16, 17, 15, 12, 59));
        SigmaDelta.Connect(Gpio);
        SigmaDelta.ApbHz = () => ApbHz;
        Gpio.FilterClockTicks = () => (double)ReferenceHz / ApbHz;
        Entry[] entries =
        [
            new(0x00, "UART0", Uart[0], [SourceUart0]),
            new(0x10, "UART1", Uart[1], [SourceUart1]),
            new(0x43, "USB_SERIAL_JTAG", UsbSerialJtag, [SourceUsbSerialJtag]),
            new(0x23, "SYSTIMER", Systimer, [SourceSystimerT0, SourceSystimerT0 + 1, SourceSystimerT0 + 2]),
            new(0x1F, "TIMG0", TimerGroup[0], [SourceTg0T0, SourceTg0Wdt]),
            new(0x20, "TIMG1", TimerGroup[1], [SourceTg1T0, SourceTg1Wdt]),
            new(0xC2, "INTERRUPT", Interrupts, []),
            new(0x04, "GPIO_SD", SigmaDelta, [], 0xF00, 0xFFF),
            new(0x04, "GPIO", Gpio, [SourceGpio]),
            new(LowPowerBlock, "RTC_CNTL", new OffsetMappedDevice(Rtc, RtcOffset), [SourceRtcCore], 0, 0x7FF),
            new(LowPowerBlock, "EFUSE", new OffsetMappedDevice(Efuse, offset => offset - 0x800), [SourceEfuse], 0x800, 0xFFF),
            new(0xC0, "SYSTEM", System, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0xC4, "EXTMEM", Extmem, []),
            new(0x26, "SYSCON", Syscon, []),
            new(0x09, "IO_MUX", IoMux, []),
            new(0x02, "SPI1", Spi1, []),
            new(0x03, "SPI0", Spi0, []),
            new(0x0E, "I2C_MST", I2cMaster, []),
            new(0x33, "WIFI_MAC", WifiMac.Page(0), []),
            new(0x34, "WIFI_MAC", WifiMac.Page(1), []),
            new(0x06, "FE", FrontEnd, [], 0x174, 0x177),
            new(0x3A, "AES", Aes, [SourceAes]),
            new(0x3B, "SHA", Sha, [SourceSha]),
            new(0x3C, "RSA", Rsa, [SourceRsa]),
            new(0x3D, "DS", DigitalSignature, []),
            new(0x3E, "HMAC", Hmac, []),
            new(0x19, "LEDC", Ledc, [SourceLedc]),
            new(0x13, "I2C0", I2c, [SourceI2c0]),
            new(0x14, "UHCI0", Uhci, [SourceUhci0]),
            new(0x24, "SPI2", Spi2, [SourceSpi2]),
            new(0x2B, "TWAI", Twai, [SourceTwai]),
            new(0x3F, "GDMA", Gdma, [SourceDma0, SourceDma0 + 1, SourceDma0 + 2]),
            new(0x16, "RMT", Rmt, [SourceRmt]),
            new(0x2D, "I2S", I2s, [SourceI2s]),
            new(0x40, "APB_SARADC", Adc, [SourceAdc]),
        ];
        foreach (var group in entries.GroupBy(e => e.Block)) byBlock[group.Key] = group.ToArray();
        gates = Gates();
        bool rsaPowered = !System.RsaPoweredDown;
        System.GatesChanged = () =>
        {
            gates.Update();
            if (!System.RsaPoweredDown && !rsaPowered) Rsa.PowerOn();
            rsaPowered = !System.RsaPoweredDown;
        };
        Gpio.InputChanged = (pin, level) =>
        {
            Rmt.Model.Edge(Gpio, pin, level);
            I2s.PinChanged(Gpio, pin);
            Rtc.PinChanged(pin, level);
            I2c.FollowLines(Gpio.EdgeAge);
            Spi2.FollowSlave(Gpio.EdgeAge);
            Twai.FollowLine(Gpio.EdgeAge);
        };
        Rtc.PinLevel = Gpio.Level;
        Rtc.PinWakes = () => Gpio.Wakes;
        Rtc.UartWakeups = new Dictionary<uint, UartWakeup>
        {
            [RtcControl.WakeUart0] = new(Gpio, Uart[0], (int)Uart0Signal, RtcControl.WakeUart0, UartWakeup.ByThreshold(Uart[0])),
            [RtcControl.WakeUart1] = new(Gpio, Uart[1], (int)Uart1Signal, RtcControl.WakeUart1, UartWakeup.ByThreshold(Uart[1])),
        };
        foreach (var group in TimerGroup) group.ResetRequested = Rtc.RequestReset;
        clocked = Clocks.Select(c => entries.Where(e => c == e.Device.Clock).Select(e => e.Device).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
    }

    const uint RsaBlock = 0x3C;

    /// <summary>What SYSTEM's clock enable and reset registers do to the peripherals, as a XIAO ESP32C3 showed
    /// (tools/measurements/c3_c6_clock_gates). LEDC's and the system timer's counters go on without their clock; the reset of the
    /// digital signature block holds AES, SHA, and RSA too, and HMAC's holds SHA; and the ADC controller's bits do nothing.</summary>
    ModuleGates Gates()
    {
        ModuleGate On(int register, int bit, uint block, EspDevice device, (uint, uint)[]? atReset = null)
        {
            if (null != atReset) device.ResetValues = atReset;
            return new ModuleGate(block, device, () => System.ClockOn(register, bit), () => System.InReset(register, bit));
        }
        const int Ds = 4, HmacBit = 5;
        ModuleGate Group(int n, int bit, uint block) =>
            On(0, bit, block, TimerGroup[n], Esp32C3ResetValues.TimerGroup) with { Counts = () => System.ClockOn(0, bit), Stop = stopped => TimerGroup[n].Stopped = stopped };
        return new ModuleGates(
        [
            On(0, 2, 0x00, Uart[0], Esp32C3ResetValues.Uart), On(0, 5, 0x10, Uart[1], Esp32C3ResetValues.Uart),
            On(0, 6, 0x24, Spi2, Esp32C3ResetValues.Spi), On(0, 7, 0x13, I2c, Esp32C3ResetValues.I2c), On(0, 8, 0x14, Uhci, Esp32C3ResetValues.Uhci),
            On(0, 9, 0x16, Rmt, Esp32C3ResetValues.Rmt), On(0, 11, 0x19, Ledc, Esp32C3ResetValues.Ledc), Group(0, 13, 0x1F), Group(1, 15, 0x20),
            On(0, 19, 0x2B, Twai), On(0, 21, 0x2D, I2s, Esp32C3ResetValues.I2s), On(0, 29, 0x23, Systimer),
            On(1, 1, 0x3A, Aes) with { InReset = () => System.InReset(1, 1) || System.InReset(1, Ds) },
            On(1, 2, 0x3B, Sha) with { InReset = () => System.InReset(1, 2) || System.InReset(1, Ds) || System.InReset(1, HmacBit), Unclocked = GatedAccess.Closed },
            On(1, 3, RsaBlock, Rsa) with { InReset = () => System.InReset(1, 3) || System.InReset(1, Ds), Released = Rsa.Released, Unclocked = GatedAccess.Closed },
            On(1, 6, 0x3F, Gdma, Gdma.AtReset(Esp32C3ResetValues.Gdma)),
        ]);
    }

    /// <summary>
    /// The eFuses of an ESP32-C3 of chip revision v0.4 with eFuse block revision v1.3, the values an ESP32-C3 module
    /// reported (esp32sim's capture of one): BLOCK1 holds the MAC address (words 0 and 1, and nothing else in word 1),
    /// WAFER_VERSION_MINOR_LO (bits 114 to 116, word 3 bits 18 to 20) 4, BLK_VERSION_MINOR (bits 120 to 122) 3, and
    /// WAFER_VERSION_MINOR_HI and WAFER_VERSION_MAJOR (bits 183 to 185) 0; BLOCK2's BLK_VERSION_MAJOR (bit 128) is 1
    /// (ESP-IDF components/efuse/esp32c3/esp_efuse_table.csv). The other fuses are 0.
    /// </summary>
    static Efuse NewEfuse(byte[] mac)
    {
        var efuse = new Efuse(mac, EfuseResetValues.Esp32C3);
        efuse.SetFactoryWord(1, 1, (uint)(mac[0] << 8 | mac[1]));
        efuse.SetFactoryWord(1, 3, 4u << 18 | 3u << 24);
        AdcCalibration.Esp32C3.Burn(efuse);
        return efuse;
    }

    // The version registers, by their offset from the peripherals' base, as the board read them (tools/measurements/c3_c6_clock_gates),
    // of the models that other chips share.
    static uint? Version(uint offset) => offset switch
    {
        0x0_007C or 0x1_007C => 0x0200_8270,       // UART0 and UART1
        0x0_0080 or 0x1_0080 => 0x4000_0500,
        0x1_60CC => 0x0200_6231,                   // RMT
        0x1_90FC => 0x1906_1700,                   // LEDC
        0x2_40F0 => 0x0200_7220,                   // SPI2
        0x3_B02C => 0x2020_0616,                   // SHA
        0x3_C830 => 0x2020_0618,                   // RSA
        0x3_F048 => 0x0200_8250,                   // GDMA
        _ => null,
    };

    Entry? Find(uint block, uint offset)
    {
        if (256 <= block || byBlock[block] is not { } candidates) return null;
        foreach (var e in candidates)
            if (null != e && e.Low <= offset && e.High >= offset) return e;
        return null;
    }

    /// <summary>The output signal that a pin's IO MUX function carries: null for the GPIO matrix's (function 1, and function 0 of the pins
    /// without another use), and none for JTAG's and the flash's pins and the functions that do not exist.</summary>
    uint? FunctionSignal(int pin) => (pin, MuxFunction(pin)) switch
    {
        (_, 1) or (<= 3 or >= 8 and <= 10 or 18 or 19, 0) => null,
        (Uart0TxPin, 0) => Uart0Signal,
        (2, 2) => SpiMisoSignal,
        (4, 2) => SpiHoldSignal,
        (5, 2) => SpiProtectSignal,
        (6, 2) => SpiClockSignal,
        (7, 2) => SpiMosiSignal,
        (10, 2) => SpiSelectSignal,
        _ => Gpio.NoSignal,
    };

    /// <summary>A CPU reset clears the permission control registers (SENSITIVE), their locks among them, as ESP-IDF's start-up expects.</summary>
    public void UnlockPermissions() => generic.Remove(0xC1);

    RegRam Generic(uint block)
    {
        if (!generic.TryGetValue(block, out var ram)) generic[block] = ram = new RegRam();
        return ram;
    }

    public uint Read32(uint address)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (0xC2 == block) Interrupts.Update(SourceStatus());
        if (RsaBlock == block && 0x800 > offset && System.RsaPoweredDown) return 0;
        return gates.Reading(block, Version(address - Base) ?? (Find(block, offset) is { } e ? e.Device.Read(offset) : Generic(block).Read(offset)));
    }

    public void Write32(uint address, uint value)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (0 != (gates.At(block) & GatedAccess.NoWrites) || RsaBlock == block && 0x800 > offset && System.RsaPoweredDown) return;
        if (Find(block, offset) is { } e)
        {
            if (0 != (e.Device.Write(offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
        // IO_MUX_GPIO0 to IO_MUX_GPIO21: the pads' pulls.
        if (0x6000_9004 <= address && 0x6000_9058 >= address) Gpio.SetPad((int)((address - 0x6000_9004) / 4), value);
        // RTC_CNTL_PAD_HOLD (GPIO0 to 5) and RTC_CNTL_DIG_PAD_HOLD (GPIO6 to 21).
        else if (0x6000_80D0 == address || 0x6000_80D4 == address) Gpio.SetHold(Read32(0x6000_80D0) & 0x3F | Read32(0x6000_80D4) & 0x3F_FFC0);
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

    /// <summary>The CPU interrupts the core may take now (see <see cref="Esp32C3InterruptController.Update"/>).
    /// </summary>
    public uint CpuLines() => Interrupts.Update(SourceStatus());

    /// <summary>Advances device time by <paramref name="reference"/> reference ticks: each clocked device receives the
    /// ticks its clock gained.</summary>
    public void Tick(ulong reference)
    {
        Gpio.PassTime(reference);
        Gpio.Collect();
        for (int d = 0; Clocks.Length > d; ++d)
        {
            pendingTicks[d] += reference;
            ulong divider = Divider(d);
            ulong ticks = pendingTicks[d] / divider;
            if (0 == ticks) continue;
            pendingTicks[d] -= ticks * divider;
            // In sleep only the RTC slow clock runs, and LEDC on the fast RC oscillator while that is kept on.
            if (Rtc.Sleeping && ClockDomain.RtcSlow != Clocks[d])
            {
                if (ClockDomain.Apb == Clocks[d] && Rtc.RcFastInSleep && Ledc.CountsRcFast) Ledc.Tick(ticks);
                continue;
            }
            foreach (var device in clocked[d]) device.Tick(ticks);
        }
        Gpio.Deliver();
        Rmt.Model.EndIdleFrames();
        I2s.Settle();
    }

    /// <summary>Reference ticks until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = Gpio.FilterDeadline;
        for (int d = 0; Clocks.Length > d; ++d)
        {
            bool stands = Rtc.Sleeping && ClockDomain.RtcSlow != Clocks[d];
            if (stands && (ClockDomain.Apb != Clocks[d] || !Rtc.RcFastInSleep || !Ledc.CountsRcFast)) continue;
            ulong divider = Divider(d);
            foreach (var device in stands ? [Ledc] : clocked[d])
            {
                if (device.NextDeadline is not ulong ticks) continue;
                ulong cycles = ulong.MaxValue / divider <= ticks ? ulong.MaxValue : (0 < ticks ? ticks - 1 : 0) * divider;
                best = null == best ? cycles : Math.Min(best.Value, cycles);
            }
        }
        return best;
    }
}
