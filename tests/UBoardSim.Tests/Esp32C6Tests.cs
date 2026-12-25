// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Xml.Linq;
using UBoardSim.Core.Debugging;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.C6;
using UBoardSim.RiscV;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-C6 chip: its memory map and cache MMU, its interrupt matrix, interrupt controller, and CLINT, its CSRs,
/// its CPU clock selection, the peripheral models at the C6's addresses, the low-power blocks, the LP core, the XIAO
/// ESP32C6 and ESP32-C6-DevKitC-1 boards, the GDB stub, and ESP-IDF's hello_world booting from the mask ROM. The boot
/// tests need Espressif's ROM ELF file and firmware, which are not in this repository: set UBOARDSIM_ESP32C6_ROM_ELF to
/// esp32c6_rev0_rom.elf (espressif/esp-rom-elfs), UBOARDSIM_ESP32C6_HELLO to a folder that holds bootloader.bin,
/// partition-table.bin, and hello_world.bin, built from ESP-IDF's examples/get-started/hello_world for the esp32c6
/// target, and UBOARDSIM_ESP32C6_LP_CORE to a folder that holds bootloader.bin, partition-table.bin, and
/// lp_core_build_system_example.bin, built from ESP-IDF's examples/system/ulp/lp_core/build_system. Without them those
/// tests are skipped.
/// </summary>
public class Esp32C6Tests
{
    const string RomVariable = "UBOARDSIM_ESP32C6_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32C6_HELLO";
    const string LpCoreVariable = "UBOARDSIM_ESP32C6_LP_CORE";

    /// <summary>The start of HP SRAM, where the tests put their programs.</summary>
    const uint Program = 0x4080_0000;

    /// <summary>A trap vector table, aligned to 256 bytes as mtvec requires.</summary>
    const uint Vectors = 0x4080_0200;

    /// <summary>The interrupt matrix's map registers and the interrupt controller's registers.</summary>
    const uint MatrixMap = 0x6001_0000, Controller = 0x2000_1000;

    /// <summary>INTPRI_CPU_INTR_FROM_CPU_0, the first software interrupt (source 22).</summary>
    const uint FromCpu0 = 0x600C_5090;

    // Register numbers of t0 to t2, t3, and t4.
    const int T0 = 5, T1 = 6, T2 = 7, T3 = 28, T4 = 29;

