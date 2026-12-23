// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32/src/periph.rs, timers.rs; esp-periph/src/rtc_cntl.rs, timg.rs, uart.rs, regi2c.rs),
// Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT License. Register layouts from ESP-IDF v4.4.7
// components/soc/esp32/include/soc.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// DPORT: the interrupt matrix (PRO_*_MAP at 0x104 and APP_*_MAP at 0x218, one word per source), the four
/// cross-core interrupts (CPU_INTR_FROM_CPU_n at 0xDC to 0xE8, bit 0), the APP CPU's reset, clock gate, and stall
/// (APPCPU_CTRL_A to C at 0x2C to 0x34, bit 0), the peripherals' resets, and the cache controllers, whose
/// invalidation finishes at once.
/// </summary>
public sealed class Dport : EspDevice
{
    public const int Sources = 69;
    readonly RegRam ram = new();
    public readonly uint[][] Map = [Enumerable.Repeat(16u, Sources).ToArray(), Enumerable.Repeat(16u, Sources).ToArray()];

    public Dport()
    {
        ram.Set(0xCC, 0xFFFC_E030);
        ram.Set(0x2C, 1);
        // The other reset values of ESP-IDF's dport_reg.h, for registers kept as storage: the cache controls of both
        // CPUs (CACHE_FLUSH_ENA; the regions masked), MEM_PD_MASK, the ROM, SRAM, and tag force-on controls, the AHB
        // MPU table, PERIP_CLK_EN, the Bluetooth low-power clock divider, the CPU record controls, the ROM and shared
        // ROM MPU tables, the IMMU and DMMU tables (entry n maps page n), the intrusion controls, FRONT_END_MEM_PD, and
        // DATE.
        foreach (uint cacheControl in new uint[] { 0x40, 0x58 })
        {
            ram.Set(cacheControl, 0x10);
            ram.Set(cacheControl + 4, 0x8FF);
        }
        ram.Set(0x8C, 1);
        ram.Set(0x94, 3);
        ram.Set(0xA0, 0xFFFF_FFFF);
        ram.Set(0xA4, 1);
        ram.Set(0xAC, 0x101);
        ram.Set(0xB4, 0xFFFF_FFFF);
        ram.Set(0xB8, 0x1FF);
        ram.Set(0xC0, 0xF9C1_E06F);
        ram.Set(0xD4, 0xFF);
        ram.Set(0xD8, 0x0200_1001);
        ram.Set(0x440, 0x100);
        ram.Set(0x468, 0x100);
        for (uint mpu = 0x494; 0x500 >= mpu; mpu += 4) ram.Set(mpu, 1);
        for (uint page = 1; 16 > page; ++page)
        {
            ram.Set(0x504 + 4 * page, page);
            ram.Set(0x544 + 4 * page, page);
        }
        ram.Set(0x584, 1);
        ram.Set(0x58C, 1);
        ram.Set(0x594, 5);
        ram.Set(0xFFC, 0x0160_5190);
    }

    /// <summary>The APP CPU's clock gate enabled, reset held, and stall.</summary>
    public (bool Clock, bool Reset, bool Stall) AppCpuControl =>
        (0 != (ram.Read(0x30) & 1), 0 != (ram.Read(0x2C) & 1), 0 != (ram.Read(0x34) & 1));

    bool appCpuReset;

    /// <summary>Whether the program wrote APPCPU_RESETTING as 1 since the last call, however briefly it stayed so. The bit is
    /// already 1 after a reset of the chip, and ESP-IDF writes it again before it clears it.</summary>
    public bool TakeAppCpuReset()
    {
        bool taken = appCpuReset;
        appCpuReset = false;
        return taken;
    }

    const uint AppCpuControlA = 0x2C;

    /// <summary>PERI_RST_EN, the cryptographic accelerators' resets, and PERIP_RST_EN, the other peripherals'.
    /// </summary>
    public const uint CryptoResets = 0x20, PeripheralResets = 0xC4;

    /// <summary>Called when PERI_RST_EN or PERIP_RST_EN is written.</summary>
    public Action? ResetsWritten { get; set; }

    public override uint Read(uint offset)
    {
        if (0x104 <= offset && 0x214 >= offset) return Map[0][(offset - 0x104) / 4];
        if (0x218 <= offset && 0x328 >= offset) return Map[1][(offset - 0x218) / 4];
        return offset switch
        {
            0x3F0 or 0x418 => 1u << 7,
            _ => ram.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x104 <= offset && 0x214 >= offset)
        {
            Map[0][(offset - 0x104) / 4] = value & 31;
            return WriteEffect.InterruptMap;
        }
        if (0x218 <= offset && 0x328 >= offset)
        {
            Map[1][(offset - 0x218) / 4] = value & 31;
            return WriteEffect.InterruptMap;
        }
        if (0x40 == offset || 0x58 == offset)
        {
            // PRO and APP CACHE_CTRL: an invalidation (bit 4) is done (bit 5) at once.
            if (0 != (value & (1u << 4))) value = (value & ~(1u << 4)) | (1u << 5);
        }
        if (AppCpuControlA == offset && 0 != (value & 1)) appCpuReset = true;
        ram.Set(offset, value);
        if (offset is CryptoResets or PeripheralResets) ResetsWritten?.Invoke();
        return WriteEffect.None;
    }

    public override ulong InterruptSources
    {
        get
        {
            ulong bits = 0;
            for (int n = 0; 4 > n; ++n) bits |= (ulong)(ram.Read(0xDC + 4 * (uint)n) & 1) << n;
            return bits;
        }
    }
}

/// <summary>
/// A classic ESP32 UART: transmitted bytes go to the host at once (the FIFO count is 0, TXFIFO_EMPTY stays raised,
/// and TX_DONE is raised again by each byte written), and host bytes enter the 128-byte receive FIFO one character
/// time apart at the programmed baud rate, waiting while it is full; the driver also reads the FIFO's length from
/// MEM_RX_STATUS's write pointer. RXFIFO_FULL follows the count against the threshold,
/// and RXFIFO_TOUT is raised while the FIFO holds bytes.
/// </summary>
public sealed class ClassicUart : EspDevice
{
    const int ReceiveFifoSize = 128;
    const uint RxFifoFull = 1u << 0, TxFifoEmpty = 1u << 1, RxFifoOverflow = 1u << 4, RxFifoTimeout = 1u << 8,
        TxDone = 1u << 14;
    const uint RxFifoReset = 1u << 17;

    /// <summary>The reset values of ESP-IDF's uart_reg.h: CLKDIV, AUTOBAUD, CONF0 (TICK_REF_ALWAYS_ON), CONF1, the pulse
    /// counters (LOWPULSE, HIGHPULSE, POSPULSE, and NEGPULSE, at their maximum count), SLEEP_CONF, SWFC_CONF, IDLE_CONF, the
    /// AT command registers, MEM_CONF (128 bytes for each FIFO), DATE, and ID.</summary>
    static readonly (uint, uint)[] UartResetValues =
    [
        (0x14, 0x2B6), (0x18, 0x1000), (0x20, 0x0800_001C), (0x24, 0x0000_6060), (0x28, 0xF_FFFF), (0x2C, 0xF_FFFF),
        (0x38, 0xF0), (0x3C, 0x1311_E000), (0x40, 0x00A4_0100), (0x48, 0x0018_6A00), (0x4C, 0x0018_6A00), (0x50, 0x1E00),
        (0x54, 0x32B), (0x58, 0x88), (0x68, 0xF_FFFF), (0x6C, 0xF_FFFF), (0x78, 0x1505_0700), (0x7C, 0x500),
    ];

    readonly RegRam ram = new() { ResetValues = UartResetValues };
    readonly Queue<byte> receive = new();
    readonly Queue<byte> incoming = new();
    ulong lineTicks;
    uint interruptRaw = TxFifoEmpty | TxDone;
    uint interruptEnable;
    bool txDoneCleared;

    public readonly List<byte> Transmitted = [];

    /// <summary>Called with each byte the program sends.</summary>
    public Action<byte>? Transmit;

    /// <summary>Called with each host byte as it enters the receive FIFO, and how many APB ticks before the end of the
    /// current <see cref="Tick"/> its stop bit ended.</summary>
    public Action<byte, double>? Received;

    public ClassicUart() => Clear();

    /// <summary>The registers and the receive FIFO; bytes still on their way from the host arrive afterwards.</summary>
    protected override void Clear()
    {
        ram.ModuleReset();
        receive.Clear();
        lineTicks = 0;
        interruptRaw = TxFifoEmpty | TxDone;
        interruptEnable = 0;
        txDoneCleared = false;
    }

    /// <summary>The bytes waiting in the receive FIFO.</summary>
    public int Pending => receive.Count;

