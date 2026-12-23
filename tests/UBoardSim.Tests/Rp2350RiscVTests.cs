// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Core.Debugging;
using UBoardSim.RiscV;
using UBoardSim.Rp2350;
using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The RP2350 with its Hazard3 cores: the choice of architecture, the timer and interrupts of the RISC-V side, the global
/// exclusive monitor, and programs from pico-examples booting through the boot ROM, which finds a RISC-V program and
/// restarts the chip with the RISC-V cores. The program tests need UBOARDSIM_RP2350_ROM, as <see cref="Rp2350Tests"/> does,
/// and UBOARDSIM_RP2350_RISCV_PROGRAMS, a folder of UF2 files built from raspberrypi/pico-examples with
/// PICO_PLATFORM=rp2350-riscv and PICO_BOARD=pico2. Without them those tests are skipped.
/// </summary>
public class Rp2350RiscVTests
{
    const string RomVariable = "UBOARDSIM_RP2350_ROM";
    const string ProgramsVariable = "UBOARDSIM_RP2350_RISCV_PROGRAMS";
    const ulong Millisecond = 1_000_000_000;
    const uint Sio = 0xD000_0000, Sram = 0x2000_0000, ArchitectureSelect = 0x4012_0158, ArchitectureStatus = 0x4012_015C;

    static Rp2350Chip Boot(string program)
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? folder = Environment.GetEnvironmentVariable(ProgramsVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the boot ROM image.");
        string path = Path.Combine(folder ?? "", program + ".uf2");
        Assert.SkipUnless(File.Exists(path), $"{ProgramsVariable} does not name a folder with {program}.uf2.");
        var chip = new Rp2350Chip();
        Assert.True(0 < chip.LoadUf2(File.ReadAllBytes(path)));
        chip.LoadRom(File.ReadAllBytes(rom));
        return chip;
    }

    static double RunUntil(Rp2350Chip chip, string text, double limitSeconds)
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

    /// <summary>A chip that OTP's BOOT_ARCH starts with its RISC-V cores, running <paramref name="program"/> from the start
    /// of SRAM on core 0; core 1 is left in an H3.BLOCK.</summary>
    static Rp2350Chip RunProgram(params uint[] program)
    {
        var chip = new Rp2350Chip();
        for (int copy = 0; 3 > copy; ++copy) chip.Otp.Program(0x40 + copy, 1u << 3);
        chip.LoadRom(new byte[Rp2350Bus.RomSize]);
        var bus = new CoreBus(chip.Bus, 0);
        for (int i = 0; program.Length > i; ++i) bus.Write32(Sram + 4 * (uint)i, program[i]);
        const uint block = 0x0000_2033, parked = Sram + 0x1000;
        bus.Write32(parked, block);
        bus.Write32(parked + 4, RiscVEncoder.J(-4, 0));
        chip.RiscVCores[0].Pc = Sram;
        chip.RiscVCores[1].Pc = parked;
        return chip;
    }

    [Fact(DisplayName = "RP2350 RISC-V: hello_serial boots through the ROM's change of architecture at 150 MHz and prints once a second")]
    public void HelloSerial()
    {
        var chip = Boot("hello_serial");
        Assert.False(chip.IsRiscV(0));
        var lineTimes = new List<ulong>();
        chip.ConsoleWritten += b =>
        {
            if ('\n' == b) lineTimes.Add(chip.TimePicoseconds);
        };
        chip.RunSeconds(3.5);
        Assert.True(chip.IsRiscV(0));
        Assert.True(chip.IsRiscV(1));
        Assert.Equal(string.Concat(Enumerable.Repeat("Hello, world!\r\n", 4)), chip.Console.ToString());
        Assert.Equal(150_000_000ul, chip.Clocks.SystemHz);
        for (int i = 1; lineTimes.Count > i; ++i)
            Assert.InRange((double)(lineTimes[i] - lineTimes[i - 1]) / Millisecond, 1001.2, 1001.4);
        // Core 1 waits in the ROM, in H3.BLOCK, for core 0 to launch it.
        Assert.True(chip.RiscVCores[1].Asleep);
        Assert.True(Rp2350Bus.RomSize > chip.RiscVCores[1].Pc);
    }

