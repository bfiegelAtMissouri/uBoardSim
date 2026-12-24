// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32/src/periph.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's peripherals at 0x3FF00000 to 0x3FF7FFFF: one table says where each modeled device sits
/// (address bits 12 to 19 select its 4 KB block) and how its interrupt sources are numbered (ESP-IDF soc.h ETS_*
/// sources); it drives register dispatch, the source status DPORT routes to each CPU, and the clock ticks. A block
/// with no model is register memory. Time is counted in ticks of a 240 MHz reference clock: the CPU clock is the
/// PLL's 80, 160, or 240 MHz (DPORT_CPU_PER_CONF CPUPERIOD_SEL) when RTC_CNTL_CLK_CONF SOC_CLK_SEL picks the PLL, with
/// an 80 MHz APB clock, or else the 40 MHz crystal or the 8 MHz RC clock divided by SYSCON_PRE_DIV_CNT + 1, which the APB
/// clock equals. SOC_CLK_SEL 3, which picks the audio PLL, is taken as the crystal.
/// </summary>
public sealed class Esp32Peripherals
{
    public const uint Base = 0x3FF0_0000;
    public const uint End = 0x3FF8_0000;
    /// <summary>The reference clock time is counted in.</summary>
    public const ulong ReferenceHz = 240_000_000;

    public const int SourceWifiMac = 0, SourceTg0T0 = 14, SourceTg1T0 = 18, SourceGpio = 22, SourceGpioNmi = 23, SourceFromCpu0 = 24,
        SourceSpi2 = 30, SourceSpi3 = 31, SourceI2s0 = 32, SourceI2s1 = 33, SourceUart0 = 34, SourceUart1 = 35, SourceUart2 = 36,
        SourcePwm0 = 39, SourcePwm1 = 40, SourceLedc = 43, SourceTwai = 45, SourceRtcCore = 46, SourceRmt = 47, SourcePcnt = 48, SourceI2c0 = 49, SourceI2c1 = 50, SourceRsa = 51, SourceSpi2Dma = 53, SourceSpi3Dma = 54, SourceTg0T0Edge = 58, SourceTg1T0Edge = 62;

    sealed record Entry(uint Block, string Name, EspDevice Device, int[] Sources, uint Offset = 0);

    public readonly Dport Dport = new();
    /// <summary>The UARTs, with their FIFOs' places in the memory they share (TRM Figure 19.3-2).</summary>
    public readonly ClassicUart[] Uart = [new(0, 384), new(128, 512), new(256, 640)];
    public readonly ClassicSpiFlash Spi0, Spi1;
    public readonly ClassicGpio Gpio = new();
    public readonly ClassicRtc Rtc;
    /// <summary>The DACs, which GPIO25 and GPIO26 carry.</summary>
    public readonly ClassicDac Dac;
    public readonly ClassicEfuse Efuse;
    public readonly ClassicSyscon Syscon = new();
    public readonly ClassicSlc Slc = new();
    public readonly ClassicAnalog Analog = new();
    public readonly ClassicWifiMac WifiMac = new();
    public readonly ClassicSha Sha = new();
    public readonly ClassicAes Aes = new();
    public readonly ClassicRsa Rsa = new();
    public readonly ClassicI2s I2s0 = new() { IsI2s0 = true }, I2s1 = new();
    public readonly ClassicLedc Ledc;
    /// <summary>I2C0 and I2C1.</summary>
    public readonly I2c[] I2c = [Peripherals.I2c.ForEsp32(), Peripherals.I2c.ForEsp32()];
    public readonly OlderRmt Rmt = OlderRmt.ForEsp32();
    public readonly ClassicPcnt Pcnt = new();
    /// <summary>MCPWM0 and MCPWM1.</summary>
    public readonly Mcpwm[] Mcpwm = [Peripherals.Mcpwm.ForEsp32(0), Peripherals.Mcpwm.ForEsp32(1)];
    public readonly Twai Twai = new(TwaiLayout.Esp32);
    /// <summary>SPI2 (HSPI) and SPI3 (VSPI).</summary>
    public readonly ClassicSpi[] Spi = [new(), new()];
    public readonly ClassicFrontEnd FrontEnd = new();
    public readonly ClassicTimerGroup[] TimerGroup;