    /// <summary>Bytes from the host, to arrive one character time apart.</summary>
    public void HostInput(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) incoming.Enqueue(b);
    }

    /// <summary>APB ticks one 10-bit character takes at the programmed baud rate.</summary>
    ulong CharacterTicks => (ulong)Math.Max(1, 10 * 80_000_000 / Baud);

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        if (0 == incoming.Count)
        {
            lineTicks = 0;
            return;
        }
        lineTicks += ticks;
        ulong character = CharacterTicks;
        bool moved = false;
        while (0 < incoming.Count && lineTicks >= character && ReceiveFifoSize > receive.Count)
        {
            lineTicks -= character;
            byte arrived = incoming.Dequeue();
            receive.Enqueue(arrived);
            Received?.Invoke(arrived, lineTicks);
            moved = true;
        }
        if (ReceiveFifoSize <= receive.Count) lineTicks = Math.Min(lineTicks, character);
        if (moved) Refresh();
    }

    public override ulong? NextDeadline => 0 == incoming.Count || ReceiveFifoSize <= receive.Count ? null
        : CharacterTicks > lineTicks ? CharacterTicks - lineTicks : 0;

    int Threshold => Math.Max(1, (int)(ram.Read(0x24) & 0x7F));

    void Refresh()
    {
        if (receive.Count >= Threshold) interruptRaw |= RxFifoFull;
        if (0 != receive.Count) interruptRaw |= RxFifoTimeout;
    }

    uint Raw => interruptRaw & (txDoneCleared ? ~TxDone : ~0u);

    /// <summary>The baud rate the clock divider gives, from the 80 MHz APB clock.</summary>
    public double Baud
    {
        get
        {
            uint divider = ram.Read(0x14);
            double divisor = (divider & 0xF_FFFF) + ((divider >> 20) & 0xF) / 16.0;
            return 0 < divisor ? 80_000_000 / divisor : 115_200;
        }
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x0:
            {
                uint b = receive.TryDequeue(out byte value) ? value : 0u;
                if (receive.Count < Threshold) interruptRaw &= ~RxFifoFull;
                return b;
            }
            case 0x4: return Raw;
            case 0x8: return Raw & interruptEnable;
            case 0xC: return interruptEnable;
            case 0x1C: return (uint)Math.Min(receive.Count, 255);
            case 0x60: return (uint)(receive.Count % ReceiveFifoSize) << 13;
            default: return ram.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0:
                Transmitted.Add((byte)value);
                Transmit?.Invoke((byte)value);
                txDoneCleared = false;
                break;
            case 0xC: interruptEnable = value; break;
            case 0x10:
                interruptRaw &= ~value | TxFifoEmpty | TxDone;
                if (0 != (value & TxDone)) txDoneCleared = true;
                Refresh();
                break;
            case 0x20:
                if (0 != (value & RxFifoReset)) receive.Clear();
                ram.Set(offset, value);
                break;
            case 0x24:
                ram.Set(offset, value);
                Refresh();
                break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (Raw & interruptEnable) ? 1ul : 0ul;
}

/// <summary>
/// The classic ESP32's RTC_CNTL block (0x3FF48000), with RTC IO at +0x400 and SENS at +0x800: the reset cause
/// (RESET_STATE, for each core), software resets (OPTIONS0 SW_SYS_RST, and SW_PROCPU_RST and SW_APPCPU_RST for one
/// core), software stalls of a core (OPTIONS0 and SW_CPU_STALL), the time in ticks of the RTC slow clock (which CLK_CONF selects, latched by
/// TIME_UPDATE), the RTC interrupt (INT_ENA at 0x3C to INT_CLR at 0x48), the RTC watchdog (WDTCONFIG0 at 0x8C to
/// WDTWPROTECT at 0xA4), which ESP-IDF's esp_restart arms and the bootloader uses and which runs by itself at a flash
/// boot (section 11.3.4: WDT_FLASHBOOT_MOD_EN, with a reset of the chip and its RTC domain at stage 0), the RTC memory CRC (RTC_MEM_CONF at
/// 0x100, a CRC-32 of the RTC fast memory words it names, in RTC_MEM_CRC_RES), the SAR ADCs (see
/// <see cref="ClassicAdc"/>), and sleep. STATE0's SLEEP_EN puts the chip to sleep: deep sleep if DIG_PWC's
/// DG_WRAP_PD_EN powers the digital domain down, light sleep otherwise. While it sleeps, the CPUs and the APB clock
/// stop and the RTC slow clock runs. It wakes, by WAKEUP_STATE's WAKEUP_ENA, when the RTC time reaches SLP_TIMER0 and
/// SLP_TIMER1 (the timer), when EXT_WAKEUP0's RTC GPIO is at EXT_WAKEUP_CONF's EXT_WAKEUP0_LV (EXT0), or when any
/// EXT_WAKEUP1 pin is high or all are low by EXT_WAKEUP1_LV (EXT1, whose pins EXT_WAKEUP1_STATUS reports), after the
/// wake delay of TIMER1's XTL_BUF_WAIT and CK8M_WAIT and 7 more slow clock cycles. WAKEUP_CAUSE then names the source;
/// light sleep raises INT_RAW's SLP_WAKEUP, and deep sleep resets the chip with reset cause 5
/// (DEEPSLEEP_RESET), keeping the RTC domain. A GPIO at its PIN_WAKEUP_ENABLE level wakes a light sleep (GPIO), and a
/// touch measurement that raises the touch interrupt during the sleep wakes either (touch). The touch sensor is modeled
/// by its counts (see <see cref="TouchHz"/>). ULP and UART wakeups and sleep rejection are not modeled.
/// </summary>
public sealed class ClassicRtc : EspDevice
{
    const uint WatchdogBase = 0x8C;
    const uint WatchdogKey = 0x50D8_3AA1;
    public readonly RegRam Ram = new();

    /// <summary>The GPIO of each RTC GPIO (ESP-IDF soc/esp32/include/soc/rtc_io_channel.h).</summary>
    public static readonly int[] RtcPins = [36, 37, 38, 39, 34, 35, 25, 26, 33, 32, 4, 0, 2, 15, 13, 12, 14, 27];

    // Nonzero reset values of the RTC_CNTL, RTC IO (+0x400), and SENS (+0x800) registers (ESP-IDF rtc_cntl_reg.h,
    // rtc_io_reg.h, and sens_reg.h), apart from the watchdog's.
    static readonly (uint Offset, uint Value)[] RtcResetValues =
    [
        (0x00, 0x1C49_2000), (0x18, 0x0030_0000), (0x1C, 0x2814_0403), (0x20, 0x0108_0000), (0x24, 0x1416_0A08),
        (0x28, 0x1020_0A08), (0x2C, 0x1214_8001), (0x30, 0x0080_0000), (0x34, 0x3000), (0x38, 0x6000), (0x70, 0x2210),
        (0x74, 0x02A0_0000), (0x7C, 0xA900_2400), (0x80, 0x0001_2925), (0x84, 0x0015_5550), (0x88, 0xAAAA_5000),
        (0xD4, 0x13FF_0000), (0x13C, 0x0160_4280),
        (0x484, 0x8000_0000), (0x488, 0x8000_0000), (0x48C, 0x8410_0010), (0x490, 0x6600_0000), (0x494, 0x5200_0000),
        (0x498, 0x4A00_0000), (0x49C, 0x5200_0000), (0x4A0, 0x4A00_0000), (0x4A4, 0x5200_0000), (0x4A8, 0x5200_0000),
        (0x4AC, 0x4A00_0000), (0x4B0, 0x4200_0000), (0x4B4, 0x0200_0000), (0x4B8, 0x0200_0000), (0x4C8, 0x0160_3160),
        (0x800, 0x0007_0902), (0x808, 0x000A_000A), (0x80C, 0x0020_000A), (0x810, 0x0707_338F), (0x818, 0xC8),
        (0x81C, 0x64), (0x820, 0x32), (0x824, 0x28), (0x828, 0x14), (0x82C, 0xF), (0x830, 0x0010_0200),
        (0x834, 0xFFFF_FFFF), (0x838, 0xFFFF_FFFF), (0x84C, 0x0006_6002), (0x858, 0x0204_1000), (0x884, 0x0040_0800),
        (0x88C, 0x3FFF_FFFF), (0x890, 0x0007_0902), (0x89C, 0x0300_0000), (0x8A0, 0x3), (0x8FC, 0x0160_5180),
    ];

    const uint State0 = 0x18, WakeupState = 0x38, IntRaw = 0x40, ExtWakeupConf = 0x60, DigPowerControl = 0x84;
    const uint ExtWakeup1 = 0xCC, ExtWakeup1Status = 0xD0, MemoryConf = 0x100, MemoryCrc = 0x104, ExtWakeup0 = 0x4BC;
    // WAKEUP_ENA and WAKEUP_CAUSE bits (ESP-IDF esp_hw_support/port/esp32/include/soc/rtc.h RTC_*_TRIG_EN).
    const uint TimerWakeup = 1u << 3, Ext0Wakeup = 1u << 0, Ext1Wakeup = 1u << 1, GpioWakeup = 1u << 2,
        TouchWakeup = 1u << 8;

    /// <summary>A GPIO with PIN_WAKEUP_ENABLE is at its level interrupt's level, which wakes a light sleep.</summary>
    public Func<bool> GpioWakeupPending { get; set; } = () => false;

    const uint ClockConfig = 0x70;

