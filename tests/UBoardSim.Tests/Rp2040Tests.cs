// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The RP2040 chip: its address map, flash interface, clocks, SIO, timer, and watchdog, and programs from pico-examples
/// booting through the boot ROM and boot2. The program tests need the boot ROM and the programs, which are not in this
/// repository: set UBOARDSIM_RP2040_ROM to the 16 KB boot ROM image (raspberrypi/pico-bootrom-rp2040, or the ROM read
/// from a board) and UBOARDSIM_RP2040_PROGRAMS to a folder of UF2 files built from raspberrypi/pico-examples for the
/// pico board (hello_serial, hello_multicore, multicore_fifo_irqs, hello_timer, hello_divider, hello_48MHz,
/// hello_gpio_irq, and blink). Without them those tests are skipped.
/// </summary>
public class Rp2040Tests
{
    const string RomVariable = "UBOARDSIM_RP2040_ROM";
    const string ProgramsVariable = "UBOARDSIM_RP2040_PROGRAMS";
    const ulong Millisecond = 1_000_000_000;

    static Rp2040Chip Boot(string program)
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? folder = Environment.GetEnvironmentVariable(ProgramsVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the boot ROM image.");
        string path = Path.Combine(folder ?? "", program + ".uf2");
        Assert.SkipUnless(File.Exists(path), $"{ProgramsVariable} does not name a folder with {program}.uf2.");
        var chip = new Rp2040Chip();
        Assert.True(0 < chip.LoadUf2(File.ReadAllBytes(path)));
        chip.LoadRom(File.ReadAllBytes(rom));
        return chip;
    }

    /// <summary>Runs until <paramref name="text"/> has appeared on UART0, or <paramref name="limitSeconds"/> pass;
    /// returns the time it appeared, in milliseconds.</summary>
    static double RunUntil(Rp2040Chip chip, string text, double limitSeconds)
    {
        ulong stop = chip.TimePicoseconds + (ulong)(limitSeconds * 1e12);
        while (chip.TimePicoseconds < stop)
        {
            chip.RunRound();
            if (chip.Console.ToString().Contains(text)) return (double)chip.TimePicoseconds / Millisecond;
        }
        Assert.Fail($"\"{text}\" did not appear in {limitSeconds} s; UART0: {chip.Console}");
        return 0;
    }

    [Fact(DisplayName = "RP2040: rp_rtc sees the RTC's synchronization delays, its immediate first second, leap years, and its latched alarm interrupt as a Pico does")]
    public void RpRtc()
    {
        var chip = Boot("rp_rtc");
        RunUntil(chip, "done", 30);
        string console = chip.Console.ToString();
        // tools/measurements/rp_rtc/measured_rp2040.txt has the Pico's printout.
        int Cycles(string pattern) => int.Parse(System.Text.RegularExpressions.Regex.Match(console, pattern).Groups[1].Value);
        // One clk_rtc cycle is 2667 cycles of clk_sys: the Pico took 2.5 cycles to show a LOAD in RTC_0 and 1.2 to 1.9
        // to the ACTIVE bits.
        // At least two clk_rtc periods (2667 cycles of clk_sys), less the tens of cycles the program's own flash fetches
        // shift its reading by.
        Assert.InRange(Cycles(@"LOAD to RTC_0 showing the time: (\d+) cycles"), 2600, 3 * 2667);
        Assert.InRange(Cycles(@"RTC_ENABLE to RTC_ACTIVE: (\d+) cycles"), 2600, 2 * 2667);
        Assert.InRange(Cycles(@"clearing RTC_ENABLE to RTC_ACTIVE clear: (\d+) cycles"), 2600, 2 * 2667);
        Assert.InRange(Cycles(@"MATCH_ENA to MATCH_ACTIVE: (\d+) cycles"), 2600, 2 * 2667);
        Assert.InRange(Cycles(@"clearing MATCH_ENA to MATCH_ACTIVE clear: (\d+) cycles"), 2600, 2 * 2667);
        Assert.InRange(Cycles(@"enable to first second: (\d+) us"), 0, 43);
        Assert.InRange(Cycles(@"second to second: (\d+) us"), 999_990, 1_000_010);
        Assert.Contains("loaded: 2024-02-28 dotw 3 23:59:58", console);
        Assert.Contains("after 23:59:59 on 2024-02-28: 2024-02-29 dotw 4 00:00:00", console);
        Assert.Contains("2024-02-28 23:59:59 + 1.5 s, FORCE_NOTLEAPYEAR: 2024-03-01 dotw 4 00:00:01", console);
        Assert.Contains("2100-02-28 23:59:59 + 1.5 s: 2100-02-29 dotw 1 00:00:01", console);
        Assert.Contains("2023-02-28 23:59:59 + 1.5 s: 2023-03-01 dotw 3 00:00:01", console);
        Assert.Contains("4095-12-31 23:59:59 + 1.5 s: 0000-01-01 dotw 0 00:00:01", console);
        Assert.Contains("2024-04-30 dotw 6 23:59:59 + 1.5 s: 2024-05-01 dotw 0 00:00:01", console);
        Assert.Contains("RTC_1 latch: RTC_0 0x02000000 RTC_1 0x007e860b; 1 s later RTC_1 alone 0x007e860b; then RTC_0 0x02000001 RTC_1 0x007e860b", console);
        Assert.Contains("INTR at 00:00:03 0", console);
        Assert.InRange(Cycles(@"second 5 to INTR: (\d+) us"), 0, 43);
        Assert.Contains("INTR raised for 3000000 us, falling at second 8", console);
        Assert.Contains("INTF set: INTR 1 INTS 1", console);
        Assert.Contains("CLKDIV_M1 = clk_rtc / 10 - 1, after 1 s: 2024-06-10 dotw 1 00:00:11", console);
    }

