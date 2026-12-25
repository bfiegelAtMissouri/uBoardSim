// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF components/soc/esp32s2 (reg_base.h, interrupts.h, and the register headers).

using System.Numerics;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32;

/// <summary>
/// The ESP32-S2's peripherals, on PeriBus1 (0x3F400000 to 0x3F4FFFFF) and PeriBus2 (0x60000000 to 0x600BFFFF), which
/// reach the same blocks, and the cache controller at 0x61800000. One table says where each modeled device sits
/// (address bits 12 to 19 select its 4 KB block) and how its interrupt sources are numbered. Devices the ESP32-S3 also
/// has are its models, through an offset map where the S2's register layout differs. A block with no model is register
/// memory. Time is counted in ticks of a 240 MHz reference clock: the CPU clock is the PLL's 80, 160, or 240 MHz
/// (SYSTEM_CPU_PER_CONF CPUPERIOD_SEL) when SYSTEM_SYSCLK_CONF SOC_CLK_SEL picks the PLL, with an 80 MHz APB clock,
/// and otherwise the 40 MHz crystal (or for SOC_CLK_SEL 2 the 8 MHz RC oscillator) divided by PRE_DIV_CNT + 1, which
/// the APB clock equals. The audio PLL path (SOC_CLK_SEL 3) is not modeled and is counted as the crystal path.
/// </summary>
public sealed class Esp32S2Peripherals
{
    public const uint Base = 0x6000_0000;
    public const uint PeriBus1 = 0x3F40_0000;
    public const uint ExtmemBase = 0x6180_0000;
    /// <summary>The reference clock time is counted in.</summary>
    public const ulong ReferenceHz = 240_000_000;

    // Interrupt sources (ESP-IDF soc/esp32s2/include/soc/interrupts.h).
    public const int SourceTg0T0 = 15, SourceTg0T1 = 16, SourceTg0Wdt = 17, SourceTg1T0 = 19, SourceTg1T1 = 20,
        SourceEfuse = 46, SourceTg1Wdt = 21, SourceGpio = 23, SourceFromCpu0 = 28, SourceSpi2 = 33, SourceSpi3 = 34, SourceI2s0 = 35, SourceUart0 = 37, SourceUart1 = 38, SourceLedc = 45, SourceUsb = 48,
        SourceRtcCore = 49, SourceRmt = 50, SourceI2c0 = 52, SourceI2c1 = 53, SourceRsa = 54, SourceSha = 55, SourceAes = 56, SourceSystimerT0 = 71;
    public const int Sources = 95;

    sealed record Entry(uint Block, string Name, EspDevice Device, int[] Sources);

    public readonly Uart[] Uart =
    [
        new() { AutobaudControl = (0x18, 1), ReceiveThresholdMask = 0x1FF },
        new() { AutobaudControl = (0x18, 1), ReceiveThresholdMask = 0x1FF },
    ];
    public readonly Esp32S2Systimer Systimer = new();
    public readonly TimerGroup[] TimerGroup = [new() { CalibrationTimeoutOffset = 0xA8, CyclesGiveResults = true }, new() { CalibrationTimeoutOffset = 0xA8, CyclesGiveResults = true, WatchdogResetCauses = (17, 8) }];
    public readonly InterruptMatrix InterruptMatrix = new(Sources, 1, 0x17C, 16, 0xFFC, 0x0190_4180);
    public readonly Gpio Gpio = new() { StrapPins = [(0, 3)] };
    public readonly RtcControl Rtc;
    public readonly Efuse Efuse;
    public readonly Esp32S2SystemRegisters System = new();
    public readonly Esp32S2Extmem Extmem = new();
    public readonly RegRam IoMux = new();
    public readonly SpiMemory Spi0 = new(false);
    public readonly SpiMemory Spi1 = new(true);
    public readonly Wdev Wdev = new(0x110);
    /// <summary>The analog register bus; the bandgap offset calibration (I2C_ULP register 3: O_DONE_FLAG bit 0,
    /// BG_O_DONE_FLAG bit 3) reads as done.</summary>
    public readonly I2cMaster I2cMaster = new(new Dictionary<uint, byte> { [0x0361] = 0x09 });
    public readonly Aes Aes = new();
    public readonly Sha Sha = new();
    public readonly Rsa Rsa = new();
    /// <summary>The USB-OTG controller, the S2's only USB device (ESP-IDF reg_base.h DR_REG_USB_BASE).</summary>
    public readonly UsbOtg UsbOtg;
    public readonly OlderRmt Rmt = OlderRmt.ForEsp32S2();
    public readonly Ledc Ledc = new(LedcLayout.Esp32S2);
    /// <summary>I2S0 as a standard transmitter: the classic ESP32's model, whose registers the S2 shares.</summary>
    public readonly Classic.ClassicI2s I2s0 = Classic.ClassicI2s.ForEsp32S2();
    /// <summary>I2C0 (0x3F413000) and I2C1 (0x3F427000) as masters, in the S2's register layout.</summary>
    public readonly I2c[] I2c = [Peripherals.I2c.ForEsp32S2(), Peripherals.I2c.ForEsp32S2()];
    /// <summary>SPI2 (0x3F424000) and SPI3 (0x3F425000) as masters with their own DMA, in the S2's layout.</summary>
    public readonly Classic.ClassicSpi[] Spi = [new(Classic.SpiLayout.Esp32S2), new(Classic.SpiLayout.Esp32S2)];

