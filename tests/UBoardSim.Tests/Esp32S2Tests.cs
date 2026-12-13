// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Components;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-S2 chip: its memory map and cache MMU, its CPU clock selection, the ESP32-S3 peripheral models reached at
/// the S2's register offsets, its system timer, and ESP-IDF's hello_world booting from the mask ROM. The boot test
/// needs Espressif's ROM ELF file and the firmware, which are not in this repository: set UBOARDSIM_ESP32S2_ROM_ELF to
/// esp32s2_rev0_rom.elf (espressif/esp-rom-elfs) and UBOARDSIM_ESP32S2_HELLO to a folder that holds bootloader.bin,
/// partition-table.bin, and hello_world.bin, built from ESP-IDF's examples/get-started/hello_world for the esp32s2
/// target. Without them it is skipped. The USB console test also needs UBOARDSIM_ESP32S2_CIRCUITPYTHON, naming
/// CircuitPython's firmware.bin for the lolin_s2_mini board (an ESP32-S2FN4R2: 4 MB of flash and 2 MB of PSRAM), and
/// the status NeoPixel test UBOARDSIM_ESP32S2_DEVKITC_CIRCUITPYTHON, naming its firmware.bin for the
/// espressif_esp32s2_devkitc_1_n4 board.
/// </summary>
public class Esp32S2Tests
{
    const string RomVariable = "UBOARDSIM_ESP32S2_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32S2_HELLO";
    const string CircuitPythonVariable = "UBOARDSIM_ESP32S2_CIRCUITPYTHON";
    const string DevKitCircuitPythonVariable = "UBOARDSIM_ESP32S2_DEVKITC_CIRCUITPYTHON";
    const string PeripheralsVariable = "UBOARDSIM_ESP32S2_PERIPHERALS";