    [Fact(DisplayName = "RP2040: hello_rtc sets the RTC through pico-sdk, which waits for RTC_ACTIVE, and the time advances a second at once and then each second of clk_rtc")]
    public void HelloRtc()
    {
        var chip = Boot("hello_rtc");
        double start = RunUntil(chip, "Hello RTC!", 2);
        chip.RunSeconds(2.5);
        // datetime_to_str's form; the program prints the time every 100 ms after a carriage return.
        string console = chip.Console.ToString();
        string last = console[(console.LastIndexOf('\r') + 1)..].TrimEnd();
        // The first second comes at once, so 2.5 s later the time is 3 s on.
        Assert.Equal("Friday 5 June 15:45:03 2020", last);
        Assert.True(0 < start);
    }

    [Fact(DisplayName = "RP2040: rtc_alarm's alarm, set 5 RTC seconds ahead with pico-sdk's rtc_set_alarm, raises RTC_IRQ when the time matches, 4 s later")]
    public void RtcAlarm()
    {
        var chip = Boot("rtc_alarm");
        double start = RunUntil(chip, "RTC Alarm!", 2);
        double fired = RunUntil(chip, "Alarm Fired At Wednesday 13 January 11:20:05 2020", 8);
        // The first second comes as the clock starts (tools/measurements/rp_rtc), so 11:20:05 arrives 4 s later.
        Assert.InRange(fired - start, 3990, 4010);
    }

    [Fact(DisplayName = "RP2040: hello_serial boots through the ROM and boot2 at 125 MHz and prints once a second")]
    public void HelloSerial()
    {
        var chip = Boot("hello_serial");
        var lineTimes = new List<ulong>();
        chip.ConsoleWritten += b =>
        {
            if ('\n' == b) lineTimes.Add(chip.TimePicoseconds);
        };
        chip.RunSeconds(3.5);
        Assert.Equal(string.Concat(Enumerable.Repeat("Hello, world!\r\n", 4)), chip.Console.ToString());
        Assert.Equal(125_000_000ul, chip.Clocks.SysHz);
        Assert.Equal(12_000_000ul, chip.Clocks.RefHz);
        // printf waits until UART0 has sent the line (stdio_flush), 15 characters at 115200 baud (1.30 ms), before the
        // program sleeps for 1 s.
        for (int i = 1; lineTimes.Count > i; ++i)
            Assert.InRange((double)(lineTimes[i] - lineTimes[i - 1]) / Millisecond, 1001.2, 1001.4);
        // Core 1 waits in the boot ROM for core 0 to launch it.
        Assert.True(chip.Cores[1].Sleeping);
        Assert.True(Rp2040Bus.RomSize > chip.Cores[1].Pc);
    }