    [Fact(DisplayName = "RP2350 RISC-V: hello_multicore launches core 1 and the cores exchange a word through the FIFOs")]
    public void HelloMulticore()
    {
        var chip = Boot("hello_multicore");
        RunUntil(chip, "Its all gone well on core 1!", 1);
        RunUntil(chip, "It's all gone well on core 0!", 1);
        Assert.StartsWith("Hello, multicore!\r\n", chip.Console.ToString());
        Assert.True(Rp2350Chip.FlashBase <= chip.RiscVCores[1].Pc);
    }

    [Fact(DisplayName = "RP2350 RISC-V: hello_timer's alarm fires after 2 s and its repeating timer every 500 ms")]
    public void HelloTimer()
    {
        var chip = Boot("hello_timer");
        double alarm = RunUntil(chip, "fired!", 3);
        double first = RunUntil(chip, "Repeat at", 1);
        Assert.InRange(alarm, 2000, 2100);
        Assert.InRange(first - alarm, 490, 510);
    }

    [Fact(DisplayName = "RP2350 RISC-V: blink toggles the Pico 2's LED (GPIO 25) every 250 ms")]
    public void Blink()
    {
        var chip = Boot("blink");
        // The reset that changes the architecture rebuilds the GPIO block.
        while (!chip.IsRiscV(0)) chip.RunRound();
        var changes = new List<(bool Level, ulong Time)>();
        chip.Gpio.PinChanged = (pin, level) =>
        {
            if (25 == pin) changes.Add((level, chip.TimePicoseconds));
        };
        chip.RunSeconds(1.1);
        Assert.InRange(changes.Count, 4, 5);
        for (int i = 1; changes.Count > i; ++i)
        {
            Assert.NotEqual(changes[i - 1].Level, changes[i].Level);
            Assert.InRange((double)(changes[i].Time - changes[i - 1].Time) / Millisecond, 249.9, 250.1);
        }
    }

    [Fact(DisplayName = "RP2350 RISC-V: hello_watchdog's reset keeps the RISC-V cores, and the program sees the reboot reason")]
    public void HelloWatchdog()
    {
        var chip = Boot("hello_watchdog");
        RunUntil(chip, "Waiting to be rebooted by watchdog", 1);
        RunUntil(chip, "Rebooted by Watchdog!", 1);
        Assert.True(chip.IsRiscV(0));
    }

    [Theory(DisplayName = "RP2350 RISC-V: programs from pico-examples print what they do on real boards")]
    [InlineData("hello_gpio_irq", "Hello GPIO IRQ\r\n")]
    [InlineData("hello_dma", "Hello, world! (from DMA)")]
    [InlineData("multicore_runner", "Fibonacci 10 is 55\r\n")]
    [InlineData("dma_control_blocks", "DMA finished.")]
    [InlineData("sniff_crc", "CRC32 check is good")]
    [InlineData("flash_xip_stream", "DMA complete")]
    [InlineData("hello_otp", "Locked read failed as expected")]
    public void Program(string program, string text) => RunUntil(Boot(program), text, 1);

    [Fact(DisplayName = "RP2350: ARCHSEL takes effect at the next reset, survives a watchdog reset, and is lost with the power")]
    public void ArchitectureSelection()
    {
        var chip = new Rp2350Chip();
        chip.LoadRom(new byte[Rp2350Bus.RomSize]);
        new CoreBus(chip.Bus, 0).Write32(ArchitectureSelect, 1);
        Assert.False(chip.IsRiscV(0));
        // WATCHDOG_CTRL.TRIGGER, and SYSCFG's or PSM's selection left at its reset value.
        new CoreBus(chip.Bus, 0).Write32(0x400D_8000, 1u << 31);
        for (int i = 0; 1000 > i; ++i) chip.RunRound();
        Assert.True(chip.IsRiscV(0));
        Assert.False(chip.IsRiscV(1));
        Assert.Equal(1u, new CoreBus(chip.Bus, 0).Read32(ArchitectureStatus));
        chip.Reset();
        Assert.False(chip.IsRiscV(0));
    }