    [Fact(DisplayName = "ESP32-S2: through ESP-IDF's drivers, I2C0 reads a BME280's chip ID and finds no device at 0x50, SPI2 exchanges bytes through its buffer words and its DMA, the RMT sends 30 pixels by refilling its memory, LEDC drives 5 kHz from the APB clock and 100 Hz from REF_TICK, I2S0 sends Philips frames by DMA, and the one-shot ADC reads 1.5 V as a 13-bit code that line-fitting calibration turns back into 1500 mV")]
    public void EspIdfPeripherals()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? path = Environment.GetEnvironmentVariable(PeripheralsVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != path && File.Exists(path), $"{PeripheralsVariable} does not name the program's flasher_args.json.");
        var plan = FlashLoader.FromFile(path, EspChip.Esp32S2, 4 << 20);
        var chip = new Esp32S2(4 << 20, 0);
        chip.LoadRom(File.ReadAllBytes(rom));
        foreach (var part in plan.Parts) chip.LoadFlash(part.Offset, part.Data);
        chip.SetVoltage(3, 1.5);
        var frames = new List<bool[]>();
        var i2sFrames = new List<UBoardSim.Esp32.Classic.I2sFrame>();
        void Connect()
        {
            var peripherals = chip.Bus.Peripherals;
            peripherals.I2c[0].Devices.Add(new Bme280(0x76));
            peripherals.Spi[0].Device = sent => sent.Select(b => (byte)~b).ToArray();
            peripherals.Rmt.FrameSent = (_, bits) => frames.Add(bits);
            peripherals.I2s0.FrameSent = frame => i2sFrames.Add(frame);
        }
        Connect();
        chip.Rebooted += Connect;
        for (double t = 0; 4 > t && !chip.Console.ToString().Contains("done"); t += 0.1) chip.RunSeconds(0.1);
        // The I2S DMA ring sends the queued samples after the buffers ahead of them.
        chip.RunSeconds(0.5);
        string console = chip.Console.ToString();
        // ESP_ERR_NOT_FOUND is 0x105 (261).
        Assert.Contains("i2c probe 0x76 0 0x50 261", console);
        Assert.Contains("i2c id 0 0x60", console);
        Assert.Contains("spi 4 bytes 0 right 4", console);
        Assert.Contains("spi 200 bytes 0 right 200", console);
        Assert.Contains("rmt 0", console);
        Assert.Contains("ledc timers 0 0", console);
        Assert.Contains("ledc channels 0 0", console);
        // 1.5 V at 12 dB: 1500 * 6328 / 2000 is about 4746, above any 12-bit code; the calibration (version 2 in the
        // eFuse) gives 1500 mV back.
        var adc = System.Text.RegularExpressions.Regex.Match(console, @"adc 0 raw (\d+) cali 0 mv (\d+)");
        Assert.True(adc.Success, console);
        Assert.InRange(int.Parse(adc.Groups[1].Value), 4740, 4750);
        Assert.Equal("1500", adc.Groups[2].Value);
        Assert.Contains("done", console);
        var gpio = chip.Bus.Peripherals.Gpio;
        var (fastHz, fastDuty) = Assert.IsType<(double, int)>(chip.Bus.Peripherals.Ledc.Output(gpio, 17));
        Assert.InRange(fastHz, 4999, 5001);
        Assert.Equal(16384, fastDuty);
        var (slowHz, slowDuty) = Assert.IsType<(double, int)>(chip.Bus.Peripherals.Ledc.Output(gpio, 16));
        Assert.InRange(slowHz, 99.9, 100.1);
        Assert.Equal(32768, slowDuty);
        // I2S: 1024 bytes written; Philips frames of two 16-bit slots carry the left and right samples one BCK period
        // after WS changes, most significant bit first.
        Assert.Contains("i2s 0 wrote 1024", console);
        Assert.Contains(i2sFrames, f => 32 == f.Length && 0x1234 == Slot(f, 1, 16) && 0x5678 >> 1 == Slot(f, 17, 15));
        static uint Slot(UBoardSim.Esp32.Classic.I2sFrame frame, int start, int bits)
        {
            uint value = 0;
            for (int k = 0; bits > k; ++k) value = (value << 1) | (frame.DataAt(start + k) ? 1u : 0);
            return value;
        }
        var frame = Assert.Single(frames);
        var expected = Enumerable.Range(0, 90).SelectMany(i => Enumerable.Range(0, 8).Select(b => 0 != ((3 * i) & (0x80 >> b))));
        Assert.Equal(expected, frame);
    }

    [Fact(DisplayName = "ESP32-S2: CircuitPython for the LOLIN S2 Mini enumerates over the USB-OTG controller and answers at its REPL on the USB serial port")]
    public void CircuitPythonUsbConsole() => RunCircuitPython(CircuitPythonVariable, 2 << 20, null);

    [Fact(DisplayName = "ESP32-S2: CircuitPython for the ESP32-S2-DevKitC-1 lights its status NeoPixel through the RMT and answers at its REPL over USB")]
    public void CircuitPythonStatusNeoPixel()
    {
        var frames = new List<bool[]>();
        RunCircuitPython(DevKitCircuitPythonVariable, 0, frames);
        Assert.NotEmpty(frames);
        Assert.All(frames, bits => Assert.Equal(24, bits.Length));
        // At the REPL the pixel is white: the same nonzero level in green, red, and blue.
        bool[] last = frames[^1];
        Assert.True(last.Any(b => b), "The last frame is dark.");
        Assert.Equal(last[..8], last[8..16]);
        Assert.Equal(last[..8], last[16..]);
    }

    /// <summary>Boots the CircuitPython image an environment variable names, opens its USB serial port, and checks
    /// its REPL; with <paramref name="frames"/>, collects the frames RMT channels send.</summary>
    static void RunCircuitPython(string variable, int psramSize, List<bool[]>? frames)
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? image = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{variable} does not name the firmware image.");
        var chip = new Esp32S2(4 << 20, psramSize);
        chip.LoadRom(File.ReadAllBytes(rom));
        chip.LoadFlash(0, File.ReadAllBytes(image));
        if (null != frames) chip.Bus.Peripherals.Rmt.FrameSent = (_, bits) => frames.Add(bits);
        var host = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        host.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        chip.PlugIn(host);

        bool RunUntil(Func<bool> condition, double seconds)
        {
            for (double t = 0; seconds > t; t += 0.05)
            {
                if (condition()) return true;
                chip.RunSeconds(0.05);
            }
            return condition();
        }

        Assert.True(RunUntil(() => host.Open, 10), "The serial port did not open: " + chip.Console);
        Assert.Contains((2, 2, 0), host.Interfaces.Select(f => (f.Class, f.Subclass, f.Protocol)));
        chip.RunSeconds(0.5);
        host.Type("\r");
        Assert.True(RunUntil(() => serial.ToString().Contains(">>> "), 3), "No REPL prompt: " + serial);
        Assert.Contains("Adafruit CircuitPython", serial.ToString());
        serial.Clear();
        host.Type("print(6*7)\r");
        Assert.True(RunUntil(() => serial.ToString().Contains("\r\n42\r\n"), 3), "No answer: " + serial);
    }

    [Fact(DisplayName = "ESP32-S2: I2C runs the S2's opcodes from its 16 command registers, and SPI2 exchanges its buffer words at W0 (0x98) when USR (bit 24) is set")]
    public void I2cAndSpiLayouts()
    {
        var peripherals = new Esp32S2Peripherals([0, 0, 0, 0, 0, 1]);
        const uint I2c0 = 0x3F41_3000, Spi2 = 0x3F42_4000;
        Assert.Equal(0xA0Bu, peripherals.Read32(I2c0 + 0x04));               // CTR at reset
        peripherals.I2c[0].Devices.Add(new Bme280(0x76));
        // RSTART, WRITE the address with ACK_CHECK_EN, WRITE 0xD0, RSTART, WRITE the read address, READ 1 with NACK,
        // STOP, in command registers 0 to 6 (the S2's opcodes in bits 11 to 13).
        uint[] commands = [0u << 11, 1u << 11 | 1u << 8 | 1, 1u << 11 | 1u << 8 | 1, 0u << 11, 1u << 11 | 1u << 8 | 1,
            2u << 11 | 1u << 10 | 1, 3u << 11];
        for (uint i = 0; commands.Length > i; ++i) peripherals.Write32(I2c0 + 0x58 + 4 * i, commands[i]);
        foreach (uint b in new uint[] { 0x76 << 1, 0xD0, 0x76 << 1 | 1 }) peripherals.Write32(I2c0 + 0x1C, b);
        peripherals.Write32(I2c0 + 0x00, 400);                                // SCL_LOW_PERIOD
        peripherals.Write32(I2c0 + 0x38, 400);                                // SCL_HIGH_PERIOD
        peripherals.Write32(I2c0 + 0x04, 0xA0B | 1u << 5);                    // TRANS_START
        peripherals.Tick(Esp32S2Peripherals.ReferenceHz / 100);
        Assert.Equal(I2c.TransComplete, peripherals.Read32(I2c0 + 0x20) & I2c.TransComplete);
        Assert.Equal(0x60u, peripherals.Read32(I2c0 + 0x1C));
        Assert.Equal(1u << 31, peripherals.Read32(I2c0 + 0x70) & 1u << 31);   // COMD6's DONE

        peripherals.Spi[0].Device = sent => sent.Select(b => (byte)(b + 1)).ToArray();
        peripherals.Write32(Spi2 + 0x18, 1u << 27 | 1u << 28 | 1);            // USER: MOSI, MISO, full duplex
        peripherals.Write32(Spi2 + 0x24, 31);                                  // MOSI_DLEN: 32 bits
        peripherals.Write32(Spi2 + 0x28, 31);
        peripherals.Write32(Spi2 + 0x98, 0x0403_0201);
        peripherals.Write32(Spi2 + 0x00, 1u << 24);
        Assert.Equal(0u, peripherals.Read32(Spi2 + 0x00) & 1u << 24);
        Assert.Equal(0x0504_0302u, peripherals.Read32(Spi2 + 0x98));
        Assert.Equal(1u << 4, peripherals.Read32(Spi2 + 0x30) & 1u << 4);    // SLAVE's TRANS_DONE
    }

    [Fact(DisplayName = "ESP32-S2: the RMT plays a channel's symbols at DIV_CNT ticks of the APB clock, raises TX_END at the end marker, and reports the WS2812 bits")]
    public void RmtTransmits()
    {
        var peripherals = new Esp32S2Peripherals([0, 0, 0, 0, 0, 1]);
        const uint Rmt = 0x3F41_6000;
        bool[]? sent = null;
        peripherals.Rmt.FrameSent = (n, bits) => sent = 1 == n ? bits : null;
        Assert.Equal(0x3910_0002u, peripherals.Read32(Rmt + 0x18));         // CH1CONF0 at reset
        // Channel 1: a 1 (high 8, low 4), a 0 (high 4, low 8), then the end marker, at DIV_CNT 2 of the APB clock.
        peripherals.Write32(Rmt + 0x400 + 4 * 64, 8 | 0x8000 | 4u << 16);
        peripherals.Write32(Rmt + 0x400 + 4 * 65, 4 | 0x8000 | 8u << 16);
        peripherals.Write32(Rmt + 0x400 + 4 * 66, 0);
        peripherals.Write32(Rmt + 0x58, 1u << 3);                           // INT_ENA: CH1_TX_END
        peripherals.Write32(Rmt + 0x1C, 1u << 17 | 1);                      // REF_ALWAYS_ON, TX_START
        Assert.Equal(1u << 20, peripherals.Read32(Rmt + 0x34) & 7u << 20);  // CH1STATUS: sending
        ulong apbTick = Esp32S2Peripherals.ReferenceHz / peripherals.ApbHz;
        peripherals.Tick(47 * apbTick);
        Assert.Null(sent);
        peripherals.Tick(apbTick);
        Assert.Equal([true, false], sent);
        Assert.Equal(1u << 3, peripherals.Read32(Rmt + 0x50));
        Assert.True(0 != (peripherals.SourceStatus()[1] & (1u << (Esp32S2Peripherals.SourceRmt - 32))));
        peripherals.Write32(Rmt + 0x5C, 1u << 3);
        Assert.Equal(0u, peripherals.Read32(Rmt + 0x50));
    }

    [Fact(DisplayName = "ESP32-S2: hello_world boots from the mask ROM, counts down in seconds, and restarts")]
    public void HelloWorldBootsAndRestarts()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        var chip = new Esp32S2();
        chip.LoadRom(File.ReadAllBytes(rom));
        chip.LoadFlash(Esp32S2.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        chip.LoadFlash(Esp32S2.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        chip.LoadFlash(Esp32S2.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "hello_world.bin")));
        // The time (in reference ticks) at which each countdown line ends.
        var lineEnds = new List<ulong>();
        chip.ConsoleWritten += b =>
        {
            if ('\n' == b && chip.Console.ToString().TrimEnd().EndsWith("seconds...")) lineEnds.Add(chip.Cycles);
        };
        chip.RunSeconds(11.5);
        string console = chip.Console.ToString();
        Assert.StartsWith("ESP-ROM:esp32s2-rc4-20191025", console);
        Assert.Contains("rst:0x1 (POWERON),boot:0x8 (SPI_FAST_FLASH_BOOT)", console);
        Assert.Contains("cpu_start: cpu freq: 160000000 Hz", console);
        Assert.Contains("This is esp32s2 chip with 1 CPU core(s)", console);
        Assert.DoesNotContain("calibration fail", console);
        Assert.Contains("Restarting now.", console);
        Assert.Contains("rst:0xc (RTC_SW_CPU_RST),boot:0x8 (SPI_FAST_FLASH_BOOT)", console);
        Assert.Equal(1, chip.Resets);
        Assert.Equal(2, console.Split("Hello world!").Length - 1);
        // The countdown waits one second between lines, timed by the CPU's own cycle counter at 160 MHz.
        Assert.True(10 <= lineEnds.Count, $"{lineEnds.Count} countdown lines");
        for (int i = 1; 10 > i; ++i)
        {
            double seconds = (double)(lineEnds[i] - lineEnds[i - 1]) / Esp32S2Peripherals.ReferenceHz;
            Assert.InRange(seconds, 0.99, 1.01);
        }
    }

    [Fact(DisplayName = "ESP32-S2: the cache MMU maps flash pages into the instruction and data buses above the internal memories")]
    public void MmuMapsFlash()
    {
        var chip = new Esp32S2(flashSize: 1 << 20);
        var page = new byte[0x10000];
        page[0x1234] = 0x5A;
        page[0x1235] = 0xA5;
        chip.LoadFlash(0x30000, page);
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Read8(0x40081234));
        // IRAM0 page 8 (0x40080000) and DROM0 page 0 (0x3F000000, the third region's first entry) map flash page 3.
        chip.Bus.Write32(Esp32S2Bus.MmuTable + 8 * 4, Esp32S2Bus.MmuFlash | 3);
        chip.Bus.Write32(Esp32S2Bus.MmuTable + 128 * 4, Esp32S2Bus.MmuFlash | 3);
        Assert.Equal(0xA55Au, chip.Bus.Read16(0x40081234));
        Assert.Equal(0x5A, chip.Bus.Read8(0x3F001234));
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Write8(0x3F001234, 0));
        // Below 0x40080000 the instruction bus reaches the internal SRAM, which the data bus sees at 0x3FFB0000.
        chip.Bus.Write32(0x3FFB0010, 0x1234_5678);
        Assert.Equal(0x1234_5678u, chip.Bus.Read32(0x40020010));
        // Peripherals take only 32-bit accesses.
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Read8(0x3F400000));
    }

    [Fact(DisplayName = "ESP32-S2: the CPU clock follows SOC_CLK_SEL and CPUPERIOD_SEL, and time counts in CPU cycles at that clock")]
    public void CpuClockSelection()
    {
        var chip = new Esp32S2();
        var peripherals = chip.Bus.Peripherals;
        // SYSCLK_CONF: the crystal, PRE_DIV_CNT 0.
        chip.Bus.Write32(0x3F4C_008C, 0);
        Assert.Equal(40_000_000ul, peripherals.CpuHz);
        Assert.Equal(40_000_000ul, peripherals.ApbHz);
        // The PLL (SOC_CLK_SEL 1) with CPUPERIOD_SEL 1.
        chip.Bus.Write32(0x3F4C_008C, 1u << 10);
        chip.Bus.Write32(0x3F4C_0018, 1);
        Assert.Equal(160_000_000ul, peripherals.CpuHz);
        Assert.Equal(80_000_000ul, peripherals.ApbHz);
        // A turn of 64 instructions at 160 MHz takes 96 ticks of the 240 MHz reference clock.
        chip.Core.Pc = 0x4002_0000;
        for (uint i = 0; 64 > i; ++i) chip.Bus.Write32(0x4002_0000 + 3 * i, 0x0020F0);
        Assert.Equal(96ul, chip.RunRound());
    }

    [Fact(DisplayName = "ESP32-S2: the system timer counts 80 a microsecond on the PLL and fires an alarm set behind the counter")]
    public void SystimerCountsAndAlarms()
    {
        var systimer = new Esp32S2Systimer();
        IEspDevice device = systimer;
        device.Tick(80);                               // 1 us of the 80 MHz APB clock, PLL_STEP 1
        systimer.Write(0x38, 1u << 31);                // UPDATE latches the counter
        Assert.Equal(80u, systimer.Read(0x40));
        systimer.OnPll = () => false;                  // on the crystal, XTAL_STEP (80 at reset) a clock
        device.Tick(1);
        systimer.Write(0x38, 1u << 31);
        Assert.Equal(160u, systimer.Read(0x40));
        systimer.Write(0x44, 1);                       // interrupt enable
        systimer.Write(0x18, 100);                     // target 0 at 100, behind the counter
        systimer.Write(0x2C, 1u << 31);                // WORK_EN
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(1);
        Assert.Equal(1ul, device.InterruptSources);
        systimer.Write(0x4C, 1);
        Assert.Equal(0ul, device.InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S2: the UART and timer group registers sit at the S2's offsets on both peripheral buses, and a timer interrupt reaches its CPU line")]
    public void PeripheralsAtS2Offsets()
    {
        var chip = new Esp32S2();
        var peripherals = chip.Bus.Peripherals;
        // UART0's FIFO on PeriBus1 and PeriBus2.
        chip.Bus.Write32(0x3F40_0000, 'O');
        chip.Bus.Write32(0x6000_0000, 'K');
        Assert.Equal("OK"u8.ToArray(), peripherals.Uart[0].Transmitted.ToArray());
        // IDLE_CONF is at 0x44 on the S2 (0x48 on the S3).
        chip.Bus.Write32(0x3F40_0044, 0x1234);
        Assert.Equal(0x1234u, peripherals.Uart[0].Read(0x48));
        // Timer group 0, timer 0: enabled, counting up, divider 2, alarm on; alarm at 10. INT_ENA_TIMERS is at 0x98.
        chip.Bus.Write32(0x3F41_F000, (1u << 31) | (1u << 30) | (2u << 13) | (1u << 10));
        chip.Bus.Write32(0x3F41_F010, 10);
        chip.Bus.Write32(0x3F41_F098, 1);
        // Interrupt matrix: source 15 (TG0_T0_LEVEL) to CPU interrupt 9.
        chip.Bus.Write32(0x3F4C_2000 + 15 * 4, 9);
        Assert.Equal(0u, peripherals.CpuLines() & (1u << 9));
        // On the PLL the APB clock is 80 MHz: 3 reference ticks an APB tick. 19 ticks count 9; the 20th reaches 10.
        chip.Bus.Write32(0x3F4C_008C, 1u << 10);
        peripherals.Tick(19 * 3);
        Assert.Equal(0u, peripherals.CpuLines() & (1u << 9));
        peripherals.Tick(3);
        Assert.Equal(1u << 9, peripherals.CpuLines() & (1u << 9));
        Assert.Equal(1u, chip.Bus.Read32(0x3F41_F0A0) & 1);    // INT_ST_TIMERS
        Assert.Equal(1u << 15, chip.Bus.Read32(0x3F4C_217C) & (1u << 15));   // INTR_STATUS_0
    }

    [Fact(DisplayName = "ESP32-S2: the RTC ADCs give 13-bit codes, saturating at 8191, and ESP-IDF's line-fitting calibration of a code gives the pin's voltage back")]
    public void AdcThirteenBitCodes()
    {
        var chip = new Esp32S2();
        // SENS_SAR_ATTEN1 (DR_REG_SENS_BASE + 0x14): channel 2 (GPIO3) at 12 dB; SENS_SAR_MEAS1_CTRL2 (+0x0C): EN_PAD
        // bit 2 (bit 21), then START (bit 17). DONE is bit 16 and DATA bits 0 to 15.
        chip.Bus.Write32(0x3F40_8814, 3u << 4);
        uint Measure(double volts)
        {
            chip.SetVoltage(3, volts);
            chip.Bus.Write32(0x3F40_880C, 1u << 21);
            chip.Bus.Write32(0x3F40_880C, 1u << 21 | 1u << 17);
            uint value = chip.Bus.Read32(0x3F40_880C);
            Assert.Equal(1u << 16, value & (1u << 16));
            return value & 0xFFFF;
        }
        uint code = Measure(1.5);
        Assert.InRange(code, 4096u, 8191u);
        Assert.InRange(Esp32S2SarAdc.Millivolts(code, 3, false), 1499, 1501);
        Assert.Equal(Esp32S2SarAdc.MaximumCode, Measure(3.3));
        Assert.Equal(0u, Measure(0));
        // ADC2 and the lower attenuations use their own calibration points: 600 mV is reading 6110 on ADC1 at 0 dB.
        Assert.InRange(Esp32S2SarAdc.Code(0.6, 0, false), 6105u, 6115u);
        Assert.InRange(Esp32S2SarAdc.Millivolts(Esp32S2SarAdc.Code(0.4, 1, true), 1, true), 399, 401);
    }

    [Fact(DisplayName = "ESP32-S2: the UART's receive threshold is CONF1 bits 0 to 8, apart from TXFIFO_EMPTY_THRHD from bit 9")]
    public void UartReceiveThresholdField()
    {
        var chip = new Esp32S2();
        var uart = chip.Bus.Peripherals.Uart[0];
        // RXFIFO_FULL_THRHD 2 and TXFIFO_EMPTY_THRHD 1 (bit 9), as ESP-IDF's uart_reg.h lays out CONF1 on the S2.
        chip.Bus.Write32(0x3F40_0024, 2u | 1u << 9);
        chip.Bus.Write32(0x3F40_000C, 1);                   // RXFIFO_FULL_INT_ENA
        uart.HostInput([0x41]);
        Assert.Equal(0u, chip.Bus.Read32(0x3F40_0008) & 1);
        uart.HostInput([0x42]);
        Assert.Equal(1u, chip.Bus.Read32(0x3F40_0008) & 1); // two bytes reach the threshold of 2, not 514
    }

    [Fact(DisplayName = "ESP32-S2: the SYSTEM and EXTMEM registers read their header reset values")]
    public void SystemAndExtmemResetValues()
    {
        var chip = new Esp32S2();
        // SYSTEM (ESP-IDF system_reg.h).
        Assert.Equal(0xCu, chip.Bus.Read32(0x3F4C_0004));          // ROM_CTRL_1
        Assert.Equal(0xC0u, chip.Bus.Read32(0x3F4C_0014));         // CPU_PERI_RST_EN
        Assert.Equal(1u, chip.Bus.Read32(0x3F4C_0068));            // RSA_PD_CTRL
        Assert.Equal(0x7FF0_0000u, chip.Bus.Read32(0x3F4C_0078));  // RTC_FASTMEM_CONFIG
        Assert.Equal(0x3F_FFFFu, chip.Bus.Read32(0x3F4C_0088));    // SRAM_CTRL_2
        Assert.Equal(1u, chip.Bus.Read32(0x3F4C_008C) & 0x3FF);    // SYSCLK_CONF: PRE_DIV_CNT 1, as before
        // EXTMEM (ESP-IDF extmem_reg.h).
        Assert.Equal(7u, chip.Bus.Read32(0x6180_0004));            // PRO_DCACHE_CTRL1: the buses shut
        Assert.Equal(0x8000u, chip.Bus.Read32(0x6180_007C));       // PRO_ICACHE_AUTOLOAD_SECTION1_SIZE
        Assert.Equal(3u, chip.Bus.Read32(0x6180_0134));            // CACHE_CONF_MISC
        Assert.Equal(0x100u, chip.Bus.Read32(0x6180_0040) & 0x100); // PRO_ICACHE_CTRL: INVALIDATE_ENA
    }
}
