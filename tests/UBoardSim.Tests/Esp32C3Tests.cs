// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-C3 chip: its memory map and cache MMU, its interrupt matrix and controller, its CSRs, its CPU clock
/// selection, the ESP32-S3 peripheral models at the C3's addresses, the XIAO ESP32C3 board, and ESP-IDF's hello_world
/// booting from the mask ROM. The boot tests need Espressif's ROM ELF file and firmware, which are not in this
/// repository: set UBOARDSIM_ESP32C3_ROM_ELF to esp32c3_rev3_rom.elf (espressif/esp-rom-elfs), UBOARDSIM_ESP32C3_HELLO
/// to a folder that holds bootloader.bin, partition-table.bin, and hello_world.bin, built from ESP-IDF's
/// examples/get-started/hello_world for the esp32c3 target, and UBOARDSIM_ESP32S3_HELLO to esp32sim's
/// web/wasm/fw/public, which also holds esp32sim's ESP32-C3 hello_world (c3-hello-bootloader.bin, c3-hello-ptable.bin,
/// and c3-hello_world.bin, ESP-IDF 5.5.4). Without them those tests are skipped.
/// </summary>
public class Esp32C3Tests
{
    const string RomVariable = "UBOARDSIM_ESP32C3_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32C3_HELLO";
    const string Esp32SimVariable = "UBOARDSIM_ESP32S3_HELLO";

    /// <summary>The start of SRAM1 on the instruction bus, where the tests put their programs.</summary>
    const uint Program = 0x4038_0000;

    /// <summary>A trap vector table, aligned to 256 bytes as mtvec requires.</summary>
    const uint Vectors = 0x4038_0200;