    [Fact(DisplayName = "RP2040: hello_multicore launches core 1 and the cores exchange a word through the FIFOs")]
    public void HelloMulticore()
    {
        var chip = Boot("hello_multicore");
        RunUntil(chip, "Its all gone well on core 1!", 1);
        RunUntil(chip, "It's all gone well on core 0!", 1);
        Assert.StartsWith("Hello, multicore!\r\n", chip.Console.ToString());
        Assert.True(Rp2040Chip.FlashBase <= chip.Cores[1].Pc);
    }

    [Fact(DisplayName = "RP2040: multicore_fifo_irqs passes words between the cores through FIFO interrupts")]
    public void MulticoreFifoInterrupts()
    {
        var chip = Boot("multicore_fifo_irqs");
        RunUntil(chip, "core 0 got 123, core 1 got 321!", 1);
    }

    [Fact(DisplayName = "RP2040: hello_timer's alarm and repeating timers fire on time")]
    public void HelloTimer()
    {
        var chip = Boot("hello_timer");
        double fired = RunUntil(chip, " fired!", 3);
        Assert.InRange(fired, 2000, 2020);
        RunUntil(chip, "Done\r\n", 15);
        string[] repeats = chip.Console.ToString().Split("\r\n").Where(line => line.StartsWith("Repeat at ")).ToArray();
        Assert.Equal(11, repeats.Length);
        long[] times = repeats.Select(line => long.Parse(line["Repeat at ".Length..])).ToArray();
        // A positive delay runs from the end of each callback, so the times creep by the callback's time, mostly the 19
        // characters of its line at 115200 baud (1.65 ms) that printf waits for; a negative one keeps a 500 ms period.
        for (int i = 1; 5 > i; ++i) Assert.InRange(times[i] - times[i - 1], 501_600, 501_800);
        for (int i = 6; 11 > i; ++i) Assert.Equal(500_000, times[i] - times[i - 1]);
        Assert.Contains("cancelled... 1", chip.Console.ToString());
    }

    [Fact(DisplayName = "RP2040: hello_divider's hardware divider results, with its state saved across an interrupt")]
    public void HelloDivider()
    {
        var chip = Boot("hello_divider");
        RunUntil(chip, "outer divide 123456 / -321 = -384", 1);
        string console = chip.Console.ToString();
        Assert.Contains("123456/-321 = -384 remainder 192", console);
        Assert.Contains("123456/321 = 384 remainder 192", console);
        Assert.Contains("inner 123 / 7 = 17", console);
    }

    [Fact(DisplayName = "RP2040: hello_48MHz's frequency counts before and after moving clk_sys to the USB PLL")]
    public void Hello48MHz()
    {
        var chip = Boot("hello_48MHz");
        RunUntil(chip, "Hello, 48MHz", 1);
        string console = chip.Console.ToString();
        Assert.Contains("pll_sys  = 125000kHz", console);
        Assert.Contains("pll_usb  = 48000kHz", console);
        Assert.Contains("clk_sys  = 48000kHz", console);
        Assert.Contains("clk_usb  = 48000kHz", console);
        Assert.Equal(48_000_000ul, chip.Clocks.SysHz);
    }

    [Fact(DisplayName = "RP2040: hello_gpio_irq reports the edges of a pin driven from outside")]
    public void HelloGpioIrq()
    {
        var chip = Boot("hello_gpio_irq");
        RunUntil(chip, "Hello GPIO IRQ\r\n", 1);
        // The program sets up the interrupt after printing.
        chip.RunSeconds(0.01);
        chip.Gpio.Drive(2, true);
        chip.RunSeconds(0.01);
        chip.Gpio.Drive(2, false);
        chip.RunSeconds(0.01);
        Assert.EndsWith("GPIO 2 EDGE_RISE\r\nGPIO 2 EDGE_FALL\r\n", chip.Console.ToString());
    }

