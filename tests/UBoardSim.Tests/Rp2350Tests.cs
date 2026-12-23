// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2350;
using UBoardSim.Rp2350.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The RP2350 chip with its Arm cores: its address map, OTP, power manager, SHA-256 accelerator, GPIO and redundancy
/// coprocessors, timers, and programs from pico-examples booting through the boot ROM. The program tests need the
/// boot ROM and the programs, which are not in this repository: set UBOARDSIM_RP2350_ROM to the 32 KB boot ROM image
/// (bootrom-combined.bin from the A4 release of raspberrypi/pico-bootrom-rp2350) and UBOARDSIM_RP2350_PROGRAMS to a
/// folder of UF2 files built from raspberrypi/pico-examples for the pico2 board (hello_serial, hello_multicore,
/// hello_timer, hello_gpio_irq, hello_watchdog, hello_dcp, hello_otp, and blink). Without them those tests are skipped.
/// </summary>
public class Rp2350Tests
{
    const string RomVariable = "UBOARDSIM_RP2350_ROM";
    const string ProgramsVariable = "UBOARDSIM_RP2350_PROGRAMS";
    const ulong Millisecond = 1_000_000_000;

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

    /// <summary>Runs until <paramref name="text"/> has appeared on UART0, or <paramref name="limitSeconds"/> pass;
    /// returns the time it appeared, in milliseconds.</summary>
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

    [Fact(DisplayName = "RP2350: rp2350_audit3 reads the factory board ID, hashes FIPS 180-2's examples with pico_sha256 by words, bytes, and DMA, drains HSTX's FIFO, streams flash words through XIP_CTRL and XIP_AUX, and runs the always-on timer from the crystal and the LPOSC with its alarm, as a Pico 2 W does")]
    public void Audit3()
    {
        var chip = Boot("rp2350_audit3");
        RunUntil(chip, "done", 40);
        string console = chip.Console.ToString();
        // tools/measurements/rp2350_audit3/measured_rp2350.txt has the Pico 2 W's printout.
        Assert.Contains("unique board ID 452ED68DA86C4FB4", console);
        Assert.Contains("000: 204fb4 37a86c 1cd68d 38452e 32e2bc 3ab40c 0dedec 274b60", console);
        const string abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string two = "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1";
        const string million = "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0";
        Assert.Contains("abc:" + abc, console);
        Assert.Contains("abc with DMA:" + abc, console);
        Assert.Contains("two blocks:" + two, console);
        Assert.Contains("two blocks, unaligned:" + two, console);
        Assert.Contains("1M a:" + million, console);
        Assert.Contains("1M a with DMA:" + million, console);
        Assert.Contains("HSTX, clk_sys 150000000 Hz, clk_hstx 150000000 Hz; reset CSR 0x10050600 EXPAND_SHIFT 0x01000100 STAT 0x00000200", console);
        Assert.Contains("9 words written with EN clear: STAT 0x00000508, after clearing WOF 0x00000108", console);
        // The FIFO empties when the shift register takes the eighth word, 7 words of 32 shifts (224 cycles of clk_hstx,
        // clk_sys here) after the first; the board, polling from a cold cache, saw it empty 705 cycles after the start.
        var drain = System.Text.RegularExpressions.Regex.Match(console, @"N_SHIFTS 32: EMPTY after (\d+) cycles");
        Assert.InRange(int.Parse(drain.Groups[1].Value), 224, 1100);
        Assert.Contains("RP2350-15 XIP stream: STAT 0x00000003 CTRL 0x00000083", console);
        var stream = System.Text.RegularExpressions.Regex.Match(console,
            @"after 10 us: STAT 0x00000005 STREAM_CTR 2 STREAM_ADDR 0x00000108; words (\w+)/(\w+) (\w+)/(\w+) (\w+)/(\w+) (\w+)/(\w+); then STAT 0x00000003 STREAM_CTR 0 STREAM_ADDR 0x00000110");
        Assert.True(stream.Success, console);
        for (int i = 1; 8 > i; i += 2) Assert.Equal(stream.Groups[i + 1].Value, stream.Groups[i].Value);
        Assert.Contains("aon_timer_start 1 running 1 TIMER 0x00010002", console);
        Assert.Contains("crystal: 2500 ms of the AON timer", console);
        Assert.Contains("aon_timer_get_time 1002.500", console);
        Assert.Contains("LPOSC: TIMER 0x00020002", console);
        var lposc = System.Text.RegularExpressions.Regex.Match(console, @"LPOSC: (\d+) ms of the AON timer");
        Assert.InRange(int.Parse(lposc.Groups[1].Value), 4646, 4657);
        Assert.Contains("back to the crystal: TIMER 0x00010002", console);
        var alarm = System.Text.RegularExpressions.Regex.Match(console, @"alarm 1.5 s ahead fired after (\d+) us; TIMER 0x00010052 INTR 0x00000002");
        Assert.True(alarm.Success);
        Assert.InRange(int.Parse(alarm.Groups[1].Value), 1499000, 1500100);
        Assert.Contains("after CLEAR: 0 ms, TIMER 0x00010042", console);
        Assert.Contains("write without the password: TIMER 0x00010042 BADPASSWD 1", console);
    }