    /// <summary>RTC_CNTL_CLK_CONF's SOC_CLK_SEL: the CPU clock's source, 0 the crystal, 1 the PLL, 2 the 8 MHz RC clock, or 3 the
    /// audio PLL.</summary>
    public int CpuClockSource => (int)(Ram.Read(ClockConfig) >> 27) & 3;

    /// <summary>The RTC slow clock's frequency by ANA_CLK_RTC_SEL: the 150 kHz RC clock, a 32.768 kHz crystal, or the 8 MHz RC
    /// clock divided by 256.</summary>
    public uint SlowClockHz => (Ram.Read(ClockConfig) >> 30) switch { 1 => 32_768, 2 => 31_250, _ => 150_000 };

    /// <summary>The voltage a part outside gives a GPIO, which the ADCs convert.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

    /// <summary>The voltage a DAC gives a GPIO, or null when none is on there.</summary>
    public Func<int, double?> DacVolts { get; set; } = _ => null;

    /// <summary>Called after a write to SENS_SAR_DAC_CTRL1, the cosine generator's.</summary>
    public Action? ToneWritten { get; set; }

    double VoltsOn(int pin) => DacVolts(pin) ?? PinVolts(pin);

    /// <summary>The level on a GPIO, which the EXT0 and EXT1 wakeups watch.</summary>
    public Func<int, bool> PinLevel { get; set; } = _ => false;

    /// <summary>The touch pad on each hardware touch slot (SENS_SAR_TOUCH_ENABLE's bits and the TOUCH_OUT and
    /// TOUCH_THRES halves): ESP-IDF's touch channels 0 to 9 with 8 and 9 swapped (touch_sensor_ll.h
    /// TOUCH_LL_CHAN_SWAP), so slot 8 is T9 on GPIO 32 and slot 9 is T8 on GPIO 33.</summary>
    public static readonly int[] TouchSlotPins = [4, 0, 2, 15, 13, 12, 14, 27, 32, 33];

    /// <summary>The charge and discharge cycles a second of the touch pad on a GPIO, which a measurement counts for
    /// SENS_SAR_TOUCH_CTRL1's TOUCH_MEAS_DELAY cycles of the 8 MHz clock. The rate does not depend on the slope,
    /// DREFH, DREFL, or DRANGE settings here.</summary>
    public Func<int, double> TouchHz { get; set; } = _ => UntouchedTouchHz;

    /// <summary>An untouched pad's rate, giving 71 counts in Arduino's default window of 0x1000 cycles, where boards
    /// are reported to read about 60 to 80; <see cref="TouchedTouchHz"/> gives 10, where touched pads read about 5 to
    /// 15.</summary>
    public const double UntouchedTouchHz = 140_000, TouchedTouchHz = 20_000;

    /// <summary>The RTC fast memory, which RTC_MEM_CONF's CRC reads.</summary>
    public byte[] FastMemory { get; set; } = new byte[0x2000];

    const uint PowerControl = 0x80;

    /// <summary>Whether a deep sleep turns the RTC fast memory off: PWC's FASTMEM_PD_EN without FASTMEM_FORCE_PU.
    /// </summary>
    public bool FastMemoryOffInSleep => 1u << 14 == (Ram.Read(PowerControl) & (1u << 14 | 1u << 13));

    /// <summary>Whether a deep sleep turns the RTC slow memory off: PWC's SLOWMEM_PD_EN without SLOWMEM_FORCE_PU.
    /// </summary>
    public bool SlowMemoryOffInSleep => 1u << 17 == (Ram.Read(PowerControl) & (1u << 17 | 1u << 16));

    /// <summary>The chip sleeps: the CPUs and the APB clock stand still.</summary>
    public bool Sleeping { get; private set; }
    bool deepSleep;

    ulong slowTicks, timeLatch, watchdogCount;
    int watchdogStage;
    bool watchdogUnlocked = true;

    /// <summary>A reset the program asked for (a reset cause), or null.</summary>
    public uint? ResetRequest { get; private set; }

    readonly uint?[] coreResets = new uint?[2];

    /// <summary>Whether the chip started from the flash (the strapping pins), so that the watchdog's flash boot protection
    /// works.</summary>
    public Func<bool> FlashBoot { get; set; } = () => false;

    public ClassicRtc()
    {
        foreach (var (offset, value) in RtcResetValues) Ram.Set(offset, value);
        SetResetCause(1);
        // The RTC watchdog's reset values (ESP-IDF rtc_cntl_reg.h): WDTCONFIG0 with WDT_FLASHBOOT_MOD_EN and
        // WDT_PAUSE_IN_SLP set, the stage timeouts, and WDTWPROTECT holding the key (TRM section 11.3.3), so the
        // watchdog takes writes until a program locks it.
        Ram.Set(WatchdogBase, 0x4C80);
        Ram.Set(WatchdogBase + 0x04, 0x1_F400);
        Ram.Set(WatchdogBase + 0x08, 0x1_3880);
        Ram.Set(WatchdogBase + 0x0C, 0xFFF);
        Ram.Set(WatchdogBase + 0x10, 0xFFF);
        Ram.Set(WatchdogBase + 0x18, WatchdogKey);
    }

    /// <summary>Records the cause of the reset that started the chip (1 power-on), for both cores.</summary>
    public void SetResetCause(uint cause)
    {
        for (int core = 0; 2 > core; ++core) SetCoreResetCause(core, cause);
        ResetRequest = null;
        Array.Clear(coreResets);
        Sleeping = false;
        waking = null;
    }

    const uint ResetState = 0x34, ResetCauses = 0xFFF;

    /// <summary>Records why <paramref name="core"/> was reset last (0 the PRO CPU).</summary>
    public void SetCoreResetCause(int core, uint cause)
    {
        int shift = 6 * core;
        Ram.Set(ResetState, (Ram.Read(ResetState) & ~(0x3Fu << shift)) | cause << shift);
    }

    void Request(uint cause) => ResetRequest ??= cause;

    /// <summary>Asks for a reset of one core with its cause; the first request stands.</summary>
    public void RequestCoreReset(int core, uint cause) => coreResets[core] ??= cause;

    /// <summary>The cause of a reset asked for one core, or null; the request ends.</summary>
    public uint? TakeCoreReset(int core)
    {
        uint? cause = coreResets[core];
        coreResets[core] = null;
        return cause;
    }

    const uint Options0 = 0x00, SoftwareStall = 0xAC;

    /// <summary>Whether software stalls a core: OPTIONS0's SW_STALL C0 field and SW_CPU_STALL's C1 field together hold
    /// 0x86, as ESP-IDF's esp_cpu_stall writes them.</summary>
    public bool Stalled(int core)
    {
        uint first = Ram.Read(Options0) >> (0 == core ? 2 : 0) & 3, second = Ram.Read(SoftwareStall) >> (0 == core ? 26 : 20) & 0x3F;
        return 0x86 == (second << 2 | first);
    }

    /// <summary>Ends the software stalls. ESP-IDF ends a stall itself around a reset of a core; that a reset of the whole
    /// chip ends it is unverified.</summary>
    public void ReleaseStalls()
    {
        Ram.Set(Options0, Ram.Read(Options0) & ~0xFu);
        Ram.Set(SoftwareStall, Ram.Read(SoftwareStall) & 0x000F_FFFF);
    }

    ulong TimerTarget => Ram.Read(0x04) | (ulong)(Ram.Read(0x08) & 0xFFFF) << 32;

    uint WakeupEnable => (Ram.Read(WakeupState) >> 11) & 0x7FF;

    /// <summary>The wakeup sources whose condition holds now, as WAKEUP_CAUSE bits, with the EXT1 pins that hold.
    /// </summary>
    (uint Cause, uint Ext1Pins) Wakeups()
    {
        uint enable = WakeupEnable, cause = 0, ext1Pins = 0;
        if (0 != (enable & TimerWakeup) && slowTicks >= TimerTarget) cause |= TimerWakeup;
        // The GPIO wakeup works in light sleep only; the touch wakeup on a measurement that raised the touch interrupt
        // while the chip slept.
        if (0 != (enable & GpioWakeup) && !deepSleep && GpioWakeupPending()) cause |= GpioWakeup;
        if (0 != (enable & TouchWakeup) && null != touchTriggeredAt) cause |= TouchWakeup;
        uint conf = Ram.Read(ExtWakeupConf);
        if (0 != (enable & Ext0Wakeup))
        {
            int rtcPin = (int)(Ram.Read(ExtWakeup0) >> 27);
            if (RtcPins.Length > rtcPin && PinLevel(RtcPins[rtcPin]) == (0 != (conf & (1u << 30)))) cause |= Ext0Wakeup;
        }
        uint select = Ram.Read(ExtWakeup1) & 0x3FFFF;
        if (0 != (enable & Ext1Wakeup) && 0 != select)
        {
            bool anyHigh = 0 != (conf & (1u << 31));
            uint high = 0;
            for (int pin = 0; RtcPins.Length > pin; ++pin)
                if (0 != (select & (1u << pin)) && PinLevel(RtcPins[pin])) high |= 1u << pin;
            if (anyHigh ? 0 != high : 0 == high) (cause, ext1Pins) = (cause | Ext1Wakeup, anyHigh ? high : select);
        }
        return (cause, ext1Pins);
    }