    [Fact(DisplayName = "RP2350: OTP's BOOT_ARCH starts the RISC-V cores, and RISCV_DISABLE and SECURE_BOOT_ENABLE keep the Arm ones")]
    public void ArchitectureFuses()
    {
        var chip = new Rp2350Chip();
        for (int copy = 0; 3 > copy; ++copy) chip.Otp.Program(0x40 + copy, 1u << 3);
        chip.Reset();
        Assert.True(chip.IsRiscV(0) && chip.IsRiscV(1));
        for (int copy = 0; 3 > copy; ++copy) chip.Otp.Program(0x38 + copy, 1u << 1);
        chip.Reset();
        Assert.False(chip.IsRiscV(0) || chip.IsRiscV(1));
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(ArchitectureSelect, 3);
        Assert.Equal(0u, bus.Read32(ArchitectureSelect));
        for (int copy = 0; 3 > copy; ++copy) chip.Otp.Program(0x38 + copy, 0);
        for (int copy = 0; 3 > copy; ++copy) chip.Otp.Program(0x40 + copy, 1u << 3 | 1);
        chip.Reset();
        Assert.False(chip.IsRiscV(0));
    }

    [Fact(DisplayName = "RP2350: RISCV_SOFTIRQ's low bits set and its high bits clear each core's software interrupt")]
    public void SoftwareInterrupts()
    {
        var chip = RunProgram(RiscVEncoder.J(0, 0));
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(Sio + 0x1A0, 2);
        chip.RunRound();
        Assert.Equal(0u, chip.RiscVCores[0].InterruptLines & 8);
        Assert.Equal(8u, chip.RiscVCores[1].InterruptLines & 8);
        Assert.Equal(0x0202u, bus.Read32(Sio + 0x1A0));
        bus.Write32(Sio + 0x1A0, 0x0301);
        Assert.Equal(0x0101u, bus.Read32(Sio + 0x1A0));
        chip.RunRound();
        Assert.Equal(8u, chip.RiscVCores[0].InterruptLines & 8);
        Assert.Equal(0u, chip.RiscVCores[1].InterruptLines & 8);
    }

    [Fact(DisplayName = "RP2350: each core has its own MTIMECMP, which wakes a RISC-V core from WFI at its cycle")]
    public void TimerCompare()
    {
        // mie.MTIE set, then WFI, then a store of 1 at 0x20002000.
        var chip = RunProgram(
            RiscVEncoder.Csr(2, 0, RiscVCpu.Mie, 5),
            RiscVEncoder.Wfi,
            RiscVEncoder.Store("sw", 6, 7, 0),
            RiscVEncoder.J(0, 0));
        var core = chip.RiscVCores[0];
        core.SetX(5, 1u << RiscVCpu.MachineTimerInterrupt);
        core.SetX(6, 1);
        core.SetX(7, Sram + 0x2000);
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(Sio + 0x1A4, 3); // EN and FULLSPEED
        const uint cycles = 100_000;
        bus.Write32(Sio + 0x1B8, cycles);
        bus.Write32(Sio + 0x1BC, 0);
        Assert.Equal(0xFFFF_FFFFu, new CoreBus(chip.Bus, 1).Read32(Sio + 0x1B8));
        ulong start = chip.SystemCycles;
        while (0 == bus.Read32(Sram + 0x2000) && start + 2 * cycles > chip.SystemCycles) chip.RunRound();
        Assert.InRange(chip.SystemCycles - start, cycles, cycles + 200);
        Assert.False(chip.Bus.Sio.TimerInterrupt(1));
    }