    readonly Entry?[] byBlock = new Entry?[128];
    readonly Dictionary<uint, RegRam> generic = [];
    readonly EspDevice[] devices;
    // The devices each clock drives, but for those held in reset.
    EspDevice[][] clocked;
    readonly Entry[] sources;

    static readonly ClockDomain[] Clocks = [ClockDomain.Apb, ClockDomain.RtcSlow, ClockDomain.Systimer];
    /// <summary>The part of a tick of each clock that has passed, in units of 1 / <see cref="ReferenceHz"/> ticks.</summary>
    readonly ulong[] pendingTicks = new ulong[Clocks.Length];

    const int CrystalSource = 0, PllSource = 1, FastRcSource = 2;

    bool OnPll => PllSource == Rtc.CpuClockSource;

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => OnPll
        ? (Dport.Read(0x3C) & 3) switch { 0 => 80_000_000, 1 => 160_000_000, _ => 240_000_000 }
        : (FastRcSource == Rtc.CpuClockSource ? 8_000_000ul : 40_000_000) / ((Syscon.Read(0) & 0x3FF) + 1);

    /// <summary>The APB clock's frequency.</summary>
    public ulong ApbHz => OnPll ? 80_000_000 : CpuHz;

    /// <summary>REF_TICK's frequency: the APB clock's over the divider that XTAL_TICK_CONF, PLL_TICK_CONF, CK8M_TICK_CONF, or
    /// APLL_TICK_CONF gives for the CPU clock's source (TRM Table 7.2-5).</summary>
    public ulong ReferenceTickHz =>
        ApbHz / ((Syscon.Read(Rtc.CpuClockSource switch { CrystalSource => 0x04, PllSource => 0x08, FastRcSource => 0x0C, _ => 0x3C }) & 0xFF) + 1);

