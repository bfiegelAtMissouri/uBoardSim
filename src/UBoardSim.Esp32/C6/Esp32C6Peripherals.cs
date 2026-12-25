// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2: chapter 5 (System and Memory, Table 5.3-2), chapter 8
// (Reset and Clock), and chapter 10 (Interrupt Matrix, Table 10.3-1). Register offsets from ESP-IDF
// components/soc/esp32c6/register/soc (reg_base.h, interrupt_matrix_reg.h, and the block headers) and source numbers
// from components/soc/esp32c6/include/soc/interrupts.h.

using UBoardSim.Esp32.Peripherals;
using static UBoardSim.Esp32.C6.Esp32C6MemoryMap;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6's peripherals at 0x60000000 to 0x600CFFFF, and the interrupt controller and CLINT registers of the CPU
/// subsystem (0x20001000 to 0x20001FFF). One table says where each modeled device sits (address bits 12 to 19 select
/// its 4 KB block, and a device can take part of a block, as the 1 KB low-power blocks do) and how its interrupt
/// sources are numbered (the order of the interrupt matrix's map registers). The blocks whose registers match the
/// ESP32-S3's or ESP32-C3's are their models: the UARTs (<see cref="Esp32C6Uart"/>), the USB Serial/JTAG controller,
/// the system timer, the timer groups (one timer each), GPIO (the first 31 of its pins), the SPI memory controllers,
/// the eFuse controller, and SHA. The PCR, the low-power blocks, the interrupt controller, the cache controller, and
/// the analog I2C master are the C6's own (<see cref="Esp32C6PowerClockReset"/>, <see cref="Esp32C6LowPower"/>,
/// <see cref="Esp32C6InterruptController"/>, <see cref="Esp32C6CacheController"/>, <see cref="Esp32C6AnalogMaster"/>).
/// LEDC (six channels, its clock selected in the PCR), I2C0 (its clock in the PCR), SPI2, and the GDMA (three channels,
/// which move SPI2's data) are the S3's models with the C6's layouts; the RMT (<see cref="CompactRmt"/>) maps the S3's
/// model; PCNT and MCPWM are the S3's models at the C6's signals; and the ADC controller is <see cref="SarAdcController"/>.
/// These count an 80 MHz clock (<see cref="ClockDomain.Pll80"/>), and the GPIO matrix and the IO MUX carry their lines to the
/// pins. A block with no model is register memory.
/// <para>
/// Time is counted in ticks of a 160 MHz reference clock. The CPU clock and the timer groups' clock are those the PCR
/// selects. The system timer counts at 16 MHz from the crystal whatever the CPU clock. The RTC slow clock is the slow
/// RC oscillator at its nominal 136 kHz (ESP-IDF's SOC_CLK_RC_SLOW_FREQ_APPROX). A clock that does not divide 160 MHz
/// evenly is approximated by the nearest whole divider below. The USB Serial/JTAG controller's start-of-frame
/// interrupt comes every 40,000 CPU cycles (1/4000 s at 160 MHz), so less often while the CPU runs slower.
/// </para>
/// </summary>
public sealed class Esp32C6Peripherals
{
    public const uint Base = 0x6000_0000;
    public const uint End = PeripheralsEnd;

    /// <summary>The reference clock time is counted in.</summary>
    public const ulong ReferenceHz = 160_000_000;

    /// <summary>The RTC slow clock's nominal frequency.</summary>
    public const ulong RtcSlowHz = 136_000;

    /// <summary>The number of interrupt sources (interrupt_matrix_reg.h: map registers 0x000 to 0x130).</summary>
    public const int SourceCount = 77;

    // Interrupt sources, numbered by the order of the INTMTX_CORE0 map registers.
    public const int SourceUhci0 = 42, SourceIeee802154 = 12, SourcePmu = 13, SourceEfuse = 14, SourceLpTimer = 15, SourceLpUart = 16, SourceLpWdt = 18, SourceFromCpu0 = 22, SourceGpio = 30, SourceUart0 = 43, SourceUart1 = 44,
        SourceI2s = 41, SourceLedc = 45, SourceTwai0 = 46, SourceUsbSerialJtag = 48, SourceRmt = 49, SourceI2c0 = 50, SourceTg0T0 = 51, SourceTg0Wdt = 53,
        SourceTg1T0 = 54, SourceTg1Wdt = 56, SourceSystimerT0 = 57, SourceAdc = 60, SourcePwm = 61, SourcePcnt = 62, SourceParallelIo = 63, SourceDmaIn0 = 66, SourceDmaOut0 = 69,
        SourceSpi2 = 72, SourceAes = 73, SourceSha = 74, SourceRsa = 75, SourceEcc = 76;

    // GPIO matrix signals (ESP-IDF components/soc/esp32c6/include/soc/gpio_sig_map.h).

    /// <summary>RMT_SIG_IN0_IDX and RMT_SIG_OUT0_IDX: receive channel 2's input and transmit channel 0's output.
    /// </summary>
    public const int RmtSignal0 = 71;

    /// <summary>I2CEXT0_SCL_OUT_IDX and I2CEXT0_SDA_OUT_IDX (the inputs have the same numbers).</summary>
    public const uint I2cSclSignal = 45, I2cSdaSignal = 46;

    /// <summary>TWAI0_RX_IDX and TWAI0_TX_IDX, then TWAI0_BUS_OFF_ON_IDX; TWAI1's are 4 further.</summary>
    public const uint TwaiSignal0 = 73;

    /// <summary>The GPIO matrix's output signal of the sigma-delta modulator's channel 0.</summary>
    public const uint SigmaDeltaSignal0 = 83;

    /// <summary>FSPICLK_OUT_IDX, FSPIQ_IN_IDX (MISO), and FSPID_OUT_IDX (MOSI) of SPI2.</summary>
    public const uint SpiClockSignal = 63, SpiMisoSignal = 64, SpiMosiSignal = 65, SpiHoldSignal = 66, SpiProtectSignal = 67;

    /// <summary>FSPICS0_OUT_IDX; the outputs of the other five chip selects follow FSPICS1_OUT_IDX.</summary>
    public const uint SpiSelectSignal = 68, SpiSelect1Signal = 101;

    /// <summary>PCNT_SIG_CH0_IN0_IDX.</summary>
    public const int PcntSignal0 = 101;