    [Fact(DisplayName = "RP2350: H3.UNBLOCK reaches both RISC-V cores")]
    public void Unblock()
    {
        const uint unblock = 0x0010_2033, block = 0x0000_2033;
        var chip = RunProgram(RiscVEncoder.Addi(0, 0, 0), RiscVEncoder.J(-4, 0));
        for (int i = 0; 10 > i; ++i) chip.RunRound();
        Assert.True(chip.RiscVCores[1].Asleep);
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(Sram + 0x1004, RiscVEncoder.J(0, 0));
        bus.Write32(Sram, unblock);
        bus.Write32(Sram + 4, block); // falls through: core 0's own signal reaches it
        bus.Write32(Sram + 8, RiscVEncoder.J(0, 0));
        chip.RiscVCores[0].Pc = Sram;
        chip.RiscVCores[0].InvalidateCode();
        for (int i = 0; 10 > i; ++i) chip.RunRound();
        Assert.Equal(Sram + 8, chip.RiscVCores[0].Pc);
        Assert.False(chip.RiscVCores[1].Asleep);
    }

    [Fact(DisplayName = "RP2350: a RISC-V core faults on code in peripheral space and on data its memory protection refuses")]
    public void AccessFaults()
    {
        var chip = RunProgram(RiscVEncoder.Jalr(0, 5, 0));
        var core = chip.RiscVCores[0];
        const uint handler = Sram + 0x800;
        new CoreBus(chip.Bus, 0).Write32(handler, RiscVEncoder.J(0, 0));
        core.TryWriteCsr(RiscVCpu.Mtvec, handler);
        core.SetX(5, 0x4000_0000);
        chip.RunRound();
        core.TryReadCsr(RiscVCpu.Mcause, out uint cause);
        core.TryReadCsr(RiscVCpu.Mepc, out uint pc);
        Assert.Equal((uint)RiscVCpu.InstructionAccessFault, cause);
        Assert.Equal(0x4000_0000u, pc);
        // Region 0 over 0x20003000 to 0x2000301F, applied to machine mode, readable only.
        var pmp = chip.RiscVCsrs[0].Protection;
        pmp.Write(Hazard3Pmp.Pmpaddr0, 0x2000_3000 >> 2 | 3);
        pmp.Write(Hazard3Pmp.Pmpcfg0, 0x9C);
        Assert.Equal(0u, core.Bus.Read32(0x2000_3000));
        var refused = Assert.Throws<RiscVBusException>(() => core.Bus.Write32(0x2000_3000, 1));
        Assert.True(refused.Write);
        core.Bus.Write32(0x2000_3020, 1);
    }

    [Fact(DisplayName = "RP2350: the exclusive monitor holds 16 bytes of SRAM for each core, until the other core or the DMA writes there")]
    public void ExclusiveMonitor()
    {
        var monitor = new ExclusiveMonitor();
        var lost = new List<int>();
        monitor.Lost = lost.Add;
        Assert.True(monitor.Read(0, 0x2000_0104));
        monitor.Written(0, 0x2000_0104); // its own write changes nothing
        monitor.Written(1, 0x2000_0110); // the next granule
        Assert.True(monitor.Write(0, 0x2000_0108));
        Assert.False(monitor.Write(0, 0x2000_0108));
        monitor.Read(0, 0x2000_0100);
        monitor.Read(1, 0x2000_0100);
        monitor.Written(1, 0x2000_010C);
        Assert.Equal([0], lost);
        Assert.False(monitor.Write(0, 0x2000_0100));
        Assert.True(monitor.Write(1, 0x2000_0100));
        monitor.Read(1, 0x2000_0100);
        monitor.Written(UBoardSim.Rp2350.ExclusiveMonitor.Dma, 0x2000_0100);
        Assert.Equal([0, 1], lost);
        Assert.False(monitor.Read(0, 0x4000_0000));
        Assert.False(monitor.Read(0, 0x2008_2000));
        Assert.False(monitor.Reserved);
    }