    [Fact(DisplayName = "RP2040: blink toggles the LED pin (GPIO 25) every 250 ms")]
    public void Blink()
    {
        var chip = Boot("blink");
        var changes = new List<(ulong Time, bool Level)>();
        chip.Gpio.PinChanged = (pin, level) =>
        {
            if (25 == pin) changes.Add((chip.TimePicoseconds, level));
        };
        chip.RunSeconds(1.2);
        Assert.True(4 <= changes.Count, $"{changes.Count} changes");
        for (int i = 1; changes.Count > i; ++i)
        {
            Assert.NotEqual(changes[i - 1].Level, changes[i].Level);
            Assert.InRange((double)(changes[i].Time - changes[i - 1].Time) / Millisecond, 249.9, 250.1);
        }
    }

    [Fact(DisplayName = "RP2040: striped SRAM, the bank aliases, atomic register aliases, and narrow peripheral writes")]
    public void AddressMap()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        // Striped: consecutive words go to banks 0, 1, 2, 3; the non-striped alias shows each bank in turn.
        bus.Write32(0, 0x2000_0004, 0x1111_1111);
        bus.Write32(0, 0x2000_0010, 0x2222_2222);
        Assert.Equal(0x1111_1111u, bus.Read32(0, 0x2101_0000));
        Assert.Equal(0x2222_2222u, bus.Read32(0, 0x2100_0004));
        // Atomic aliases on a peripheral register (timer INTE at 0x40054038).
        bus.Write32(0, 0x4005_4038, 0x1);
        bus.Write32(0, 0x4005_6038, 0x6);       // set
        bus.Write32(0, 0x4005_7038, 0x2);       // clear
        bus.Write32(0, 0x4005_5038, 0x9);       // XOR
        Assert.Equal(0xCu, bus.Read32(0, 0x4005_4038));
        // An 8-bit write reaches every lane of the word: SIO's GPIO_OUT_SET with 0x01 sets pins 0, 8, 16, and 24.
        chip.Bus.Write8(0, 0xD000_0014, 0x01);
        Assert.Equal(0x0101_0101u, chip.Gpio.SioOut);
        // Each core reads its own CPUID.
        Assert.Equal(0u, bus.Read32(0, 0xD000_0000));
        Assert.Equal(1u, bus.Read32(1, 0xD000_0000));
        Assert.Throws<UBoardSim.Arm.ArmBusException>(() => bus.Read32(0, 0x3000_0000));
    }

    /// <summary>A boot ROM image: core 1 parks; core 0 sets the watchdog tick to 6 cycles of clk_ref, starts SysTick
    /// with a reload of 0xFFFFFF and the CSR value the test leaves at 0x20000108, stores SYST_CALIB at 0x20000104, and
    /// then stores SYST_CVR at 0x20000100 in a loop of LDR, STR, NOP, and B (7 cycles, so rounds end mid-instruction).
    /// </summary>
    static byte[] SysTickRom()
    {
        uint[] words =
        [
            0x20001000, 0x00000009, 0x6800480A, 0xD1102800, 0x490A4809, 0x480A6001, 0x6041490A, 0x60812100, 0x68994B09,
            0x68C26001, 0x6882605A, 0x46C0601A, 0xE7FEE7FB, 0xD0000000, 0x4005802C, 0x00000206, 0xE000E010, 0x00FFFFFF,
            0x20000100,
        ];
        return words.SelectMany(BitConverter.GetBytes).ToArray();
    }

    [Theory(DisplayName = "RP2040: SysTick counts the processor clock in step with the chip's time, its reference clock is the watchdog tick, and SYST_CALIB reads 0x270F")]
    [InlineData(5u)]
    [InlineData(1u)]
    public void SysTickClocks(uint control)
    {
        var chip = new Rp2040Chip();
        chip.LoadRom(SysTickRom());
        chip.Bus.Write32(0, 0x2000_0108, control);
        chip.RunSeconds(0.0005);
        uint startCount = chip.Bus.Read32(0, 0x2000_0100);
        ulong startTime = chip.TimePicoseconds;
        chip.RunSeconds(0.002);
        uint counted = (startCount - chip.Bus.Read32(0, 0x2000_0100)) & 0xFF_FFFF;
        UInt128 elapsed = chip.TimePicoseconds - startTime;
        Assert.Equal(0x270Fu, chip.Bus.Read32(0, 0x2000_0104));
        if (0 != (control & 4))
        {
            // The processor clock: within the loop's 7 cycles of clk_sys's count over the same time.
            double expected = (double)(elapsed * chip.Clocks.SysHz / 1_000_000_000_000);
            Assert.InRange(counted, expected - 7, expected + 7);
        }
        else
        {
            // The reference: one count per watchdog tick, 6 cycles of clk_ref.
            double expected = (double)(elapsed * chip.Clocks.RefHz / 1_000_000_000_000) / 6;
            Assert.InRange(counted, expected - 2, expected + 2);
        }
    }

    [Fact(DisplayName = "RP2040: SYSCFG, PADS_QSPI, and IO_QSPI start at pico-sdk's reset values")]
    public void ResetValues()
    {
        var bus = new Rp2040Chip().Bus;
        Assert.Equal(0x1000_0000u, bus.Read32(0, 0x4000_4008));     // PROC_CONFIG: PROC1_DAP_INSTID 1, neither halted
        Assert.Equal(0x66u, bus.Read32(0, 0x4000_4014));            // DBGFORCE
        Assert.Equal(0x56u, bus.Read32(0, 0x4002_0004));            // GPIO_QSPI_SCLK
        for (uint sd = 0; 4 > sd; ++sd) Assert.Equal(0x52u, bus.Read32(0, 0x4002_0008 + 4 * sd));
        Assert.Equal(0x5Au, bus.Read32(0, 0x4002_0018));            // GPIO_QSPI_SS
        for (uint pin = 0; 6 > pin; ++pin) Assert.Equal(0x1Fu, bus.Read32(0, 0x4001_8004 + 8 * pin));
    }

    [Fact(DisplayName = "RP2040: the SSI reaches the flash: JEDEC ID, read, write enable, program, erase, and status")]
    public void FlashThroughSsi()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        ulong now = 0;
        chip.Flash.TimePicoseconds = () => now;
        byte[] Command(params byte[] bytes)
        {
            bus.Write32(0, 0x4001_800C, 2u << 8);    // CS low
            var result = bytes.Select(b =>
            {
                bus.Write32(0, 0x1800_0060, b);
                return (byte)bus.Read32(0, 0x1800_0060);
            }).ToArray();
            bus.Write32(0, 0x4001_800C, 3u << 8);    // CS high
            return result;
        }
        bus.Write32(0, 0x1800_0000, 7u << 16);       // 8-bit frames, TX and RX
        bus.Write32(0, 0x1800_0008, 1);
        Assert.Equal([0xEF, 0x40, 0x15], Command(0x9F, 0, 0, 0)[1..]);
        Command(0x06);
        Assert.Equal(0x02, Command(0x05, 0)[1]);     // WEL
        Command(0x02, 0x00, 0x10, 0x00, 0x12, 0x34);
        Assert.Equal(0x03, Command(0x05, 0)[1]);     // BUSY and WEL while the page programs
        Assert.Equal(0xFF, Command(0x9F, 0, 0, 0)[1]); // other commands are ignored while BUSY
        now += 368_000_000;
        Assert.Equal(0x03, Command(0x05, 0)[1]);
        now += 1_000_000;
        Assert.Equal(0x00, Command(0x05, 0)[1]);     // done 369 us later; WEL clears
        Assert.Equal([0x12, 0x34, 0xFF], Command(0x03, 0x00, 0x10, 0x00, 0, 0, 0)[4..]);
        Assert.Equal(0x12, bus.Read8(0, 0x1000_1000));
        Command(0x06);
        Command(0x20, 0x00, 0x10, 0x00);
        Assert.Equal(0xFF, bus.Read8(0, 0x1000_1000));
        Assert.Equal(0x03, Command(0x05, 0)[1]);
        now += 31_645_000_000;                       // a sector erase takes 31.645 ms
        Assert.Equal(0x00, Command(0x05, 0)[1]);
        // Without write enable a program does nothing.
        Command(0x02, 0x00, 0x20, 0x00, 0x00);
        Assert.Equal(0xFF, bus.Read8(0, 0x1000_2000));
    }

    [Fact(DisplayName = "RP2040: SIO divider, spinlocks, and FIFOs")]
    public void Sio()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        ulong cycle = 100;
        bus.Sio.CoreCycles = _ => cycle;
        bus.Write32(0, 0xD000_0068, unchecked((uint)-7));    // SDIVIDEND
        bus.Write32(0, 0xD000_006C, 2);                      // SDIVISOR
        Assert.Equal(2u, bus.Read32(0, 0xD000_0078));        // DIRTY, not yet READY
        cycle += 9;
        Assert.Equal(3u, bus.Read32(0, 0xD000_0078));        // READY, DIRTY
        Assert.Equal(unchecked((uint)-1), bus.Read32(0, 0xD000_0074));
        Assert.Equal(unchecked((uint)-3), bus.Read32(0, 0xD000_0070));
        Assert.Equal(1u, bus.Read32(0, 0xD000_0078));
        // Core 1's divider is its own.
        Assert.Equal(0u, bus.Read32(1, 0xD000_0070));
        // A spinlock: the first read claims it, the next finds it taken, a write frees it.
        Assert.Equal(1u << 5, bus.Read32(0, 0xD000_0114));
        Assert.Equal(0u, bus.Read32(1, 0xD000_0114));
        Assert.Equal(1u << 5, bus.Read32(0, 0xD000_005C));
        bus.Write32(1, 0xD000_0114, 0);
        Assert.Equal(1u << 5, bus.Read32(1, 0xD000_0114));
        // FIFO from core 0 to core 1, and an underflow flag on core 0's empty one.
        bus.Write32(0, 0xD000_0054, 0xABCD);
        Assert.Equal(3u, bus.Read32(1, 0xD000_0050) & 3);   // VLD, RDY
        Assert.True(chip.Bus.Sio.Interrupt(1));
        Assert.Equal(0xABCDu, bus.Read32(1, 0xD000_0058));
        bus.Read32(0, 0xD000_0058);
        Assert.Equal(8u, bus.Read32(0, 0xD000_0050) & 8);   // ROE
    }

    /// <summary>Places Thumb <paramref name="code"/> at 0x20000000 for core 0, with its registers r0 to r7 set from
    /// <paramref name="registers"/>, and parks core 1 in a loop in SCRATCH_X, where its fetches
    /// do not hold core 0's back.</summary>
    static void LoadCode(Rp2040Chip chip, ushort[] code, params uint[] registers)
    {
        for (int i = 0; code.Length > i; ++i) chip.Bus.Write16(0, 0x2000_0000 + 2 * (uint)i, code[i]);
        chip.Bus.Write16(0, 0x2004_0000, 0xE7FE);                               // b .
        for (int i = 0; registers.Length > i; ++i) chip.Cores[0].SetRegister(i, registers[i]);
        chip.Cores[0].SetRegister(15, 0x2000_0000);
        chip.Cores[1].SetRegister(15, 0x2004_0000);
    }

    const ushort Nop = 0xBF00, Loop = 0xE7FE;

    /// <summary>The count of the RP2040 audit's PIO program: core 0 enables a state machine that counts down X until
    /// its JMP pin (GPIO 6) reads 1, then sets GPIO 6 through SIO 22 cycles later.</summary>
    static uint PioCountUntilPin(bool bypass)
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        const uint pio = 0x5020_0000, sm0 = pio + 0xC8;
        // 0: mov x, ~null; 1: jmp pin 3; 2: jmp x-- 1; 3: mov isr, x; 4: push block; 5: jmp 5
        bus.Write32(0, 0x4000_F000, 1u << 10);                                  // RESETS: take PIO0 out of reset
        ushort[] program = [0xA02B, 0x00C3, 0x0041, 0xA0C1, 0x8020, 0x0005];
        for (int i = 0; program.Length > i; ++i) bus.Write32(0, pio + 0x48 + 4 * (uint)i, program[i]);
        bus.Write32(0, sm0 + 0x04, 6u << 24 | 0x1Fu << 12);                    // EXECCTRL: JMP_PIN 6
        bus.Write32(0, sm0 + 0x10, 0x0000);                                     // jmp 0
        if (bypass) bus.Write32(0, pio + 0x38, 1u << 6);                        // INPUT_SYNC_BYPASS
        bus.Write32(0, 0x4001_4034, 5);                                         // GPIO6_CTRL: SIO
        bus.Write32(0, 0xD000_0024, 1u << 6);                                   // GPIO_OE_SET
        // str r0, [r1]; 20 nops; str r2, [r3]; b .
        var code = new List<ushort> { 0x6008 };
        code.AddRange(Enumerable.Repeat(Nop, 20));
        code.AddRange([0x601A, Loop]);
        LoadCode(chip, [.. code], 1, pio, 1u << 6, 0xD000_0014);
        for (int round = 0; 4 > round; ++round) chip.RunRound();
        Assert.Equal(1u, (bus.Read32(0, pio + 0x0C) >> 4) & 0xF);              // FLEVEL: one word in RX FIFO 0
        return ~bus.Read32(0, pio + 0x20);
    }

    [Fact(DisplayName = "RP2040: PIO sees a core's CTRL and GPIO_OUT_SET writes in the cycles they take effect, through the 2-cycle input synchronizer unless INPUT_SYNC_BYPASS is set")]
    public void PioInputSynchronizer()
    {
        // Measured on a Raspberry Pi Pico: 11 counts synchronized, 10 bypassed (2 PIO cycles each).
        Assert.Equal(11u, PioCountUntilPin(false));
        Assert.Equal(10u, PioCountUntilPin(true));
    }

    [Fact(DisplayName = "RP2040: SIO GPIO_IN reads an output set through GPIO_OUT_SET 2 cycles late unless SYSCFG PROC_IN_SYNC_BYPASS is set")]
    public void SioInputSynchronizer()
    {
        // Measured on a Raspberry Pi Pico, with n NOPs between the store and the load: n = 0 to 5 read 0 0 1 1 1 1
        // synchronized, and 1 for every n bypassed.
        foreach (bool bypass in new[] { false, true })
            for (int n = 0; 6 > n; ++n)
            {
                var chip = new Rp2040Chip();
                var bus = chip.Bus;
                bus.Write32(0, 0x4001_4034, 5);                                 // GPIO6_CTRL: SIO
                bus.Write32(0, 0xD000_0024, 1u << 6);                           // GPIO_OE_SET
                if (bypass) bus.Write32(0, 0x4000_400C, 1u << 6);               // PROC_IN_SYNC_BYPASS
                // str r0, [r1] (GPIO_OUT_SET); n nops; ldr r4, [r2] (GPIO_IN); b .
                var code = new List<ushort> { 0x6008 };
                code.AddRange(Enumerable.Repeat(Nop, n));
                code.AddRange([0x6814, Loop]);
                LoadCode(chip, [.. code], 1u << 6, 0xD000_0014, 0xD000_0004);
                chip.RunRound();
                Assert.Equal(bypass || 2 <= n, 0 != (chip.Cores[0].GetRegister(4) & (1u << 6)));
            }
    }

    [Fact(DisplayName = "RP2040: a watchdog reset restarts the cores, keeping SRAM and the scratch registers")]
    public void WatchdogReset()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the boot ROM image.");
        var chip = new Rp2040Chip();
        chip.LoadRom(File.ReadAllBytes(rom));
        chip.Bus.Write32(0, 0x2000_1000, 0x5555_AAAA);
        chip.Bus.Write32(0, 0x4005_801C, 0x1234);            // SCRATCH4
        chip.Bus.Write32(0, 0x4005_8000, 1u << 31);          // CTRL TRIGGER
        chip.RunRound();
        Assert.Equal(2, chip.ResetCount);
        Assert.Equal(0x5555_AAAAu, chip.Bus.Read32(0, 0x2000_1000));
        Assert.Equal(0x1234u, chip.Bus.Read32(0, 0x4005_801C));
        Assert.Equal(2u, chip.Bus.Read32(0, 0x4005_8008));   // REASON: forced
    }
}