    /// <summary>PWM0_OUT0A_OUT_IDX and PWM0_SYNC0_IN_IDX, which have one number, and PWM0_CAP0_IN_IDX.</summary>
    public const int PwmSignal0 = 87, PwmCaptureSignal0 = 93;

    /// <summary>PCR_I2C_SCLK_CONF, PCR_LEDC_SCLK_CONF, PCR_RMT_SCLK_CONF, PCR_PWM_CLK_CONF, and PCR_SPI2_CLKM_CONF.</summary>
    const uint PcrI2cClock = 0x24, PcrLedcClock = 0x38, PcrRmtClock = 0x30, PcrPwmClock = 0xA0, PcrSpiClock = 0xC4;

    /// <summary>PCR_TIMERGROUP0_CONF_REG, which the timers' and the watchdog's clocks follow, and the distance to timer group 1's.</summary>
    const uint PcrTimerGroup0 = 0x3C, PcrTimerGroupStride = 0x0C;

    /// <summary>PCR_PARL_IO_CONF_REG; the receiver's and the transmitter's clocks follow.</summary>
    const uint PcrParallelIo = 0xA4;

    const uint RsaBlock = 0x8A;

    /// <summary>The block of PMU, LP_CLKRST, the eFuse controller, and the RTC timer (1 KB each).</summary>
    const uint LowPowerBlock0 = 0xB0;

    const uint HpSystemBlock = 0x95;

    sealed record Entry(uint Block, string Name, EspDevice Device, int[] Sources, uint Low = 0, uint High = 0xFFF);

    public readonly Esp32C6Uart[] Uart = [new(), new()];
    public readonly UsbSerialJtag UsbSerialJtag = new(160_000_000);
    public readonly Systimer Systimer = new();
    public readonly TimerGroup[] TimerGroup =
    [
        new() { Timers = 1, CrystalByConfig = false, RtcSlowHz = RtcSlowHz, WatchdogResetCauses = (Esp32C6LowPower.ResetTimerGroup0Cpu, Esp32C6LowPower.ResetTimerGroup0System) },
        new() { Timers = 1, CrystalByConfig = false, RtcSlowHz = RtcSlowHz, WatchdogResetCauses = (Esp32C6LowPower.ResetTimerGroup1Cpu, Esp32C6LowPower.ResetTimerGroup1System) },
    ];

    /// <summary>The interrupt matrix: 77 sources, one core, the status registers at 0x134, and the date register at
    /// 0x7FC.</summary>
    public readonly InterruptMatrix Matrix = new(SourceCount, 1, 0x134, 0, 0x7FC, 0x0220_3510);

    public readonly Esp32C6InterruptController Interrupts = new();
    public readonly Esp32C6Clint Clint = new();
    public readonly Esp32C6InterruptPriority InterruptPriority;

    /// <summary>GPIO, whose strapping register holds 0x6C, which the mask ROM prints as SPI_FAST_FLASH_BOOT: GPIO9
    /// (bit 3) and GPIO8 (bit 2) high select SPI boot (TRM section 9.2.2, which places them in GPIO_STRAPPING[3:2]);
    /// the other bits are not checked against the manual.</summary>
    public readonly Gpio Gpio = new(GpioMatrixLayout.Esp32C6) { Strap = 0x60, StrapPins = [(9, 3), (8, 2)], FloatingHigh = false,
        // 60 ms: the pins of an ESP32-C6 board held 5 to 270 ms (tools/measurements/floating_pins).
        FloatingHold = 8000, ReadsInputEnable = true, PullDownWins = true };

    public readonly Esp32C6LowPower LowPower;
    public readonly Efuse Efuse;
    public readonly Esp32C6PowerClockReset Clocks = new();
    public readonly Esp32C6CacheController Cache = new();
    public readonly RegRam IoMux = new();

    /// <summary>IO_MUX_GPIO0 to IO_MUX_GPIO30 as an ESP32-C6 read them at the start of an Arduino sketch's setup()
    /// (tools/measurements/c6_pads): GPIO9, the USB pins GPIO12 and 13 at drive strength 3 (GPIO13 pulled up), UART0's GPIO16 and 17 pulled
    /// up, and the SPI flash's pins GPIO24 to 30.</summary>
    public static readonly uint[] IoMuxAtStart =
    [
        0x0802, 0x0802, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0B02, 0x0A02, 0x0A02, 0x0E02, 0x0F02, 0x0A02, 0x0A02,
        0x0B00, 0x0B00, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0A02, 0x0700, 0x0702, 0x1702, 0x1802, 0x1702, 0x0702, 0x0702,
    ];

    /// <summary>The current a pad's output is rated for at FUN_DRV 0 to 3: about 5, 10, 20, and 40 mA, as the ESP32-C3's.</summary>
    public int DriveMilliamps(int pin) => 5 << (int)((IoMux.Read(0x04 + 4 * (uint)pin) >> 10) & 3);
    public readonly SpiMemory Spi0 = new(false, FlashChip.Esp32C6Board);
    public readonly SpiMemory Spi1 = new(true, FlashChip.Esp32C6Board);
    public readonly Esp32C6AnalogMaster AnalogMaster = new();
    public readonly Sha Sha;
    public readonly Aes Aes;
    public readonly Rsa Rsa;
    public readonly Ecc Ecc;
    public readonly Hmac Hmac;
    public readonly DigitalSignature DigitalSignature;
    public readonly Ledc Ledc = new(LedcLayout.Esp32C6);
    public readonly I2c I2c = new() { OnLines = true, Clearing = I2c.BusClearing.PulsesAtOnce };
    public readonly GpSpi Spi2;

    /// <summary>The two CAN controllers, which count the 40 MHz crystal.</summary>
    public readonly Twai[] Twai = [new(TwaiLayout.Esp32C6) { ClockTicks = 2 }, new(TwaiLayout.Esp32C6) { ClockTicks = 2 }];

    /// <summary>The pulse counter.</summary>
    public readonly Pcnt Pcnt = new() { FirstSignal = PcntSignal0, ClockTicks = 2 };

    /// <summary>The motor control PWM, whose source clock PCR_PWM_CLK_CONF divides (<see cref="PwmHz"/>).</summary>
    public readonly Mcpwm Mcpwm;
    public readonly Gdma Gdma = new(GdmaLayout.Esp32C6);
    /// <summary>What the GDMA moves data for.</summary>
    public readonly Uhci Uhci = new() { NoSetRegister = true };
    public readonly GdmaClients GdmaClients;