    /// <summary>A clock's frequency: the APB clock's, the RTC slow clock's, or the fixed 16 MHz the flash's times are counted in.
    /// </summary>
    ulong Frequency(int clock) => Clocks[clock] switch
    {
        ClockDomain.Apb => ApbHz, ClockDomain.RtcSlow => Rtc.SlowClockHz, _ => 16_000_000,
    };

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    public Esp32Peripherals(byte[] mac, int flashSize, ClassicRtc? rtc = null, ClassicEfuse? efuse = null)
    {
        Rtc = rtc ?? new ClassicRtc();
        Rtc.PinLevel = Gpio.Level;
        Rtc.PadInputs = Gpio.RtcInput;
        Rtc.PadsWritten = Gpio.RtcWritten;
        Dac = new ClassicDac(Rtc.Ram.Read, () => (double)Elapsed / ReferenceHz);
        (Rtc.DacVolts, Rtc.ToneWritten) = (Dac.Volts, Dac.ToneWritten);
        Dac.ToneWritten();
        Gpio.ReadRtc = Rtc.Ram.Read;
        Gpio.DigitalDomainOff = () => Rtc.DigitalDomainOff;
        Gpio.RtcWritten();
        Efuse = efuse ?? new ClassicEfuse(mac);
        Ledc = new ClassicLedc { ApbHz = () => ApbHz, ReferenceTickHz = () => ReferenceTickHz };
        Spi0 = new ClassicSpiFlash(false, flashSize);
        Spi1 = new ClassicSpiFlash(true, flashSize);
        Syscon.VoltsOn = Rtc.VoltsOn;
        I2s0.Scan = () => Syscon.FeedsI2s ? Syscon.Scan() : null;
        Dac.StreamCode = channel => I2s0.DacCodes[channel];
        TimerGroup = [NewTimerGroup(7), NewTimerGroup(8)];
        Entry[] entries =
        [
            new(0x00, "DPORT", Dport, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0x01, "AES", Aes, []),
            new(0x02, "RSA", Rsa, [SourceRsa]),
            new(0x03, "SHA", Sha, []),
            new(0x40, "UART0", Uart[0], [SourceUart0]),
            new(0x42, "SPI1", Spi1, []),
            new(0x43, "SPI0", Spi0, []),
            new(0x44, "GPIO", Gpio, [SourceGpio, SourceGpioNmi]),
            new(0x48, "RTC_CNTL", Rtc, [SourceRtcCore]),
            new(0x49, "IO_MUX", Gpio, [], ClassicGpio.IoMuxOffset),
            new(0x46, "FE", FrontEnd, []),
            new(0x4E, "I2C_MST", Analog, []),
            new(0x4F, "I2S0", I2s0, [SourceI2s0]),
            new(0x50, "UART1", Uart[1], [SourceUart1]),
            new(0x53, "I2C0", I2c[0], [SourceI2c0]),
            new(0x56, "RMT", Rmt, [SourceRmt]),
            new(0x57, "PCNT", Pcnt, [SourcePcnt]),
            new(0x58, "SLC", Slc, []),
            new(0x59, "LEDC", Ledc, [SourceLedc]),
            new(0x5A, "EFUSE", Efuse, []),
            new(0x5E, "PWM0", Mcpwm[0], [SourcePwm0]),
            new(0x5F, "TIMG0", TimerGroup[0], [SourceTg0T0, SourceTg0T0 + 1, SourceTg0T0 + 2, SourceTg0T0 + 3,
                SourceTg0T0Edge, SourceTg0T0Edge + 1, SourceTg0T0Edge + 2, SourceTg0T0Edge + 3]),
            new(0x60, "TIMG1", TimerGroup[1], [SourceTg1T0, SourceTg1T0 + 1, SourceTg1T0 + 2, SourceTg1T0 + 3,
                SourceTg1T0Edge, SourceTg1T0Edge + 1, SourceTg1T0Edge + 2, SourceTg1T0Edge + 3]),
            new(0x64, "SPI2", Spi[0], [SourceSpi2, SourceSpi2Dma]),
            new(0x65, "SPI3", Spi[1], [SourceSpi3, SourceSpi3Dma]),
            new(0x66, "SYSCON", Syscon, []),
            new(0x67, "I2C1", I2c[1], [SourceI2c1]),
            new(0x6B, "TWAI", Twai, [SourceTwai]),
            new(0x6C, "PWM1", Mcpwm[1], [SourcePwm1]),
            new(0x6D, "I2S1", I2s1, [SourceI2s1]),
            new(0x6E, "UART2", Uart[2], [SourceUart2]),
            new(0x73, "WIFI_MAC", WifiMac, [SourceWifiMac]),
            new(0x74, "WIFI_MAC", WifiMac, [], 0x1000),
            new(0x75, "WIFI_MAC", WifiMac, [], 0x2000),
        ];
        foreach (var e in entries) byBlock[e.Block] = e;
        ConnectSignals();
        Pcnt.Connect(Gpio);
        Rtc.GpioWakeupPending = Gpio.WakeupPending;
        for (int n = 0; TimerGroup.Length > n; ++n)
        {
            int core = n;
            TimerGroup[n].ResetRequested = RequestReset;
            TimerGroup[n].CoreResetRequested = () => Rtc.RequestCoreReset(core, 11);
        }
        TimerGroup[0].FlashBoot = Rtc.FlashBoot = () => Gpio.FlashBoot;
        devices = entries.Where(e => 0 == e.Offset).Select(e => e.Device).ToArray();
        clocked = ClockedDevices();
        Dport.ResetsWritten = ApplyResets;
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
    }

    ClassicTimerGroup NewTimerGroup(uint systemResetCause) =>
        new()
        {
            SystemResetCause = systemResetCause, ApbHz = () => ApbHz, ReferenceTickHz = () => ReferenceTickHz,
            SlowClockHz = () => Rtc.SlowClockHz,
        };