    [Fact(DisplayName = "RP2350: GDB sees the RISC-V cores with Hazard3's CSRs once the chip runs them, steps and stops them, and a reset keeps them")]
    public void Debugger()
    {
        var chip = RunProgram(RiscVEncoder.Addi(10, 10, 1), RiscVEncoder.Addi(10, 10, 1), RiscVEncoder.Ebreak, RiscVEncoder.J(0, 0));
        var stub = new SelectedGdbStub(() =>
            chip.IsRiscV(0) ? new RiscVGdbStub(chip, RiscVGdbStub.Hazard3CsrNames) : new ArmGdbStub(chip));

        string RunToStop()
        {
            for (int round = 0; 1000 > round && !chip.Execution.Halted; ++round) chip.RunRound();
            Assert.True(chip.Execution.Halted);
            return stub.TakeStopReply()!;
        }

        string Pc(int thread)
        {
            stub.Handle($"Hg{thread}");
            return stub.Handle("p20")!;
        }

        stub.Attach();
        string description = stub.Handle("qXfer:features:read:target.xml:0,ffff")!;
        Assert.Contains("riscv:rv32", description);
        foreach (string name in new[] { "meinext", "meicontext", "msleep", "pmpcfgm0", "tdata1" })
            Assert.Contains($"name=\"{name}\"", description);
        Assert.Equal("00000020", Pc(1));
        Assert.Null(stub.Handle("vCont;s:1"));
        Assert.StartsWith("T05", RunToStop());
        Assert.Equal("04000020", Pc(1));
        Assert.Equal("01000000", stub.Handle("pa"));
        Assert.Null(stub.Handle("c"));
        Assert.StartsWith("T05", RunToStop());
        Assert.Equal("08000020", Pc(1));
        Assert.Equal("OK", stub.Handle("qRcmd," + Convert.ToHexString("reset"u8)));
        Assert.True(chip.IsRiscV(0));
        Assert.Equal("fc7d0000", Pc(1));
        stub.Detach();
        chip.Otp.Program(0x40, 0);
        chip.Otp.Program(0x41, 0);
        chip.Reset();
        stub.Attach();
        Assert.Contains("org.gnu.gdb.arm", stub.Handle("qXfer:features:read:target.xml:0,ffff"));
    }

    [Fact(DisplayName = "RP2350: a RISC-V core's User mode is Non-secure on the bus: it has the Non-secure SIO, and ACCESSCTRL refuses it a UART")]
    public void UserModeBusAccess()
    {
        const uint user = Sram + 0x100, handler = Sram + 0x200, uart0Control = 0x4007_0030, doorbellInSet = 0x188;
        const int loadFault = 5, everything = 0x1F;
        var chip = RunProgram(
            RiscVEncoder.Csr(1, 0, RiscVCpu.Mtvec, 5),
            RiscVEncoder.Csr(1, 0, Hazard3Pmp.Pmpaddr0, 6),
            RiscVEncoder.Csr(1, 0, Hazard3Pmp.Pmpcfg0, 7),
            RiscVEncoder.Csr(1, 0, RiscVCpu.Mepc, 8),
            RiscVEncoder.Csr(1, 0, RiscVCpu.Mstatus, 0),   // MPP: User mode
            RiscVEncoder.Mret);
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(user, RiscVEncoder.Store("sw", 9, 10, 0));
        bus.Write32(user + 4, RiscVEncoder.I(0, 11, 2, 12, 0x03)); // lw x12, 0(x11)
        bus.Write32(handler, RiscVEncoder.J(0, 0));
        var core = chip.RiscVCores[0];
        core.SetX(5, handler);
        core.SetX(6, uint.MaxValue);
        core.SetX(7, everything);
        core.SetX(8, user);
        core.SetX(9, 1);
        core.SetX(10, Sio + doorbellInSet);
        core.SetX(11, uart0Control);
        uint Csr(int number) => core.TryReadCsr(number, out uint value) ? value : throw new ArgumentOutOfRangeException(nameof(number));
        chip.RunRound();
        Assert.True(chip.Bus.Sio.DoorbellInterrupt(0, true));
        Assert.False(chip.Bus.Sio.DoorbellInterrupt(0, false));
        Assert.Equal(handler, core.Pc);
        Assert.Equal((uint)loadFault, Csr(RiscVCpu.Mcause));
        Assert.Equal(user + 4, Csr(RiscVCpu.Mepc));
    }
}