    [Fact(DisplayName = "RP2350: hello_serial boots through the ROM's checks and flash scan at 150 MHz and prints once a second")]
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
        Assert.Equal(150_000_000ul, chip.Clocks.SystemHz);
        Assert.Equal(12_000_000ul, chip.Clocks.ReferenceHz);
        // printf waits until UART0 has sent the line (stdio_flush), 15 characters at 115200 baud (1.30 ms), before the
        // program sleeps for 1 s.
        for (int i = 1; lineTimes.Count > i; ++i)
            Assert.InRange((double)(lineTimes[i] - lineTimes[i - 1]) / Millisecond, 1001.2, 1001.4);
        // The boot ROM's redundancy checks all passed, and core 1 waits in the ROM for core 0 to launch it.
        Assert.Empty(chip.Redundancy[0].Failures);
        Assert.True(chip.Cores[1].Sleeping);
        Assert.True(Rp2350Bus.RomSize > chip.Cores[1].Pc);
    }

    [Fact(DisplayName = "RP2350: hello_multicore launches core 1 and the cores exchange a word through the FIFOs")]
    public void HelloMulticore()
    {
        var chip = Boot("hello_multicore");
        RunUntil(chip, "Its all gone well on core 1!", 1);
        RunUntil(chip, "It's all gone well on core 0!", 1);
        Assert.StartsWith("Hello, multicore!\r\n", chip.Console.ToString());
        Assert.True(Rp2350Chip.FlashBase <= chip.Cores[1].Pc);
    }

    [Fact(DisplayName = "RP2350: hello_timer's alarm fires after 2 s and its repeating timer every 500 ms")]
    public void HelloTimer()
    {
        var chip = Boot("hello_timer");
        double start = RunUntil(chip, "Hello Timer!", 1);
        double fired = RunUntil(chip, " fired!", 3);
        // Each character reaches the console as its stop bit ends (86.8 us at 115200 baud), so the line that reports the
        // alarm arrives about 1.3 ms after the alarm.
        Assert.InRange(fired - start, 2000.0, 2003.0);
        double first = RunUntil(chip, "Repeat at ", 1);
        chip.RunSeconds(0.6);
        var repeats = chip.Console.ToString().Split('\n').Where(line => line.StartsWith("Repeat at ")).ToList();
        Assert.Equal(2, repeats.Count);
        long[] times = repeats.Select(line => long.Parse(line["Repeat at ".Length..].Trim())).ToArray();
        // The repeating timer's positive delay runs from the end of each callback, which waits for its line (19
        // characters at 115200 baud, 1.65 ms) to leave UART0.
        Assert.InRange(times[1] - times[0], 501_600, 501_800);
        // The repeating timer starts once the line about the alarm has left UART0, and "Repeat at " takes 10 characters.
        Assert.InRange(first - fired, 500.0, 502.5);
    }

    [Fact(DisplayName = "RP2350: blink toggles the Pico 2's LED (GPIO 25) every 250 ms through the GPIO coprocessor")]
    public void Blink()
    {
        var chip = Boot("blink");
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

    [Fact(DisplayName = "RP2350: hello_gpio_irq reports a rising and a falling edge driven on GPIO 2")]
    public void HelloGpioIrq()
    {
        var chip = Boot("hello_gpio_irq");
        RunUntil(chip, "Hello GPIO IRQ", 1);
        chip.RunSeconds(0.01);
        chip.Gpio.Drive(2, true);
        RunUntil(chip, "GPIO 2 EDGE_RISE", 0.01);
        chip.Gpio.Drive(2, false);
        RunUntil(chip, "GPIO 2 EDGE_FALL", 0.01);
    }

    [Fact(DisplayName = "RP2350: hello_watchdog lets the watchdog reset the chip and sees the reboot reason")]
    public void HelloWatchdog()
    {
        var chip = Boot("hello_watchdog");
        RunUntil(chip, "Clean boot", 1);
        RunUntil(chip, "Rebooted by Watchdog!", 3);
        Assert.Equal(2, chip.ResetCount);
    }

    [Fact(DisplayName = "RP2350: hello_dcp's dot products, IIR filter, and FFT butterflies come out right through the double-precision coprocessor")]
    public void HelloDcp()
    {
        var chip = Boot("hello_dcp");
        RunUntil(chip, "Radix-4 butterfly", 1);
        chip.RunSeconds(0.01);
        string output = chip.Console.ToString();
        Assert.Contains("(1,2,3).(4,5,6)=32\r\n", output);
        Assert.Contains("(1+pow(2,-20),2,3).(1-pow(2,-20),5,6)=28.999999999999091\r\n", output);
        Assert.Contains("y[ 1]=0.594416\r\n", output);
        Assert.Contains("Radix-2 DIF butterfly of (2+3j,5+7j) with twiddle factor (1.5+2.5j)=(7+10j,5.5-13.5j)", output);
        Assert.Contains("Radix-4 butterfly of (2+3j,5+7j,11+17j,41+43j)=(59+70j,-33-30j,-45+22j,27-50j)", output);
    }

    [Fact(DisplayName = "RP2350: the double-precision coprocessor's engaged flag and state survive a save and restore in mid-sequence")]
    public void DoubleCoprocessorSaveRestore()
    {
        var dcp = new DoubleCoprocessor();
        static (uint, uint) Split(double value) => ((uint)BitConverter.DoubleToUInt64Bits(value), (uint)(BitConverter.DoubleToUInt64Bits(value) >> 32));
        static double Join((uint Low, uint High) words) => BitConverter.UInt64BitsToDouble((ulong)words.High << 32 | words.Low);
        var (a0, a1) = Split(1.5);
        var (b0, b1) = Split(2.25);
        dcp.Write64(1, 0, a0, a1);                                  // WXUP
        Assert.True(dcp.Engaged);
        Assert.Equal(1u << 31, dcp.Read(0, 0, 0, 1, true) & (1u << 31));    // PCMP sees the engaged flag
        // An interrupting handler saves the state (PXMD, PYMD, REFD), uses the coprocessor, and restores it.
        var savedX = dcp.Read64(0, 8, true);
        var savedY = dcp.Read64(0, 9, true);
        var savedStatus = dcp.Read64(0, 10, false);
        Assert.False(dcp.Engaged);
        var (c0, c1) = Split(10.0);
        dcp.Write64(1, 0, c0, c1);
        dcp.Write64(1, 1, c0, c1);
        Assert.Equal(20.0, Join(dcp.Read64(1, 0, false)));         // RDDA
        dcp.Write64(0, 0, savedX.Low, savedX.High);                 // WXMD
        dcp.Write64(0, 1, savedY.Low, savedY.High);                 // WYMD
        dcp.Write64(0, 2, savedStatus.Low, savedStatus.High);       // WEFD
        // The interrupted sequence goes on: WYUP, then the product.
        dcp.Write64(1, 1, b0, b1);
        Assert.Equal(1.5 * 2.25, Join(dcp.Read64(5, 0, false)));    // RDDM
        Assert.False(dcp.Engaged);
    }

    [Fact(DisplayName = "RP2350: the SHA-256 accelerator hashes a padded block written byte-swapped through WDATA")]
    public void Sha256Block()
    {
        var sha = new Sha256();
        sha.Write(0x00, 0x1201);
        // "abc" with its padding, as little-endian words (BSWAP is on at reset).
        sha.Write(0x04, 0x8063_6261);
        for (int i = 1; 15 > i; ++i) sha.Write(0x04, 0);
        sha.Write(0x04, 0x1800_0000);
        uint[] expected = [0xBA7816BF, 0x8F01CFEA, 0x414140DE, 0x5DAE2223, 0xB00361A3, 0x96177A9C, 0xB410FF61, 0xF20015AD];
        for (uint i = 0; 8 > i; ++i) Assert.Equal(expected[i], sha.Read(0x08 + 4 * i));
        Assert.Equal(6u, sha.Read(0x00) & 6);
    }

    [Fact(DisplayName = "RP2350: OTP rows read through the ECC and raw windows, ECC corrects one wrong bit, and CRITICAL takes the 3-of-8 vote of CRIT1")]
    public void OtpReads()
    {
        var chip = new Rp2350Chip();
        uint code = Otp.EccEncode(0x3456);
        chip.Otp.Program(0x400, code);
        chip.Otp.Program(0x401, Otp.EccEncode(0xABCD) ^ (1u << 3));                // one wrong data bit
        chip.Otp.Program(0x402, Otp.EccEncode(0x1111) ^ (1u << 18));               // one wrong parity bit
        chip.Otp.Program(0x403, Otp.EccEncode(0x2222) ^ 0x3);                      // two wrong bits
        chip.Otp.Program(0x404, ~Otp.EccEncode(0x5555) & 0x3F_FFFF | 0xC0_0000);  // stored inverted (BRP)
        for (int copy = 0; 3 > copy; ++copy) chip.Otp.Program(0x40 + copy, 1);
        var bus = new CoreBus(chip.Bus, 0);
        Assert.Equal(0xABCD_3456u, bus.Read32(0x4013_0000 + 0x400 * 2));
        Assert.Equal(code, bus.Read32(0x4013_4000 + 0x400 * 4));
        Assert.Equal(code, bus.Read32(0x4013_C000 + 0x400 * 4));
        Assert.Equal(0x1111u, bus.Read16(0x4013_0000 + 0x402 * 2));
        Assert.Equal(0x2221u, bus.Read16(0x4013_0000 + 0x403 * 2));
        Assert.Throws<ArmBusException>(() => bus.Read32(0x4013_8000 + 0x402 * 2));
        Assert.Equal(0x5555u, bus.Read16(0x4013_0000 + 0x404 * 2));
        // SECURE_BOOT_ENABLE: set in 3 of the 8 copies.
        Assert.Equal(1u, bus.Read32(0x4012_0148));
        chip.Otp.Program(0x42, 0);
        Assert.Equal(0u, bus.Read32(0x4012_0148));
    }

    [Fact(DisplayName = "RP2350: hello_otp programs ECC and raw rows through the boot ROM, sees ECC correct one bit, is refused clearing bits, and locks a page")]
    public void HelloOtp()
    {
        var chip = Boot("hello_otp");
        RunUntil(chip, "Locked read failed as expected", 2);
        chip.RunSeconds(0.05);
        string output = chip.Console.ToString();
        Assert.Contains("ECC Write succeeded\r\n", output);
        Assert.Contains("ECC Data read is \"Hello from OTP\"\r\n", output);
        Assert.Contains("Raw overwrite of ECC data succeeded\r\n", output);
        // Two bits flipped in the first row stay wrong; one bit flipped in another row is corrected.
        Assert.Contains("ECC Data read is now \"xello from OTP\"\r\n", output);
        Assert.Contains("Overwrite of ECC data failed as expected\r\n", output);
        Assert.Contains("Raw Data read is \"Hello from OTP\"\r\n", output);
        Assert.Contains("Raw Data read is now \"~o~~o~~~oo~o~~\"\r\n", output);
        Assert.Contains("OTP Software Lock Done\r\n", output);
        Assert.DoesNotContain("ERROR", output);
        Assert.Equal(Otp.EccEncode(0x6C6C), chip.Otp.Row(0x401));
    }

    [Fact(DisplayName = "RP2350: POWMAN writes need the 0x5AFE password, atomic set and clear included, except to the scratch registers")]
    public void PowmanPassword()
    {
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        const uint Pwrup0 = 0x4010_008C;
        bus.Write32(Pwrup0, 0x0123);
        Assert.Equal(0x3Fu, bus.Read32(Pwrup0));
        Assert.Equal(1u, bus.Read32(0x4010_0000));
        bus.Write32(Pwrup0, 0x5AFE_0123);
        Assert.Equal(0x0123u, bus.Read32(Pwrup0));
        bus.Write32(Pwrup0 + 0x3000, 0x5AFE_0003);
        Assert.Equal(0x0120u, bus.Read32(Pwrup0));
        bus.Write32(Pwrup0 + 0x2000, 0x5AFE_0001);
        Assert.Equal(0x0121u, bus.Read32(Pwrup0));
        // BADPASSWD clears when written with the password.
        bus.Write32(0x4010_0000, 0x5AFE_0001);
        Assert.Equal(0u, bus.Read32(0x4010_0000));
        const uint Scratch0 = 0x4010_00B0;
        bus.Write32(Scratch0, 0x1234_5678);
        Assert.Equal(0x1234_5678u, bus.Read32(Scratch0));
        Assert.Equal(0u, bus.Read32(0x4010_0000));
    }

    [Fact(DisplayName = "RP2350: ROM writes are ignored, the boot RAM has atomic aliases, and XIP reads go through ATRANS")]
    public void AddressMap()
    {
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(0x0000_0010, 0x1234_5678);
        Assert.Equal(0u, bus.Read32(0x0000_0010));
        bus.Write32(0x400E_0100, 0xF0);
        bus.Write32(0x400E_2100, 0x0F);
        Assert.Equal(0xFFu, bus.Read32(0x400E_0100));
        bus.Write32(0x400E_3100, 0x11);
        Assert.Equal(0xEEu, bus.Read32(0x400E_0100));
        chip.LoadFlash(0x1000, [1, 2, 3, 4]);
        Assert.Equal(0x0403_0201u, bus.Read32(0x1000_1000));
        Assert.Equal(0x0403_0201u, bus.Read32(0x1C00_1000));
        // ATRANS1 maps the second 4 MB window onto flash offset 0 (BASE 0, SIZE 0x400 pages).
        bus.Write32(0x400D_0038, 0x0400_0000);
        Assert.Equal(0x0403_0201u, bus.Read32(0x1040_1000));
        Assert.Throws<ArmBusException>(() => bus.Read32(0x3000_0000));
    }

    [Fact(DisplayName = "RP2350: the GPIO coprocessor drives pins through SIO's output and output enable, and reads inputs")]
    public void GpioCoprocessorPins()
    {
        var gpio = new Gpio();
        var unit = new GpioCoprocessor(gpio, new QspiBank(gpio, new QspiPins()));
        gpio.Control[5] = Gpio.FunctionSio;
        gpio.Pad[5] = 0x40;
        unit.Write(0, 0, 4, 0, 1u << 5);        // gpioc_lo_oe_put
        unit.Write(6, 0, 0, 0, 5);              // gpioc_bit_out_set
        Assert.True(gpio.Level(5));
        Assert.Equal(1u << 5, unit.Read(0, 0, 8, 0, false) & (1u << 5));
        unit.Write64(4, 0, 5, 0);               // gpioc_bit_out_put(5, false)
        Assert.False(gpio.Level(5));
        unit.Write64(10, 0, 1u << 5, 0);        // gpioc_index_out_set(0, mask)
        Assert.True(gpio.Level(5));
        unit.Write(1, 0, 0, 0, 1u << 5);        // gpioc_lo_out_xor
        Assert.False(gpio.Level(5));
        Assert.Throws<ArmCoprocessorException>(() => unit.Operate(0, 0, 0, 0, 0));
    }

    [Fact(DisplayName = "RP2350: PSM FRCE_OFF.PROC1, as multicore_reset_core1 uses it, holds core 1, which then starts in the boot ROM and sends core 0 a 0")]
    public void ResetCore1()
    {
        const uint forceOffSet = 0x4001_A004, forceOffClear = 0x4001_B004, done = 0x4001_800C, core1 = 1u << 24;
        const uint fifoStatus = 0xD000_0050, fifoRead = 0xD000_0058;
        var chip = Boot("hello_multicore");
        RunUntil(chip, "It's all gone well on core 0!", 1);
        var bus = new CoreBus(chip.Bus, 0);
        while (0 != (bus.Read32(fifoStatus) & 1)) bus.Read32(fifoRead);
        Assert.True(Rp2350Chip.FlashBase <= chip.Cores[1].Pc);
        bus.Write32(forceOffSet, core1);
        Assert.Equal(0x01FF_FFFFu & ~core1, bus.Read32(done));
        ulong cycles = chip.Cores[1].Cycles;
        chip.RunSeconds(0.0001);
        Assert.Equal(cycles, chip.Cores[1].Cycles);
        bus.Write32(forceOffClear, core1);
        Assert.Equal(0x01FF_FFFFu, bus.Read32(done));
        chip.RunSeconds(0.001);
        Assert.True(Rp2350Bus.RomSize > chip.Cores[1].Pc);
        Assert.Empty(chip.Redundancy[1].Failures);
        Assert.Equal(1u, bus.Read32(fifoStatus) & 1);
        Assert.Equal(0u, bus.Read32(fifoRead));
    }

    [Fact(DisplayName = "RP2350: core 1 takes the architecture ARCHSEL selects when FRCE_OFF.PROC1 releases it")]
    public void ResetCore1ToRiscV()
    {
        const uint forceOff = 0x4001_8004, architecture = 0x4012_0158, architectureStatus = 0x4012_015C;
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(architecture, 3);
        Assert.Equal(0u, bus.Read32(architectureStatus));
        bus.Write32(forceOff, 1u << 24);
        bus.Write32(forceOff, 0);
        Assert.Equal(2u, bus.Read32(architectureStatus));
        Assert.Equal((false, true), (chip.IsRiscV(0), chip.IsRiscV(1)));
    }

    [Fact(DisplayName = "RP2350: the glitch detector's TRIG_FORCE sets TRIG_STATUS, and resets the chip when ARM or the OTP arms it; LOCK holds its settings")]
    public void GlitchDetectorForced()
    {
        const uint detector = 0x4015_8000, arm = detector, disarm = detector + 4, sensitivity = detector + 8, locked = detector + 0xC,
            status = detector + 0x10, force = detector + 0x14, chipReset = 0x4010_002C, scratch = 0x400D_800C, powerScratch = 0x4010_00B0;
        const uint notArmed = 0x5BAD, hadGlitch = 1u << 26;
        var chip = new Rp2350Chip();
        CoreBus Bus() => new(chip.Bus, 0);
        Bus().Write32(scratch, 0x1234);
        Bus().Write32(powerScratch, 0x5678);
        Assert.Equal(notArmed, Bus().Read32(arm));
        Bus().Write32(force, 5);
        chip.RunRound();
        Assert.Equal((0, 5u), (chip.ResetCount, Bus().Read32(status)));
        Assert.Equal(0u, Bus().Read32(force));
        Bus().Write32(status, 4);
        Assert.Equal(1u, Bus().Read32(status));

        Bus().Write32(arm, 0);
        Bus().Write32(force, 2);
        chip.RunRound();
        Assert.Equal((1, 3u), (chip.ResetCount, Bus().Read32(status)));
        Assert.Equal(hadGlitch, Bus().Read32(chipReset) & ~1u);
        Assert.Equal((0u, 0x5678u), (Bus().Read32(scratch), Bus().Read32(powerScratch)));
        Assert.Equal(notArmed, Bus().Read32(arm));

        Bus().Write32(locked, 1);
        Bus().Write32(arm, 0);
        Bus().Write32(sensitivity, 0xDE);
        Bus().Write32(locked, 0);
        Assert.Equal((notArmed, 0u, 1u), (Bus().Read32(arm), Bus().Read32(sensitivity), Bus().Read32(locked)));

        // CRIT1.GLITCH_DETECTOR_ENABLE arms it from the next reset on, unless DISARM holds its pattern.
        for (int copy = 0; 8 > copy; ++copy) chip.Otp.Program(0x40 + copy, 1u << 4);
        chip.Reset();
        Assert.Equal(0u, Bus().Read32(status));
        Bus().Write32(disarm, 0xDCAF);
        Bus().Write32(force, 1);
        chip.RunRound();
        Assert.Equal(2, chip.ResetCount);
        Bus().Write32(disarm, 0);
        Bus().Write32(force, 1);
        chip.RunRound();
        Assert.Equal(3, chip.ResetCount);
    }

    [Fact(DisplayName = "RP2350: the redundancy coprocessor checks canaries, booleans, and the step count once salted")]
    public void RedundancyChecks()
    {
        var rcp = new RedundancyCoprocessor(0);
        Assert.Equal(RedundancyCoprocessor.False, rcp.Read(1, 0, 0, 0, false));
        Assert.Throws<ArmCoprocessorException>(() => rcp.Read(0, 1, 2, 1, false));
        rcp.Write64(8, 0, 0x1234_5678, 0x9ABC_DEF0);
        Assert.Equal(RedundancyCoprocessor.True, rcp.Read(1, 0, 0, 0, false));
        uint canary = rcp.Read(0, 1, 2, 1, false);
        rcp.Write(0, 1, 2, 1, canary);
        Assert.Throws<ArmCoprocessorException>(() => rcp.Write(0, 1, 3, 1, canary));
        rcp.Write(2, 0, 0, 0, RedundancyCoprocessor.True);
        Assert.Throws<ArmCoprocessorException>(() => rcp.Write(2, 0, 0, 0, RedundancyCoprocessor.False));
        rcp.Write(4, 0, 5, 0, 0);
        rcp.Write(5, 0, 5, 1, 0);
        rcp.Write(5, 0, 6, 1, 0);
        Assert.Throws<ArmCoprocessorException>(() => rcp.Write(5, 0, 6, 1, 0));
        rcp.Write64(7, 0, 42, 42);
        Assert.Throws<ArmCoprocessorException>(() => rcp.Write64(7, 0, 42, 43));
        Assert.Equal(5, rcp.Failures.Count);
    }

    [Fact(DisplayName = "RP2350: TIMER0 counts the tick generator's 1 µs ticks from the 12 MHz clk_ref and fires an alarm")]
    public void TimerTicks()
    {
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(0x4004_8000, 0x00FA_BAA0);  // XOSC on
        bus.Write32(0x4001_0030, 2);            // clk_ref from XOSC
        bus.Write32(0x4010_801C, 12);           // TIMER0 tick: 12 cycles
        bus.Write32(0x4010_8018, 1);
        bus.Write32(0x4002_3000, 1u << 23);     // TIMER0 out of reset
        bus.Write32(0x400B_0040, 1);            // INTE alarm 0
        bus.Write32(0x400B_0010, 1000);         // ALARM0
        foreach (var core in chip.Cores) core.Reset();
        while (0 == (bus.Read32(0x400B_003C) & 1) && 2 * Millisecond > chip.TimePicoseconds) chip.RunRound();
        Assert.InRange((double)chip.TimePicoseconds / Millisecond, 0.999, 1.01);
        Assert.Equal(1u, chip.Timers[0].InterruptLines);
    }

    [Fact(DisplayName = "RP2350: GPIO_NSMASK0 and GPIO_NSMASK1 take writes without ACCESSCTRL's password, the other registers only with it, and the SWD pad resets to 0x5A")]
    public void AccessctrlNsMaskAndSwdPad()
    {
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        const uint NsMask0 = 0x4006_000C, NsMask1 = 0x4006_0010, Rom = 0x4006_0014;
        bus.Write32(NsMask0, 0x8000_0001);
        Assert.Equal(0x8000_0001u, bus.Read32(NsMask0));
        bus.Write32(NsMask0 + 0x2000, 0x0001_0000);   // atomic set, as pico-sdk's gpio_assign_to_ns
        bus.Write32(NsMask0 + 0x3000, 0x0000_0001);   // atomic clear
        Assert.Equal(0x8001_0000u, bus.Read32(NsMask0));
        bus.Write32(NsMask1, 0xFFFF_FFFF);
        Assert.Equal(0xFF00_FFFFu, bus.Read32(NsMask1));
        Assert.Throws<ArmBusException>(() => bus.Write32(Rom, 0x0000_0000));
        Assert.Equal(0xFFu, bus.Read32(Rom));
        bus.Write32(Rom, 0xACCE_0000);
        Assert.Equal(0u, bus.Read32(Rom));
        Assert.Equal(0x5Au, bus.Read32(0x4003_80C4));  // SWCLK
        Assert.Equal(0x5Au, bus.Read32(0x4003_80C8));  // SWD
    }

    [Fact(DisplayName = "RP2350: QMI direct mode holds DIRECT_TX until chip select, and sends a 16-bit entry's low byte first")]
    public void QmiDirectMode()
    {
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        const uint Csr = 0x400D_0000, Tx = 0x400D_0004, Rx = 0x400D_0008;
        bus.Write32(Tx, 0x9F);                                   // JEDEC ID, written with EN clear as the boot ROM does
        Assert.Equal(0u, bus.Read32(Csr) & (1u << 11));          // TXEMPTY clear: it waits
        bus.Write32(Csr, 0x5);                                   // EN and ASSERT_CS0N
        Assert.Equal(1u << 11, bus.Read32(Csr) & (1u << 11));
        bus.Write32(Tx, 1u << 18);                               // 16 bits: the ID's first two bytes
        bus.Write32(Tx, 0);
        bus.Write32(Csr, 0x1);
        Assert.Equal(0xFFu, bus.Read32(Rx));
        Assert.Equal(0x40EFu, bus.Read32(Rx));                   // the first byte back is the low byte
        Assert.Equal(0x16u, bus.Read32(Rx));                     // 4 MB
    }

    [Fact(DisplayName = "RP2350: the frequency counter measures the source FC0_SRC numbers, and SYST_CALIB reads 0x2710")]
    public void FrequencyCounterSources()
    {
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        uint Measure(uint source)
        {
            bus.Write32(0x4001_00A0, source);
            return bus.Read32(0x4001_00A8) >> 5;
        }
        Assert.Equal((uint)(chip.Clocks.ReferenceHz / 1000), Measure(8));
        Assert.Equal((uint)(chip.Clocks.SystemHz / 1000), Measure(9));
        Assert.Equal(0u, Measure(6));                                // GPIN0
        Assert.Equal(32u, Measure(14));                              // the low-power oscillator
        Assert.Equal(0x2710u, chip.Cores[0].SysTickCalibration);
    }

    [Fact(DisplayName = "RP2350: a TRNG sample takes 41 cycles plus 850 or 192 sample periods, as fitted to a Pico 2 W")]
    public void TrngTiming()
    {
        ulong now = 0;
        var trng = new UBoardSim.Rp2350.Peripherals.Trng { SystemCycles = () => now };
        Assert.Equal(0x0Fu, trng.Read(0x1C0));
        trng.Write(0x12C, 1);
        now += 41 + 850 * 0xFFFFul - 1;
        Assert.Equal(1u, trng.Read(0x1B8));                          // TRNG_BUSY
        Assert.Equal(0u, trng.Read(0x110));
        ++now;
        Assert.Equal(1u, trng.Read(0x110));                          // TRNG_VALID
        Assert.Equal(0u, trng.Read(0x1B8));
        // pico-sdk's configuration: SAMPLE_CNT1 0 and the decorrelators bypassed.
        trng.Reset();
        trng.Write(0x130, 0);
        trng.Write(0x138, 0xE);
        trng.Write(0x12C, 1);
        now += 232;
        Assert.Equal(1u, trng.Read(0x1B8));
        ++now;
        Assert.Equal(0u, trng.Read(0x1B8));
        for (uint offset = 0x114; 0x128 >= offset; offset += 4) trng.Read(offset);
        Assert.Equal(1u, trng.Read(0x1B8));                          // reading EHR_DATA5 starts the next sample
    }

    /// <summary>A boot ROM image for the M33: core 1 parks; core 0 sets DEMCR.TRCENA and DWT_CTRL.CYCCNTENA, then
    /// stores CYCCNT at 0x20000100 in a loop.</summary>
    static byte[] CycleCountRom()
    {
        uint[] words =
        [
            0x20001000, 0x00000009, 0x4050F04F, 0x28006800, 0x4806D10B, 0x7180F04F, 0x48056001, 0x60012101, 0x68414A04,
            0xBF006011, 0xE7FEE7FB, 0xE000EDFC, 0xE0001000, 0x20000100,
        ];
        return words.SelectMany(BitConverter.GetBytes).ToArray();
    }

    [Fact(DisplayName = "RP2350: DWT CYCCNT counts the core's cycles once DEMCR.TRCENA and CYCCNTENA are set")]
    public void DwtCycleCount()
    {
        var chip = new Rp2350Chip();
        chip.LoadRom(CycleCountRom());
        var bus = new CoreBus(chip.Bus, 0);
        chip.RunSeconds(0.0002);
        uint start = bus.Read32(0x2000_0100);
        ulong startCycles = chip.Cores[0].Cycles;
        chip.RunSeconds(0.001);
        uint counted = bus.Read32(0x2000_0100) - start;
        double expected = chip.Cores[0].Cycles - startCycles;
        Assert.True(1000 < counted);
        Assert.InRange(counted, expected - 16, expected + 16);
    }

    [Fact(DisplayName = "RP2350: SYSRESETREQ restarts the chip, keeps POWMAN.CHIP_RESET and the watchdog scratch registers, and clears REASON")]
    public void SystemResetRequest()
    {
        var chip = new Rp2350Chip();
        chip.LoadRom(CycleCountRom());
        var bus = new CoreBus(chip.Bus, 0);
        Assert.Equal(1u << 16, bus.Read32(0x4010_002C));            // HAD_POR
        bus.Write32(0x400D_800C, 0x1234_5678);
        int resets = chip.ResetCount;
        chip.Cores[0].SystemResetRequested!();
        chip.RunRound();
        Assert.Equal(resets + 1, chip.ResetCount);
        Assert.Equal(1u << 16, bus.Read32(0x4010_002C));
        Assert.Equal(0u, bus.Read32(0x400D_8008));
        Assert.Equal(0x1234_5678u, bus.Read32(0x400D_800C));
    }

    [Fact(DisplayName = "RP2350: core 1's or the DMA's write between a Cortex-M33's LDREX and STREX fails the STREX, and one outside SRAM stores but reports failure")]
    public void ExclusiveStoresAcrossCores()
    {
        const uint sram = 0x2000_0000, data = 0x2000_0100, watchdogScratch = 0x400D_800C;
        var chip = new Rp2350Chip();
        var bus = new CoreBus(chip.Bus, 0);
        bus.Write32(sram, 0x0F00_E851);     // ldrex r0, [r1]
        bus.Write32(sram + 4, 0x3200_E841); // strex r2, r3, [r1]
        var core = chip.Cores[0];

        uint Swap(uint address, Action between)
        {
            core.Pc = sram;
            core.SetRegister(1, address);
            core.SetRegister(3, 42);
            core.Step();
            between();
            core.Step();
            return core.GetRegister(2);
        }

        Assert.Equal(1u, Swap(data, () => new CoreBus(chip.Bus, 1) { Cycle = () => 0 }.Write32(data + 8, 7)));
        Assert.Equal(0u, bus.Read32(data));
        Assert.Equal(1u, Swap(data, () => bus.Write8(data, 0))); // a bus without a cycle count is the DMA's
        Assert.Equal(0u, Swap(data, () => bus.Write32(data + 16, 7)));
        Assert.Equal(42u, bus.Read32(data));
        Assert.Equal(1u, Swap(watchdogScratch, () => { }));
        Assert.Equal(42u, bus.Read32(watchdogScratch));
    }
}