    /// <summary>The bits of DPORT_PERIP_RST_EN and DPORT_PERI_RST_EN (ESP-IDF soc/esp32/register/soc/dport_reg.h) and the
    /// blocks each resets: the FRC timers, SPI0 and SPI1, UART0, I2S0, UART1, SPI2, I2C0, UHCI0, the RMT, PCNT, LEDC, UHCI1,
    /// timer groups 0 and 1, SPI3, PWM0, I2C1, TWAI, PWM1, I2S1, UART2, PWM2, and PWM3; and AES, SHA, and RSA.</summary>
    static readonly (uint Register, int Bit, uint[] Blocks)[] Resettable =
    [
        (Dport.PeripheralResets, 0, [0x47]), (Dport.PeripheralResets, 1, [0x42, 0x43]), (Dport.PeripheralResets, 2, [0x40]),
        (Dport.PeripheralResets, 4, [0x4F]), (Dport.PeripheralResets, 5, [0x50]), (Dport.PeripheralResets, 6, [0x64]),
        (Dport.PeripheralResets, 7, [0x53]), (Dport.PeripheralResets, 8, [0x54]), (Dport.PeripheralResets, 9, [0x56]),
        (Dport.PeripheralResets, 10, [0x57]), (Dport.PeripheralResets, 11, [0x59]), (Dport.PeripheralResets, 12, [0x4C]),
        (Dport.PeripheralResets, 13, [0x5F]), (Dport.PeripheralResets, 15, [0x60]), (Dport.PeripheralResets, 16, [0x65]),
        (Dport.PeripheralResets, 17, [0x5E]), (Dport.PeripheralResets, 18, [0x67]), (Dport.PeripheralResets, 19, [0x6B]),
        (Dport.PeripheralResets, 20, [0x6C]), (Dport.PeripheralResets, 21, [0x6D]), (Dport.PeripheralResets, 23, [0x6E]),
        (Dport.PeripheralResets, 25, [0x6F]), (Dport.PeripheralResets, 26, [0x70]),
        (Dport.CryptoResets, 0, [0x01]), (Dport.CryptoResets, 1, [0x03]), (Dport.CryptoResets, 2, [0x02]),
    ];
    const uint SpiDmaReset = 1u << 22;

    readonly bool[] held = new bool[128];

    EspDevice DeviceAt(uint block) => byBlock[block]?.Device ?? Generic(block);

    EspDevice[][] ClockedDevices()
    {
        var stopped = Enumerable.Range(0, held.Length).Where(block => held[block]).Select(block => DeviceAt((uint)block)).ToHashSet();
        return Clocks.Select(clock => devices.Where(d => clock == d.Clock && !stopped.Contains(d)).ToArray()).ToArray();
    }

    /// <summary>Resets the peripherals whose reset bit was set, and holds them, stopped and taking no writes, until it is
    /// cleared.</summary>
    void ApplyResets()
    {
        foreach (var (register, bit, blocks) in Resettable)
        {
            bool isSet = 0 != (Dport.Read(register) & (1u << bit));
            foreach (uint block in blocks)
            {
                if (isSet && !held[block]) DeviceAt(block).ModuleReset();
                held[block] = isSet;
            }
        }
        if (0 != (Dport.Read(Dport.PeripheralResets) & SpiDmaReset))
            foreach (var spi in Spi) spi.ResetDma();
        clocked = ClockedDevices();
    }

    /// <summary>GPIO matrix signals (ESP-IDF soc/esp32/include/soc/gpio_sig_map.h) of the UARTs' TXD and RXD, the I2C
    /// controllers' SCL and SDA, the TWAI controller's RX and TX (then BUS_OFF_ON), and the RMT channels. A UART's RTS and CTS have the number after its TXD's
    /// and RXD's, and UART0's DTR and DSR the one after that.</summary>
    public const int SignalU0Txd = 14, SignalU1Txd = 17, SignalU2Txd = 198, SignalI2c0Scl = 29, SignalI2c0Sda = 30,
        SignalI2c1Scl = 95, SignalI2c1Sda = 96, SignalTwaiRx = 94, SignalTwaiTx = 123, SignalRmt0 = OlderRmt.TxSignal0;

    /// <summary>The I2S transmitters' BCK and WS as a master, and their serial data (I2SnO_DATA_OUT23).</summary>
    public const int SignalI2s0Bck = 23, SignalI2s0Ws = 25, SignalI2s0Data = 163, SignalI2s1Bck = 24, SignalI2s1Ws = 26, SignalI2s1Data = 189;

