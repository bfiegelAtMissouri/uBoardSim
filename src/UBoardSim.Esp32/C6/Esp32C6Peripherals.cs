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
/// model; and the ADC controller is <see cref="SarAdcController"/>. LEDC, I2C0, and the RMT count an 80 MHz clock
/// (<see cref="ClockDomain.Pll80"/>). A block with no model is register memory.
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
    public const int SourcePmu = 13, SourceLpWdt = 18, SourceFromCpu0 = 22, SourceGpio = 30, SourceUart0 = 43, SourceUart1 = 44,
        SourceLedc = 45, SourceUsbSerialJtag = 48, SourceRmt = 49, SourceI2c0 = 50, SourceTg0T0 = 51, SourceTg0Wdt = 53,
        SourceTg1T0 = 54, SourceTg1Wdt = 56, SourceSystimerT0 = 57, SourceAdc = 60, SourceDmaIn0 = 66, SourceDmaOut0 = 69,
        SourceSpi2 = 72, SourceSha = 74;

    // GPIO matrix signals (ESP-IDF components/soc/esp32c6/include/soc/gpio_sig_map.h).

    /// <summary>RMT_SIG_IN0_IDX and RMT_SIG_OUT0_IDX: receive channel 2's input and transmit channel 0's output.
    /// </summary>
    public const int RmtSignal0 = 71;

    /// <summary>I2CEXT0_SCL_OUT_IDX and I2CEXT0_SDA_OUT_IDX (the inputs have the same numbers).</summary>
    public const uint I2cSclSignal = 45, I2cSdaSignal = 46;

    /// <summary>FSPICLK_OUT_IDX, FSPIQ_IN_IDX (MISO), and FSPID_OUT_IDX (MOSI) of SPI2.</summary>
    public const uint SpiClockSignal = 63, SpiMisoSignal = 64, SpiMosiSignal = 65;

    /// <summary>PCR_I2C_SCLK_CONF, PCR_RMT_SCLK_CONF, and PCR_LEDC_SCLK_CONF.</summary>
    const uint PcrI2cClock = 0x24, PcrLedcClock = 0x38, PcrRmtClock = 0x30;

    /// <summary>The block of PMU, LP_CLKRST, the eFuse controller, and the RTC timer (1 KB each).</summary>
    const uint LowPowerBlock0 = 0xB0;

    sealed record Entry(uint Block, string Name, EspDevice Device, int[] Sources, uint Low = 0, uint High = 0xFFF);

    public readonly Uart[] Uart = [new(), new()];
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
    public readonly Gpio Gpio = new(GpioMatrixLayout.Esp32C6) { Strap = 0x60, StrapPins = [(9, 3), (8, 2)] };

    public readonly Esp32C6LowPower LowPower;
    public readonly Efuse Efuse;
    public readonly Esp32C6PowerClockReset Clocks = new();
    public readonly Esp32C6CacheController Cache = new();
    public readonly RegRam IoMux = new();
    public readonly SpiMemory Spi0 = new(false, FlashChip.Esp32C6Board);
    public readonly SpiMemory Spi1 = new(true, FlashChip.Esp32C6Board);
    public readonly Esp32C6AnalogMaster AnalogMaster = new();
    public readonly Sha Sha = new();
    public readonly Ledc Ledc = new(LedcLayout.Esp32C6);
    public readonly I2c I2c = new();
    public readonly GpSpi Spi2 = new();
    public readonly Gdma Gdma = new(GdmaLayout.Esp32C6);
    public readonly CompactRmt Rmt = new(RmtSignal0);

    /// <summary>The ADC controller: ADC1 channels 0 to 6 are GPIO0 to GPIO6; the C6 has no ADC2.</summary>
    public readonly SarAdcController Adc = new((unit, channel) => 1 == unit && 7 > channel ? channel : -1);

    /// <summary>The RTC watchdog and the RTC timer, as part of <see cref="LowPower"/>.</summary>
    public Esp32C6LowPower Rtc => LowPower;

    readonly Entry?[][] byBlock = new Entry?[256][];
    readonly Dictionary<uint, RegRam> generic = [];
    readonly EspDevice[][] clocked;
    readonly Entry[] sources;
    readonly uint[] status = new uint[3];
    readonly RegRam userInterruptController = new();

    static readonly ClockDomain[] Domains =
        [ClockDomain.Systimer, ClockDomain.Apb, ClockDomain.RtcSlow, ClockDomain.Cpu, ClockDomain.Pll80];
    readonly ulong[] pendingTicks = new ulong[Domains.Length];

    /// <summary>The CPU clock's frequency.</summary>
    public ulong CpuHz => Clocks.CpuHz;

    /// <summary>The frequency of the clock the timer groups count (see <see cref="Esp32C6PowerClockReset"/>).</summary>
    public ulong TimerGroupHz => Clocks.TimerGroupHz;

    ulong Divider(int clock) => Domains[clock] switch
    {
        ClockDomain.Systimer => ReferenceHz / 16_000_000,
        ClockDomain.RtcSlow => ReferenceHz / RtcSlowHz,
        ClockDomain.Cpu => Math.Max(1, ReferenceHz / CpuHz),
        ClockDomain.Pll80 => ReferenceHz / 80_000_000,
        _ => Math.Max(1, ReferenceHz / TimerGroupHz),
    };

    /// <summary>A SPI1 command waits to run against the flash.</summary>
    public bool SpiExecutePending { get; set; }

    /// <param name="mac">The MAC address in eFuse.</param>
    /// <param name="lowPower">The low-power blocks to keep across a reset that does not reset them; null for new ones.
    /// </param>
    /// <param name="efuse">The eFuses to keep across a reset; null for new ones holding <paramref name="mac"/>.</param>
    public Esp32C6Peripherals(byte[] mac, Esp32C6LowPower? lowPower = null, Efuse? efuse = null)
    {
        Efuse = efuse ?? NewEfuse(mac);
        LowPower = lowPower ?? new Esp32C6LowPower();
        InterruptPriority = new Esp32C6InterruptPriority(Interrupts);
        Entry[] entries =
        [
            new(0x00, "UART0", new Esp32C6Uart(Uart[0]), [SourceUart0]),
            new(0x01, "UART1", new Esp32C6Uart(Uart[1]), [SourceUart1]),
            new(0x02, "SPI0", new Esp32C6SpiMemory(Spi0), []),
            new(0x03, "SPI1", new Esp32C6SpiMemory(Spi1), []),
            new(0x08, "TIMG0", TimerGroup[0], [SourceTg0T0, SourceTg0Wdt]),
            new(0x09, "TIMG1", TimerGroup[1], [SourceTg1T0, SourceTg1Wdt]),
            new(0x0A, "SYSTIMER", Systimer, [SourceSystimerT0, SourceSystimerT0 + 1, SourceSystimerT0 + 2]),
            new(0x0F, "USB_SERIAL_JTAG", UsbSerialJtag, [SourceUsbSerialJtag]),
            new(0x10, "INTMTX", Matrix, []),
            new(0x89, "SHA", Sha, [SourceSha]),
            new(0x90, "IO_MUX", IoMux, []),
            new(0x91, "GPIO", Gpio, [SourceGpio]),
            new(0x96, "PCR", Clocks, []),
            new(0xAF, "I2C_ANA_MST", new OffsetMappedDevice(AnalogMaster, offset => offset - 0x800), [], 0x800, 0xFFF),
            new(LowPowerBlock0, "LP_BLOCK0", LowPower, [SourceLpWdt, SourcePmu], 0, 0x7FF),
            new(LowPowerBlock0, "EFUSE", new OffsetMappedDevice(Efuse, offset => offset - 0x800), [], 0x800, 0xBFF),
            new(LowPowerBlock0, "RTC_TIMER", LowPower, [], 0xC00, 0xFFF),
            new(0xB1, "LP_BLOCK1", new OffsetMappedDevice(LowPower, offset => offset + 0x1000), []),
            new(0xB2, "LP_BLOCK2", new OffsetMappedDevice(LowPower, offset => offset + 0x2000), []),
            new(0xC5, "INTPRI", InterruptPriority, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0xC8, "EXTMEM", Cache, []),
            new(0x07, "LEDC", new ReclockedDevice(Ledc, ClockDomain.Pll80), [SourceLedc]),
            new(0x04, "I2C0", new ReclockedDevice(I2c, ClockDomain.Pll80), [SourceI2c0]),
            new(0x81, "SPI2", Spi2, [SourceSpi2]),
            new(0x80, "GDMA", Gdma, [SourceDmaOut0, SourceDmaOut0 + 1, SourceDmaOut0 + 2, SourceDmaIn0, SourceDmaIn0 + 1,
                SourceDmaIn0 + 2]),
            new(0x06, "RMT", new ReclockedDevice(Rmt, ClockDomain.Pll80), [SourceRmt]),
            new(0x0E, "APB_SARADC", Adc, [SourceAdc]),
        ];
        foreach (var group in entries.GroupBy(e => e.Block)) byBlock[group.Key] = group.ToArray();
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
        Gpio.InputChanged = (pin, level) => Rmt.Model.Edge(Gpio, pin, level);
        // The low-power blocks appear in three entries; each device is clocked once.
        clocked = Domains.Select(c => entries.Select(e => e.Device is OffsetMappedDevice mapped ? mapped.Device : e.Device)
            .Distinct().Where(d => c == d.Clock).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
    }

    /// <summary>
    /// The eFuses of an ESP32-C6 of chip revision v0.1 with eFuse block revision v0.3: BLOCK1 holds the MAC address
    /// (words 0 and 1, and nothing else in word 1), WAFER_VERSION_MINOR (bits 114 to 117, word 3 bits 18 to 21) 1,
    /// WAFER_VERSION_MAJOR (bits 118 and 119) 0, PKG_VERSION 0, and BLK_VERSION_MINOR (bits 123 to 125, word 3 bits 27
    /// to 29) 3 (ESP-IDF components/efuse/esp32c6/esp_efuse_table.csv). These revisions are those of a common module,
    /// not read from one. The other fuses are 0.
    /// </summary>
    static Efuse NewEfuse(byte[] mac)
    {
        var efuse = new Efuse(mac);
        efuse.SetFactoryWord(1, 1, (uint)(mac[0] << 8 | mac[1]));
        efuse.SetFactoryWord(1, 3, 1u << 18 | 3u << 27);
        return efuse;
    }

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
        return Find(block, offset) is { } e ? e.Device.Read(offset) : Generic(block).Read(offset);
    }

    public void Write32(uint address, uint value)
    {
        if (IsCpuRegister(address))
        {
            WriteCpuRegister(address, value);
            return;
        }
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (Find(block, offset) is { } e)
        {
            if (0 != (e.Device.Write(offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
        // IO_MUX_GPIO0 to IO_MUX_GPIO30: the pads' pulls.
        if (Esp32C6MemoryMap.IoMux + 0x04 <= address && Esp32C6MemoryMap.IoMux + 0x7C >= address)
            Gpio.SetPad((int)((address - Esp32C6MemoryMap.IoMux - 0x04) / 4), value);
    }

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

    /// <summary>Advances device time by <paramref name="reference"/> reference ticks: each clocked device receives the
    /// ticks its clock gained.</summary>
    public void Tick(ulong reference)
    {
        for (int d = 0; Domains.Length > d; ++d)
        {
            pendingTicks[d] += reference;
            ulong divider = Divider(d);
            ulong ticks = pendingTicks[d] / divider;
            if (0 == ticks) continue;
            pendingTicks[d] -= ticks * divider;
            foreach (var device in clocked[d]) device.Tick(ticks);
            if (ClockDomain.Cpu == Domains[d]) Clint.Tick(ticks);
        }
        Rmt.Model.EndIdleFrames();
    }

    /// <summary>Reference ticks until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = null;
        for (int d = 0; Domains.Length > d; ++d)
        {
            ulong divider = Divider(d);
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