    const uint TouchCtrl1 = 0x858, TouchThreshold = 0x85C, TouchOut = 0x870, TouchCtrl2 = 0x884, TouchEnable = 0x88C;
    const uint TouchDone = 1u << 10, TouchActive = 0x3FF, TouchInterrupt = 1u << 6;
    const double TouchClockHz = 8e6;
    // The slow clock cycle a touch measurement ends at, and the one the timer starts the next at.
    ulong? touchEndsAt;
    ulong touchNextAt;
    // When a measurement during the sleep raised the touch interrupt.
    ulong? touchTriggeredAt;

    bool TouchTimerMode => 0 == (Ram.Read(TouchCtrl2) & (1u << 13)) && 0 != (Ram.Read(State0) & (1u << 23));

    /// <summary>Starts a touch measurement: XPD_WAIT and then TOUCH_MEAS_DELAY cycles of the 8 MHz clock, all enabled
    /// pads together.</summary>
    void StartTouch(ulong at)
    {
        uint ctrl1 = Ram.Read(TouchCtrl1);
        double cycles = (ctrl1 & 0xFFFF) + ((ctrl1 >> 16) & 0xFF);
        touchEndsAt = at + Math.Max(1, (ulong)Math.Ceiling(cycles * SlowClockHz / TouchClockHz));
        Ram.Set(TouchCtrl2, Ram.Read(TouchCtrl2) & ~TouchDone);
    }

    void EndTouch(ulong at)
    {
        touchEndsAt = null;
        uint ctrl1 = Ram.Read(TouchCtrl1), enable = Ram.Read(TouchEnable);
        double window = (ctrl1 & 0xFFFF) / TouchClockHz;
        bool above = 0 != (ctrl1 & (1u << 24));
        uint active = 0;
        for (int slot = 0; TouchSlotPins.Length > slot; ++slot)
        {
            if (0 == (enable & (1u << slot))) continue;
            uint count = (uint)Math.Min(0xFFFF, Math.Floor(TouchHz(TouchSlotPins[slot]) * window));
            uint word = TouchOut + 4 * (uint)(slot / 2), shift = 0 == slot % 2 ? 16u : 0;
            Ram.Set(word, (Ram.Read(word) & ~(0xFFFFu << (int)shift)) | count << (int)shift);
            uint threshold = (Ram.Read(TouchThreshold + 4 * (uint)(slot / 2)) >> (int)shift) & 0xFFFF;
            if (above ? count > threshold : count < threshold) active |= 1u << slot;
        }
        uint ctrl2 = Ram.Read(TouchCtrl2);
        // The active pads stay until TOUCH_MEAS_EN_CLR clears them.
        Ram.Set(TouchCtrl2, ctrl2 | active | TouchDone);
        // TOUCH_OUT_1EN: an active pad in SET1 raises the interrupt; clear, one in SET1 and one in SET2 must be.
        uint set1 = (enable >> 20) & 0x3FF, set2 = (enable >> 10) & 0x3FF;
        bool raise = 0 != (ctrl1 & (1u << 25)) ? 0 != (active & set1) : 0 != (active & set1) && 0 != (active & set2);
        if (raise) Ram.Set(IntRaw, Ram.Read(IntRaw) | TouchInterrupt);
        if (raise && Sleeping && null == touchTriggeredAt) touchTriggeredAt = at;
        touchNextAt = at + ((ctrl2 >> 14) & 0xFFFF);
    }

    /// <summary>The measurement timer starts (TOUCH_SLP_TIMER_EN with TOUCH_START_FORCE clear): a measurement now,
    /// then one each TOUCH_SLEEP_CYCLES slow clock cycles after the last ends.</summary>
    void StartTouchTimer()
    {
        touchNextAt = slowTicks;
        TickTouch();
    }

    /// <summary>Runs the measurements due by now, each at its own time.</summary>
    void TickTouch()
    {
        while (true)
        {
            if (touchEndsAt is ulong end)
            {
                if (slowTicks < end) return;
                EndTouch(end);
            }
            if (!TouchTimerMode || slowTicks < touchNextAt) return;
            StartTouch(touchNextAt);
        }
    }

    // A wakeup's cause and EXT1 pins, while the chip waits out its wake delay.
    (uint Cause, uint Ext1Pins)? waking;
    ulong wakeAt, sleptAt;

    /// <summary>The slow clock cycles from a wakeup to the CPU's run: TIMER1's XTL_BUF_WAIT and CK8M_WAIT and a delay
    /// of 7, as ESP-IDF's esp_light_sleep_start accounts for the hardware (RTC_CNTL_WAKEUP_DELAY_CYCLES in
    /// esp_hw_support/port/esp32/include/soc/rtc.h).</summary>
    ulong WakeDelay
    {
        get
        {
            uint timer1 = Ram.Read(0x1C);
            return ((timer1 >> 14) & 0x3FF) + ((timer1 >> 6) & 0xFF) + 7;
        }
    }

    void CheckWakeup()
    {
        if (null == waking)
        {
            var found = Wakeups();
            if (0 == found.Cause) return;
            waking = found;
            // A timer wakeup starts at its target, or when the chip went to sleep if that was later; a touch wakeup at
            // the measurement that raised the interrupt.
            ulong from = 0 != (found.Cause & TimerWakeup) ? Math.Max(TimerTarget, sleptAt)
                : 0 != (found.Cause & TouchWakeup) && touchTriggeredAt is ulong touchAt ? touchAt : slowTicks;
            wakeAt = from + WakeDelay;
        }
        if (slowTicks < wakeAt) return;
        var (cause, ext1Pins) = waking.Value;
        waking = null;
        Sleeping = false;
        Ram.Set(WakeupState, (Ram.Read(WakeupState) & ~0x7FFu) | cause);
        if (0 != ext1Pins) Ram.Set(ExtWakeup1Status, ext1Pins);
        Ram.Set(State0, Ram.Read(State0) & ~(1u << 31));
        if (deepSleep) Request(5);
        else Ram.Set(IntRaw, Ram.Read(IntRaw) | 1);
    }

    public override ulong? NextDeadline => touchEndsAt is ulong end ? (end > slowTicks ? end - slowTicks : 1)
        : TouchTimerMode ? (touchNextAt > slowTicks ? touchNextAt - slowTicks : 1)
        : !Sleeping ? null
        : null != waking ? (wakeAt > slowTicks ? wakeAt - slowTicks : 1)
        : 0 != (WakeupEnable & TimerWakeup) ? (TimerTarget > slowTicks ? TimerTarget - slowTicks : 1) : null;

    // WDTCONFIG0: WDT_FLASHBOOT_MOD_EN, which core the CPU reset stage resets, and the stage actions.
    const uint FlashBootProtection = 1u << 10, WatchdogResetsAppCpu = 1u << 8, WatchdogResetsProCpu = 1u << 9;
    const uint ResetRtc = 4;

    const uint RtcIo = 0x400, RtcIoEnd = 0x4C8, RtcOut = 0x400, RtcEnable = 0x40C, RtcStatus = 0x418, RtcInput = 0x424;
    const uint DigitalIsolation = 0x88, HoldForce = 0xC8;

    /// <summary>Called when the program changes the pads' RTC side or their holds, or the chip goes into or out of sleep.
    /// </summary>
    public Action? PadsWritten { get; set; }

    /// <summary>The levels RTC_GPIO_IN reads.</summary>
    public Func<uint> PadInputs { get; set; } = () => 0;

    /// <summary>The digital domain is off: the chip is in deep sleep.</summary>
    public bool DigitalDomainOff => Sleeping && deepSleep;

    /// <summary>A CRC-32 (the IEEE polynomial) of RTC fast memory words <paramref name="first"/> to
    /// <paramref name="first"/> + <paramref name="length"/>.</summary>
    uint FastMemoryCrc(int first, int length)
    {
        uint crc = 0xFFFF_FFFF;
        for (int i = 4 * first; FastMemory.Length > i && 4 * (first + length + 1) > i; ++i)
        {
            crc ^= FastMemory[i];
            for (int b = 0; 8 > b; ++b) crc = (crc >> 1) ^ (0 != (crc & 1) ? 0xEDB8_8320 : 0);
        }
        return ~crc;
    }

    public override ClockDomain? Clock => ClockDomain.RtcSlow;