    /// <summary>SPI2's (HSPI) and SPI3's (VSPI) signals: CLK, D, Q, WP, HD, CS0, CS1, and CS2.</summary>
    public static readonly int[] HspiSignals = [8, 10, 9, 13, 12, 11, 61, 62], VspiSignals = [63, 65, 64, 67, 66, 68, 69, 70];

    /// <summary>Joins a UART's lines to the GPIO matrix's signals.</summary>
    void ConnectUart(ClassicUart uart, int signal)
    {
        void Report(int output, double age)
        {
            if (Gpio.Watched(output)) Gpio.Report(output, age);
        }
        (uart.ApbHz, uart.ReferenceTickHz) = (() => ApbHz, () => ReferenceTickHz);
        Gpio.ConnectSignal(signal, () => uart.TxLevel);
        Gpio.ConnectSignal(signal + 1, () => uart.RtsLevel);
        uart.TxWatched = () => Gpio.Watched(signal);
        uart.TxChanged = age => Report(signal, age);
        uart.RtsChanged = () => Report(signal + 1, 0);
        Gpio.ListenOn(signal, level => uart.RxChanged(level, Gpio.EdgeAge), unrouted: true);
        Gpio.ListenOn(signal + 1, uart.CtsChangedTo, unrouted: true);
        if (SignalU0Txd != signal) return;
        Gpio.ConnectSignal(signal + 2, () => uart.DtrLevel);
        uart.DtrChanged = age => Report(signal + 2, age);
        Gpio.ListenOn(signal + 2, uart.DsrChangedTo, unrouted: true);
    }

    /// <summary>Joins an I2C controller's lines to the GPIO matrix's signals; the program makes their pads open drain. A line that no pad
    /// is routed to has the level the controller gives it.</summary>
    void ConnectI2c(I2c i2c, int scl, int sda)
    {
        Gpio.ConnectSignal(scl, () => i2c.SclOut);
        Gpio.ConnectSignal(sda, () => i2c.SdaOut);
        i2c.ApbHz = () => ApbHz;
        i2c.SclLine = () => Gpio.SignalInput(scl) ?? i2c.SclOut;
        i2c.SdaLine = () => Gpio.SignalInput(sda) ?? i2c.SdaOut;
        i2c.LinesChanged = age =>
        {
            if (Gpio.Watched(scl)) Gpio.Report(scl, age);
            if (Gpio.Watched(sda)) Gpio.Report(sda, age);
        };
        Gpio.ListenOn(scl, _ => i2c.FollowLines(Gpio.EdgeAge), unrouted: true);
        Gpio.ListenOn(sda, _ => i2c.FollowLines(Gpio.EdgeAge), unrouted: true);
    }