    readonly Entry?[] byBlock = new Entry?[256];
    readonly Dictionary<uint, RegRam> generic = [];
    readonly EspDevice[][] clocked;
    readonly Entry[] sources;
    readonly uint[] status = new uint[4];

    static readonly ClockDomain[] Clocks = [ClockDomain.Systimer, ClockDomain.Apb, ClockDomain.RtcSlow, ClockDomain.Cpu];
    readonly ulong[] pendingTicks = new ulong[Clocks.Length];

    /// <summary>SYSTEM_SYSCLK_CONF SOC_CLK_SEL (bits 10 and 11): 0 the crystal, 1 the PLL, 2 the RC oscillator, 3 the
    /// audio PLL.</summary>
    uint ClockSource => (System.Ram.Read(0x8C) >> 10) & 3;

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => 1 == ClockSource
        ? (System.Ram.Read(0x18) & 3) switch { 0 => 80_000_000, 1 => 160_000_000, _ => 240_000_000 }
        : (2 == ClockSource ? 8_000_000ul : 40_000_000ul) / ((System.Ram.Read(0x8C) & 0x3FF) + 1);

    /// <summary>The APB clock's frequency.</summary>
    public ulong ApbHz => 1 == ClockSource ? 80_000_000 : CpuHz;

    ulong Divider(int clock) => Clocks[clock] switch
    {
        ClockDomain.RtcSlow => Rtc.SlowClockDivider(ReferenceHz),
        ClockDomain.Cpu => ReferenceHz / CpuHz,
        _ => ReferenceHz / ApbHz,
    };

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    /// <summary>
    /// The UART registers from IDLE_CONF (0x44) to NEGPULSE (0x70) sit one word lower than the ESP32-S3's (the S2 has
    /// no TXBRK_CONF), and DATE and ID two words lower (the S2 has no CLK_CONF: its UART clock is the 80 MHz APB
    /// clock).
    /// </summary>
    static uint? UartOffset(uint offset) => 0x44 <= offset && 0x70 >= offset ? offset + 4 : 0x74 <= offset && 0x78 >= offset ? offset + 8 : offset;

    /// <summary>The timer group's interrupt registers are at 0x98 to 0xA8 (the ESP32-S3's at 0x70 to 0x80); 0x70 to
    /// 0x94 hold the S2's LACT timer, which is not modeled.</summary>
    static uint? TimerGroupOffset(uint offset) =>
        0x98 <= offset && 0xA8 >= offset ? offset - 0x28 : 0x70 <= offset && 0x94 >= offset ? null : offset;

    /// <summary>
    /// The RTC block: RTC_CNTL registers from DIG_PWC (0x8C) to ULP_CP_TIMER_1 (0x130) sit one word lower than the
    /// ESP32-S3's, whose REGULATOR_DRV_CTRL the S2 lacks; RTC_CNTL_DATE is at 0x138. In SENS (0x800 on), the touch
    /// thresholds sit one word lower (no TOUCH_DENOISE), the touch status registers 0x38 higher, and the coprocessor
    /// registers 0x40 higher. RTCIO (0x400) matches.
    /// </summary>
    static uint? RtcOffset(uint offset) => offset switch
    {
        >= 0x8C and <= 0x134 => offset + 4,
        0x138 => 0x1FC,
        >= 0x860 and <= 0x894 => offset + 4,
        >= 0x8D4 and <= 0x918 => offset - 0x38,
        >= 0x924 and <= 0x940 => offset - 0x40,
        0x948 => 0x9FC,
        _ => offset,
    };