    public override void Tick(ulong ticks)
    {
        slowTicks += ticks;
        TickTouch();
        if (Sleeping) CheckWakeup();
        uint config = Ram.Read(WatchdogBase);
        if (0 == (config & (1u << 31)))
        {
            if (0 == (config & FlashBootProtection) || !FlashBoot()) return;
            config = (config & 0x7_FFFF) | ResetRtc << 28;
        }
        // WDT_PAUSE_IN_SLP stops the watchdog while the chip sleeps.
        if (Sleeping && 0 != (config & (1u << 7))) return;
        watchdogCount += ticks;
        while (4 > watchdogStage)
        {
            ulong timeout = Ram.Read(WatchdogBase + 4 + 4 * (uint)watchdogStage);
            uint action = (config >> (28 - 3 * watchdogStage)) & 7;
            if (0 == action)
            {
                ++watchdogStage;
                continue;
            }
            if (watchdogCount < timeout) break;
            watchdogCount = 0;
            ++watchdogStage;
            switch (action)
            {
                case 1: Ram.Set(0x40, Ram.Read(0x40) | (1u << 3)); break;
                case 2:
                    if (0 != (config & WatchdogResetsProCpu)) RequestCoreReset(0, 13);
                    if (0 != (config & WatchdogResetsAppCpu)) RequestCoreReset(1, 13);
                    break;
                case 3: Request(9); break;
                case ResetRtc: Request(16); break;
            }
            if (null != ResetRequest) break;
        }
        if (4 <= watchdogStage) watchdogStage = 0;
    }

    public override uint Read(uint offset) => offset switch
    {
        0x0C => Ram.Read(offset) | (1u << 30),
        0x10 => (uint)timeLatch,
        0x14 => (uint)(timeLatch >> 32),
        0x44 => Ram.Read(0x40) & Ram.Read(0x3C),
        RtcInput => PadInputs(),
        RtcOut + 4 or RtcOut + 8 or RtcEnable + 4 or RtcEnable + 8 or RtcStatus + 4 or RtcStatus + 8 => 0,
        _ => Ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x0:
                if (0 != (value & (1u << 31))) Request(3);
                if (0 != (value & (1u << 5))) RequestCoreReset(0, 12);
                if (0 != (value & (1u << 4))) RequestCoreReset(1, 12);
                Ram.Set(offset, value & ~((1u << 31) | (1u << 5) | (1u << 4)));
                break;
            case 0x0C:
                if (0 != (value & (1u << 31))) timeLatch = slowTicks;
                Ram.Set(offset, value & ~(1u << 31));
                break;
            case ResetState: Ram.Set(offset, (value & ~ResetCauses) | (Ram.Read(offset) & ResetCauses)); break;
            case 0x48: Ram.Set(0x40, Ram.Read(0x40) & ~value); break;
            case RtcOut + 4 or RtcEnable + 4 or RtcStatus + 4: Ram.Set(offset - 4, Ram.Read(offset - 4) | value); break;
            case RtcOut + 8 or RtcEnable + 8 or RtcStatus + 8: Ram.Set(offset - 8, Ram.Read(offset - 8) & ~value); break;
            case State0:
            {
                bool wasTimer = TouchTimerMode;
                Ram.Set(offset, value);
                if (TouchTimerMode && !wasTimer) StartTouchTimer();
                if (0 != (value & (1u << 31)) && !Sleeping)
                {
                    deepSleep = 0 != (Ram.Read(DigPowerControl) & (1u << 31));
                    Sleeping = true;
                    sleptAt = slowTicks;
                    touchTriggeredAt = null;
                    CheckWakeup();
                }
                break;
            }
            case ExtWakeup1:
                Ram.Set(offset, value & ~(1u << 18));
                if (0 != (value & (1u << 18))) Ram.Set(ExtWakeup1Status, 0);
                break;
            case MemoryConf:
                if (0 != (value & (1u << 8)))
                {
                    Ram.Set(MemoryCrc, FastMemoryCrc((int)((value >> 9) & 0x7FF), (int)((value >> 20) & 0x7FF)));
                    value |= 1u << 31;
                }
                else value &= ~(1u << 31);
                Ram.Set(offset, value);
                break;
            case 0x854:
                Ram.Set(offset, ClassicAdc.Measure(Ram.Read(offset), value, Ram.Read(0x834), Ram.Read(0x82C) & 3,
                    0 != (Ram.Read(0x800) & (1u << 28)), false, VoltsOn));
                break;
            case 0x894:
                Ram.Set(offset, ClassicAdc.Measure(Ram.Read(offset), value, Ram.Read(0x838), (Ram.Read(0x82C) >> 2) & 3,
                    0 != (Ram.Read(0x890) & (1u << 29)), true, VoltsOn));
                break;
            case TouchCtrl2:
            {
                // TOUCH_MEAS_DONE and the active pads are the sensor's; TOUCH_MEAS_EN_CLR clears the active pads.
                uint before = Ram.Read(TouchCtrl2);
                bool wasTimer = TouchTimerMode;
                uint held = before & (TouchDone | TouchActive);
                if (0 != (value & (1u << 30))) held &= ~TouchActive;
                Ram.Set(offset, (value & ~(1u << 30 | TouchDone | TouchActive)) | held);
                // A rising TOUCH_START_EN starts a measurement when TOUCH_START_FORCE gives the start to software.
                if (0 != (value & (1u << 13)) && 0 != (value & (1u << 12)) && 0 == (before & (1u << 12)))
                    StartTouch(slowTicks);
                if (TouchTimerMode && !wasTimer) StartTouchTimer();
                break;
            }
            case WatchdogBase + 0x18:
                watchdogUnlocked = WatchdogKey == value;
                Ram.Set(offset, value);
                break;
            case WatchdogBase + 0x14:
                if (watchdogUnlocked && 0 != (value & (1u << 31))) (watchdogCount, watchdogStage) = (0, 0);
                break;
            case >= WatchdogBase and <= WatchdogBase + 0x10:
                if (!watchdogUnlocked) break;
                if (WatchdogBase == offset && 0 != ((value ^ Ram.Read(offset)) & (1u << 31))) (watchdogCount, watchdogStage) = (0, 0);
                Ram.Set(offset, value);
                break;
            default: Ram.Set(offset, value); break;
        }
        if (offset is >= RtcIo and < RtcIoEnd or DigitalIsolation or HoldForce or State0) PadsWritten?.Invoke();
        if (ClassicDac.ToneControl == offset) ToneWritten?.Invoke();
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (Ram.Read(0x40) & Ram.Read(0x3C)) ? 1ul : 0ul;
}

/// <summary>
/// A classic timer group: timers T0 and T1 (64-bit, CONFIG at 0x00 and 0x24), the LACT timer ESP-IDF's esp_timer
/// counts with (CONFIG 0x70, RTC 0x74, the rest from 0x78), the main system watchdog (WDTCONFIG0 0x48 to WDTWPROTECT
/// 0x64), which in timer group 0 runs by itself at a flash boot (section 11.3.4: WDT_FLASHBOOT_MOD_EN, with a system reset
/// at stage 0), the RTC slow clock calibration (RTCCALICFG 0x68, which takes RTC_CALI_MAX cycles of the clock it measures, and
/// repeats with RTC_CALI_START_CYCLING), and the interrupt registers
/// (INT_ENA 0x98, INT_RAW 0x9C, INT_ST 0xA0, INT_CLR 0xA4). As on the classic chip, a timer's interrupt lines follow
/// its raw status and its CONFIG LEVEL_INT_EN (bit 11) and EDGE_INT_EN (bit 12), not INT_ENA.
/// </summary>
public sealed class ClassicTimerGroup : EspDevice
{
    const ulong XtalHz = 40_000_000;

    /// <summary>The APB clock's frequency, whose ticks <see cref="Tick"/> counts.</summary>
    public Func<ulong> ApbHz { get; init; } = () => 80_000_000;

    /// <summary>REF_TICK's frequency, which the LACT timer counts with LACT_USE_REFTICK.</summary>
    public Func<ulong> ReferenceTickHz { get; init; } = () => 1_000_000;

    /// <summary>The clock RTCCALICFG's RTC_CALI_CLK_SEL (bits 13 and 14) calibrates: the RTC slow clock, the 8 MHz RC clock
    /// divided by 256, or a 32.768 kHz crystal.</summary>
    ulong CalibratedHz => ((ram.Read(Calibration) >> 13) & 3) switch { 1 => 31_250, 2 => 32_768, _ => SlowClockHz() };

    /// <summary>The RTC slow clock's frequency.</summary>
    public Func<ulong> SlowClockHz { get; init; } = () => 150_000;

    sealed class Timer
    {
        public uint Config;
        public ulong Count, Latch, Alarm, Load, PrescaleTicks;

        public Timer(uint config) => Reset(config);

        /// <summary>The registers' reset values, with <paramref name="config"/> in CONFIG.</summary>
        public void Reset(uint config)
        {
            Config = config;
            Count = Latch = Alarm = Load = PrescaleTicks = 0;
        }

        static ulong Divisor(uint config) => ((config >> 13) & 0xFFFF) switch { 0 => 65536, 1 => 2, var d => d };