    /// <summary>Gives the peripherals' output signals their levels in the GPIO matrix, and the UARTs and I2C controllers their input
    /// signals. The TWAI controller's TX stays recessive, high, since a frame's bits are not drawn; an RMT channel gives
    /// the level of the symbol it sends, or its idle level; a LEDC channel its PWM wave; and a MCPWM generator its output. The
    /// MCPWM units follow their sync and capture inputs.</summary>
    void ConnectSignals()
    {
        foreach (var (uart, signal) in Uart.Zip([SignalU0Txd, SignalU1Txd, SignalU2Txd])) ConnectUart(uart, signal);
        (Uart[0].ResetsFifosOf, Uart[1].ResetsFifosOf) = ([Uart[0]], [Uart[1], Uart[2]]);
        foreach (var (i2c, scl, sda) in new[] { (I2c[0], SignalI2c0Scl, SignalI2c0Sda), (I2c[1], SignalI2c1Scl, SignalI2c1Sda) })
            ConnectI2c(i2c, scl, sda);
        Spi[0].Connect(Gpio, HspiSignals, () => ApbHz);
        Spi[1].Connect(Gpio, VspiSignals, () => ApbHz);
        // DPORT_SPI_DMA_CHAN_SEL: SPI2's channel in bits 2 and 3 and SPI3's in bits 4 and 5, 0 for none.
        for (int n = 0; Spi.Length > n; ++n)
        {
            int shift = 2 + 2 * n;
            Spi[n].HasDmaChannel = () => 0 != (Dport.Read(0x5A8) >> shift & 3);
        }
        // RTC_CNTL_ANA_CONF's PLLA_FORCE_PD (bit 23) and PLLA_FORCE_PU (bit 24).
        I2s0.AudioPllHz = I2s1.AudioPllHz = () => 1u << 24 == (Rtc.Read(0x30) & 3u << 23) ? Analog.AudioPllHz : 0;
        I2s0.Connect(Gpio, new(SignalI2s0Bck, SignalI2s0Ws, SignalI2s0Data, 27, 28, 155), () => ApbHz);
        I2s1.Connect(Gpio, new(SignalI2s1Bck, SignalI2s1Ws, SignalI2s1Data, 164, 165, 181), () => ApbHz);
        Gpio.ConnectSignal(SignalTwaiTx, () => Twai.TxLevel);
        Gpio.ConnectSignal(SignalTwaiTx + 1, () => Twai.OnBus);
        Twai.RxLine = () => Gpio.SignalInput(SignalTwaiRx) ?? true;
        Twai.TxWatched = () => Gpio.Watched(SignalTwaiTx);
        Twai.TxChanged = age => Gpio.Report(SignalTwaiTx, age);
        Gpio.ListenOn(SignalTwaiRx, _ => Twai.FollowLine(Gpio.EdgeAge), unrouted: true);
        for (int n = 0; 8 > n; ++n)
        {
            int channel = n;
            Gpio.ConnectSignal(SignalRmt0 + n, () => Rmt.OutputLevel(channel));
            Gpio.ListenOn(OlderRmt.RxSignal0 + n, level => Rmt.InputChanged(channel, level, Gpio.EdgeAge * ApbHz));
        }
        Rmt.LineWatched = channel => Gpio.Watched(SignalRmt0 + channel);
        Rmt.LineChanged = (channel, age) =>
        {
            if (Gpio.Watched(SignalRmt0 + channel)) Gpio.Report(SignalRmt0 + channel, age / ApbHz);
        };
        Rmt.ApbTicksPerReferenceTick = () => (long)(ApbHz / ReferenceTickHz);
        for (int signal = ClassicLedc.HighSpeedSignal0; ClassicLedc.LowSpeedSignal0 + 8 > signal; ++signal)
        {
            int ledcSignal = signal;
            Gpio.ConnectSignal(signal, () => Ledc.SignalLevel(ledcSignal), () => Ledc.TicksToEdge(ledcSignal));
        }
        foreach (var unit in Mcpwm)
        {
            for (int n = 0; 6 > n; ++n)
            {
                int generator = n;
                Gpio.ConnectSignal((int)unit.OutputSignal0 + n, () => unit.Level(generator), unit.TicksToChange);
            }
            unit.FollowInputs(signal => Gpio.SignalInput(signal) ?? false);
            foreach (int first in new[] { unit.SyncSignal0, unit.FaultSignal0, unit.CaptureSignal0 })
                for (int n = 0; 3 > n; ++n)
                {
                    int signal = first + n;
                    Gpio.ListenOn(signal, level => unit.InputChanged(signal, level, Gpio.EdgeAge));
                }
        }
    }

    /// <summary>A reset a watchdog asked for (a reset cause), or null.</summary>
    public uint? ResetRequest => watchdogReset ?? Rtc.ResetRequest;
    uint? watchdogReset;

    void RequestReset(uint cause) => watchdogReset ??= cause;

    /// <summary>Whether <paramref name="address"/> is a UART's FIFO register, which a read pops.</summary>
    public static bool IsUartFifo(uint address) => address is 0x3FF4_0000 or 0x3FF5_0000 or 0x3FF6_E000;

    RegRam Generic(uint block)
    {
        if (generic.TryGetValue(block, out var ram)) return ram;
        generic[block] = ram = new RegRam { ResetValues = ClassicResetValues.Of(block) };
        ram.ModuleReset();
        return ram;
    }