    static byte[] Rom()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        return File.ReadAllBytes(rom);
    }

    static void LoadProgram(Esp32C3 chip, uint address, params uint[] words)
    {
        for (int i = 0; words.Length > i; ++i) chip.Bus.Write32(address + 4 * (uint)i, words[i]);
        chip.Core.Pc = address;
    }

    [Fact(DisplayName = "ESP32-C3: hello_world boots from the mask ROM, counts down in seconds on UART0 and USB Serial/JTAG, and restarts")]
    public void HelloWorldBootsAndRestarts()
    {
        byte[] rom = Rom();
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        var chip = new Esp32C3();
        chip.LoadRom(rom);
        chip.LoadFlash(Esp32C3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        chip.LoadFlash(Esp32C3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        chip.LoadFlash(Esp32C3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "hello_world.bin")));
        // The time (in reference ticks) at which each countdown line ends.
        var lineEnds = new List<ulong>();
        chip.ConsoleWritten += b =>
        {
            if ('\n' == b && chip.Console.ToString().TrimEnd().EndsWith("seconds...")) lineEnds.Add(chip.Cycles);
        };
        // UART0 sends at 115200 baud, so each boot's log takes about 0.22 s before "Hello world!".
        chip.RunSeconds(12);
        string console = chip.Console.ToString();
        Assert.StartsWith("ESP-ROM:esp32c3-api1-20210207", console);
        Assert.Contains("rst:0x1 (POWERON),boot:0x8 (SPI_FAST_FLASH_BOOT)", console);
        Assert.Contains("boot: chip revision: v0.4", console);
        Assert.Contains("boot: efuse block revision: v1.3", console);
        Assert.Contains("cpu_start: cpu freq: 160000000 Hz", console);
        Assert.Contains("This is esp32c3 chip with 1 CPU core(s), WiFi/BLE, silicon revision v0.4", console);
        Assert.Contains("Restarting now.", console);
        Assert.Contains("rst:0xc (RTC_SW_CPU_RST),boot:0x8 (SPI_FAST_FLASH_BOOT)", console);
        Assert.Equal(1, chip.Resets);
        Assert.Equal(2, console.Split("Hello world!").Length - 1);
        // ESP-IDF's secondary console: the ROM and the program print the same text on USB Serial/JTAG, which sends it
        // in packets while UART0 sends a character at a time, so either may be ahead of the other.
        string usb = chip.UsbConsole.ToString();
        Assert.Contains("Hello world!", usb);
        Assert.True(console.StartsWith(usb, StringComparison.Ordinal) || usb.StartsWith(console, StringComparison.Ordinal));
        // The countdown waits one second between lines (vTaskDelay, timed by the system timer's tick interrupt). Each
        // line's end is when its last byte leaves UART0; the first line waits behind the chip information still in the
        // transmit FIFO, so the intervals are compared from the second on.
        Assert.True(10 <= lineEnds.Count, $"{lineEnds.Count} countdown lines");
        for (int i = 2; 10 > i; ++i)
        {
            double seconds = (double)(lineEnds[i] - lineEnds[i - 1]) / Esp32C3Peripherals.ReferenceHz;
            Assert.InRange(seconds, 0.99, 1.01);
        }
    }

    [Fact(DisplayName = "ESP32-C3: esp32sim's hello_world (ESP-IDF 5.5.4) prints its console as recorded")]
    public void Esp32SimHelloWorldBoots()
    {
        byte[] rom = Rom();
        string? folder = Environment.GetEnvironmentVariable(Esp32SimVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "c3-hello_world.bin")),
            $"{Esp32SimVariable} does not name the folder with c3-hello_world.bin.");
        var chip = new Esp32C3();
        chip.LoadRom(rom);
        chip.LoadFlash(Esp32C3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "c3-hello-bootloader.bin")));
        chip.LoadFlash(Esp32C3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "c3-hello-ptable.bin")));
        chip.LoadFlash(Esp32C3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "c3-hello_world.bin")));
        chip.RunSeconds(3);
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Esp32Golden", "hello-c3.console.txt"));
        // The log's millisecond timestamps are not compared: esp32sim sent each UART byte at once, and the simulator
        // takes a character time for each (87 us at 115200 baud), as the chip does.
        static string WithoutTimes(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\b([IWE]) \(\d+\)", "$1 (t)");
        Assert.Equal(WithoutTimes(expected), WithoutTimes(chip.Console.ToString()));
    }

    [Fact(DisplayName = "ESP32-C3: one MMU table maps flash pages into both cache buses; SRAM1 and ROM1 appear on both buses")]
    public void MemoryMap()
    {
        var chip = new Esp32C3(flashSize: 1 << 20);
        // The core starts at the ROM's _start.
        Assert.Equal(0x4000_0000u, chip.Core.Pc);
        var page = new byte[0x10000];
        page[0x1234] = 0x5A;
        page[0x1235] = 0xA5;
        chip.LoadFlash(0x30000, page);
        Assert.Throws<RiscVBusException>(() => chip.Bus.Read8(0x4201_1234));
        // Entry 1 maps flash page 3 at 0x42010000 on the instruction bus and 0x3C010000 on the data bus.
        chip.Bus.Write32(Esp32C3Bus.MmuTable + 1 * 4, 3);
        Assert.Equal(0xA55Au, chip.Bus.Read16(0x4201_1234));
        Assert.Equal(0x5A, chip.Bus.Read8(0x3C01_1234));
        Assert.Throws<RiscVBusException>(() => chip.Bus.Write8(0x3C01_1234, 0));
        // Bit 8 marks an entry invalid.
        chip.Bus.Write32(Esp32C3Bus.MmuTable + 1 * 4, Esp32C3Bus.MmuInvalid | 3);
        Assert.Throws<RiscVBusException>(() => chip.Bus.Read8(0x3C01_1234));
        // SRAM1 on the data bus is SRAM1 on the instruction bus; SRAM0 (0x4037C000) is on the instruction bus only.
        chip.Bus.Write32(0x3FC8_0010, 0x1234_5678);
        Assert.Equal(0x1234_5678u, chip.Bus.Read32(0x4038_0010));
        chip.Bus.Write32(0x4037_C000, 0xCAFE);
        Assert.Equal(0xCAFEu, chip.Bus.Read32(0x4037_C000));
        // ROM1 (0x40040000) is also at 0x3FF00000.
        chip.Bus.Load(0x4004_0000, [0x11, 0x22]);
        Assert.Equal(0x2211, chip.Bus.Read16(0x3FF0_0000));
        // The peripherals ignore byte writes outside the UART FIFOs, as on the XIAO ESP32C3, and take byte reads.
        chip.Bus.Write32(0x600C_0010, 0x1234_5678);
        chip.Bus.Write8(0x600C_0011, 0xAB);
        Assert.Equal(0x1234_5678u, chip.Bus.Read32(0x600C_0010));
        Assert.Equal(0x12, chip.Bus.Read8(0x600C_0013));
    }

    [Fact(DisplayName = "ESP32-C3: the interrupt controller offers enabled interrupts at or above the threshold, and the core takes the highest priority through its vector")]
    public void InterruptControllerPriorityAndThreshold()
    {
        var chip = new Esp32C3();
        var peripherals = chip.Bus.Peripherals;
        // FROM_CPU_INTR0 (source 50) to CPU interrupt 5 at priority 3, FROM_CPU_INTR1 (51) to 7 at priority 5.
        chip.Bus.Write32(0x600C_2000 + 50 * 4, 5);
        chip.Bus.Write32(0x600C_2000 + 51 * 4, 7);
        chip.Bus.Write32(0x600C_2114 + 5 * 4, 3);
        chip.Bus.Write32(0x600C_2114 + 7 * 4, 5);
        chip.Bus.Write32(0x600C_2104, 1u << 5 | 1u << 7);
        chip.Bus.Write32(0x600C_2194, 1);
        chip.Bus.Write32(0x600C_0028, 1);
        chip.Bus.Write32(0x600C_002C, 1);
        Assert.Equal(1u << 5 | 1u << 7, peripherals.CpuLines());
        Assert.Equal(1u << (50 - 32) | 1u << (51 - 32), chip.Bus.Read32(0x600C_20FC));
        Assert.Equal(7, peripherals.Interrupts.Select(1u << 5 | 1u << 7));
        // A threshold of 4 masks priority 3; one of 6 masks both.
        chip.Bus.Write32(0x600C_2194, 4);
        Assert.Equal(1u << 7, peripherals.CpuLines());
        chip.Bus.Write32(0x600C_2194, 6);
        Assert.Equal(0u, peripherals.CpuLines());
        // Equal priorities: the lower number first.
        chip.Bus.Write32(0x600C_2194, 1);
        chip.Bus.Write32(0x600C_2114 + 5 * 4, 5);
        Assert.Equal(5, peripherals.Interrupts.Select(peripherals.CpuLines()));
        // The core takes the interrupt at mtvec + 4 x 5 with mcause 0x80000005 once mstatus.MIE is set.
        Assert.True(chip.Core.TryWriteCsr(RiscVCpu.Mtvec, Vectors));
        for (uint n = 0; 32 > n; ++n) chip.Bus.Write32(Vectors + 4 * n, RiscVEncoder.J(0, 0));
        LoadProgram(chip, Program, RiscVEncoder.Csr(6, 0, RiscVCpu.Mstatus, 8), RiscVEncoder.Nop, RiscVEncoder.J(0, 0));
        chip.RunRound();
        Assert.Equal(Vectors + 4 * 5, chip.Core.Pc);
        Assert.True(chip.Core.TryReadCsr(RiscVCpu.Mcause, out uint cause));
        Assert.Equal(0x8000_0005u, cause);
    }

    [Fact(DisplayName = "ESP32-C3: an edge interrupt latches on the rising edge and stays pending until CPU_INT_CLEAR; a level interrupt follows its source")]
    public void EdgeAndLevelInterrupts()
    {
        var chip = new Esp32C3();
        var peripherals = chip.Bus.Peripherals;
        // FROM_CPU_INTR2 (source 52) to interrupt 9, edge; FROM_CPU_INTR3 (53) to interrupt 10, level.
        chip.Bus.Write32(0x600C_2000 + 52 * 4, 9);
        chip.Bus.Write32(0x600C_2000 + 53 * 4, 10);
        chip.Bus.Write32(0x600C_2108, 1u << 9);
        chip.Bus.Write32(0x600C_2114 + 9 * 4, 1);
        chip.Bus.Write32(0x600C_2114 + 10 * 4, 1);
        chip.Bus.Write32(0x600C_2104, 1u << 9 | 1u << 10);
        chip.Bus.Write32(0x600C_0030, 1);
        chip.Bus.Write32(0x600C_0034, 1);
        Assert.Equal(1u << 9 | 1u << 10, peripherals.CpuLines());
        chip.Bus.Write32(0x600C_0030, 0);
        chip.Bus.Write32(0x600C_0034, 0);
        Assert.Equal(1u << 9, peripherals.CpuLines());
        Assert.Equal(1u << 9, chip.Bus.Read32(0x600C_2110));
        chip.Bus.Write32(0x600C_210C, 1u << 9);
        Assert.Equal(0u, peripherals.CpuLines());
    }

    [Fact(DisplayName = "ESP32-C3: mpccr counts cycles outside WFI once enabled (also through 0x800 to 0x802), and the trigger and GPIO CSRs hold their values")]
    public void CustomCsrs()
    {
        var chip = new Esp32C3();
        var cpu = chip.Core;
        LoadProgram(chip, Program, Enumerable.Repeat(RiscVEncoder.Nop, 16).Append(RiscVEncoder.Wfi).ToArray());
        Assert.True(cpu.TryReadCsr(0x7E1, out uint mode));
        Assert.Equal(3u, mode);
        for (int i = 0; 4 > i; ++i) cpu.Step();
        Assert.True(cpu.TryReadCsr(0x7E2, out uint count));
        Assert.Equal(0u, count);
        // CYCLE through the alias the mask ROM uses.
        Assert.True(cpu.TryWriteCsr(0x800, 1));
        for (int i = 0; 10 > i; ++i) cpu.Step();
        Assert.True(cpu.TryReadCsr(0x7E2, out count));
        Assert.Equal(10u, count);
        Assert.True(cpu.TryReadCsr(0x802, out uint alias));
        Assert.Equal(count, alias);
        // The core reaches WFI and waits for a round: the count does not move while it waits.
        chip.RunRound();
        chip.RunRound();
        Assert.True(cpu.Waiting);
        Assert.True(cpu.TryReadCsr(0x7E2, out uint waited));
        chip.RunRound();
        Assert.True(cpu.TryReadCsr(0x7E2, out uint later));
        Assert.Equal(waited, later);
        // COUNT_EN clear stops it; a write sets it.
        Assert.True(cpu.TryWriteCsr(0x7E1, 0));
        Assert.True(cpu.TryWriteCsr(0x7E2, 1234));
        Assert.True(cpu.TryReadCsr(0x7E2, out count));
        Assert.Equal(1234u, count);
        // tdata1's type reads 2; the GPIO output CSR keeps 8 bits.
        Assert.True(cpu.TryWriteCsr(0x7A1, 0));
        Assert.True(cpu.TryReadCsr(0x7A1, out uint data1));
        Assert.Equal(2u, data1 >> 28);
        Assert.True(cpu.TryWriteCsr(0x805, 0x1FF));
        Assert.True(cpu.TryReadCsr(0x805, out uint gpioOut));
        Assert.Equal(0xFFu, gpioOut);
        Assert.False(cpu.TryReadCsr(0x806, out _));
    }

    [Fact(DisplayName = "ESP32-C3: the CPU clock follows SOC_CLK_SEL, PRE_DIV_CNT, and CPUPERIOD_SEL, and time counts in CPU cycles at that clock")]
    public void CpuClockSelection()
    {
        var chip = new Esp32C3();
        var peripherals = chip.Bus.Peripherals;
        // At reset: the crystal divided by PRE_DIV_CNT + 1 = 2.
        Assert.Equal(20_000_000ul, peripherals.CpuHz);
        chip.Bus.Write32(0x600C_0058, 0);
        Assert.Equal(40_000_000ul, peripherals.CpuHz);
        Assert.Equal(40_000_000ul, peripherals.ApbHz);
        // The PLL with CPUPERIOD_SEL 0 and 1.
        chip.Bus.Write32(0x600C_0058, 1u << 10);
        chip.Bus.Write32(0x600C_0008, 0);
        Assert.Equal(80_000_000ul, peripherals.CpuHz);
        chip.Bus.Write32(0x600C_0008, 1);
        Assert.Equal(160_000_000ul, peripherals.CpuHz);
        Assert.Equal(80_000_000ul, peripherals.ApbHz);
        // 64 NOPs at 40 MHz take 256 ticks of the 160 MHz reference clock.
        chip.Bus.Write32(0x600C_0058, 0);
        LoadProgram(chip, Program, Enumerable.Repeat(RiscVEncoder.Nop, 80).ToArray());
        Assert.Equal(256ul, chip.RunRound());
    }

    [Fact(DisplayName = "ESP32-C3: the eFuses, timer groups, and RTC watchdog answer at the C3's addresses and interrupt sources")]
    public void PeripheralsAtC3Addresses()
    {
        var chip = new Esp32C3(mac: [0x58, 0xCF, 0x79, 0x12, 0x34, 0x56]);
        var peripherals = chip.Bus.Peripherals;
        // eFuse BLOCK1 at 0x60008844: the MAC address, and the wafer minor version 4 in word 3 bits 18 to 20.
        Assert.Equal(0x7912_3456u, chip.Bus.Read32(0x6000_8844));
        Assert.Equal(0x58CFu, chip.Bus.Read32(0x6000_8848));
        Assert.Equal(4u, (chip.Bus.Read32(0x6000_8850) >> 18) & 7);
        // On the PLL the APB clock is 80 MHz: 2 reference ticks an APB tick.
        chip.Bus.Write32(0x600C_0058, 1u << 10);
        // Timer group 0's one timer: enabled, counting up, divider 2, alarm at 10, its interrupt (bit 0) enabled.
        chip.Bus.Write32(0x6001_F000, (1u << 31) | (1u << 30) | (2u << 13) | (1u << 10));
        chip.Bus.Write32(0x6001_F010, 10);
        chip.Bus.Write32(0x6001_F070, 1);
        peripherals.Tick(19 * 2);
        Assert.Equal(0u, peripherals.SourceStatus()[1] & 1u << (Esp32C3Peripherals.SourceTg0T0 - 32));
        peripherals.Tick(2);
        Assert.Equal(1u << (Esp32C3Peripherals.SourceTg0T0 - 32), peripherals.SourceStatus()[1] & 1u << 0);
        // The timer group's watchdog interrupt is bit 1 (source 33): stage 0 interrupts after 5 watchdog ticks.
        chip.Bus.Write32(0x6001_F064, 0x50D8_3AA1);
        chip.Bus.Write32(0x6001_F04C, 1u << 16);
        chip.Bus.Write32(0x6001_F050, 5);
        chip.Bus.Write32(0x6001_F048, (1u << 31) | (1u << 29));
        chip.Bus.Write32(0x6001_F070, 3);
        peripherals.Tick(6 * 2);
        Assert.Equal(1u << (Esp32C3Peripherals.SourceTg0Wdt - 32), peripherals.SourceStatus()[1] & 1u << 1);
        Assert.Equal(2u, chip.Bus.Read32(0x6001_F078) & 2);
        // The RTC watchdog (WDTCONFIG0 at 0x60008090, WDTWPROTECT at 0x600080A8): stage 0 resets the system after 10
        // slow clock ticks.
        chip.Bus.Write32(0x6000_80A8, 0x50D8_3AA1);
        chip.Bus.Write32(0x6000_8094, 10);
        chip.Bus.Write32(0x6000_8090, (1u << 31) | (3u << 28));
        Assert.Null(peripherals.Rtc.ResetRequest);
        peripherals.Tick(11 * (Esp32C3Peripherals.ReferenceHz / Esp32C3Peripherals.RtcSlowHz));
        Assert.Equal(RtcControl.ResetRtcWatchdogSystem, peripherals.Rtc.ResetRequest);
        chip.RunRound();
        Assert.Equal(1, chip.Resets);
        Assert.Equal(RtcControl.ResetRtcWatchdogSystem, chip.Bus.Read32(0x6000_8038) & 0x3F);
    }

    [Fact(DisplayName = "ESP32-C3: the XIAO ESP32C3's header pins are its GPIOs, BOOT pulls GPIO9 low, and the board boots hello_world on the USB console")]
    public void XiaoBoard()
    {
        var board = new XiaoEsp32C3(Rom());
        var gpio = board.Chip.Bus.Peripherals.Gpio;
        Assert.Equal("D10", board.GetPin(10).Name);
        var changed = new List<string>();
        board.GetPin(10).DriveChanged += pin => changed.Add(pin.Name);
        // GPIO_ENABLE_W1TS and GPIO_OUT_W1TS for GPIO10 (D10).
        board.Chip.Bus.Write32(0x6000_4024, 1u << 10);
        board.Chip.Bus.Write32(0x6000_4008, 1u << 10);
        Assert.True(board.OutputLevel(10));
        Assert.Equal(["D10"], changed);
        Assert.Null(board.OutputLevel(9));
        // GPIO_IN: GPIO9 reads high while floating, low while BOOT is pressed.
        Assert.NotEqual(0u, board.Chip.Bus.Read32(0x6000_403C) & 1u << 9);
        board.SetBootButton(true);
        Assert.Equal(0u, board.Chip.Bus.Read32(0x6000_403C) & 1u << 9);
        board.SetBootButton(false);
        Assert.True(gpio.Level(XiaoEsp32C3.BootButton));
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        board.PressReset();
        board.LoadFlash(Esp32C3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        board.LoadFlash(Esp32C3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        board.LoadFlash(Esp32C3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "hello_world.bin")));
        board.Chip.RunSeconds(1);
        Assert.Contains("Hello world!", board.Chip.UsbConsole.ToString());
    }
}