        public void Step(ulong apbTicks, Action onAlarm)
        {
            if (0 == (Config & (1u << 31))) return;
            ulong divisor = Divisor(Config);
            PrescaleTicks += apbTicks;
            bool increase = 0 != (Config & (1u << 30));
            bool reached = increase ? Count >= Alarm : Count <= Alarm;
            if (0 != (Config & (1u << 10)) && 0 == (Config & (1u << 29)) && reached)
            {
                onAlarm();
                Config &= ~(1u << 10);
            }
            if (PrescaleTicks < divisor) return;
            ulong steps = PrescaleTicks / divisor;
            PrescaleTicks %= divisor;
            ulong alarm = Alarm;
            ulong? Gap(ulong c)
            {
                ulong? d = increase ? (alarm >= c ? alarm - c : null) : (c >= alarm ? c - alarm : null);
                return 0 < d ? d : null;
            }
            if (0 != (Config & (1u << 10)) && Gap(Count) is ulong distance && distance <= steps)
            {
                onAlarm();
                steps -= distance;
                if (0 != (Config & (1u << 29)))
                {
                    Count = Load;
                    if (Gap(Load) is ulong period) steps %= period;
                }
                else
                {
                    Count = Alarm;
                    Config &= ~(1u << 10);
                }
            }
            Count = increase ? Count + steps : Count - steps;
        }

        public ulong? Deadline
        {
            get
            {
                if (0 == (Config & (1u << 31)) || 0 == (Config & (1u << 10))) return null;
                ulong divisor = Divisor(Config);
                bool oneShot = 0 == (Config & (1u << 29));
                ulong steps;
                if (0 != (Config & (1u << 30)))
                {
                    if (Count >= Alarm) return oneShot ? 0 : null;
                    steps = Alarm - Count;
                }
                else
                {
                    if (Count <= Alarm) return oneShot ? 0 : null;
                    steps = Count - Alarm;
                }
                ulong ticks = ulong.MaxValue / divisor < steps ? ulong.MaxValue : steps * divisor;
                return ticks > PrescaleTicks ? ticks - PrescaleTicks : 0;
            }
        }

        public uint Read(uint o) => o switch
        {
            0x0 => Config, 0x4 => (uint)Latch, 0x8 => (uint)(Latch >> 32), 0x10 => (uint)Alarm,
            0x14 => (uint)(Alarm >> 32), 0x18 => (uint)Load, 0x1C => (uint)(Load >> 32), _ => 0,
        };

        public void Write(uint o, uint v)
        {
            switch (o)
            {
                case 0x0: Config = v; break;
                case 0xC: Latch = Count; break;
                case 0x10: Alarm = (Alarm & ~0xFFFF_FFFFul) | v; break;
                case 0x14: Alarm = (Alarm & 0xFFFF_FFFF) | ((ulong)v << 32); break;
                case 0x18: Load = (Load & ~0xFFFF_FFFFul) | v; break;
                case 0x1C: Load = (Load & 0xFFFF_FFFF) | ((ulong)v << 32); break;
                case 0x20: Count = Load; break;
            }
        }
    }

    const uint Calibration = 0x68, CalibrationReady = 1u << 15, CalibrationStart = 1u << 31, CalibrationCycling = 1u << 12;

    // RTCCALICFG resets to RTC_CALI_START_CYCLING, the 8 MHz clock divided by 256, and one cycle of it.
    readonly RegRam ram = new() { ResetValues = [(Calibration, 0x1_3000), (0xF8, 0x0160_4290)] };
    // LACTCONFIG resets with LACT_CPST_EN (bit 8) and LACT_USE_REFTICK (bit 9) set (ESP-IDF timer_group_reg.h).
    const uint TimerConfigAtReset = 0x6000_2000, LactConfigAtReset = 0x6000_2300;
    readonly Timer[] timers = [new(TimerConfigAtReset), new(TimerConfigAtReset)];
    readonly Timer lact = new(LactConfigAtReset);
    const uint LactCountsReference = 1u << 9;
    uint lactRtc, interruptRaw, interruptEnable;

    // Parts of a REF_TICK tick that have passed, in units of 1 / ApbHz ticks.
    ulong referenceOwed;

    // A calibration's APB ticks to go, or null while none runs, and its result: crystal cycles in RTC_CALI_MAX cycles.
    ulong? calibrationLeft;
    bool calibrationReady;
    uint calibrationResult;

    uint CalibrationCycles => (ram.Read(Calibration) >> 16) & 0x7FFF;

    void StartCalibration() => calibrationLeft = CalibrationCycles * ApbHz() / CalibratedHz;

    void TickCalibration(ulong apbTicks)
    {
        if (calibrationLeft is not ulong left) return;
        if (left > apbTicks)
        {
            calibrationLeft = left - apbTicks;
            return;
        }
        calibrationReady = true;
        calibrationResult = (uint)(CalibrationCycles * XtalHz / CalibratedHz);
        calibrationLeft = null;
        if (0 != (ram.Read(Calibration) & CalibrationCycling)) StartCalibration();
    }

    const uint WatchdogKey = 0x50D8_3AA1, FlashBootProtection = 1u << 14;
    uint watchdogConfig0, watchdogConfig1, watchdogProtect;
    readonly uint[] watchdogHold = new uint[4];
    ulong watchdogTicks;
    int watchdogStage;

    public ClassicTimerGroup() => Clear();

    protected override void Clear()
    {
        ram.ModuleReset();
        foreach (var timer in timers) timer.Reset(TimerConfigAtReset);
        lact.Reset(LactConfigAtReset);
        lactRtc = interruptRaw = interruptEnable = 0;
        // WDTWPROTECT resets to the key (TRM section 11.3.3), so the watchdog takes writes until a program locks it.
        (watchdogConfig0, watchdogConfig1, watchdogProtect) = (0x0004_C000, 1u << 16, WatchdogKey);
        uint[] holds = [26_000_000, 0x7FF_FFFF, 0xF_FFFF, 0xF_FFFF];
        holds.CopyTo(watchdogHold, 0);
        (watchdogTicks, watchdogStage) = (0, 0);
        (calibrationReady, calibrationResult, referenceOwed) = (false, 0, 0);
        StartCalibration();
    }

    /// <summary>The cause of the whole system's reset by this group's watchdog.</summary>
    public uint SystemResetCause { get; init; } = 7;

    /// <summary>The watchdog's CPU reset stage: timer group 0's resets the PRO CPU, and group 1's the APP CPU.</summary>
    public Action? CoreResetRequested { get; set; }

    /// <summary>Whether the chip started from the flash, so that the watchdog's flash boot protection works; false for
    /// timer group 1, which has none.</summary>
    public Func<bool> FlashBoot { get; set; } = () => false;

    public Action<uint>? ResetRequested { get; set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    const uint WatchdogEnable = 1u << 31, ResetSystem = 3;

    /// <summary>WDTCONFIG0 as the watchdog works by it, or null while it does not run. The flash boot protection has a
    /// system reset at stage 0.</summary>
    uint? WatchdogActions => 0 != (watchdogConfig0 & WatchdogEnable) ? watchdogConfig0
        : 0 != (watchdogConfig0 & FlashBootProtection) && FlashBoot() ? ResetSystem << 29 : null;

    static uint Action(uint config, int stage) => (config >> (29 - 2 * stage)) & 3;

    ulong WatchdogTickLength => Math.Max(1, watchdogConfig1 >> 16);

    bool LactFollowsReference => 0 != (lact.Config & LactCountsReference);

    /// <summary>The ticks of the LACT timer's clock in <paramref name="apbTicks"/>.</summary>
    ulong LactTicks(ulong apbTicks)
    {
        if (!LactFollowsReference) return apbTicks;
        referenceOwed += apbTicks * ReferenceTickHz();
        (ulong ticks, referenceOwed) = Math.DivRem(referenceOwed, ApbHz());
        return ticks;
    }

    ulong? LactDeadline => !LactFollowsReference || lact.Deadline is not ulong ticks || ulong.MaxValue / ApbHz() <= ticks ? lact.Deadline
        : ticks * ApbHz() / ReferenceTickHz();

    public override void Tick(ulong apbTicks)
    {
        timers[0].Step(apbTicks, () => interruptRaw |= 1);
        timers[1].Step(apbTicks, () => interruptRaw |= 2);
        lact.Step(LactTicks(apbTicks), () => interruptRaw |= 8);
        TickCalibration(apbTicks);
        if (WatchdogActions is not uint config) return;
        watchdogTicks += apbTicks;
        for (int guard = 0; 8 > guard; ++guard)
        {
            ulong timeout = Math.Max(1, (ulong)watchdogHold[watchdogStage]) * WatchdogTickLength;
            if (watchdogTicks < timeout) return;
            watchdogTicks -= timeout;
            uint action = Action(config, watchdogStage);
            if (1 == action) interruptRaw |= 4;
            else if (2 == action) CoreResetRequested?.Invoke();
            else if (ResetSystem == action) ResetRequested?.Invoke(SystemResetCause);
            watchdogStage = (watchdogStage + 1) & 3;
        }
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            foreach (var deadline in (ReadOnlySpan<ulong?>)[timers[0].Deadline, timers[1].Deadline, LactDeadline])
                if (deadline is ulong d) best = null == best ? d : Math.Min(best.Value, d);
            if (WatchdogActions is uint config && 0 != Action(config, watchdogStage))
            {
                ulong timeout = Math.Max(1, (ulong)watchdogHold[watchdogStage]) * WatchdogTickLength;
                ulong left = timeout > watchdogTicks ? timeout - watchdogTicks : 0;
                best = null == best ? left : Math.Min(best.Value, left);
            }
            return best;
        }
    }