    public uint Read32(uint address)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        // DPORT_PRO_INTR_STATUS_0 to 2 and APP_INTR_STATUS_0 to 2: the asserted sources.
        if (0x3FF0_00EC <= address && 0x3FF0_0100 >= address)
        {
            int core = 0x3FF0_00F8 > address ? 0 : 1;
            int word = (int)((address - (0 == core ? 0x3FF0_00ECu : 0x3FF0_00F8u)) / 4);
            return SourceStatus(core)[word];
        }
        return 128 > block && byBlock[block] is { } e ? e.Device.Read(e.Offset + offset) : Generic(block).Read(offset);
    }

    /// <summary>Reads a register, and tells whether the read changed its device's interrupts, as one that takes a byte from a FIFO
    /// can.</summary>
    public uint Read32(uint address, out bool interruptsChanged)
    {
        uint block = (address - Base) >> 12;
        var device = 128 > block ? byBlock[block]?.Device : null;
        ulong before = device?.InterruptSources ?? 0;
        uint value = Read32(address);
        interruptsChanged = null != device && before != device.InterruptSources;
        return value;
    }

    public void Write32(uint address, uint value)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (128 > block && held[block]) return;
        if (128 > block && byBlock[block] is { } e)
        {
            if (0 != (e.Device.Write(e.Offset + offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
    }

    readonly uint[] status = new uint[3];

    /// <summary>The interrupt sources asserted to <paramref name="core"/> (0 the PRO CPU), one bit per source number.
    /// The GPIO interrupt differs between the CPUs.</summary>
    public uint[] SourceStatus(int core)
    {
        Array.Clear(status);
        foreach (var e in sources)
        {
            ulong bits = e.Device == Gpio
                ? (Gpio.Interrupt(core, false) ? 1ul : 0) | (Gpio.Interrupt(core, true) ? 2ul : 0)
                : e.Device.InterruptSources;
            for (int b = 0; 0 != bits && e.Sources.Length > b; ++b, bits >>= 1)
                if (0 != (bits & 1)) status[e.Sources[b] / 32] |= 1u << (e.Sources[b] % 32);
        }
        return status;
    }

    /// <summary>The CPU interrupt lines of a core: each asserted source routed through DPORT's map.</summary>
    public uint CpuLines(int core)
    {
        uint[] status = SourceStatus(core);
        uint lines = 0;
        for (int source = 0; Dport.Sources > source; ++source)
        {
            if (0 == (status[source / 32] & (1u << (source % 32)))) continue;
            uint line = Dport.Map[core][source];
            if (32 > line) lines |= 1u << (int)line;
        }
        return lines;
    }

    /// <summary>Reference ticks since the peripherals were made.</summary>
    public ulong Elapsed { get; private set; }

    /// <summary>Advances device time by <paramref name="reference"/> ticks of the reference clock.</summary>
    public void Tick(ulong reference)
    {
        Elapsed += reference;
        Gpio.Collect();
        for (int d = 0; Clocks.Length > d; ++d)
        {
            // While the chip sleeps, the APB clock stops.
            if (Rtc.Sleeping && ClockDomain.Apb == Clocks[d]) continue;
            (ulong ticks, pendingTicks[d]) = Math.DivRem(pendingTicks[d] + reference * Frequency(d), ReferenceHz);
            if (0 == ticks) continue;
            foreach (var device in clocked[d]) device.Tick(ticks);
        }
        Gpio.Deliver();
        foreach (var uart in Uart) uart.Settle();
        I2s0.Settle();
        I2s1.Settle();
        Rmt.Settle();
    }

    /// <summary>Reference ticks until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = null;
        void Consider(int clock, ulong? deadline)
        {
            if (deadline is not ulong ticks) return;
            ulong cycles = ulong.MaxValue / ReferenceHz <= ticks ? ulong.MaxValue
                : (0 < ticks ? ticks - 1 : 0) * ReferenceHz / Frequency(clock);
            best = null == best ? cycles : Math.Min(best.Value, cycles);
        }
        for (int d = 0; Clocks.Length > d; ++d)
        {
            if (Rtc.Sleeping && ClockDomain.Apb == Clocks[d]) continue;
            foreach (var device in clocked[d]) Consider(d, device.NextDeadline);
            if (ClockDomain.Apb == Clocks[d]) Consider(d, Gpio.TicksToEdge());
        }
        return best;
    }
}