    static byte[] Rom()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        return File.ReadAllBytes(rom);
    }

    static string Firmware(string variable, string application)
    {
        string? folder = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, application)),
            $"{variable} does not name the folder with {application}.");
        return folder;
    }

    static void LoadImages(Action<uint, byte[]> load, string folder, string application)
    {
        load(Esp32C6.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "bootloader.bin")));
        load(Esp32C6.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "partition-table.bin")));
        load(Esp32C6.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, application)));
    }

    static void LoadProgram(Esp32C6 chip, uint address, params uint[] words)
    {
        for (int i = 0; words.Length > i; ++i) chip.Bus.Write32(address + 4 * (uint)i, words[i]);
        chip.Core.Pc = address;
    }

    static uint Lw(int rd, int rs1, int offset) => RiscVEncoder.I(offset, rs1, 2, rd, 0x03);

    static uint Sw(int rs2, int rs1, int offset) => RiscVEncoder.S(offset, rs2, rs1, 2);

    static uint Or(int rd, int rs1, int rs2) => RiscVEncoder.R(0, rs2, rs1, 6, rd);

    [Fact(DisplayName = "ESP32-C6: hello_world boots from the mask ROM, counts down in seconds on UART0 and USB Serial/JTAG, and restarts")]
    public void HelloWorldBootsAndRestarts()
    {
        byte[] rom = Rom();
        string folder = Firmware(HelloVariable, "hello_world.bin");
        var chip = new Esp32C6();
        chip.Bus.Peripherals.Gpio.SetBoardPullUp(8, true); // as on the boards
        chip.LoadRom(rom);
        LoadImages(chip.LoadFlash, folder, "hello_world.bin");
        // The time (in reference ticks) at which each countdown line ends.
        var lineEnds = new List<ulong>();
        chip.ConsoleWritten += b =>
        {
            if ('\n' == b && chip.Console.ToString().TrimEnd().EndsWith("seconds...")) lineEnds.Add(chip.Cycles);
        };
        // UART0 sends each boot's log at 115200 baud.
        chip.RunSeconds(12);
        string console = chip.Console.ToString();
        Assert.StartsWith("ESP-ROM:esp32c6-20220919", console);
        Assert.Contains("rst:0x1 (POWERON),boot:0x6c (SPI_FAST_FLASH_BOOT)", console);
        Assert.Contains("boot: chip revision: v0.1", console);
        Assert.Contains("boot: efuse block revision: v0.3", console);
        Assert.Contains("cpu_start: cpu freq: 160000000 Hz", console);
        Assert.Contains("This is esp32c6 chip with 1 CPU core(s), WiFi/BLE, 802.15.4 (Zigbee/Thread), silicon revision v0.1", console);
        Assert.Contains("Restarting now.", console);
        Assert.Contains("rst:0xc (SW_CPU),boot:0x6c (SPI_FAST_FLASH_BOOT)", console);
        Assert.Equal(1, chip.Resets);
        Assert.Equal(2, console.Split("Hello world!").Length - 1);
        Assert.DoesNotContain("Guru Meditation", console);
        // ESP-IDF's secondary console: the ROM and the program print the same text on USB Serial/JTAG, which sends it
        // in packets while UART0 sends a character at a time, so either may be ahead of the other.
        string usb = chip.UsbConsole.ToString();
        Assert.Contains("Hello world!", usb);
        Assert.True(console.StartsWith(usb, StringComparison.Ordinal) || usb.StartsWith(console, StringComparison.Ordinal));
        // The countdown waits one second between lines (vTaskDelay, timed by the system timer's tick interrupt). The first
        // waits behind the chip information still in the transmit FIFO, so the intervals are compared from the second on.
        Assert.True(10 <= lineEnds.Count, $"{lineEnds.Count} countdown lines");
        for (int i = 2; 10 > i; ++i)
        {
            double seconds = (double)(lineEnds[i] - lineEnds[i - 1]) / Esp32C6Peripherals.ReferenceHz;
            Assert.InRange(seconds, 0.99, 1.01);
        }
    }

    [Fact(DisplayName = "ESP32-C6: ESP-IDF's LP core build_system example runs its program on the LP core, and the HP core prints the sum")]
    public void LpCoreExampleRuns()
    {
        byte[] rom = Rom();
        const string application = "lp_core_build_system_example.bin";
        string folder = Firmware(LpCoreVariable, application);
        var chip = new Esp32C6();
        chip.LoadRom(rom);
        LoadImages(chip.LoadFlash, folder, application);
        chip.RunSeconds(1.5);
        string console = chip.Console.ToString();
        Assert.Contains("Sum calculated by ULP using external library func: 11", console);
        Assert.Contains("Example finished", console);
        Assert.Equal(1, chip.LpCore.Wakeups);
        // The program's main returned and ulp_lp_core_halt() asked the PMU to put the core to sleep.
        Assert.False(chip.LpCore.Running);
    }

    [Fact(DisplayName = "ESP32-C6: the MMU maps flash pages of the size SPI_MEM_MMU_PAGE_SIZE selects; HP SRAM, LP SRAM, and ROM are where Table 5.3-1 puts them")]
    public void MemoryMap()
    {
        var chip = new Esp32C6(flashSize: 1 << 20);
        // The core starts at the ROM's _start.
        Assert.Equal(0x4000_0000u, chip.Core.Pc);
        var page = new byte[0x10000];
        page[0x1234] = 0x5A;
        page[0x1235] = 0xA5;
        chip.LoadFlash(0x30000, page);
        Assert.Throws<RiscVBusException>(() => chip.Bus.Read8(0x4201_1234));
        // 64 KB pages: entry 1 maps flash page 3 at 0x42010000.
        chip.Bus.Write32(Esp32C6Bus.MmuIndex, 1);
        chip.Bus.Write32(Esp32C6Bus.MmuContent, Esp32C6Bus.MmuValid | 3);
        Assert.Equal(0xA55Au, chip.Bus.Read16(0x4201_1234));
        Assert.Equal(Esp32C6Bus.MmuValid | 3, chip.Bus.Read32(Esp32C6Bus.MmuContent));
        Assert.Throws<RiscVBusException>(() => chip.Bus.Write8(0x4201_1234, 0));
        // 32 KB pages (page size code 1): entry 2 covers 0x42010000 again, and flash page 6 is offset 0x30000.
        chip.Bus.Write32(Esp32C6Bus.MmuPowerControl, 1u << 3);
        Assert.Equal(0x8000, chip.Bus.PageSize);
        chip.Bus.Write32(Esp32C6Bus.MmuIndex, 2);
        chip.Bus.Write32(Esp32C6Bus.MmuContent, Esp32C6Bus.MmuValid | 6);
        Assert.Equal(0x5A, chip.Bus.Read8(0x4201_1234));
        // Without the valid bit the entry maps nothing.
        chip.Bus.Write32(Esp32C6Bus.MmuContent, 6);
        Assert.Throws<RiscVBusException>(() => chip.Bus.Read8(0x4201_1234));
        // HP SRAM (0x40800000 to 0x4087FFFF) and LP SRAM (0x50000000 to 0x50003FFF); nothing just past them.
        chip.Bus.Write32(0x4087_FFFC, 0x1234_5678);
        Assert.Equal(0x1234_5678u, chip.Bus.Read32(0x4087_FFFC));
        chip.Bus.Write32(0x5000_3FFC, 0xCAFE);
        Assert.Equal(0xCAFEu, chip.Bus.Read32(0x5000_3FFC));
        Assert.Throws<RiscVBusException>(() => chip.Bus.Read8(0x4088_0000));
        Assert.Throws<RiscVBusException>(() => chip.Bus.Read8(0x5000_4000));
        // The ROM (0x40000000 to 0x4004FFFF) is read-only.
        Assert.True(chip.Bus.Load(0x4004_FFFE, [0x11, 0x22]));
        Assert.Equal(0x2211, chip.Bus.Read16(0x4004_FFFE));
        Assert.Throws<RiscVBusException>(() => chip.Bus.Write8(0x4000_0000, 0));
        // The peripherals take byte accesses: a byte write merges into the register.
        chip.Bus.Write32(0x6009_5010, 0x1234_5678);
        chip.Bus.Write8(0x6009_5011, 0xAB);
        Assert.Equal(0x1234_AB78u, chip.Bus.Read32(0x6009_5010));
        Assert.Equal(0x12, chip.Bus.Read8(0x6009_5013));
    }

    [Fact(DisplayName = "ESP32-C6: the interrupt controller offers enabled interrupts at or above the threshold, mie gates them, and the core takes the highest priority through its vector")]
    public void InterruptControllerPriorityAndThreshold()
    {
        var chip = new Esp32C6();
        var peripherals = chip.Bus.Peripherals;
        // FROM_CPU_INTR0 (source 22) to CPU interrupt 5 at priority 3, FROM_CPU_INTR1 (23) to 8 at priority 5.
        chip.Bus.Write32(MatrixMap + 22 * 4, 5);
        chip.Bus.Write32(MatrixMap + 23 * 4, 8);
        chip.Bus.Write32(Controller + 0x10 + 5 * 4, 3);
        chip.Bus.Write32(Controller + 0x10 + 8 * 4, 5);
        chip.Bus.Write32(Controller, 1u << 5 | 1u << 8);
        chip.Bus.Write32(Controller + 0x90, 1);
        chip.Bus.Write32(FromCpu0, 1);
        chip.Bus.Write32(FromCpu0 + 4, 1);
        Assert.Equal(1u << 5 | 1u << 8, peripherals.CpuLines());
        // INTMTX_CORE0_INT_STATUS_REG_0 shows the sources; CPU_INT_EIP_STATUS the pending interrupts.
        Assert.Equal(1u << 22 | 1u << 23, chip.Bus.Read32(0x6001_0134));
        Assert.Equal(1u << 5 | 1u << 8, chip.Bus.Read32(Controller + 0xC));
        Assert.Equal(8, peripherals.Interrupts.Select(1u << 5 | 1u << 8));
        // A threshold of 4 masks priority 3; one of 6 masks both. INTPRI's copy of the threshold is the same register.
        chip.Bus.Write32(Controller + 0x90, 4);
        Assert.Equal(1u << 8, peripherals.CpuLines());
        Assert.Equal(4u, chip.Bus.Read32(0x600C_508C));
        chip.Bus.Write32(0x600C_508C, 6);
        Assert.Equal(0u, peripherals.CpuLines());
        // Equal priorities: the lower number first. An external interrupt goes before the CLINT's.
        chip.Bus.Write32(Controller + 0x90, 1);
        chip.Bus.Write32(Controller + 0x10 + 5 * 4, 5);
        Assert.Equal(5, peripherals.Interrupts.Select(peripherals.CpuLines()));
        Assert.Equal(8, peripherals.Interrupts.Select(1u << 3 | 1u << 7 | 1u << 8));
        Assert.Equal(3, peripherals.Interrupts.Select(1u << 3 | 1u << 7));
        // The core takes nothing while mie is clear, then interrupt 5 at mtvec + 4 x 5 with mcause 0x80000005.
        Assert.True(chip.Core.TryWriteCsr(RiscVCpu.Mtvec, Vectors));
        for (uint n = 0; 32 > n; ++n) chip.Bus.Write32(Vectors + 4 * n, RiscVEncoder.J(0, 0));
        LoadProgram(chip, Program, RiscVEncoder.Csr(6, 0, RiscVCpu.Mstatus, 8), RiscVEncoder.Nop, RiscVEncoder.J(0, 0));
        chip.RunRound();
        Assert.Equal(Program + 8, chip.Core.Pc);
        Assert.True(chip.Core.TryWriteCsr(RiscVCpu.Mie, 1u << 5 | 1u << 8));
        chip.Bus.InterruptsDirty = true;
        chip.RunRound();
        Assert.Equal(Vectors + 4 * 5, chip.Core.Pc);
        Assert.True(chip.Core.TryReadCsr(RiscVCpu.Mcause, out uint cause));
        Assert.Equal(0x8000_0005u, cause);
    }

    [Fact(DisplayName = "ESP32-C6: an edge interrupt latches on the rising edge and stays pending until CPU_INT_CLEAR; a level interrupt follows its source")]
    public void EdgeAndLevelInterrupts()
    {
        var chip = new Esp32C6();
        var peripherals = chip.Bus.Peripherals;
        // FROM_CPU_INTR2 (source 24) to interrupt 9, edge; FROM_CPU_INTR3 (25) to interrupt 10, level.
        chip.Bus.Write32(MatrixMap + 24 * 4, 9);
        chip.Bus.Write32(MatrixMap + 25 * 4, 10);
        chip.Bus.Write32(Controller + 0x4, 1u << 9);
        chip.Bus.Write32(Controller + 0x10 + 9 * 4, 1);
        chip.Bus.Write32(Controller + 0x10 + 10 * 4, 1);
        chip.Bus.Write32(Controller, 1u << 9 | 1u << 10);
        chip.Bus.Write32(FromCpu0 + 8, 1);
        chip.Bus.Write32(FromCpu0 + 12, 1);
        Assert.Equal(1u << 9 | 1u << 10, peripherals.CpuLines());
        chip.Bus.Write32(FromCpu0 + 8, 0);
        chip.Bus.Write32(FromCpu0 + 12, 0);
        Assert.Equal(1u << 9, peripherals.CpuLines());
        chip.Bus.Write32(Controller + 0x8, 1u << 9);
        Assert.Equal(0u, peripherals.CpuLines());
        // The CLINT's interrupts cannot be configured here.
        chip.Bus.Write32(Controller, 0xFFFF_FFFF);
        Assert.Equal(~Esp32C6InterruptController.LocalInterrupts, chip.Bus.Read32(Controller));
    }

    [Fact(DisplayName = "ESP32-C6: the CLINT raises the machine software interrupt (3) and, while counting, the machine timer interrupt (7)")]
    public void CoreLocalInterrupts()
    {
        var chip = new Esp32C6();
        var peripherals = chip.Bus.Peripherals;
        chip.Bus.Write32(0x2000_1800, 1);
        Assert.Equal(1u << 3, peripherals.CpuLines());
        chip.Bus.Write32(0x2000_1800, 0);
        // MTIMECMP 100; MTCE and MTIE set. MTIME counts CPU cycles (40 MHz at reset: 4 reference ticks each).
        chip.Bus.Write32(0x2000_1810, 100);
        chip.Bus.Write32(0x2000_1814, 0);
        chip.Bus.Write32(0x2000_1804, 3);
        peripherals.Tick(100 * 4);
        Assert.Equal(0u, peripherals.CpuLines());
        Assert.Equal(100u, chip.Bus.Read32(0x2000_1808));
        peripherals.Tick(4);
        Assert.Equal(1u << 7, peripherals.CpuLines());
        // MTIP reads in MTIMECTL; a later compare value takes the interrupt away.
        Assert.Equal(7u, chip.Bus.Read32(0x2000_1804) & 7);
        chip.Bus.Write32(0x2000_1810, 1000);
        Assert.Equal(0u, peripherals.CpuLines());
    }

    [Fact(DisplayName = "ESP32-C6: the HP core's identity CSRs and misa follow the TRM; mpccr counts cycles through the ROM's aliases; the user CSRs hold their values")]
    public void CoreCsrs()
    {
        var chip = new Esp32C6();
        var cpu = chip.Core;
        uint Read(int number)
        {
            Assert.True(cpu.TryReadCsr(number, out uint value), $"CSR 0x{number:X}");
            return value;
        }
        Assert.Equal(0x612u, Read(RiscVCpu.Mvendorid));
        Assert.Equal(0x8000_0002u, Read(RiscVCpu.Marchid));
        Assert.Equal(2u, Read(RiscVCpu.Mimpid));
        Assert.Equal(0x4010_1105u, Read(RiscVCpu.Misa));
        Assert.Equal(0x111u, Read(0x303));
        // mtvec is vectored only, aligned to 256 bytes; utvec too.
        Assert.True(cpu.TryWriteCsr(RiscVCpu.Mtvec, 0x4080_0123));
        Assert.Equal(0x4080_0101u, Read(RiscVCpu.Mtvec));
        Assert.True(cpu.TryWriteCsr(0x005, 0x4080_0200));
        Assert.Equal(0x4080_0201u, Read(0x005));
        // No standard counters (section 1.5.1); 16 PMP regions; the PMA registers.
        Assert.False(cpu.TryReadCsr(RiscVCpu.Mcycle, out _));
        Assert.True(cpu.TryReadCsr(RiscVCpu.Pmpaddr0 + 15, out _));
        Assert.True(cpu.TryWriteCsr(0xBDF, 0x1234));
        Assert.Equal(0x1234u, Read(0xBDF));
        // CYCLE through the alias the mask ROM uses.
        LoadProgram(chip, Program, Enumerable.Repeat(RiscVEncoder.Nop, 16).ToArray());
        Assert.True(cpu.TryWriteCsr(0x800, 1));
        for (int i = 0; 10 > i; ++i) cpu.Step();
        Assert.Equal(10u, Read(0x7E2));
    }

    [Fact(DisplayName = "ESP32-C6: the CPU clock follows the PCR's SOC_CLK_SEL and dividers, and time counts in CPU cycles at that clock")]
    public void CpuClockSelection()
    {
        var chip = new Esp32C6();
        var clocks = chip.Bus.Peripherals.Clocks;
        const uint Sysclk = 0x6009_6110, CpuFreq = 0x6009_6118;
        // At reset: the crystal, undivided.
        Assert.Equal(40_000_000ul, clocks.CpuHz);
        Assert.Equal(40_000_000ul, clocks.ApbHz);
        // The PLL (480 MHz / 3), then divided by 2, then forced to 120 MHz.
        chip.Bus.Write32(Sysclk, (chip.Bus.Read32(Sysclk) & ~(3u << 16)) | 1u << 16);
        Assert.Equal(160_000_000ul, clocks.CpuHz);
        chip.Bus.Write32(CpuFreq, 1u << 8);
        Assert.Equal(80_000_000ul, clocks.CpuHz);
        chip.Bus.Write32(CpuFreq, 1u << 16);
        Assert.Equal(120_000_000ul, clocks.CpuHz);
        // CLK_XTAL_FREQ is read-only.
        chip.Bus.Write32(Sysclk, 0);
        Assert.Equal(40u, chip.Bus.Read32(Sysclk) >> 24);
        // The fast RC oscillator divided by CPU_LS_DIV_NUM + 1.
        chip.Bus.Write32(Sysclk, 2u << 16);
        chip.Bus.Write32(CpuFreq, 1);
        Assert.Equal(8_750_000ul, clocks.CpuHz);
        // 64 NOPs at 40 MHz take 256 ticks of the 160 MHz reference clock.
        chip.Bus.Write32(Sysclk, 0);
        chip.Bus.Write32(CpuFreq, 0);
        LoadProgram(chip, Program, Enumerable.Repeat(RiscVEncoder.Nop, 80).ToArray());
        Assert.Equal(256ul, chip.RunRound());
    }

    [Fact(DisplayName = "ESP32-C6: the eFuses, timer groups, RTC watchdog, and software resets answer at the C6's addresses and interrupt sources")]
    public void PeripheralsAtC6Addresses()
    {
        var chip = new Esp32C6(mac: [0x40, 0x4C, 0xCA, 0x12, 0x34, 0x56]);
        var peripherals = chip.Bus.Peripherals;
        // eFuse BLOCK1 at 0x600B0844: the MAC address, and the wafer minor version 1 in word 3 bits 18 to 21.
        Assert.Equal(0xCA12_3456u, chip.Bus.Read32(0x600B_0844));
        Assert.Equal(0x404Cu, chip.Bus.Read32(0x600B_0848));
        Assert.Equal(1u, (chip.Bus.Read32(0x600B_0850) >> 18) & 0xF);
        // Timer group 0's timer counts the crystal (40 MHz: 4 reference ticks a tick): enabled, counting up, divider
        // 2, alarm at 10, its interrupt (bit 0, source 51) enabled.
        chip.Bus.Write32(0x6000_8000, (1u << 31) | (1u << 30) | (2u << 13) | (1u << 10));
        chip.Bus.Write32(0x6000_8010, 10);
        chip.Bus.Write32(0x6000_8070, 1);
        peripherals.Tick(19 * 4);
        Assert.Equal(0u, peripherals.SourceStatus()[1] & 1u << (Esp32C6Peripherals.SourceTg0T0 - 32));
        peripherals.Tick(4);
        Assert.Equal(1u << (Esp32C6Peripherals.SourceTg0T0 - 32), peripherals.SourceStatus()[1] & 1u << (Esp32C6Peripherals.SourceTg0T0 - 32));
        // The RTC watchdog (LP_WDT_CONFIG0 at 0x600B1C00, WPROTECT at 0x600B1C18): stage 0 resets the HP system after
        // 10 slow clock ticks, recorded as cause 0x09 in LP_CLKRST_RESET_CAUSE.
        chip.Bus.Write32(0x600B_1C18, 0x50D8_3AA1);
        chip.Bus.Write32(0x600B_1C04, 10);
        chip.Bus.Write32(0x600B_1C00, (1u << 31) | (3u << 28));
        Assert.Null(peripherals.LowPower.ResetRequest);
        peripherals.Tick(11 * (Esp32C6Peripherals.ReferenceHz / Esp32C6Peripherals.RtcSlowHz));
        Assert.Equal(Esp32C6LowPower.ResetRtcWatchdogSystem, peripherals.LowPower.ResetRequest);
        chip.RunRound();
        Assert.Equal(1, chip.Resets);
        Assert.Equal(Esp32C6LowPower.ResetRtcWatchdogSystem, chip.Bus.Read32(0x600B_0410) & 0x1F);
        // The low-power blocks kept the watchdog's configuration; LP_AON_SYS_CFG HPSYS_SW_RESET resets with cause 0x03.
        Assert.Equal(10u, chip.Bus.Read32(0x600B_1C04));
        chip.Bus.Write32(0x600B_1034, 1u << 31);
        chip.RunRound();
        Assert.Equal(2, chip.Resets);
        Assert.Equal(Esp32C6LowPower.ResetSoftwareSystem, chip.Bus.Read32(0x600B_0410) & 0x1F);
        // The RTC timer latches the slow clock count on MAIN_TIMER_UPDATE.
        ulong ticks = peripherals.LowPower.SlowTicks;
        chip.Bus.Write32(0x600B_0C10, 1u << 28);
        Assert.Equal((uint)chip.Bus.Peripherals.LowPower.SlowTicks, chip.Bus.Read32(0x600B_0C14));
        Assert.True(ticks <= chip.Bus.Peripherals.LowPower.SlowTicks);
    }

    [Fact(DisplayName = "ESP32-C6: the HP core wakes the LP core through the PMU; it starts at 0x50000080, sleeps on SLEEP_REQ, and with SLP_RESET_EN restarts at the next wakeup")]
    public void LpCoreWakeAndSleep()
    {
        var chip = new Esp32C6();
        const uint Counter = 0x4087_0000;
        // The LP program: increment the word at Counter, clear PMU_LP_INT_RAW's HP_SW_TRIGGER (which would wake it again), ask to sleep (PMU_LP_CPU_PWR1 SLEEP_REQ, keeping WAKEUP_EN),
        // and wait.
        uint[] program =
        [
            RiscVEncoder.Lui(T0, Counter), Lw(T1, T0, 0), RiscVEncoder.Addi(T1, T1, 1), Sw(T1, T0, 0),
            RiscVEncoder.Lui(T2, 0x600B_0000), RiscVEncoder.Lui(T3, 0x8000_0000), Sw(T3, T2, 0x178), Lw(T4, T2, 0x180), Or(T4, T4, T3),
            Sw(T4, T2, 0x180), RiscVEncoder.J(0, 0),
        ];
        for (int i = 0; program.Length > i; ++i) chip.Bus.Write32(Esp32C6LpCore.ResetVector + 4 * (uint)i, program[i]);
        // The HP core spins in SRAM.
        LoadProgram(chip, Program, RiscVEncoder.J(0, 0));
        chip.Run(10_000);
        Assert.False(chip.LpCore.Running);
        Assert.Equal(0u, chip.Bus.Read32(Counter));
        // HP_TRIGGER_LP without the HP wakeup source does not wake it.
        chip.Bus.Write32(0x600B_0184, 1u << 31);
        chip.Run(10_000);
        Assert.Equal(0, chip.LpCore.Wakeups);
        Assert.NotEqual(0u, chip.Bus.Read32(0x600B_016C) & 1u << 31);
        // WAKEUP_EN bit 0 and SLP_RESET_EN, then HP_TRIGGER_LP.
        chip.Bus.Write32(0x600B_0180, 1);
        chip.Bus.Write32(0x600B_017C, 1u << 30);
        chip.Bus.Write32(0x600B_0184, 1u << 31);
        chip.Run(10_000);
        Assert.Equal(1, chip.LpCore.Wakeups);
        Assert.Equal(1u, chip.Bus.Read32(Counter));
        Assert.False(chip.LpCore.Running);
        Assert.Equal(1u, chip.LpCore.Core.ReadGdbRegister(RiscVCpu.GdbCsrBase + RiscVCpu.Mhartid));
        Assert.Equal(0u, chip.Bus.Read32(0x600B_016C) & 1u << 31);
        chip.Bus.Write32(0x600B_0184, 1u << 31);
        chip.Run(10_000);
        Assert.Equal(2, chip.LpCore.Wakeups);
        Assert.Equal(2u, chip.Bus.Read32(Counter));
        // LP_TRIGGER_HP raises the PMU interrupt (source 13) while PMU_INT_ENA enables SW_INT.
        chip.Bus.Write32(0x600B_0164, 1u << 29);
        chip.Bus.Write32(0x600B_0184, 1u << 30);
        Assert.NotEqual(0u, chip.Bus.Peripherals.SourceStatus()[0] & 1u << Esp32C6Peripherals.SourcePmu);
        chip.Bus.Write32(0x600B_0168, 1u << 29);
        Assert.Equal(0u, chip.Bus.Peripherals.SourceStatus()[0] & 1u << Esp32C6Peripherals.SourcePmu);
        // The LP core cannot reach the ROM or INTPRI.
        var lpBus = chip.LpCore.Core.Bus;
        Assert.Throws<RiscVBusException>(() => lpBus.Read32(0x4000_0000));
        Assert.Throws<RiscVBusException>(() => lpBus.Read32(0x600C_5090));
        Assert.Equal(2u, lpBus.Read32(Counter));
    }

    [Fact(DisplayName = "ESP32-C6: the XIAO ESP32C6's and the DevKitC-1's header pins are their GPIOs, BOOT pulls GPIO9 low, and the XIAO boots hello_world on the USB console")]
    public void Boards()
    {
        byte[] rom = Rom();
        var devKit = new Esp32C6DevKitC1(rom);
        Assert.Equal(Esp32C6DevKitC1.FlashSize, devKit.Chip.Bus.Flash.Length);
        Assert.Equal(23, devKit.Pins.Count);
        Assert.Equal("TX", devKit.Pins[11].Name);
        Assert.Equal("GPIO9", devKit.Pins[20].Name);
        // GPIO_ENABLE_W1TS and GPIO_OUT_W1TS for GPIO8, the RGB LED's data pin.
        devKit.Chip.Bus.Write32(0x6009_1024, 1u << Esp32C6DevKitC1.RgbLed);
        devKit.Chip.Bus.Write32(0x6009_1008, 1u << Esp32C6DevKitC1.RgbLed);
        Assert.True(devKit.OutputLevel(Esp32C6DevKitC1.RgbLed));
        var board = new XiaoEsp32C6(rom);
        var gpio = board.Chip.Bus.Peripherals.Gpio;
        Assert.Equal("D10", board.GetPin(10).Name);
        var changed = new List<string>();
        board.GetPin(10).DriveChanged += pin => changed.Add(pin.Name);
        // GPIO_ENABLE_W1TS and GPIO_OUT_W1TS for GPIO18 (D10).
        board.Chip.Bus.Write32(0x6009_1024, 1u << 18);
        board.Chip.Bus.Write32(0x6009_1008, 1u << 18);
        Assert.True(board.OutputLevel(18));
        Assert.Equal(["D10"], changed);
        Assert.Null(board.OutputLevel(XiaoEsp32C6.UserLed));
        // GPIO_IN: GPIO9 reads high while floating, low while BOOT is pressed.
        Assert.NotEqual(0u, board.Chip.Bus.Read32(0x6009_103C) & 1u << 9);
        board.SetBootButton(true);
        Assert.Equal(0u, board.Chip.Bus.Read32(0x6009_103C) & 1u << 9);
        board.SetBootButton(false);
        Assert.True(gpio.Level(Esp32C6Board.BootButton));
        string folder = Firmware(HelloVariable, "hello_world.bin");
        board.PressReset();
        LoadImages(board.LoadFlash, folder, "hello_world.bin");
        board.Chip.RunSeconds(1);
        Assert.Contains("Hello world!", board.Chip.UsbConsole.ToString());
    }

    [Fact(DisplayName = "ESP32-C6: the GDB stub describes the HP core's CSRs, stops at a breakpoint, and disables the watchdogs at the halt")]
    public void GdbStub()
    {
        var chip = new Esp32C6();
        LoadProgram(chip, Program, RiscVEncoder.Addi(12, 12, 1), RiscVEncoder.Addi(12, 12, 1), RiscVEncoder.J(-8, 0));
        // The RTC watchdog is armed.
        chip.Bus.Write32(0x600B_1C18, 0x50D8_3AA1);
        chip.Bus.Write32(0x600B_1C00, 1u << 31 | 3u << 28);
        var stub = new RiscVGdbStub(chip, RiscVGdbStub.Esp32C6CsrNames);
        stub.Attach();
        var text = new StringBuilder();
        for (int offset = 0; ; offset += 0x100)
        {
            string reply = stub.Handle($"qXfer:features:read:target.xml:{offset:x},100")!;
            text.Append(reply[1..]);
            if ('l' == reply[0]) break;
        }
        var registers = XDocument.Parse(text.ToString()).Root!.Elements("feature")
            .SelectMany(feature => feature.Elements("reg"))
            .ToDictionary(register => (string)register.Attribute("name")!, register => (int)register.Attribute("regnum")!);
        Assert.Equal(65 + 0x304, registers["mie"]);
        Assert.Equal(65 + 0x303, registers["mideleg"]);
        Assert.Equal(65 + 0x7E2, registers["mpccr"]);
        Assert.Equal(65 + 0xBC0, registers["pma_cfg0"]);
        Assert.False(registers.ContainsKey("mcycle"));
        Assert.Equal("OK", stub.Handle($"Z0,{Program + 4:x},4"));
        Assert.Null(stub.Handle("c"));
        for (int round = 0; 1000 > round && !chip.Execution.Halted; ++round) chip.RunRound();
        Assert.True(chip.Execution.Halted);
        Assert.Equal(Program + 4, chip.Core.Pc);
        Assert.Equal(0u, chip.Bus.Read32(0x600B_1C00));
    }
}