    /// <param name="mac">The MAC address in eFuse.</param>
    /// <param name="rtc">The RTC controller to keep across a reset that does not reset the RTC domain; null for a new
    /// one.</param>
    /// <param name="efuse">The eFuses to keep across a reset; null for new ones holding <paramref name="mac"/>.</param>
    /// <param name="usbOtg">The USB-OTG controller to keep across a chip reset, so that the host on its cable stays
    /// attached; null for a new one.</param>
    public Esp32S2Peripherals(byte[] mac, RtcControl? rtc = null, Efuse? efuse = null, UsbOtg? usbOtg = null)
    {
        if (null == efuse)
        {
            efuse = new Efuse(mac, EfuseResetValues.Esp32S2);
            // BLOCK2 word 4: BLK_VERSION_MINOR (bits 132 to 134) 2, ADC calibration version 2, with every calibration
            // field 0 (esp_efuse_table.csv); ADC_CALIB (bits 128 to 131) and TEMP_CALIB (bits 135 to 143) 0.
            efuse.SetFactoryWord(2, 4, 2u << 4);
        }
        Efuse = efuse;
        UsbOtg = usbOtg ?? new UsbOtg();
        Rtc = rtc ?? new RtcControl { RcSlowHz = 90_000, RcFastHz = 8_500_000, RefusalShift = 13 };
        foreach (var group in TimerGroup)
        {
            group.CalibratedHz = Rtc.CalibratedHz;
            group.ApbHz = () => ApbHz;
        }
        // The S2's RTC ADCs give 13-bit codes.
        Rtc.AdcCode = Esp32S2SarAdc.Code;
        Entry[] entries =
        [
            new(0x00, "UART0", new OffsetMappedDevice(Uart[0], UartOffset), [SourceUart0]),
            new(0x10, "UART1", new OffsetMappedDevice(Uart[1], UartOffset), [SourceUart1]),
            new(0x23, "SYSTIMER", Systimer, [SourceSystimerT0, SourceSystimerT0 + 1, SourceSystimerT0 + 2]),
            new(0x1F, "TIMG0", new OffsetMappedDevice(TimerGroup[0], TimerGroupOffset), [SourceTg0T0, SourceTg0T1, SourceTg0Wdt]),
            new(0x20, "TIMG1", new OffsetMappedDevice(TimerGroup[1], TimerGroupOffset), [SourceTg1T0, SourceTg1T1, SourceTg1Wdt]),
            new(0xC2, "INTERRUPT", InterruptMatrix, []),
            new(0x04, "GPIO", Gpio, [SourceGpio]),
            new(0x08, "RTC", new OffsetMappedDevice(Rtc, RtcOffset), [SourceRtcCore]),
            new(0x1A, "EFUSE", Efuse, [SourceEfuse]),
            new(0xC0, "SYSTEM", System, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0x09, "IO_MUX", IoMux, []),
            new(0x02, "SPI1", Spi1, []),
            new(0x03, "SPI0", Spi0, []),
            new(0x35, "WDEV", Wdev, []),
            new(0x0E, "I2C_MST", I2cMaster, []),
            new(0x3A, "AES", Aes, [SourceAes]),
            new(0x3B, "SHA", Sha, [SourceSha]),
            new(0x3C, "RSA", Rsa, [SourceRsa]),
            new(0x80, "USB_OTG", UsbOtg, [SourceUsb]),
            .. Enumerable.Range(0, 7).Select(n => new Entry(0x81 + (uint)n, "USB_OTG", UsbOtg.Fifo(n), [])),
            new(0x16, "RMT", Rmt, [SourceRmt]),
            new(0x19, "LEDC", Ledc, [SourceLedc]),
            new(0x0F, "I2S0", I2s0, [SourceI2s0]),
            new(0x13, "I2C0", I2c[0], [SourceI2c0]),
            new(0x27, "I2C1", I2c[1], [SourceI2c1]),
            new(0x24, "SPI2", Spi[0], [SourceSpi2]),
            new(0x25, "SPI3", Spi[1], [SourceSpi3]),
        ];
        foreach (var e in entries) byBlock[e.Block] = e;
        Gpio.InputChanged = (pin, level) => Rtc.PinChanged(pin, level);
        Rtc.PinLevel = Gpio.Level;
        Rtc.RtcGpioDrive = Gpio.SetRtcDrive;
        Rtc.ReapplyRtcGpio();
        Rtc.PinWakes = () => Gpio.Wakes;
        foreach (var group in TimerGroup) group.ResetRequested = Rtc.RequestReset;
        Systimer.OnPll = () => 1 == ClockSource;
        Ledc.TickHz = () => ApbHz;
        Rmt.ApbTicksPerReferenceTick = () => (long)(ApbHz / 1_000_000);
        clocked = Clocks.Select(c => entries.Where(e => c == e.Device.Clock).Select(e => e.Device).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
        // LEDC's nonzero reset values (ESP-IDF soc/esp32s2/register/soc/ledc_reg.h): each channel's CONF1 DUTY_INC,
        // each timer's RST, and the date.
        for (uint channel = 0; 8 > channel; ++channel) Ledc.Write(0x0C + 0x14 * channel, 1u << 30);
        for (uint timer = 0; 4 > timer; ++timer) Ledc.Write(0xA0 + 8 * timer, 1u << 23);
        Ledc.Write(0xFC, 0x1904_0200);
        // SPI2's and SPI3's nonzero reset values (ESP-IDF soc/esp32s2/register/soc/spi_reg.h).
        foreach (var spi in Spi)
            foreach (var (offset, value) in new (uint, uint)[]
                { (0x8, 0x2C_0000), (0xC, 0x4010), (0x10, 0x2000), (0x14, 0x8000_3043), (0x18, 0x8000_00C0),
                  (0x1C, 0xB800_0007), (0x20, 0x7000_0000), (0x2C, 0x3E), (0x30, 0x200), (0x38, 0xD800_0000),
                  (0x40, 0x0A00_0000), (0x4C, 0x200), (0x90, 0x8000_0000), (0x94, 0x8000_0000), (0xF8, 0x1_0001),
                  (0x3FC, 0x0190_7240) })
                spi.Write(offset, value);
        // USB_WRAP_OTG_CONF (AHB_CLK_FORCE_ON and PHY_CLK_FORCE_ON) and USB_WRAP_DATE (ESP-IDF usb_wrap_reg.h).
        Generic(UsbWrapBlock).Set(0, 0x18_0000);
        Generic(UsbWrapBlock).Set(0x3FC, 0x1903_1200);
        RouteUsbPhy();
    }

    const uint UsbWrapBlock = 0x39;

    /// <summary>The OTG core reaches the cable through the internal PHY unless USB_WRAP_OTG_CONF.PHY_SEL (bit 2) picks
    /// an external one.</summary>
    void RouteUsbPhy() => UsbOtg.SetPhy(0 == (Generic(UsbWrapBlock).Read(0) & (1u << 2)));

    RegRam Generic(uint block)
    {
        if (!generic.TryGetValue(block, out var ram)) generic[block] = ram = new RegRam();
        return ram;
    }

    /// <summary>The PeriBus2 address of a peripheral address on either bus.</summary>
    static uint Canonical(uint address) => PeriBus1 <= address && PeriBus1 + 0x10_0000 > address ? address - PeriBus1 + Base : address;

    public uint Read32(uint address)
    {
        if (ExtmemBase <= address) return Extmem.Read(address & 0xFFF);
        address = Canonical(address);
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (0xC2 == block) InterruptMatrix.Status = (uint[])SourceStatus().Clone();
        return byBlock[block] is { } e ? e.Device.Read(offset) : Generic(block).Read(offset);
    }

    public void Write32(uint address, uint value)
    {
        if (ExtmemBase <= address)
        {
            Extmem.Write(address & 0xFFF, value);
            return;
        }
        address = Canonical(address);
        if (0x6000_9004 <= address && 0x6000_90BC >= address) Gpio.SetPad((int)((address - 0x6000_9004) / 4), value);
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (byBlock[block] is { } e)
        {
            if (0 != (e.Device.Write(offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
        if (0x6003_9000 == address) RouteUsbPhy();
        // SYSTEM_PERIP_RST_EN0's USB_RST (bit 23).
        else if (0x600C_0048 == address) UsbOtg.SetReset(0 != (value & (1u << 23)));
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

    /// <summary>The CPU interrupt lines: each asserted source routed through the interrupt matrix.</summary>
    public uint CpuLines()
    {
        uint[] status = SourceStatus();
        uint lines = 0;
        for (int word = 0; 4 > word; ++word)
        {
            for (uint bits = status[word]; 0 != bits; bits &= bits - 1)
            {
                int source = word * 32 + BitOperations.TrailingZeroCount(bits);
                if (InterruptMatrix.Sources <= source) break;
                uint line = InterruptMatrix.Map[0][source];
                if (32 > line) lines |= 1u << (int)line;
            }
        }
        return lines;
    }

    /// <summary>Advances device time by <paramref name="reference"/> reference ticks: each clocked device receives the
    /// ticks its clock gained.</summary>
    public void Tick(ulong reference)
    {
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
    }

    /// <summary>Reference ticks until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = null;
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