    /// <summary>The parallel IO controller.</summary>
    public readonly ParallelIo ParallelIo = new();
    public readonly I2s I2s = new() { DateValue = 0x0220_1070, DoneAfterReset = false };
    public readonly SigmaDelta SigmaDelta = new(SigmaDeltaSignal0, 4, Esp32C6ResetValues.SigmaDelta);
    public readonly CompactRmt Rmt = new(RmtSignal0);

    /// <summary>The 802.15.4 radio, and the event task matrix that starts it at a set time.</summary>
    public readonly Esp32C6Ieee802154 Ieee802154 = new();

    /// <summary>The ADC controller: ADC1 channels 0 to 6 are GPIO0 to GPIO6; the C6 has no ADC2.</summary>
    public readonly SarAdcController Adc;

    /// <summary>The RTC watchdog and the RTC timer, as part of <see cref="LowPower"/>.</summary>
    public Esp32C6LowPower Rtc => LowPower;

    readonly Entry?[][] byBlock = new Entry?[256][];
    readonly Dictionary<uint, RegRam> generic = [];
    readonly EspDevice[][] clocked;
    readonly Entry[] sources;
    readonly ModuleGates gates;
    readonly ReclockedDevice ledcClock, systimerClock, pwmClock;
    readonly ReclockedDevice[] twaiClocks;
    readonly uint[] status = new uint[3];
    readonly RegRam userInterruptController = new();

    static readonly ClockDomain[] Domains =
        [ClockDomain.Systimer, ClockDomain.RtcSlow, ClockDomain.Cpu, ClockDomain.Pll80];
    readonly ulong[] pendingTicks = new ulong[Domains.Length];

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => Clocks.CpuHz;

    ulong Divider(int clock) => Domains[clock] switch
    {
        ClockDomain.Systimer => ReferenceHz / 16_000_000,
        ClockDomain.RtcSlow => ReferenceHz / RtcSlowHz,
        ClockDomain.Cpu => Math.Max(1, ReferenceHz / CpuHz),
        _ => ReferenceHz / 80_000_000,
    };

    // PCR_PWM_CLK_CONF: DIV_NUM (bits 12 to 19) and SEL (20 and 21): 1 160 MHz, 2 the crystal, 3 RC_FAST.
    double PwmHz()
    {
        uint conf = Clocks.Ram.Read(PcrPwmClock);
        return (conf >> 20 & 3) switch { 2 => 40e6, 3 => 17.5e6, _ => 160e6 } / ((conf >> 12 & 0xFF) + 1);
    }

