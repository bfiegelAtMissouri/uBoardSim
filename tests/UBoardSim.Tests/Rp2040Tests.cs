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
        for (int i = 1; lineTimes.Count > i; ++i)
            Assert.InRange((double)(lineTimes[i] - lineTimes[i - 1]) / Millisecond, 999.9, 1000.1);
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
        // A positive delay runs from the end of each callback, so the times creep; a negative one keeps a 500 ms period.
        for (int i = 1; 5 > i; ++i) Assert.InRange(times[i] - times[i - 1], 500_000, 500_100);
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
        Assert.Equal(0x00, Command(0x05, 0)[1]);
        Assert.Equal([0x12, 0x34, 0xFF], Command(0x03, 0x00, 0x10, 0x00, 0, 0, 0)[4..]);
        Assert.Equal(0x12, bus.Read8(0, 0x1000_1000));
        Command(0x06);
        Command(0x20, 0x00, 0x10, 0x00);
        Assert.Equal(0xFF, bus.Read8(0, 0x1000_1000));
        // Without write enable a program does nothing.
        Command(0x02, 0x00, 0x20, 0x00, 0x00);
        Assert.Equal(0xFF, bus.Read8(0, 0x1000_2000));
    }

    [Fact(DisplayName = "RP2040: SIO divider, spinlocks, and FIFOs")]
    public void Sio()
    {
        var chip = new Rp2040Chip();
        var bus = chip.Bus;
        bus.Write32(0, 0xD000_0068, unchecked((uint)-7));    // SDIVIDEND
        bus.Write32(0, 0xD000_006C, 2);                      // SDIVISOR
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