    public override uint Read(uint offset)
    {
        if (0x24 > offset) return timers[0].Read(offset);
        if (0x48 > offset) return timers[1].Read(offset - 0x24);
        return offset switch
        {
            0x48 => watchdogConfig0,
            0x4C => watchdogConfig1,
            >= 0x50 and <= 0x5C => watchdogHold[(offset - 0x50) / 4],
            0x64 => watchdogProtect,
            Calibration => ram.Read(offset) | (calibrationReady ? CalibrationReady : 0),
            0x6C => calibrationResult << 7,
            0x70 => lact.Config,
            0x74 => lactRtc,
            >= 0x78 and <= 0x94 => lact.Read(offset - 0x74),
            0x98 => interruptEnable,
            0x9C => interruptRaw,
            0xA0 => interruptRaw & interruptEnable,
            _ => ram.Read(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x24 > offset) timers[0].Write(offset, value);
        else if (0x48 > offset) timers[1].Write(offset - 0x24, value);
        else if (0x64 == offset) watchdogProtect = value;
        else if (0x48 <= offset && 0x60 >= offset)
        {
            if (WatchdogKey != watchdogProtect) return WriteEffect.None;
            if (0x48 == offset)
            {
                if (value != watchdogConfig0) (watchdogStage, watchdogTicks) = (0, 0);
                watchdogConfig0 = value;
            }
            else if (0x4C == offset) watchdogConfig1 = value;
            else if (0x60 == offset) (watchdogStage, watchdogTicks) = (0, 0);
            else watchdogHold[(offset - 0x50) / 4] = value;
        }
        else if (0x70 == offset) lact.Config = value;
        else if (0x74 == offset) lactRtc = value;
        else if (0x78 <= offset && 0x94 >= offset) lact.Write(offset - 0x74, value);
        else if (0x98 == offset) interruptEnable = value;
        else if (0xA4 == offset) interruptRaw &= ~value;
        else if (Calibration == offset)
        {
            bool starts = 0 != (value & ~ram.Read(offset) & (CalibrationStart | CalibrationCycling));
            ram.Set(offset, value & ~CalibrationReady);
            if (!starts) return WriteEffect.None;
            calibrationReady = false;
            StartCalibration();
        }
        else ram.Set(offset, value);
        return WriteEffect.None;
    }

    /// <summary>Sources: T0, T1, WDT, LACT (level), then T0, T1, WDT, LACT (edge).</summary>
    public override ulong InterruptSources
    {
        get
        {
            ulong bits = 0;
            for (int n = 0; 2 > n; ++n)
            {
                if (0 == (interruptRaw & (1u << n))) continue;
                if (0 != (timers[n].Config & (1u << 11))) bits |= 1ul << n;
                if (0 != (timers[n].Config & (1u << 12))) bits |= 1ul << (4 + n);
            }
            if (0 != (interruptRaw & 4) && 0 != (interruptEnable & 4)) bits |= 1ul << 2;
            if (0 != (interruptRaw & 8))
            {
                if (0 != (lact.Config & (1u << 11))) bits |= 1ul << 3;
                if (0 != (lact.Config & (1u << 12))) bits |= 1ul << 7;
            }
            return bits;
        }
    }
}

/// <summary>The classic ESP32's eFuses as read: the MAC address and its CRC, chip revision 3 (ECO3), and a
/// package of ESP32-D0WD-V3. Reads and programming commands finish at once.</summary>
public sealed class ClassicEfuse : EspDevice
{
    // EFUSE_CLK, EFUSE_CONF, and EFUSE_DAC_CONF (ESP-IDF soc/esp32/register/soc/efuse_reg.h).
    readonly RegRam ram = new() { ResetValues = [(0xF8, 0x4052), (0xFC, 0x1_0000), (0x118, 0x28)] };

    public ClassicEfuse(byte[] mac)
    {
        ram.ModuleReset();
        ram.Set(0x04, (uint)(mac[2] << 24 | mac[3] << 16 | mac[4] << 8 | mac[5]));
        byte crc = 0;
        foreach (byte b in mac)
        {
            crc ^= b;
            for (int i = 0; 8 > i; ++i) crc = (byte)((crc >> 1) ^ (0 != (crc & 1) ? 0x8C : 0));
        }
        ram.Set(0x08, (uint)(crc << 16 | mac[0] << 8 | mac[1]));
        ram.Set(0x0C, 1u << 15);
        ram.Set(0x10, 0x10u << 8);
        ram.Set(0x14, 1u << 20);
    }

    uint command;

    /// <summary>EFUSE_CMD reads back the command once (busy), then 0 (done).</summary>
    public override uint Read(uint offset)
    {
        if (0x104 != offset) return ram.Read(offset);
        uint value = command;
        command = 0;
        return value;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x104 == offset) command = value;
        else ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>The SDIO slave link controller, as far as the mask ROM's boot needs it: the link registers read as
/// parked.</summary>
public sealed class ClassicSlc : EspDevice
{
    readonly RegRam ram = new() { ResetValues = ClassicResetValues.Slc };

    public ClassicSlc() => ram.ModuleReset();

    protected override void Clear() => ram.ModuleReset();

    public override uint Read(uint offset)
    {
        uint v = ram.Read(offset);
        return offset is 0x3C or 0x40 or 0x44 or 0x48 ? (v & ~(7u << 28)) | (1u << 31) : v;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, offset is 0x3C or 0x40 or 0x44 or 0x48 ? value & 0xF_FFFF : value);
        return WriteEffect.None;
    }
}

/// <summary>The analog I2C master the ROM and ESP-IDF set the PLL and bias through (hosts at 0x0 to 0x10): writes are
/// kept and read back, and the RF PLL's calibration reads as done.</summary>
public sealed class ClassicAnalog : EspDevice
{
    readonly RegRam ram = new();
    readonly Dictionary<uint, byte> registers = [];

