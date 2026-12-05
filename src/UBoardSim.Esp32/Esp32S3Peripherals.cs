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
    public const ulong CpuHz = 240_000_000;

    // Interrupt sources (ESP-IDF soc/interrupts.h).
    public const int SourceUhci0 = 14, SourceRtcCore = 39, SourceGpio = 16, SourceSpi2 = 21, SourceSpi3 = 22, SourceLcdCam = 24, SourceI2s0 = 25, SourceI2s1 = 26,
        SourceUart0 = 27, SourceUart1 = 28, SourceUart2 = 29, SourceSdHost = 30, SourcePwm0 = 31, SourcePwm1 = 32, SourceLedc = 35, SourceTwai = 37,
        SourceUsbOtg = 38, SourceRmt = 40, SourcePcnt = 41, SourceI2c0 = 42, SourceI2c1 = 43, SourceTg0T0 = 50,
        SourceTg0T1 = 51, SourceTg0Wdt = 52, SourceTg1T0 = 53, SourceTg1T1 = 54, SourceTg1Wdt = 55,
        SourceSystimerT0 = 57, SourceDmaIn0 = 66, SourceDmaOut0 = 71, SourceRsa = 76, SourceAes = 77, SourceSha = 78,
        SourceFromCpu0 = 79, SourceUsbSerialJtag = 96;

    sealed record Entry(uint Block, string Name, IEspDevice Device, int[] Sources, uint Low = 0, uint High = 0xFFF);

    public readonly Uart[] Uart = [new(), new(), new()];
    public readonly UsbSerialJtag UsbSerialJtag = new(CpuHz);
    public readonly Systimer Systimer = new();
    public readonly TimerGroup[] TimerGroup = [new(), new() { WatchdogResetCauses = (17, 8) }];
    public readonly InterruptMatrix InterruptMatrix = new();
    public readonly Gpio Gpio = new();
    public readonly RtcControl Rtc;
    public readonly Efuse Efuse;
    public readonly SystemRegisters System = new();
    public readonly Extmem Extmem = new();
    public readonly RegRam IoMux = new();
    public readonly SpiMemory Spi0 = new(false);
    public readonly SpiMemory Spi1 = new(true);
    public readonly Sha Sha = new();
    public readonly I2cMaster I2cMaster = new();
    public readonly Wdev Wdev = new();
    public readonly WifiMac WifiMac = new();
    public readonly FrontEnd FrontEnd = new();
    public readonly Rmt Rmt = new();
    public readonly GpSpi[] GpSpi = [new(), new()];
    public readonly Gdma Gdma = new();
    public readonly I2c[] I2c = [new(), new()];
    public readonly Ledc Ledc = new();
    public readonly Pcnt Pcnt = new();
    public readonly I2s[] I2s = [new(), new()];
    public readonly Mcpwm[] Mcpwm = [new(0), new(1)];
    public readonly Aes Aes = new();
    public readonly Rsa Rsa = new();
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
    readonly IEspDevice[][] clocked;
    readonly Entry[] sources;
    readonly uint[] status = new uint[4];

    static readonly (ClockDomain Domain, ulong Divider)[] Clocks =
        [(ClockDomain.Systimer, 15), (ClockDomain.Apb, 3), (ClockDomain.RtcSlow, 1600), (ClockDomain.Cpu, 1)];
    ulong totalCycles;
    readonly ulong[] ticksDone = new ulong[Clocks.Length];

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
        Efuse = efuse ?? new Efuse(mac);
        Hmac = new Hmac(Efuse);
        DigitalSignature = new DigitalSignature(Hmac);
        UsbOtg = usbOtg ?? new UsbOtg();
        Rtc = rtc ?? new RtcControl();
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
            new(0x04, "GPIO", Gpio, [SourceGpio]),
            new(0x08, "RTC", Rtc, [SourceRtcCore]),
            new(0x07, "EFUSE", Efuse, []),
            new(0xC0, "SYSTEM", System, [SourceFromCpu0, SourceFromCpu0 + 1, SourceFromCpu0 + 2, SourceFromCpu0 + 3]),
            new(0xC4, "EXTMEM", Extmem, []),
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
            new(0x40, "APB_SARADC", DigitalAdc, []),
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
            Pcnt.Edge(Gpio, pin, level);
            Rmt.Edge(Gpio, pin, level);
            foreach (var unit in Mcpwm) unit.Edge(Gpio, pin, level);
            Rtc.PinChanged();
        };
        Rtc.PinLevel = Gpio.Level;
        DigitalAdc.PinVolts = pin => Rtc.PinVolts(pin);
        Rtc.RtcGpioDrive = Gpio.SetRtcDrive;
        Rtc.ReapplyRtcGpio();
        Rtc.I2cDevices = () => I2c[0].Devices;
        // GPIO_PINn: WAKEUP_ENABLE (bit 10) with a level interrupt type (bits 7 to 9: 4 low, 5 high).
        Rtc.PinWakeLevel = pin => 0 == (Gpio.PinConfig[pin] & (1u << 10)) ? null
            : ((Gpio.PinConfig[pin] >> 7) & 7) switch { 4 => false, 5 => true, _ => null };
        foreach (var group in TimerGroup) group.ResetRequested = Rtc.RequestReset;
        System.PeripheralReset0 = bits =>
        {
            if (0 != (bits & (1u << 8))) Uhci.ModuleReset();
        };
        clocked = Clocks.Select(c => entries.Where(e => c.Domain == e.Device.Clock).Select(e => e.Device).ToArray()).ToArray();
        sources = entries.Where(e => 0 < e.Sources.Length).ToArray();
    }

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

    public uint Read32(uint address)
    {
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (0xC2 == block) InterruptMatrix.Status = (uint[])SourceStatus().Clone();
        return Find(block, offset) is { } e ? e.Device.Read(offset) : Generic(block).Read(offset);
    }

    public void Write32(uint address, uint value)
    {
        if (0x6000_9004 <= address && 0x6000_90C4 >= address) Gpio.SetPad((int)((address - 0x6000_9004) / 4), value);
        uint block = (address - Base) >> 12, offset = address & 0xFFF;
        if (Find(block, offset) is { } e)
        {
            if (0 != (e.Device.Write(offset, value) & WriteEffect.SpiExecute)) SpiExecutePending = true;
        }
        else Generic(block).Set(offset, value);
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
        totalCycles += cycles;
        for (int d = 0; Clocks.Length > d; ++d)
        {
            ulong ticks = totalCycles / Clocks[d].Divider - ticksDone[d];
            if (0 == ticks) continue;
            ticksDone[d] += ticks;
            // In sleep only the RTC slow clock runs.
            if (Rtc.Sleeping && ClockDomain.RtcSlow != Clocks[d].Domain) continue;
            foreach (var device in clocked[d]) device.Tick(ticks);
        }
    }

    /// <summary>CPU cycles until the earliest device deadline, or null if no device has one.</summary>
    public ulong? CyclesUntilDeadline()
    {
        ulong? best = null;
        for (int d = 0; Clocks.Length > d; ++d)
        {
            if (Rtc.Sleeping && ClockDomain.RtcSlow != Clocks[d].Domain) continue;
            foreach (var device in clocked[d])
            {
                if (device.NextDeadline is not ulong ticks) continue;
                ulong cycles = (0 < ticks ? ticks - 1 : 0) * Clocks[d].Divider;
                best = null == best ? cycles : Math.Min(best.Value, cycles);
            }
        }
        return best;
    }
}
