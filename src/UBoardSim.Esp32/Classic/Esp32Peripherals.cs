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
/// an 80 MHz APB clock, or else the 40 MHz crystal divided by SYSCON_PRE_DIV_CNT + 1, which the APB clock equals.
/// </summary>
public sealed class Esp32Peripherals
{
    public const uint Base = 0x3FF0_0000;
    public const uint End = 0x3FF8_0000;
    /// <summary>The reference clock time is counted in.</summary>
    public const ulong ReferenceHz = 240_000_000;

    public const int SourceWifiMac = 0, SourceTg0T0 = 14, SourceTg1T0 = 18, SourceGpio = 22, SourceGpioNmi = 23, SourceFromCpu0 = 24,
        SourceSpi2 = 30, SourceSpi3 = 31, SourceI2s0 = 32, SourceUart0 = 34, SourceUart1 = 35, SourceUart2 = 36,
        SourceLedc = 43, SourceRtcCore = 46, SourceRmt = 47, SourceI2c0 = 49, SourceI2c1 = 50, SourceRsa = 51, SourceTg0T0Edge = 58, SourceTg1T0Edge = 62;

    sealed record Entry(uint Block, string Name, IEspDevice Device, int[] Sources, uint Offset = 0);

    public readonly Dport Dport = new();
    public readonly ClassicUart[] Uart = [new(), new(), new()];
    public readonly ClassicSpiFlash Spi0, Spi1;
    public readonly ClassicGpio Gpio = new();
    public readonly ClassicRtc Rtc;
    public readonly ClassicEfuse Efuse;
    public readonly RegRam Syscon = new();
    public readonly ClassicSlc Slc = new();
    public readonly ClassicAnalog Analog = new();
    public readonly ClassicWifiMac WifiMac = new();
    public readonly ClassicSha Sha = new();
    public readonly ClassicAes Aes = new();
    public readonly ClassicRsa Rsa = new();
    public readonly ClassicI2s I2s0 = new();
    public readonly ClassicLedc Ledc = new();
    /// <summary>I2C0 and I2C1.</summary>
    public readonly I2c[] I2c = [Peripherals.I2c.ForEsp32(), Peripherals.I2c.ForEsp32()];
    public readonly OlderRmt Rmt = OlderRmt.ForEsp32();
    /// <summary>SPI2 (HSPI) and SPI3 (VSPI).</summary>
    public readonly ClassicSpi[] Spi = [new(), new()];
    public readonly ClassicFrontEnd FrontEnd = new();
    public readonly ClassicTimerGroup[] TimerGroup = [new(), new() { WatchdogResetCauses = (17, 8) }];

    readonly Entry?[] byBlock = new Entry?[128];
    readonly Dictionary<uint, RegRam> generic = [];
    readonly IEspDevice[][] clocked;
    readonly Entry[] sources;

    static readonly ClockDomain[] Clocks = [ClockDomain.Apb, ClockDomain.RtcSlow];
    readonly ulong[] pendingTicks = new ulong[Clocks.Length];

    bool OnPll => 1 == ((Rtc.Ram.Read(0x70) >> 27) & 3);

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => OnPll
        ? (Dport.Read(0x3C) & 3) switch { 0 => 80_000_000, 1 => 160_000_000, _ => 240_000_000 }
        : 40_000_000 / ((Syscon.Read(0) & 0x3FF) + 1);

    /// <summary>The APB clock's frequency.</summary>
    public ulong ApbHz => OnPll ? 80_000_000 : CpuHz;