    // PCR_SARADC_CLKM_CONF: DIV_A (bits 0 to 5), DIV_B (6 to 11), DIV_NUM (12 to 19), and SEL (20 and 21).
    double AdcClockPeriod()
    {
        uint conf = Clocks.Ram.Read(0x84), a = conf & 0x3F, b = conf >> 6 & 0x3F;
        double source = (conf >> 20 & 3) switch { 0 => 40e6, 1 => 80e6, _ => 17.5e6 };
        return ((conf >> 12 & 0xFF) + 1 + (0 == a ? 0 : (double)b / a)) * 80e6 / source;
    }

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    /// <param name="mac">The MAC address in eFuse.</param>
    /// <param name="lowPower">The low-power blocks to keep across a reset that does not reset them; null for new ones.
    /// </param>
    /// <param name="efuse">The eFuses to keep across a reset; null for new ones holding <paramref name="mac"/>.</param>
    public Esp32C6Peripherals(byte[] mac, Esp32C6LowPower? lowPower = null, Efuse? efuse = null)
    {
        Efuse = efuse ?? NewEfuse(mac);
        Hmac = new Hmac(Efuse);
        DigitalSignature = new DigitalSignature(Hmac);
        // HP_SYSTEM_SEC_DPA_CONF_REG: SEC_DPA_LEVEL (bits 0 and 1), which SEC_DPA_CFG_SEL (bit 2) selects instead of the eFuse's, 0.
        var times = new Esp32C6EngineTimes(() => Generic(HpSystemBlock).Read(0x08) is var conf && 0 != (conf & 4) ? conf & 3 : 0);
        Sha = new() { BlockTime = times.Sha, DmaTime = times.ShaByDma };
        Aes = new() { BlockTime = times.Aes, DmaTime = times.AesByDma };
        Rsa = new()
        {
            QueryReadsIdle = true, ClearingTime = (130, 30), ProductTime = times.RsaProduct, ModularProductTime = times.RsaModularProduct,
            PowerTime = times.RsaPower,
        };
        Ecc = new() { Time = times.Ecc };
        // PCR_SPI2_CLKM_CONF SPI2_CLKM_SEL (bits 20 and 21): 0 the crystal, 1 80 MHz, 2 RC_FAST.
        Spi2 = new()
        {
            RawWritable = true, Timed = true, ErrorsPastBufferOnly = true,
            SourceTicks = () => (Clocks.Ram.Read(PcrSpiClock) >> 20 & 3) switch { 0 => 2, 1 => 1, _ => 80 / 17.5 },
        };
        Mcpwm = new((uint)PwmSignal0, PwmCaptureSignal0, PwmSignal0) { SourceHz = PwmHz };
        GdmaClients = new(Spi2, Sha, Aes, Uhci, Uart, times.Copy);
        LowPower = lowPower ?? new Esp32C6LowPower();
        InterruptPriority = new Esp32C6InterruptPriority(Interrupts);
        Adc = new(AdcStreamLayout.Esp32C6, AdcCalibration.Esp32C6, (unit, channel) => 1 == unit && 7 > channel ? channel : -1)
        {
            ClockPeriod = AdcClockPeriod, FixedTime = Esp32C6EngineTimes.Conversion, TemperatureDac = () => AnalogMaster.AnalogRegister(0x69, 6),
            PinVolts = gpio => Gpio.Level(gpio) ? 3.3 : 0,
        };
        ledcClock = new ReclockedDevice(Ledc, ClockDomain.Pll80);
        pwmClock = new ReclockedDevice(Mcpwm, ClockDomain.Pll80);
        twaiClocks = [.. Twai.Select(twai => new ReclockedDevice(twai, ClockDomain.Pll80))];
        systimerClock = new ReclockedDevice(Systimer, ClockDomain.Systimer);
        Entry[] entries =
        [
            new(0x00, "UART0", new ReclockedDevice(Uart[0], ClockDomain.Pll80), [SourceUart0]),
            new(0x01, "UART1", new ReclockedDevice(Uart[1], ClockDomain.Pll80), [SourceUart1]),
            new(0x02, "SPI0", new Esp32C6SpiMemory(Spi0), []),
            new(0x03, "SPI1", new Esp32C6SpiMemory(Spi1), []),
            new(0x08, "TIMG0", new ReclockedDevice(TimerGroup[0], ClockDomain.Pll80), [SourceTg0T0, SourceTg0Wdt]),
            new(0x09, "TIMG1", new ReclockedDevice(TimerGroup[1], ClockDomain.Pll80), [SourceTg1T0, SourceTg1Wdt]),
            new(0x0A, "SYSTIMER", systimerClock, [SourceSystimerT0, SourceSystimerT0 + 1, SourceSystimerT0 + 2]),
            new(0x0F, "USB_SERIAL_JTAG", UsbSerialJtag, [SourceUsbSerialJtag]),
            new(0x10, "INTMTX", Matrix, []),
            new(0x88, "AES", new ReclockedDevice(Aes, ClockDomain.Pll80), [SourceAes]),
            new(0x89, "SHA", new ReclockedDevice(Sha, ClockDomain.Pll80), [SourceSha]),
            new(0x8A, "RSA", new ReclockedDevice(Rsa, ClockDomain.Pll80), [SourceRsa]),
            new(0x8B, "ECC", new ReclockedDevice(Ecc, ClockDomain.Pll80), [SourceEcc]),
            new(0x8C, "DS", DigitalSignature, []),
            new(0x8D, "HMAC", Hmac, []),
            new(0x90, "IO_MUX", IoMux, []),
            new(0x91, "GPIO_EXT", new ReclockedDevice(SigmaDelta, ClockDomain.Pll80), [], 0xF00, 0xFFF),
            new(0x91, "GPIO", Gpio, [SourceGpio]),
            new(0x96, "PCR", Clocks, []),
            new(0xA0, "BASEBAND", new Esp32C6Baseband(), []),
            new(0xA3, "IEEE802154", Ieee802154, [SourceIeee802154]),
            new(0xA8, "RADIO_ETM", new OffsetMappedDevice(new Esp32C6RadioEventMatrix(Ieee802154), offset => offset - 0x800), [], 0x800, 0xFFF),
            new(0xA4, "WIFI_MAC", new Esp32C6WifiMac(), []),
            new(0xAD, "WIFI_TIMER", new Esp32C6WifiTimer(), []),
            new(0xAF, "I2C_ANA_MST", new OffsetMappedDevice(AnalogMaster, offset => offset - 0x800), [], 0x800, 0xFFF),
            new(LowPowerBlock0, "LP_BLOCK0", LowPower, [SourceLpWdt, SourcePmu, SourceLpTimer], 0, 0x7FF),
            new(LowPowerBlock0, "EFUSE", new OffsetMappedDevice(Efuse, offset => offset - 0x800), [SourceEfuse], 0x800, 0xBFF),
            new(LowPowerBlock0, "RTC_TIMER", LowPower, [], 0xC00, 0xFFF),
            new(0xB1, "LP_UART", new OffsetMappedDevice(new ReclockedDevice(LowPower.Uart, ClockDomain.Pll80), offset => offset - 0x400), [SourceLpUart], 0x400, 0x7FF),
            new(0xB1, "LP_I2C", new OffsetMappedDevice(new ReclockedDevice(LowPower.I2c, ClockDomain.Pll80), offset => offset - 0x800), [SourceLpUart + 1], 0x800, 0xBFF),
            new(0xB1, "LP_BLOCK1", new OffsetMappedDevice(LowPower, offset => offset + 0x1000), []),
            new(0xB2, "LP_BLOCK2", new OffsetMappedDevice(LowPower, offset => offset + 0x2000), []),
            new(0xC5, "INTPRI", InterruptPriority, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0xC8, "EXTMEM", Cache, []),
            new(0x07, "LEDC", ledcClock, [SourceLedc]),
            new(0x04, "I2C0", new ReclockedDevice(I2c, ClockDomain.Pll80), [SourceI2c0]),
            new(0x05, "UHCI0", new ReclockedDevice(Uhci, ClockDomain.Pll80), [SourceUhci0]),
            new(0x0B, "TWAI0", twaiClocks[0], [SourceTwai0]),
            new(0x0D, "TWAI1", twaiClocks[1], [SourceTwai0 + 1]),
            new(0x81, "SPI2", new ReclockedDevice(Spi2, ClockDomain.Pll80), [SourceSpi2]),
            new(0x80, "GDMA", new ReclockedDevice(Gdma, ClockDomain.Pll80), [SourceDmaOut0, SourceDmaOut0 + 1, SourceDmaOut0 + 2, SourceDmaIn0, SourceDmaIn0 + 1,
                SourceDmaIn0 + 2]),
            new(0x06, "RMT", new ReclockedDevice(Rmt, ClockDomain.Pll80), [SourceRmt]),
            new(0x12, "PCNT", new ReclockedDevice(Pcnt, ClockDomain.Pll80), [SourcePcnt]),
            new(0x14, "MCPWM", pwmClock, [SourcePwm]),
            new(0x15, "PARL_IO", new ReclockedDevice(ParallelIo, ClockDomain.Pll80), [SourceParallelIo]),
            new(0x0C, "I2S", new ReclockedDevice(I2s, ClockDomain.Pll80), [SourceI2s]),
            new(0x0E, "APB_SARADC", new ReclockedDevice(Adc, ClockDomain.Pll80), [SourceAdc]),
        ];
        foreach (var group in entries.GroupBy(e => e.Block)) byBlock[group.Key] = group.ToArray();
        gates = Gates();
        bool rsaPowered = !Clocks.RsaPoweredDown;
        Clocks.GatesChanged = () =>
        {
            gates.Update();
            if (!Clocks.RsaPoweredDown && !rsaPowered) Rsa.PowerOn();
            rsaPowered = !Clocks.RsaPoweredDown;
            ParallelIo.ClocksChanged();
        };
        ParallelIo.ClockRegisters = () => (Clocks.Ram.Read(PcrParallelIo + 4), Clocks.Ram.Read(PcrParallelIo + 8));
        for (int n = 0; TimerGroup.Length > n; ++n)
        {
            uint timerClock = PcrTimerGroup0 + 4 + PcrTimerGroupStride * (uint)n;
            TimerGroup[n].TimerClock = () => Clocks.FunctionClock(timerClock);
            TimerGroup[n].WatchdogClock = () => Clocks.FunctionClock(timerClock + 4);
            // The calibration counts the fast RC oscillator divided by 32, as ESP-IDF takes it on chips from version 0.1 on. No board here
            // has a 32 kHz crystal.
            TimerGroup[n].CalibratedHz = clock => clock switch { 1 => 17_500_000 / 32, 2 => 0, _ => RtcSlowHz };
        }
        foreach (var group in TimerGroup) group.ResetRequested = LowPower.RequestReset;
        // PCR_LEDC_SCLK_CONF LEDC_SCLK_SEL (bits 20 and 21): 1 PLL_F80M, 2 RC_FAST, 3 XTAL, as LEDC_CONF's selection.
        Ledc.SourceSelect = () => (Clocks.Ram.Read(PcrLedcClock) >> 20) & 3;
        // PCR_I2C_SCLK_CONF: DIV_A (bits 0 to 5), DIV_B (6 to 11), DIV_NUM (12 to 19), and SEL (20), rearranged.
        I2c.ClockConf = () =>
        {
            uint conf = Clocks.Ram.Read(PcrI2cClock);
            return ((conf >> 12) & 0xFF) | (conf & 0x3F) << 8 | ((conf >> 6) & 0x3F) << 14 | ((conf >> 20) & 1) << 20;
        };
        // PCR_RMT_SCLK_CONF: DIV_A (bits 0 to 5), DIV_B (6 to 11), DIV_NUM (12 to 19), and SEL (20 and 21), rearranged.
        Rmt.Model.GroupClockConf = () =>
        {
            uint conf = Clocks.Ram.Read(PcrRmtClock);
            return (conf >> 12 & 0xFF) << 4 | (conf & 0xFFF) << 12 | (conf >> 20 & 3) << 24;
        };
        // PCR_I2S_TX_CLKM_CONF, its divider's fraction, and the receiver's: DIV_NUM (bits 12 to 19), SEL (20 and 21), EN (22), and, in the
        // receiver's, MCLK_SEL (23), rearranged.
        I2s.ClockRegisters = offset =>
        {
            uint from = Clocks.Ram.Read(offset switch { 0x34 => 0x70, 0x3C => 0x74, 0x30 => 0x78, _ => 0x7Cu });
            return offset is 0x38 or 0x3C ? from : (from >> 12 & 0xFF) | (from >> 22 & 1) << 26 | (from >> 20 & 3) << 27 | (from >> 23 & 1) << 29;
        };
        // PCR_IOMUX_CLK_CONF: SEL (bits 20 and 21: 1 80 MHz, 2 RC_FAST, taken as 16 MHz, 3 the crystal) and EN (22).
        SigmaDelta.SourceTicks = () => Clocks.Ram.Read(PcrIoMuxClock) is var conf && 0 == (conf & 1u << 22) ? 0 : (conf >> 20 & 3) switch { 1 => 1, 2 => 5, 3 => 2, _ => 0u };
        Gpio.FilterClockTicks = () => 0 == SigmaDelta.SourceTicks() ? double.PositiveInfinity : 2.0 * SigmaDelta.SourceTicks();
        for (int n = 0; Uart.Length > n; ++n)
        {
            uint uartClock = PcrUartClock0 + PcrUartStride * (uint)n;
            Uart[n].FunctionClock = () => Clocks.Ram.Read(uartClock);
        }
        ConnectLines();
        for (int pin = 0; IoMuxAtStart.Length > pin; ++pin)
        {
            IoMux.Set(0x04 + 4 * (uint)pin, IoMuxAtStart[pin]);
            Gpio.SetPad(pin, IoMuxAtStart[pin]);
        }
        // The low-power blocks appear in three entries; each device is clocked once.
        clocked = Domains.Select(c => entries.Select(e => e.Device is OffsetMappedDevice mapped ? mapped.Device : e.Device)
            .Distinct().Where(d => c == d.Clock).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
    }

    /// <summary>What the PCR's clocks and resets do to the peripherals, as an ESP32-C6 showed (tools/measurements/c3_c6_clock_gates). The
    /// counters go on without their registers' clock, and stand without their function clock. MCPWM's and TWAI's registers need the
    /// function clock too, and SPI2's need it alone, without which they give the last word read. The reset of the digital signature
    /// block holds AES, SHA, and RSA too, and HMAC's holds SHA.</summary>
    ModuleGates Gates()
    {
        // A PCR_x_CONF_REG has CLK_EN in bit 0 and RST_EN in bit 1.
        ModuleGate On(uint conf, uint block, EspDevice device, (uint, uint)[]? atReset = null, int clockBit = 0)
        {
            if (null != atReset) device.ResetValues = atReset;
            return new ModuleGate(block, device, () => Clocks.On(conf, clockBit), () => Clocks.On(conf, clockBit + 1));
        }
        ModuleGate OnFunctionClock(uint conf, uint clock, uint block, EspDevice device, (uint, uint)[]? atReset = null) =>
            On(conf, block, device, atReset) with { FunctionClock = () => Clocks.On(clock, FunctionClockEnable) };
        // A TWAI controller's function clock follows its PCR_TWAIn_CONF_REG.
        ModuleGate CanGate(int n, uint conf, uint block) => OnFunctionClock(conf, conf + 4, block, Twai[n]) with
        {
            Counts = () => Clocks.On(conf + 4, FunctionClockEnable), Stop = stopped => twaiClocks[n].Stopped = stopped,
        };
        const uint Ds = 0xE0, HmacConf = 0xE4;
        return new ModuleGates(
        [
            On(0x00, 0x00, Uart[0], Esp32C6ResetValues.Uart) with { Unclocked = GatedAccess.Closed }, On(0x0C, 0x01, Uart[1], Esp32C6ResetValues.Uart),
            On(0x20, 0x04, I2c, Esp32C6ResetValues.I2c), On(0x28, 0x05, Uhci, Esp32C6ResetValues.Uhci), On(0x2C, 0x06, Rmt, Esp32C6ResetValues.Rmt),
            On(0x34, 0x07, Ledc, Esp32C6ResetValues.Ledc) with { Counts = () => Clocks.On(PcrLedcClock, FunctionClockEnable), Stop = stopped => ledcClock.Stopped = stopped },
            On(PcrTimerGroup0, 0x08, TimerGroup[0], Esp32C6ResetValues.TimerGroup), On(PcrTimerGroup0 + PcrTimerGroupStride, 0x09, TimerGroup[1], Esp32C6ResetValues.TimerGroup),
            On(0x54, 0x0A, Systimer) with { Counts = () => Clocks.On(0x58, FunctionClockEnable), Stop = stopped => systimerClock.Stopped = stopped },
            CanGate(0, 0x5C, 0x0B), CanGate(1, 0x64, 0x0D),
            On(0x6C, 0x0C, I2s, Esp32C6ResetValues.I2s),
            On(0x80, 0x0E, Adc, Esp32C6ResetValues.Adc, 2) with { Held = GatedAccess.NoWrites },
            On(0x94, 0x12, Pcnt, Esp32C6ResetValues.Pcnt), On(0x98, 0x13, Generic(0x13)),
            On(0x9C, 0x14, Mcpwm) with
            {
                FunctionClock = PwmClocked, Counts = PwmClocked, Stop = stopped => pwmClock.Stopped = stopped,
            },
            On(PcrParallelIo, 0x15, ParallelIo, Esp32C6ResetValues.ParallelIo) with { Unclocked = GatedAccess.Closed },
            On(0xBC, 0x80, Gdma, Gdma.AtReset(Esp32C6ResetValues.Gdma)),
            OnFunctionClock(0xC0, 0xC4, 0x81, Spi2, Esp32C6ResetValues.Spi) with
            {
                Unclocked = GatedAccess.Open, WithoutFunctionClock = GatedAccess.NoWrites | GatedAccess.ReadsLast,
            },
            On(0xC8, 0x88, Aes) with { InReset = () => Clocks.On(0xC8, 1) || Clocks.On(Ds, 1) },
            On(0xCC, 0x89, Sha) with { InReset = () => Clocks.On(0xCC, 1) || Clocks.On(Ds, 1) || Clocks.On(HmacConf, 1) },
            On(0xD0, RsaBlock, Rsa) with { InReset = () => Clocks.On(0xD0, 1) || Clocks.On(Ds, 1), Released = Rsa.Released },
            On(0xD8, 0x8B, Ecc),
        ]);
    }

    // What the GPIO matrix and the IO MUX's own functions carry between the peripherals and the pins, each edge at its time.
    void ConnectLines()
    {
        Ledc.Connect(Gpio);
        for (uint n = 0; Uart.Length > n; ++n)
        {
            var uart = Uart[n];
            uint signal = Uart0Signal + 3 * n;
            void Report(uint output, double age)
            {
                if (Gpio.Watched(output)) Gpio.Report(output, age);
            }
            Gpio.ConnectSignal(signal, () => uart.TxLevel);
            Gpio.ConnectSignal(signal + 1, () => uart.RtsLevel);
            Gpio.ConnectSignal(signal + 2, () => uart.DtrLevel);
            uart.RxLine = () => Gpio.InputSignal(signal);
            uart.CtsLine = () => Gpio.InputSignal(signal + 1);
            uart.TxWatched = () => Gpio.Watched(signal);
            uart.TxChanged = age => Report(signal, age);
            uart.RtsChanged = () => Report(signal + 1, 0);
            uart.DtrChanged = age => Report(signal + 2, age);
        }
        // The IO MUX's function 2 is SPI2's.
        // Its function 0 is UART0's.
        Gpio.DirectOutput = FunctionSignal;
        Gpio.DirectInput = signal => Esp32C6LowPower.TxSignal <= signal ? LowPower.PeripheralInput(signal) : Uart0Signal == signal && 0 == MuxFunction(Uart0RxPin) ? Uart0RxPin : signal switch { SpiMisoSignal => (int?)2, SpiMosiSignal => 7, SpiHoldSignal => 4, SpiProtectSignal => 5, SpiClockSignal => 6, SpiSelectSignal => 16, _ => null }
            is int pin && 2 == MuxFunction(pin) ? pin : null;
        uint[] selects = [SpiSelectSignal, .. Enumerable.Range((int)SpiSelect1Signal, 5).Select(signal => (uint)signal)];
        Spi2.Connect(Gpio, new(SpiClockSignal, SpiMisoSignal, SpiMosiSignal, selects, SpiHoldSignal, SpiProtectSignal), 80_000_000);
        Rmt.Model.Connect(Gpio, RmtSignal0, 80_000_000, 2);
        Gpio.ConnectSignal(I2cSclSignal, () => I2c.SclOut);
        Gpio.ConnectSignal(I2cSdaSignal, () => I2c.SdaOut);
        I2c.SclLine = () => Gpio.InputSignal(I2cSclSignal, I2c.SclOut);
        I2c.SdaLine = () => Gpio.InputSignal(I2cSdaSignal, I2c.SdaOut);
        I2c.LinesChanged = age =>
        {
            if (Gpio.Watched(I2cSclSignal)) Gpio.Report(I2cSclSignal, age);
            if (Gpio.Watched(I2cSdaSignal)) Gpio.Report(I2cSdaSignal, age);
        };
        for (uint n = 0; 2 > n; ++n) Twai[n].Connect(Gpio, TwaiSignal0 + 4 * n, TwaiSignal0 + 4 * n, TwaiSignal0 + 4 * n + 1);
        Gpio.ListenOn(Enumerable.Range(PcntSignal0, 16));
        Mcpwm.Connect(Gpio);
        I2s.Connect(Gpio, new(13, 14, 15, 16, 17, 15, 12, 18));
        SigmaDelta.Connect(Gpio);
        ParallelIo.Connect(Gpio);
        Gpio.InputChanged = (pin, level) =>
        {
            Pcnt.Edge(Gpio, pin);
            Rmt.Model.Edge(Gpio, pin, level);
            I2s.PinChanged(Gpio, pin);
            ParallelIo.PinChanged(Gpio.EdgeAge);
            Mcpwm.Edge(Gpio, pin, level);
            I2c.FollowLines(Gpio.EdgeAge);
            LowPower.I2c.FollowLines(Gpio.EdgeAge);
            Spi2.FollowSlave(Gpio.EdgeAge);
            foreach (var twai in Twai) twai.FollowLine(Gpio.EdgeAge);
            LowPower.PinChanged(pin, level);
        };
        void ReportLowPower(uint signal, double age)
        {
            if (Gpio.Watched(signal)) Gpio.Report(signal, age);
        }
        Gpio.ConnectSignal(Esp32C6LowPower.TxSignal, () => LowPower.Uart.TxLevel);
        Gpio.ConnectSignal(Esp32C6LowPower.RtsSignal, () => LowPower.Uart.RtsLevel);
        Gpio.ConnectSignal(Esp32C6LowPower.DtrSignal, () => LowPower.Uart.DtrLevel);
        LowPower.Uart.RxLine = () => Gpio.InputSignal(Esp32C6LowPower.RxSignal);
        LowPower.Uart.CtsLine = () => Gpio.InputSignal(Esp32C6LowPower.CtsSignal, false);
        LowPower.Uart.TxWatched = () => Gpio.Watched(Esp32C6LowPower.TxSignal);
        LowPower.Uart.TxChanged = age => ReportLowPower(Esp32C6LowPower.TxSignal, age);
        LowPower.Uart.RtsChanged = () => ReportLowPower(Esp32C6LowPower.RtsSignal, 0);
        LowPower.Uart.DtrChanged = age => ReportLowPower(Esp32C6LowPower.DtrSignal, age);
        // The I2C's pins only pull down.
        Gpio.ConnectSignal(Esp32C6LowPower.SclSignal, () => LowPower.I2c.SclOut, () => !LowPower.I2c.SclOut);
        Gpio.ConnectSignal(Esp32C6LowPower.SdaSignal, () => LowPower.I2c.SdaOut, () => !LowPower.I2c.SdaOut);
        LowPower.I2c.SclLine = () => Gpio.InputSignal(Esp32C6LowPower.SclSignal, LowPower.I2c.SclOut);
        LowPower.I2c.SdaLine = () => Gpio.InputSignal(Esp32C6LowPower.SdaSignal, LowPower.I2c.SdaOut);
        LowPower.I2c.LinesChanged = age =>
        {
            ReportLowPower(Esp32C6LowPower.SclSignal, age);
            ReportLowPower(Esp32C6LowPower.SdaSignal, age);
        };
        LowPower.PinLevel = Gpio.Level;
        LowPower.PadsLosePower = Gpio.LosePower;
        LowPower.LowPowerPadsChanged = Gpio.SetLowPowerPads;
        LowPower.PinWakes = () => Gpio.Wakes;
        LowPower.UartWakeups = new[] { Esp32C6LowPower.WakeUart0, Esp32C6LowPower.WakeUart1 }.Zip(Uart).ToDictionary(pair => pair.First,
            pair => new UartWakeup(Gpio, pair.Second, (int)Uart0Signal + 3 * Array.IndexOf(Uart, pair.Second), pair.First, pair.Second.WakeupEdges));
    }

    /// <summary>A pin's IO MUX function: MCU_SEL, bits 12 to 14 of IO_MUX_GPIOn.</summary>
    public uint MuxFunction(int pin) => IoMux.Read(0x04 + 4 * (uint)pin) >> 12 & 7;

    bool PwmClocked() => Clocks.On(PcrPwmClock, FunctionClockEnable) && 0 != (Clocks.Ram.Read(PcrPwmClock) >> 20 & 3);

    // UART0's TXD, RTS, and DTR are signals 6 to 8, and UART1's follow; the first two numbers are RXD's and CTS's as inputs.
    const uint Uart0Signal = 6;
    const int Uart0TxPin = 16, Uart0RxPin = 17;
    const uint PcrIoMuxClock = 0xEC, PcrUartClock0 = 0x04, PcrUartStride = 0x0C;

    // The bit of a function clock's register that enables it.
    const int FunctionClockEnable = 22;

    /// <summary>
    /// The eFuses of an ESP32-C6 of chip revision v0.1 with eFuse block revision v0.3: BLOCK1 holds the MAC address
    /// (words 0 and 1, and nothing else in word 1), WAFER_VERSION_MINOR (bits 114 to 117, word 3 bits 18 to 21) 1,
    /// WAFER_VERSION_MAJOR (bits 118 and 119) 0, PKG_VERSION 0, and BLK_VERSION_MINOR (bits 123 to 125, word 3 bits 27
    /// to 29) 3 (ESP-IDF components/efuse/esp32c6/esp_efuse_table.csv). These revisions are those of a common module,
    /// not read from one. The other fuses are 0.
    /// </summary>
    static Efuse NewEfuse(byte[] mac)
    {
        var efuse = new Efuse(mac, EfuseResetValues.Esp32C6);
        efuse.SetFactoryWord(1, 1, (uint)(mac[0] << 8 | mac[1]));
        efuse.SetFactoryWord(1, 3, 1u << 18 | 3u << 27);
        AdcCalibration.Esp32C6.Burn(efuse);
        return efuse;
    }

    // The version registers, by their offset from the peripherals' base, as the board read them (tools/measurements/c3_c6_clock_gates),
    // of the models that other chips share.
    static uint? Version(uint offset) => offset switch
    {
        0x0_009C or 0x0_109C => 0x0000_0500,       // UART0 and UART1
        0x0_60CC => 0x0210_8213,                   // RMT
        0x0_80F8 or 0x0_90F8 => 0x0220_6072,       // timer groups
        0x8_0068 => 0x0220_2250,                   // GDMA
        0x8_10F0 => 0x0220_1300,                   // SPI2
        0x8_902C => 0x2020_1229,                   // SHA
        0x8_A830 => 0x2020_0618,                   // RSA
        _ => null,
    };

    Entry? Find(uint block, uint offset)
    {
        if (256 <= block || byBlock[block] is not { } candidates) return null;
        foreach (var e in candidates)
            if (null != e && e.Low <= offset && e.High >= offset) return e;
        return null;
    }

    RegRam Generic(uint block)
    {
        if (!generic.TryGetValue(block, out var ram)) generic[block] = ram = new RegRam();
        return ram;
    }

    /// <summary>True for an address of the interrupt controller and CLINT registers in the CPU subsystem.</summary>
    public static bool IsCpuRegister(uint address) => InterruptControllerMachine <= address && CpuRegistersEnd > address;

    public uint Read32(uint address)
    {
        if (IsCpuRegister(address)) return ReadCpuRegister(address);
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (0x10 == block || 0xC5 == block) CpuLines();
        if (RsaBlock == block && 0x800 > offset && Clocks.RsaPoweredDown) return 0;
        return gates.Reading(block, Version(address - Base) ?? (Find(block, offset) is { } e ? e.Device.Read(offset) : Generic(block).Read(offset)));
    }

    public void Write32(uint address, uint value)
    {
        if (IsCpuRegister(address))
        {
            WriteCpuRegister(address, value);
            return;
        }
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (0 != (gates.At(block) & GatedAccess.NoWrites) || RsaBlock == block && 0x800 > offset && Clocks.RsaPoweredDown) return;
        if (Find(block, offset) is { } e)
        {
            if (0 != (e.Device.Write(offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
        // IO_MUX_GPIO0 to IO_MUX_GPIO30: the pads' pulls.
        if (Esp32C6MemoryMap.IoMux + 0x04 <= address && Esp32C6MemoryMap.IoMux + 0x7C >= address)
            Gpio.SetPad((int)((address - Esp32C6MemoryMap.IoMux - 0x04) / 4), value);
        // GPIO_EXT_GLITCH_FILTER_CH0 to CH7.
        else if (0x91 == block && 0xF30 <= offset && 0xF4C >= offset) Gpio.SetFlexFilter((int)(offset - 0xF30) / 4, value);
        // LP_AON_GPIO_HOLD0 (GPIO0 to 30).
        else if (0xB1 == block && 0x2C == offset) Gpio.SetHold(value);
    }

    /// <summary>The output signal that a pin's IO MUX function carries: null for the GPIO matrix's (function 1, and function 0 of the pins
    /// without another use), and none for JTAG's, SDIO's, and the flash's pins and the functions that do not exist.</summary>
    uint? FunctionSignal(int pin) => LowPower.PeripheralPin(pin) ?? (pin, MuxFunction(pin)) switch
    {
        (_, 1) or (<= 3 or >= 8 and <= 15, 0) => null,
        (Uart0TxPin, 0) => Uart0Signal,
        (2, 2) => SpiMisoSignal,
        (4, 2) => SpiHoldSignal,
        (5, 2) => SpiProtectSignal,
        (6, 2) => SpiClockSignal,
        (7, 2) => SpiMosiSignal,
        (16, 2) => SpiSelectSignal,
        (>= 17 and <= 21, 2) => SpiSelect1Signal + (uint)(pin - 17),
        _ => (uint?)Gpio.NoSignal,
    };

    uint ReadCpuRegister(uint address)
    {
        CpuLines();
        uint offset = address - InterruptControllerMachine;
        return offset switch
        {
            < 0x400 => Interrupts.Read(offset),
            < 0x800 => userInterruptController.Read(offset),
            _ => Clint.Read(offset - 0x800),
        };
    }

    void WriteCpuRegister(uint address, uint value)
    {
        uint offset = address - InterruptControllerMachine;
        if (0x400 > offset) Interrupts.Write(offset, value);
        else if (0x800 > offset) userInterruptController.Set(offset, value);
        else Clint.Write(offset - 0x800, value);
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

    /// <summary>
    /// The CPU interrupts the core may take now: the external interrupts the controller offers (see
    /// <see cref="Esp32C6InterruptController.Update"/>) from the sources the matrix routes, and the CLINT's lines. The
    /// matrix's status registers are updated on the way.
    /// </summary>
    public uint CpuLines()
    {
        uint[] asserted = SourceStatus();
        Matrix.Status = [asserted[0], asserted[1], asserted[2], 0];
        uint raw = 0;
        for (int word = 0; 3 > word; ++word)
        {
            for (uint bits = asserted[word]; 0 != bits; bits &= bits - 1)
            {
                int source = word * 32 + System.Numerics.BitOperations.TrailingZeroCount(bits);
                if (SourceCount <= source) break;
                raw |= 1u << (int)(Matrix.Map[0][source] & 0x1F);
            }
        }
        return Interrupts.Update(raw) | Clint.Lines;
    }

    bool LedcInSleep => LowPower.RcFastInSleep && Ledc.CountsRcFast;

    /// <summary>Advances device time by <paramref name="reference"/> reference ticks: each clocked device receives the
    /// ticks its clock gained.</summary>
    public void Tick(ulong reference)
    {
        Gpio.PassTime(reference);
        Gpio.Collect();
        for (int d = 0; Domains.Length > d; ++d)
        {
            pendingTicks[d] += reference;
            ulong divider = Divider(d);
            ulong ticks = pendingTicks[d] / divider;
            if (0 == ticks) continue;
            pendingTicks[d] -= ticks * divider;
            if (LowPower.Sleeping && ClockDomain.RtcSlow != Domains[d])
            {
                // In sleep only the slow clock runs, LEDC on the fast RC oscillator while that is kept on, and the low-power peripherals.
                if (ClockDomain.Pll80 != Domains[d]) continue;
                if (LedcInSleep) ledcClock.Tick(ticks);
                LowPower.Uart.Tick(ticks);
                LowPower.I2c.Tick(ticks);
                continue;
            }
            foreach (var device in clocked[d]) device.Tick(ticks);
            if (ClockDomain.Cpu == Domains[d]) Clint.Tick(ticks);
        }
        Gpio.Deliver();
        Pcnt.PassFiltered(Gpio);
        Rmt.Model.EndIdleFrames();
        I2s.Settle();
    }

    /// <summary>Reference ticks until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = Gpio.FilterDeadline;
        for (int d = 0; Domains.Length > d; ++d)
        {
            ulong divider = Divider(d);
            if (LowPower.Sleeping && ClockDomain.RtcSlow != Domains[d])
            {
                if (ClockDomain.Pll80 != Domains[d]) continue;
                if (LedcInSleep) best = Earlier(best, ledcClock.NextDeadline, divider);
                best = Earlier(best, LowPower.Uart.NextDeadline, divider);
                best = Earlier(best, LowPower.I2c.NextDeadline, divider);
                continue;
            }
            foreach (var device in clocked[d]) best = Earlier(best, device.NextDeadline, divider);
            if (ClockDomain.Cpu == Domains[d]) best = Earlier(best, Clint.NextDeadline, divider);
        }
        return best;
    }

    /// <summary>The earlier of <paramref name="best"/> and a deadline of <paramref name="deadline"/> ticks of a clock
    /// <paramref name="divider"/> reference ticks long.</summary>
    static ulong? Earlier(ulong? best, ulong? deadline, ulong divider)
    {
        if (deadline is not ulong ticks) return best;
        ulong cycles = ulong.MaxValue / divider <= ticks ? ulong.MaxValue : (0 < ticks ? ticks - 1 : 0) * divider;
        return null == best ? cycles : Math.Min(best.Value, cycles);
    }
}