    public override uint Read(uint offset)
    {
        uint value = ram.Read(offset);
        if (offset is 0 or 4 or 8 or 12 or 16)
        {
            if (0 != (value & (1u << 24))) return value & ~(1u << 25);
            uint data = registers.GetValueOrDefault((offset << 16) | (value & 0xFFFF));
            uint result = (value & ~(0xFFu << 16) & ~(1u << 25)) | (data << 16);
            return 4 == offset && 0x0762 == (value & 0xFFFF) ? result | (1u << 23) : result;
        }
        return offset switch
        {
            0x4C => (value & 0x3FFF_FFFF) | (1u << 24),
            0x50 => value & ~(7u << 24),
            0x168 => value & ~(1u << 31),
            0xC4 => value & ~(1u << 8),
            _ => value,
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (offset is 0 or 4 or 8 or 12 or 16 && 0 != (value & (1u << 24)))
            registers[(offset << 16) | (value & 0xFFFF)] = (byte)(value >> 16);
        ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>
/// SPI0 or SPI1, the flash controllers, on the shared SPI memory engine (<see cref="SpiMemory"/>), whose registers
/// are laid out as on the ESP32-S3: the classic offsets are translated, and the address register is MSB-aligned. SPI1's
/// transactions take their clocks, and the flash its erase and program times.
/// </summary>
public sealed class ClassicSpiFlash : EspDevice
{
    const uint Date = 0x3FC;
    readonly SpiMemory engine;
    readonly RegRam sram = new() { ResetValues = InSram(true) };

    /// <summary>The flash of an ESP32 module, with the typical times of a 32 Mbit chip's data sheet (Winbond's W25Q32JV: 45 ms
    /// for a sector, 150 ms for a 64 KB block, 0.4 ms for a page). No classic ESP32's flash has been measured.</summary>
    public static readonly FlashChip ModuleFlash = new(0x20, 0x40)
    {
        ProgramBase = 30, ProgramPerByte = 1.45, SectorErase = 45_000, BlankSectorErase = 45_000, BlockErase = 150_000, BlankBlockErase = 150_000,
    };

    static (uint, uint)[] InSram(bool inSram) => SpiLayout.ClassicResetValues.Where(reset => inSram == IsSram(reset.Item1)).ToArray();

    public ClassicSpiFlash(bool isSpi1, int flashSize)
    {
        engine = new SpiMemory(isSpi1, ModuleFlash) { AddressMsbAligned = true, ClockDivider = ClassicSpi.ClockDivider, StatusReadAtReset = 0 };
        engine.SetFlashSize(flashSize);
        engine.Registers.ResetValues = InSram(false).Select(reset => (Translate(reset.Item1), reset.Item2)).ToArray();
        engine.Registers.ModuleReset();
        sram.ModuleReset();
    }

    /// <summary>The registers; the flash keeps its own state.</summary>
    protected override void Clear()
    {
        engine.Registers.ModuleReset();
        for (uint word = 0; 16 > word; ++word) engine.Write(0x58 + 4 * word, 0);
        sram.ModuleReset();
    }

    public override ClockDomain? Clock => engine.Clock;

    public override void Tick(ulong ticks) => engine.Tick(ticks);

    /// <summary>The registers for an external SRAM, which the engine has not.</summary>
    static bool IsSram(uint offset) => 0x54 <= offset && 0x7C >= offset;

    static uint Translate(uint offset) => offset switch
    {
        0x10 => 0x2C, 0x14 => 0x10, 0x18 => 0x14, 0x1C => 0x18, 0x20 => 0x1C, 0x24 => 0x20, 0x28 => 0x24, 0x2C => 0x28,
        >= 0x80 and <= 0xBC => offset - 0x28,
        _ => offset,
    };

    public override uint Read(uint offset) => IsSram(offset) ? sram.Read(offset)
        : Date == offset ? engine.Registers.Read(offset) : engine.Read(Translate(offset));

    public override WriteEffect Write(uint offset, uint value)
    {
        if (IsSram(offset)) return sram.Write(offset, value);
        return engine.Write(Translate(offset), value);
    }

    /// <summary>Runs the pending command against the flash; true if it changed the flash.</summary>
    public bool Execute(byte[] flash) => engine.Execute(flash, []);
}

/// <summary>
/// The classic SHA accelerator (0x3FF03000): the message block and the digest share SHA_TEXT (32 words, big-endian
/// message words as ESP-IDF writes them); each algorithm's START (from the initial hash) or CONTINUE hashes the block,
/// LOAD copies the hash into SHA_TEXT, and BUSY reads 0. SHA-1, SHA-256, and SHA-384 with SHA-512 (which share one
/// engine) keep their states apart. The 64-bit words of SHA-384 and SHA-512 are in SHA_TEXT high word first.
/// </summary>
public sealed class ClassicSha : EspDevice
{
    readonly uint[] text = new uint[32];

    protected override void Clear()
    {
        foreach (Array state in new Array[] { text, sha1, sha256, sha512 }) Array.Clear(state);
    }

    readonly uint[] sha1 = new uint[5];
    readonly uint[] sha256 = new uint[8];
    readonly ulong[] sha512 = new ulong[8];

    static readonly uint[] Sha1Initial = [0x6745_2301, 0xEFCD_AB89, 0x98BA_DCFE, 0x1032_5476, 0xC3D2_E1F0];
    static readonly uint[] Sha256Initial =
        [0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19];
    static readonly ulong[] Sha384Initial =
    [
        0xCBBB9D5DC1059ED8, 0x629A292A367CD507, 0x9159015A3070DD17, 0x152FECD8F70E5939, 0x67332667FFC00B31,
        0x8EB44A8768581511, 0xDB0C2E0D64F98FA7, 0x47B5481DBEFA4FA4,
    ];
    static readonly ulong[] Sha512Initial =
    [
        0x6A09E667F3BCC908, 0xBB67AE8584CAA73B, 0x3C6EF372FE94F82B, 0xA54FF53A5F1D36F1, 0x510E527FADE682D1,
        0x9B05688C2B3E6C1F, 0x1F83D9ABFB41BD6B, 0x5BE0CD19137E2179,
    ];

    public override uint Read(uint offset) => 0x80 > offset ? text[offset / 4] : 0;

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x80 > offset)
        {
            text[offset / 4] = value;
            return WriteEffect.None;
        }
        if (0xBC < offset || 0 == (value & 1)) return WriteEffect.None;
        int algorithm = (int)((offset - 0x80) / 16);
        uint operation = offset & 15;
        if (0 == operation || 4 == operation)
        {
            bool start = 0 == operation;
            switch (algorithm)
            {
                case 0:
                    if (start) Sha1Initial.CopyTo(sha1, 0);
                    ShaCompression.Sha1(sha1, text[..16]);
                    break;
                case 1:
                    if (start) Sha256Initial.CopyTo(sha256, 0);
                    ShaCompression.Sha256(sha256, text[..16]);
                    break;
                default:
                    if (start) (2 == algorithm ? Sha384Initial : Sha512Initial).CopyTo(sha512, 0);
                    var block = new ulong[16];
                    for (int i = 0; 16 > i; ++i) block[i] = (ulong)text[2 * i] << 32 | text[2 * i + 1];
                    ShaCompression.Sha512(sha512, block);
                    break;
            }
        }
        else if (8 == operation)
        {
            switch (algorithm)
            {
                case 0: sha1.CopyTo(text, 0); break;
                case 1: sha256.CopyTo(text, 0); break;
                default:
                    for (int i = 0; 8 > i; ++i) (text[2 * i], text[2 * i + 1]) = ((uint)(sha512[i] >> 32), (uint)sha512[i]);
                    break;
            }
        }
        return WriteEffect.None;
    }
}

/// <summary>The radio front end (FE, 0x3FF46000): kept as register memory, except that the IQ estimation the Wi-Fi
/// PHY's calibration starts (bits 0 and 1 at 0x7C) reads as done (bit 31) at once. The calibration's arithmetic is
/// not modeled.</summary>
public sealed class ClassicFrontEnd : EspDevice
{
    readonly RegRam ram = new();

    public override uint Read(uint offset)
    {
        uint value = ram.Read(offset);
        return 0x7C == offset && 3 == (value & 3) ? value | (1u << 31) : value;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, 0x7C == offset ? value & ~(1u << 31) : value);
        return WriteEffect.None;
    }
}

/// <summary>
/// The Wi-Fi MAC (0x3FF73000 to 0x3FF75FFF), only as far as starting the Wi-Fi driver needs it, with no radio: its
/// registers are memory, the hardware reads as ready (0xD24 bit 0), the microsecond counter (0xC00) and the TSF
/// timers (latched by 0x2010) count, and a frame put on a transmit queue (0xD20 down to 0xD00 in steps of 8, bit 31)
/// is sent at the next tick: its queue's done bit (0xCC8) and the transmit event (0xC48 bit 7) are raised, which the
/// interrupt (with 0xC40) reports. Nothing is received. The random number register WDEV_RND (0x3FF75144) gives a new
/// 32-bit value at each read.
/// </summary>
public sealed class ClassicWifiMac : EspDevice
{
    const uint TransmitQueue0 = 0xD20;
    const uint TransmitEvent = 1u << 7;

    readonly RegRam[] ram = [new(), new(), new()];
    ulong apbTicks;
    uint events, transmitDone;
    readonly ulong[] tsfOffset = new ulong[3], tsfLatched = new ulong[3];
    readonly List<int> transmitting = [];
    ulong random = (ulong)Random.Shared.NextInt64() | 1;

    uint Get(uint offset) => ram[offset >> 12].Read(offset);
    void Set(uint offset, uint value) => ram[offset >> 12].Set(offset, value);

    ulong Microseconds => apbTicks / 80;

    static int QueueOf(uint offset) =>
        TransmitQueue0 >= offset && 0 == (TransmitQueue0 - offset) % 8 && 5 > (TransmitQueue0 - offset) / 8
            ? (int)((TransmitQueue0 - offset) / 8) : -1;

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks)
    {
        apbTicks += ticks;
        foreach (int queue in transmitting)
        {
            transmitDone |= 1u << queue;
            events |= TransmitEvent;
            uint register = TransmitQueue0 - 8 * (uint)queue;
            Set(register, Get(register) & ~(3u << 30));
            Set(0x1270 - 60 * (uint)queue, 0);
        }
        transmitting.Clear();
    }

    public override uint Read(uint offset)
    {
        if (0x2144 == offset)
        {
            random ^= random << 13;
            random ^= random >> 7;
            random ^= random << 17;
            return (uint)(random >> 16);
        }
        return offset switch
        {
            0xD24 => Get(offset) | 1,
            0xC00 => (uint)Microseconds,
            0xC48 => events,
            0xCBC or 0xCC0 or 0xCC4 => 0,
            0xCC8 => transmitDone,
            0x2014 => (uint)tsfLatched[0],
            0x2018 => (uint)(tsfLatched[0] >> 32),
            0x2054 => (uint)tsfLatched[1],
            0x2058 => (uint)(tsfLatched[1] >> 32),
            0x2090 => (uint)tsfLatched[2],
            0x2094 => (uint)(tsfLatched[2] >> 32),
            _ => Get(offset),
        };
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x2144: break;
            case 0xC4C: events &= ~value; break;
            case 0xCC4: transmitDone &= ~value; break;
            case 0x084: Set(offset, value & ~1u); break;
            case 0x2010:
            {
                ulong now = Microseconds;
                for (int n = 0; 3 > n; ++n)
                    if (0 != (value & (1u << n))) tsfLatched[n] = now + tsfOffset[n];
                uint[] lows = [0x2024, 0x2060, 0x209C];
                for (int n = 0; 3 > n; ++n)
                    if (0 != (value & (1u << (6 + n))))
                        tsfOffset[n] = ((ulong)Get(lows[n] + 4) << 32 | Get(lows[n])) - now;
                Set(offset, value & ~0x1C0u);
                break;
            }
            default:
                Set(offset, value);
                if (QueueOf(offset) is int queue and >= 0 && 0 != (value & (1u << 31))) transmitting.Add(queue);
                break;
        }
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (events & Get(0xC40)) ? 1ul : 0ul;
}