    ulong Divider(int clock) => ClockDomain.Apb == Clocks[clock] ? ReferenceHz / ApbHz : 1600;

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    public Esp32Peripherals(byte[] mac, int flashSize, ClassicRtc? rtc = null, ClassicEfuse? efuse = null)
    {
        Rtc = rtc ?? new ClassicRtc();
        Rtc.PinLevel = Gpio.Level;
        Efuse = efuse ?? new ClassicEfuse(mac);
        Spi0 = new ClassicSpiFlash(false, flashSize);
        Spi1 = new ClassicSpiFlash(true, flashSize);
        Syscon.Set(0x7C, 0x1604_2000 | (1u << 31));
        foreach (var uart in Uart) uart.Write(0x20, 0x0800_001C | (1u << 27));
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
            new(0x58, "SLC", Slc, []),
            new(0x59, "LEDC", Ledc, []),
            new(0x5A, "EFUSE", Efuse, []),
            new(0x5F, "TIMG0", TimerGroup[0], [SourceTg0T0, SourceTg0T0 + 1, SourceTg0T0 + 2, SourceTg0T0 + 3,
                SourceTg0T0Edge, SourceTg0T0Edge + 1, SourceTg0T0Edge + 2, SourceTg0T0Edge + 3]),
            new(0x60, "TIMG1", TimerGroup[1], [SourceTg1T0, SourceTg1T0 + 1, SourceTg1T0 + 2, SourceTg1T0 + 3,
                SourceTg1T0Edge, SourceTg1T0Edge + 1, SourceTg1T0Edge + 2, SourceTg1T0Edge + 3]),
            new(0x64, "SPI2", Spi[0], [SourceSpi2]),
            new(0x65, "SPI3", Spi[1], [SourceSpi3]),
            new(0x66, "SYSCON", Syscon, []),
            new(0x67, "I2C1", I2c[1], [SourceI2c1]),
            new(0x6E, "UART2", Uart[2], [SourceUart2]),
            new(0x73, "WIFI_MAC", WifiMac, [SourceWifiMac]),
            new(0x74, "WIFI_MAC", WifiMac, [], 0x1000),
            new(0x75, "WIFI_MAC", WifiMac, [], 0x2000),
        ];
        foreach (var e in entries) byBlock[e.Block] = e;
        ConnectSignals();
        Rtc.GpioWakeupPending = Gpio.WakeupPending;
        foreach (var group in TimerGroup) group.ResetRequested = cause => RequestReset(cause);
        clocked = Clocks.Select(c => entries.Where(e => 0 == e.Offset && c == e.Device.Clock)
            .Select(e => e.Device).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
    }

    /// <summary>GPIO matrix output signals (ESP-IDF soc/esp32/include/soc/gpio_sig_map.h) of the UARTs' TXD, the I2C
    /// controllers' SCL and SDA, the RMT channels, and the LEDC channels.</summary>
    public const int SignalU0Txd = 14, SignalU1Txd = 17, SignalU2Txd = 198, SignalI2c0Scl = 29, SignalI2c0Sda = 30,
        SignalI2c1Scl = 95, SignalI2c1Sda = 96, SignalRmt0 = OlderRmt.TxSignal0;

    /// <summary>Gives the peripherals' output signals their levels in the GPIO matrix. A UART's TXD stays at its idle
    /// level, high, since a byte leaves at once (ESP32-11); I2C's SCL and SDA are released, high, since a transaction's
    /// bits are not drawn; an RMT channel gives the level of the symbol it sends, or its idle level; a LEDC channel
    /// its PWM wave.</summary>
    void ConnectSignals()
    {
        foreach (int signal in new[] { SignalU0Txd, SignalU1Txd, SignalU2Txd, SignalI2c0Scl, SignalI2c0Sda,
                     SignalI2c1Scl, SignalI2c1Sda })
            Gpio.ConnectSignal(signal, () => true);
        for (int n = 0; 8 > n; ++n)
        {
            int channel = n;
            Gpio.ConnectSignal(SignalRmt0 + n, () => Rmt.OutputLevel(channel), true);
        }
        for (int signal = ClassicLedc.HighSpeedSignal0; ClassicLedc.LowSpeedSignal0 + 8 > signal; ++signal)
        {
            int ledcSignal = signal;
            Gpio.ConnectSignal(signal, () => Ledc.SignalLevel(ledcSignal, (double)Elapsed / ReferenceHz), true);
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
        if (!generic.TryGetValue(block, out var ram)) generic[block] = ram = new RegRam();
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

    public void Write32(uint address, uint value)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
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

    /// <summary>Advances device time by <paramref name="reference"/> ticks of the reference clock.</summary>
    /// <summary>Reference ticks since the peripherals were made.</summary>
    public ulong Elapsed { get; private set; }

    public void Tick(ulong reference)
    {
        Elapsed += reference;
        for (int d = 0; Clocks.Length > d; ++d)
        {
            // While the chip sleeps, the APB clock stops.
            if (Rtc.Sleeping && ClockDomain.Apb == Clocks[d]) continue;
            pendingTicks[d] += reference;
            ulong divider = Divider(d);
            ulong ticks = pendingTicks[d] / divider;
            if (0 == ticks) continue;
            pendingTicks[d] -= ticks * divider;
            foreach (var device in clocked[d]) device.Tick(ticks);
        }
    }

    /// <summary>Reference ticks until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = null;
        for (int d = 0; Clocks.Length > d; ++d)
        {
            if (Rtc.Sleeping && ClockDomain.Apb == Clocks[d]) continue;
            foreach (var device in clocked[d])
            {
                if (device.NextDeadline is not ulong ticks) continue;
                ulong cycles = ulong.MaxValue / Divider(d) <= ticks ? ulong.MaxValue
                    : (0 < ticks ? ticks - 1 : 0) * Divider(d);
                best = null == best ? cycles : Math.Min(best.Value, cycles);
            }
        }
        return best;
    }
}
