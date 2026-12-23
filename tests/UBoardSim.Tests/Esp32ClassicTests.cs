// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Numerics;
using System.Text;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Classic;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;
using UBoardSim.Components;
using UBoardSim.Components.Instruments;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.Components.Storage;
using ClassicEsp32 = UBoardSim.Esp32.Classic.Esp32;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32 and the MKS DLC32 V2.1 board: peripheral models through their registers, the board's shift
/// register and stepper drivers, program loading, ESP-IDF's hello_world, and FluidNC. The tests that boot firmware need
/// files that are not in this repository and are skipped without them: UBOARDSIM_ESP32_ROM_ELF names
/// esp32_rev300_rom.elf (espressif/esp-rom-elfs); UBOARDSIM_ESP32_HELLO names a folder holding
/// classic-hello-bootloader.bin, classic-hello-ptable.bin, and classic-hello_world.bin (esp32sim's web/wasm/fw/public);
/// UBOARDSIM_FLUIDNC names the folder of FluidNC's v4.1.1 posix release; and UBOARDSIM_FLUIDNC_CONFIGS names a copy of
/// bdring/fluidnc-config-files. tools/fetch_fluidnc.sh fetches the last two. UBOARDSIM_DLC32_I2S_SKETCH names
/// tests/Sketches/Dlc32I2s's merged image (Dlc32I2s.ino.merged.bin from the Arduino IDE's Export Compiled Binary).
/// UBOARDSIM_ESP32_PERIPHERALS names the build/flasher_args.json of tests/EspIdfPrograms/classic_peripherals, which
/// tools/build_esp_idf_programs.sh builds.
/// </summary>
public class Esp32ClassicTests
{
    const string RomVariable = "UBOARDSIM_ESP32_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32_HELLO";
    const string FluidNcVariable = "UBOARDSIM_FLUIDNC";
    const string ConfigsVariable = "UBOARDSIM_FLUIDNC_CONFIGS";
    const string Dlc32SketchVariable = "UBOARDSIM_DLC32_I2S_SKETCH";
    const string PeripheralsVariable = "UBOARDSIM_ESP32_PERIPHERALS";

    static byte[] Rom()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        return File.ReadAllBytes(rom);
    }

    [Fact(DisplayName = "ESP32: hello_world boots from the mask ROM, and its one-second delays take one second")]
    public void HelloWorldBoots()
    {
        byte[] rom = Rom();
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "classic-hello_world.bin")),
            $"{HelloVariable} does not name the folder with classic-hello_world.bin.");
        var chip = new ClassicEsp32();
        chip.LoadRom(rom);
        chip.LoadFlash(ClassicEsp32.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "classic-hello-bootloader.bin")));
        chip.LoadFlash(ClassicEsp32.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "classic-hello-ptable.bin")));
        chip.LoadFlash(0x10000, File.ReadAllBytes(Path.Combine(folder, "classic-hello_world.bin")));
        var lineEnds = new List<double>();
        chip.ConsoleWritten += b =>
        {
            if ('\n' == b) lineEnds.Add((double)chip.Cycles / Esp32Peripherals.ReferenceHz);
        };
        chip.RunSeconds(2.5);
        string console = chip.Console.ToString();
        Assert.StartsWith("ets Jul 29 2019 12:21:46", console);
        Assert.Contains("Hello world!", console);
        Assert.Contains("This is esp32 chip with 2 CPU core(s), WiFi/BTBLE, silicon revision v3.0, 4MB external flash", console);
        string[] lines = console.Split('\n');
        int ten = Array.FindIndex(lines, l => l.StartsWith("Restarting in 10 seconds"));
        int nine = Array.FindIndex(lines, l => l.StartsWith("Restarting in 9 seconds"));
        Assert.True(0 < ten && ten + 1 == nine, console);
        Assert.InRange(lineEnds[nine] - lineEnds[ten], 0.99, 1.01);
    }

    [Fact(DisplayName = "ESP32: AES transforms AES_TEXT in place, RSA's MULT_START multiplies in Montgomery form or plainly by MULT_MODE, and both report ready")]
    public void AesAndRsaRegisters()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint Aes = 0x3FF0_1000, Rsa = 0x3FF0_2000;
        // FIPS-197 appendix C.1: key 00 01 ... 0F, plaintext 00 11 ... FF, in little-endian words.
        for (uint i = 0; 4 > i; ++i)
        {
            uint b = 4 * i;
            peripherals.Write32(Aes + 0x10 + 4 * i, b | (b + 1) << 8 | (b + 2) << 16 | (b + 3) << 24);
            peripherals.Write32(Aes + 0x30 + 4 * i, 0x11 * b | 0x11 * (b + 1) << 8 | 0x11 * (b + 2) << 16 | 0x11 * (b + 3) << 24);
        }
        peripherals.Write32(Aes + 0x08, 0);
        peripherals.Write32(Aes + 0x00, 1);
        Assert.Equal(1u, peripherals.Read32(Aes + 0x04));
        Assert.Equal(0xD8E0_C469u, peripherals.Read32(Aes + 0x30));
        Assert.Equal(0x5AC5_B470u, peripherals.Read32(Aes + 0x3C));
        peripherals.Write32(Aes + 0x08, 4);
        peripherals.Write32(Aes + 0x00, 1);
        Assert.Equal(0x3322_1100u, peripherals.Read32(Aes + 0x30));

        Assert.Equal(1u, peripherals.Read32(Rsa + 0x818));                 // RSA_CLEAN: memory ready
        // 512-bit Montgomery product: M = 2 ** 512 - 1 (R mod M = 1), X = 5, Z = 7 gives 35.
        for (uint i = 0; 16 > i; ++i) peripherals.Write32(Rsa + 4 * i, uint.MaxValue);
        peripherals.Write32(Rsa + 0x600, 5);
        peripherals.Write32(Rsa + 0x200, 7);
        peripherals.Write32(Rsa + 0x80C, 0);
        peripherals.Write32(Rsa + 0x810, 1);
        Assert.Equal(1u, peripherals.Read32(Rsa + 0x814));
        Assert.True(0 != (peripherals.SourceStatus(0)[1] & (1u << (Esp32Peripherals.SourceRsa - 32))));
        Assert.Equal(35u, peripherals.Read32(Rsa + 0x200));
        peripherals.Write32(Rsa + 0x814, 1);
        Assert.Equal(0u, peripherals.Read32(Rsa + 0x814));
        // A plain product (MULT_MODE 9: 512-bit factors): X in the X block, Y in the Z block's upper half.
        peripherals.Write32(Rsa + 0x600, 0xFFFF_FFFF);
        peripherals.Write32(Rsa + 0x200 + 64, 0x1_0000);
        peripherals.Write32(Rsa + 0x80C, 9);
        peripherals.Write32(Rsa + 0x810, 1);
        Assert.Equal(0xFFFF_0000u, peripherals.Read32(Rsa + 0x200));
        Assert.Equal(0xFFFFu, peripherals.Read32(Rsa + 0x204));
    }

    [Fact(DisplayName = "ESP32: SENS reads its header reset values, and a forced MEAS1_START converts the pin's voltage, inverted unless SAR1_DATA_INV is set")]
    public void AdcRegisters()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint Sens = 0x3FF4_8800;
        Assert.Equal(0xFFFF_FFFFu, peripherals.Read32(Sens + 0x34));     // SAR_ATTEN1: 12 dB on every channel
        Assert.Equal(0x0007_0902u, peripherals.Read32(Sens + 0x00));     // SAR_READ_CTRL
        Assert.Equal(0x0160_3160u, peripherals.Read32(0x3FF4_84C8));     // RTC_IO_DATE
        peripherals.Rtc.PinVolts = gpio => 39 == gpio ? 1.0 : 0;
        uint code = ClassicAdc.Code(1.0, 3, false);
        uint start = 1u << 31 | 1u << (19 + 3) | 1u << 18;               // EN_PAD_FORCE, channel 3 (GPIO 39), START_FORCE
        peripherals.Write32(Sens + 0x54, start);
        Assert.Equal(0u, peripherals.Read32(Sens + 0x54) & 1u << 16);
        peripherals.Write32(Sens + 0x54, start | 1u << 17);
        uint value = peripherals.Read32(Sens + 0x54);
        Assert.Equal(1u << 16, value & 1u << 16);
        Assert.Equal(~code & 0xFFF, value & 0xFFFF);
        peripherals.Write32(Sens + 0x00, 0x0007_0902 | 1u << 28);        // SAR1_DATA_INV
        peripherals.Write32(Sens + 0x54, start);
        peripherals.Write32(Sens + 0x54, start | 1u << 17);
        Assert.Equal(code, peripherals.Read32(Sens + 0x54) & 0xFFFF);
        Assert.InRange(ClassicAdc.Millivolts(code, 3, false), 998, 1002);
    }

    [Fact(DisplayName = "ESP32: SLEEP_EN stops the APB clock until the RTC timer's target and the wake delay, then light sleep raises SLP_WAKEUP and deep sleep asks for reset cause 5; EXT0 wakes on its pin's level")]
    public void SleepRegisters()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint Rtc = 0x3FF4_8000;
        const ulong SlowTick = Esp32Peripherals.ReferenceHz / 150_000;
        peripherals.Write32(Rtc + 0x04, 1500);                              // SLP_TIMER0: 10 ms
        peripherals.Write32(Rtc + 0x18, 1u << 31);                          // SLEEP_EN
        Assert.True(peripherals.Rtc.Sleeping);
        var group = peripherals.TimerGroup[0];
        group.Write(0x00, 1u << 31 | 1u << 30 | 2u << 13);                 // T0 counts up, APB / 2
        group.Write(0x0C, 1);
        uint count = group.Read(0x04);
        peripherals.Tick(1499 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        group.Write(0x0C, 1);
        Assert.Equal(count, group.Read(0x04));
        // The wake delay: TIMER1's reset XTL_BUF_WAIT (80) and CK8M_WAIT (16), and 7 more.
        peripherals.Tick(103 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        peripherals.Tick(SlowTick);
        Assert.False(peripherals.Rtc.Sleeping);
        Assert.Equal(1u, peripherals.Read32(Rtc + 0x40) & 1);               // SLP_WAKEUP_INT_RAW
        Assert.Equal(1u << 3, peripherals.Read32(Rtc + 0x38) & 0x7FF);      // WAKEUP_CAUSE: the timer
        Assert.Null(peripherals.ResetRequest);

        // Deep sleep on EXT0: RTC GPIO 10 (GPIO 4) going high.
        peripherals.Gpio.SetInput(4, false);
        peripherals.Write32(Rtc + 0x38, 1u << 11);                          // WAKEUP_ENA: EXT0
        peripherals.Write32(0x3FF4_84BC, 10u << 27);                        // RTC_IO_EXT_WAKEUP0_SEL
        peripherals.Write32(Rtc + 0x60, 1u << 30);                          // EXT_WAKEUP0_LV: high
        peripherals.Write32(Rtc + 0x84, 1u << 31);                          // DG_WRAP_PD_EN
        peripherals.Write32(Rtc + 0x18, 1u << 31);
        peripherals.Tick(100 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        peripherals.Gpio.SetInput(4, true);
        peripherals.Tick(SlowTick);                                         // the RTC sees the level
        peripherals.Tick(102 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        peripherals.Tick(SlowTick);
        Assert.False(peripherals.Rtc.Sleeping);
        Assert.Equal(1u, peripherals.Read32(Rtc + 0x38) & 0x7FF);
        Assert.Equal(5u, peripherals.ResetRequest);
    }

    /// <summary>The rest of the console line that starts with <paramref name="prefix"/>.</summary>
    static string After(string console, string prefix)
    {
        string? line = console.Split('\n').FirstOrDefault(l => l.StartsWith(prefix));
        Assert.True(null != line, $"No line starts with \"{prefix}\":\n{console}");
        return line[prefix.Length..].TrimEnd('\r');
    }

    static BigInteger Hex(string text) => BigInteger.Parse("0" + text.Trim(), NumberStyles.HexNumber);

    [Fact(DisplayName = "ESP32: through ESP-IDF's drivers, the one-shot ADC reads the pin voltages back through its calibration, the hardware AES and RSA give FIPS-197's and the arithmetic's results, I2C0 reads a BME280's chip ID at the bus's rate and reports a missing device, the RMT sends 30 WS2812 pixels at its resolution, the touch sensor counts a touched and an untouched pad, a light sleep lasts its timer, and a deep sleep restarts the chip with DEEPSLEEP_RESET and the RTC memory kept")]
    public void EspIdfPeripherals()
    {
        byte[] rom = Rom();
        string? path = Environment.GetEnvironmentVariable(PeripheralsVariable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{PeripheralsVariable} does not name the program's flasher_args.json.");
        var plan = FlashLoader.FromFile(path, EspChip.Esp32, 4 << 20);
        var chip = new ClassicEsp32();
        chip.LoadRom(rom);
        foreach (var part in plan.Parts) chip.LoadFlash(part.Offset, part.Data);
        chip.SetVoltage(36, 1.5);
        chip.SetVoltage(34, 0.5);
        chip.SetVoltage(25, 2.0);
        chip.Bus.Peripherals.I2c[0].Devices.Add(new Bme280(0x76));
        chip.SetTouched(4, true);
        var frames = new List<bool[]>();
        chip.Bus.Peripherals.Rmt.FrameSent = (_, bits) => frames.Add(bits);
        double deepSleepAt = 0, secondBootAt = 0;
        var line = new StringBuilder();
        chip.ConsoleWritten += b =>
        {
            if ('\n' != b)
            {
                line.Append((char)b);
                return;
            }
            double now = (double)chip.Cycles / Esp32Peripherals.ReferenceHz;
            if (line.ToString().StartsWith("deep sleep")) deepSleepAt = now;
            if (line.ToString().StartsWith("boot 2")) secondBootAt = now;
            line.Clear();
        };
        for (double t = 0; 5 > t && !chip.Console.ToString().Contains("done"); t += 0.1) chip.RunSeconds(0.1);
        string console = chip.Console.ToString();

        // ADC1 channel 0 (GPIO 36) at 12 dB and channel 6 (GPIO 34) at 0 dB with 10 bits; ADC2 channel 8 (GPIO 25).
        uint code = ClassicAdc.Code(1.5, 3, false);
        Assert.StartsWith($"raw {code} mV {ClassicAdc.Millivolts(code, 3, false)} us ", After(console, "adc1 ch0 "));
        Assert.InRange(ClassicAdc.Millivolts(code, 3, false), 1497, 1503);
        Assert.Equal($"raw {ClassicAdc.Code(0.5, 0, false) >> 2}", After(console, "adc1 ch6 "));
        code = ClassicAdc.Code(2.0, 3, true);
        Assert.Equal($"raw {code} mV {ClassicAdc.Millivolts(code, 3, true)}", After(console, "adc2 ch8 "));

        Assert.Equal("69c4e0d86a7b0430d8cdb78070b4c55a back", After(console, "aes128 "));
        Assert.Equal("8ea2b7ca516745bfeafc49904b496089 back", After(console, "aes256 "));

        var m = (BigInteger.One << 1023) + 1155;
        var x = BigInteger.ModPow(3, 300, m);
        Assert.Equal(x, Hex(After(console, "rsa x ")));
        Assert.Equal(BigInteger.ModPow(x, 65537, m), Hex(After(console, "rsa exp ")));
        Assert.Equal(x * x, Hex(After(console, "rsa mul ")));
        Assert.Equal(x * x % m, Hex(After(console, "rsa mod ")));
        // Touch: 4000 cycles of the 8 MHz clock count 10 of the touched pad's cycles and 70 of the untouched one's.
        Assert.StartsWith("t0 10 t2 70 us ", After(console, "touch "));

        // ESP_ERR_NOT_FOUND is 0x105 (261). The BME280's chip ID is 0x60; reading it at 100 kHz takes 36 bit periods
        // (two address bytes, the register, and the ID, each with its acknowledge), 360 us, besides the start, the
        // restart, the stop, and the driver.
        Assert.Contains("i2c probe 0x76 0 0x50 261", console);
        string id = After(console, "i2c id ");
        Assert.StartsWith("0 0x60 us ", id);
        Assert.InRange(int.Parse(id["0 0x60 us ".Length..]), 360, 1000);
        // 720 bits of 1.2 us each take 864 us.
        string rmt = After(console, "rmt ");
        Assert.StartsWith("0 us ", rmt);
        Assert.InRange(int.Parse(rmt["0 us ".Length..]), 864, 1000);
        // Touch: 4000 cycles of the 8 MHz clock count 10 of the touched pad's cycles and 70 of the untouched one's.
        Assert.StartsWith("t0 10 t2 70 us ", After(console, "touch "));
        var frame = Assert.Single(frames);
        var expected = Enumerable.Range(0, 90).SelectMany(i => Enumerable.Range(0, 8).Select(b => 0 != ((3 * i) & (0x80 >> b))));
        Assert.Equal(expected, frame);

        // ESP_SLEEP_WAKEUP_TIMER is 4 and ESP_RST_DEEPSLEEP 8. ESP-IDF shortens the sleep by its estimate of the time
        // to go to sleep and come back, which for the first light sleep takes the time back to the program as 476 us.
        string light = After(console, "light sleep wakeup 4 us ");
        Assert.InRange(int.Parse(light), 200_000 - 476, 200_000 + 476);
        Assert.Contains("rst:0x5 (DEEPSLEEP_RESET)", console);
        Assert.Equal("reset 8 wakeup 4", After(console, "boot 2 "));
        // The sleep, and the ROM's, the bootloader's, and ESP-IDF's messages at 115200 baud.
        Assert.InRange(secondBootAt - deepSleepAt, 0.3, 0.7);
        Assert.Contains("done", console);
    }

    /// <summary>The value a frame's slot carries: <paramref name="bits"/> periods from <paramref name="start"/>, most
    /// significant first.</summary>
    static uint Slot(I2sFrame frame, int start, int bits)
    {
        uint value = 0;
        for (int k = 0; bits > k; ++k) value = (value << 1) | (frame.DataAt(start + k) ? 1u : 0);
        return value;
    }

    [Fact(DisplayName = "ESP32: I2S0 in FIFO mode as FluidNC sets it up sends a frame of two 16-bit slots per word, the low half first, and holds TX_PUT_DATA while at the threshold or below")]
    public void I2sFifo()
    {
        var i2s = new ClassicI2s();
        EspDevice device = i2s;
        var frames = new List<I2sFrame>();
        i2s.FrameSent = frames.Add;
        i2s.Write(0xAC, 5);                     // CLKM_DIV_NUM 5: 32 MHz
        i2s.Write(0xB0, 2 | 16u << 12);         // TX_BCK_DIV_NUM 2 (BCK 16 MHz), TX_BITS_MOD 16: a 32-period frame every 2 us
        i2s.Write(0x20, 2u << 6);               // TX_DATA_NUM 2, TX_FIFO_MOD 0 (16-bit, two channels)
        i2s.Write(0x14, 1u << 1);               // TX_PUT_DATA_INT_ENA
        foreach (uint word in new uint[] { 0xAAAA_0001, 0xAAAA_0001, 0xBBBB_0002, 0xCCCC_0003 }) i2s.Write(0, word);
        Assert.Equal(0ul, device.InterruptSources);
        Assert.Null(device.NextDeadline);       // not started
        i2s.Write(0x08, 1u << 4 | 1u << 16);    // TX_START, TX_MSB_RIGHT
        Assert.Equal(0ul, device.InterruptSources);
        Assert.Equal(320ul, device.NextDeadline);   // two frames of 160 APB ticks until two words remain
        device.Tick(159);
        Assert.Empty(frames);
        device.Tick(1);
        var frame = Assert.Single(frames);
        Assert.Equal(32, frame.Length);
        // The left slot (WS low) carries the low half, the right slot (WS high) the high half, most significant bit first.
        Assert.Equal(0x0001u, Slot(frame, 0, 16));
        Assert.Equal(0xAAAAu, Slot(frame, 16, 16));
        Assert.Equal(0xFFFF_0000ul, frame.Ws);
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(160);
        Assert.Equal(2, frames.Count);
        Assert.Equal(2, i2s.Count);
        // Two words left: at the threshold, the interrupt holds until the handler refills the FIFO.
        Assert.Equal(1ul, device.InterruptSources);
        i2s.Write(0x18, 1u << 1);
        Assert.Equal(1ul, device.InterruptSources);
        Assert.Equal(0ul, device.NextDeadline);
        device.Tick(320);
        Assert.Equal([0x0001u, 0x0001u, 0x0002u, 0x0003u], frames.Select(f => Slot(f, 0, 16)));
        // With the FIFO empty the last frame repeats; a frame like the two before it is not reported again.
        device.Tick(1600);
        Assert.Equal(14ul, i2s.FramesSent);
        Assert.Equal(5, frames.Count);
        i2s.Write(0x08, (1u << 4) | (1u << 2)); // TX_FIFO_RESET
        Assert.Equal(0, i2s.Count);
    }

    [Fact(DisplayName = "ESP32: I2S0 Philips format delays the data one BCK period after WS, and a 32-bit stereo frame takes two words, the left first")]
    public void I2sPhilips()
    {
        var i2s = new ClassicI2s();
        var frames = new List<I2sFrame>();
        i2s.FrameSent = frames.Add;
        i2s.Write(0xAC, 5);
        i2s.Write(0xB0, 2 | 32u << 12);         // 32-bit slots: a 64-period frame
        i2s.Write(0x20, 2u << 13);              // TX_FIFO_MOD 2: 32-bit, two channels
        foreach (uint word in new uint[] { 0x8000_0003, 0x0000_0001, 0x8000_0003, 0x0000_0001 }) i2s.Write(0, word);
        i2s.Write(0x08, 1u << 4 | 1u << 10);    // TX_START, TX_MSB_SHIFT
        ((EspDevice)i2s).Tick(2 * 320);      // a 64-period frame every 4 us: 320 APB ticks
        Assert.Equal(2, frames.Count);
        var first = frames[0];
        Assert.Equal(64, first.Length);
        Assert.Equal(0xFFFF_FFFF_0000_0000ul, first.Ws);
        Assert.False(first.DataAt(0));          // nothing before the first frame
        Assert.True(first.DataAt(1));           // the left word's most significant bit, one period after WS fell
        Assert.Equal(0x8000_0003u >> 1, Slot(first, 1, 31));
        Assert.True(first.DataAt(32));          // the left word's last bit, in the right slot's first period
        Assert.Equal(0u, Slot(first, 33, 31));
        Assert.True(frames[1].DataAt(0));       // the right word's last bit carries into the next frame
    }

    [Fact(DisplayName = "ESP32: I2S0 DMA reads a descriptor ring into the FIFO, raises OUT_EOF when an EOF descriptor's last word is sent, and stops at the end of a chain")]
    public void I2sDma()
    {
        const uint Dram = 0x3FFB_0000;
        var memory = new byte[0x1000];
        var i2s = new ClassicI2s
        {
            ReadMemory = address => memory[address - Dram],
            WriteMemory = (address, value) => memory[address - Dram] = value,
        };
        EspDevice device = i2s;
        void Put(uint address, uint value) => BitConverter.GetBytes(value).CopyTo(memory, address - Dram);
        void Descriptor(uint at, int length, uint buffer, uint next)
        {
            Put(at, (uint)length | (uint)length << 12 | 1u << 30 | 1u << 31);
            Put(at + 4, buffer);
            Put(at + 8, next);
        }
        // Two descriptors in a ring, each with 40 words (40 frames in mode 0).
        for (int i = 0; 80 > i; ++i) Put(Dram + 0x100 + 4 * (uint)i, (uint)i);
        Descriptor(Dram + 0x10, 160, Dram + 0x100, Dram + 0x20);
        Descriptor(Dram + 0x20, 160, Dram + 0x1A0, Dram + 0x10);
        i2s.Write(0xAC, 5);
        i2s.Write(0xB0, 2 | 16u << 12);
        i2s.Write(0x60, 1u << 8 | 1u << 6);     // OUT_EOF_MODE: EOF when the data is sent; OUT_AUTO_WRBACK
        i2s.Write(0x20, 1u << 12);              // DSCR_EN
        i2s.Write(0x14, 1u << 12);              // OUT_EOF_INT_ENA
        i2s.Write(0x30, (Dram + 0x10) & 0xFFFFF | 1u << 29);
        Assert.Equal(ClassicI2s.FifoLength, i2s.Count);
        Assert.Equal(0u, i2s.Read(0x0C) & (1u << 12));
        Assert.Equal(0, memory[0x13] & 0x80); // the first descriptor, used up, is back with the CPU
        i2s.Write(0x08, 1u << 4 | 1u << 16);
        Assert.Equal(160ul, device.NextDeadline);
        device.Tick(39 * 160);
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(160);                       // the first descriptor's 40th word is sent
        Assert.Equal(1ul, device.InterruptSources);
        Assert.Equal(Dram + 0x10, i2s.Read(0x38));
        Assert.Equal(Dram + 0x100, i2s.Read(0x40));
        i2s.Write(0x18, 1u << 12);
        device.Tick(40 * 160);                  // the second descriptor
        Assert.Equal(Dram + 0x20, i2s.Read(0x38));
        Assert.Equal(ClassicI2s.FifoLength, i2s.Count);   // the ring goes round

        // A chain whose last descriptor points nowhere ends with OUT_TOTAL_EOF; with CHECK_OWNER, a descriptor the
        // CPU still owns stops the engine with OUT_DSCR_ERR.
        i2s.Write(0x60, 1u << 1);               // OUT_RST stops the ring
        i2s.Write(0x08, 1u << 2);
        Descriptor(Dram + 0x30, 8, Dram + 0x100, 0);
        i2s.Write(0x30, (Dram + 0x30) & 0xFFFFF | 1u << 29);
        Assert.Equal(2, i2s.Count);
        Assert.NotEqual(0u, i2s.Read(0x0C) & (1u << 16));
        i2s.Write(0x08, 1u << 2);
        i2s.Write(0x60, 1u << 12);
        Put(Dram + 0x30, 8 | 8 << 12);          // owner bit clear
        i2s.Write(0x30, (Dram + 0x30) & 0xFFFFF | 1u << 29);
        Assert.Equal(0, i2s.Count);
        Assert.NotEqual(0u, i2s.Read(0x0C) & (1u << 14));
    }

    [Fact(DisplayName = "ESP32: the timer group and RTC watchdogs reset unlocked, with the header's reset values, and lock on another key")]
    public void WatchdogWriteProtectionResetsUnlocked()
    {
        var group = new ClassicTimerGroup();
        // TIMG_WDTWPROTECT resets to the key (TRM section 11.3.3), so WDTCONFIG1 takes a write.
        Assert.Equal(0x50D8_3AA1u, group.Read(0x64));
        group.Write(0x4C, 5u << 16);
        Assert.Equal(5u << 16, group.Read(0x4C));
        group.Write(0x64, 0);                              // lock
        group.Write(0x4C, 7u << 16);
        Assert.Equal(5u << 16, group.Read(0x4C));
        Assert.Equal(0x6000_2300u, group.Read(0x70));      // LACTCONFIG: LACT_CPST_EN and LACT_USE_REFTICK

        var rtc = new ClassicRtc();
        Assert.Equal(0x50D8_3AA1u, rtc.Read(0xA4));        // RTC_CNTL_WDTWPROTECT
        Assert.Equal(0x4C80u, rtc.Read(0x8C));             // WDTCONFIG0: WDT_FLASHBOOT_MOD_EN, WDT_PAUSE_IN_SLP
        Assert.Equal(0x1_F400u, rtc.Read(0x90));           // WDTCONFIG1, the stage 0 timeout
        Assert.Equal(0xFFFu, rtc.Read(0x9C));              // WDTCONFIG4
        rtc.Write(0x90, 1234);
        Assert.Equal(1234u, rtc.Read(0x90));
        rtc.Write(0xA4, 0);                                // lock
        rtc.Write(0x90, 5678);
        Assert.Equal(1234u, rtc.Read(0x90));
    }

    [Fact(DisplayName = "ESP32: DPORT, the UARTs, LEDC, I2S0, I2C0 and I2C1, and the RMT read their header reset values")]
    public void ClassicResetValues()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        // DPORT (ESP-IDF dport_reg.h).
        Assert.Equal(0xF9C1_E06Fu, peripherals.Read32(0x3FF0_00C0));  // PERIP_CLK_EN
        Assert.Equal(0x10u, peripherals.Read32(0x3FF0_0040));         // PRO_CACHE_CTRL: CACHE_FLUSH_ENA
        Assert.Equal(0x8FFu, peripherals.Read32(0x3FF0_005C));        // APP_CACHE_CTRL1
        Assert.Equal(1u, peripherals.Read32(0x3FF0_04A4));            // SHROM_MPU_TABLE0
        Assert.Equal(15u, peripherals.Read32(0x3FF0_0540));           // IMMU_TABLE15
        Assert.Equal(15u, peripherals.Read32(0x3FF0_0580));           // DMMU_TABLE15
        Assert.Equal(16u, peripherals.Read32(0x3FF0_0104));           // PRO_MAC_INTR_MAP: no CPU interrupt
        // UART2 (ESP-IDF uart_reg.h).
        Assert.Equal(0x88u, peripherals.Read32(0x3FF6_E058));         // MEM_CONF: 128 bytes for each FIFO
        Assert.Equal(0x00A4_0100u, peripherals.Read32(0x3FF6_E040));  // IDLE_CONF
        Assert.Equal(0xF_FFFFu, peripherals.Read32(0x3FF6_E028));     // LOWPULSE
        Assert.Equal(0x1000u, peripherals.Read32(0x3FF6_E018));       // AUTOBAUD
        // LEDC (ESP-IDF ledc_reg.h): CONF1's DUTY_INC and the timers' RST.
        Assert.Equal(1u << 30, peripherals.Read32(0x3FF5_900C));      // HSCH0_CONF1
        Assert.Equal(1u << 30, peripherals.Read32(0x3FF5_9138));      // LSCH7_CONF1
        Assert.Equal(1u << 24, peripherals.Read32(0x3FF5_9178));      // LSTIMER3_CONF
        // I2S0 (ESP-IDF i2s_reg.h).
        Assert.Equal(0x0003_0300u, peripherals.Read32(0x3FF4_F008));  // CONF
        Assert.Equal(0x1820u, peripherals.Read32(0x3FF4_F020));       // FIFO_CONF: DSCR_EN, both data numbers 32
        Assert.Equal(0x100u, peripherals.Read32(0x3FF4_F060));        // LC_CONF: OUT_EOF_MODE
        Assert.Equal(4u, peripherals.Read32(0x3FF4_F0AC));            // CLKM_CONF: CLKM_DIV_NUM 4
        Assert.Equal(0x0041_0186u, peripherals.Read32(0x3FF4_F0B0));  // SAMPLE_RATE_CONF
        Assert.Equal(16, peripherals.I2s0.SlotBits);
        // I2C0 and I2C1 (ESP-IDF i2c_reg.h).
        foreach (uint i2c in new uint[] { 0x3FF5_3000, 0x3FF6_7000 })
        {
            Assert.Equal(3u, peripherals.Read32(i2c + 0x04));              // CTR: SCL_FORCE_OUT, SDA_FORCE_OUT
            Assert.Equal(0x0155_408Bu, peripherals.Read32(i2c + 0x18));    // FIFO_CONF
            Assert.Equal(8u, peripherals.Read32(i2c + 0x40));              // SCL_START_HOLD
            Assert.Equal(8u, peripherals.Read32(i2c + 0x54));              // SDA_FILTER_CFG
            Assert.Equal(0x1604_2000u, peripherals.Read32(i2c + 0xF8));    // DATE
        }
        // The RMT (ESP-IDF rmt_reg.h): eight channels.
        Assert.Equal(0x3110_0002u, peripherals.Read32(0x3FF5_6020));  // CH0CONF0
        Assert.Equal(0xF20u, peripherals.Read32(0x3FF5_605C));        // CH7CONF1: MEM_OWNER, RX_FILTER_THRES
        Assert.Equal(0x0040_0040u, peripherals.Read32(0x3FF5_60CC));  // CH7CARRIER_DUTY
        Assert.Equal(0x80u, peripherals.Read32(0x3FF5_60EC));         // CH7_TX_LIM
        Assert.Equal(0x1602_2600u, peripherals.Read32(0x3FF5_60FC));  // DATE
    }

    [Fact(DisplayName = "ESP32: a GPIO at its PIN_WAKEUP_ENABLE level wakes a light sleep but not a deep sleep, and a timer-driven touch measurement below threshold wakes the chip")]
    public void GpioAndTouchWakeups()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint Rtc = 0x3FF4_8000, Sens = 0x3FF4_8800;
        const ulong SlowTick = Esp32Peripherals.ReferenceHz / 150_000;
        // GPIO 5: low-level wakeup (INT_TYPE 4, PIN_WAKEUP_ENABLE), held high.
        peripherals.Gpio.SetInput(5, true);
        peripherals.Write32(0x3FF4_9000 + 0x6C, 1u << 9 | 2u << 12);         // IO_MUX: GPIO, FUN_IE
        peripherals.Write32(0x3FF4_4088 + 4 * 5, 4u << 7 | 1u << 10);
        peripherals.Write32(Rtc + 0x38, 1u << (11 + 2));                    // WAKEUP_ENA: GPIO
        peripherals.Write32(Rtc + 0x84, 1u << 31);                          // DG_WRAP_PD_EN: deep sleep
        peripherals.Write32(Rtc + 0x18, 1u << 31);
        peripherals.Gpio.SetInput(5, false);
        peripherals.Tick(200 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);                              // the GPIO wakeup is light sleep only
        peripherals.Rtc.SetResetCause(1);
        peripherals.Gpio.SetInput(5, true);
        peripherals.Write32(Rtc + 0x84, 0);
        peripherals.Write32(Rtc + 0x18, 1u << 31);
        peripherals.Tick(10 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        peripherals.Gpio.SetInput(5, false);
        peripherals.Tick(SlowTick);
        peripherals.Tick(103 * SlowTick);
        Assert.False(peripherals.Rtc.Sleeping);
        Assert.Equal(1u << 2, peripherals.Read32(Rtc + 0x38) & 0x7FF);      // WAKEUP_CAUSE: GPIO
        Assert.Null(peripherals.ResetRequest);

        // Touch: T0 (GPIO 4) in SET1 with threshold 40 and TOUCH_OUT_1EN, measured by the timer every 150 slow cycles
        // for 0x1000 cycles of the 8 MHz clock; a finger arrives during the sleep.
        peripherals.Write32(0x3FF4_4088 + 4 * 5, 0);
        peripherals.Write32(Sens + 0x58, 1u << 25 | 0x1000);
        peripherals.Write32(Sens + 0x8C, 1u << 0 | 1u << 20);
        peripherals.Write32(Sens + 0x5C, 40u << 16);
        peripherals.Write32(Sens + 0x84, 150u << 14);                       // TOUCH_SLEEP_CYCLES, START_FORCE clear
        peripherals.Write32(Rtc + 0x38, 1u << (11 + 8));                    // WAKEUP_ENA: touch
        peripherals.Write32(Rtc + 0x84, 1u << 31);
        peripherals.Write32(Rtc + 0x18, 1u << 31 | 1u << 23);               // SLEEP_EN, TOUCH_SLP_TIMER_EN
        peripherals.Tick(1000 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        Assert.Equal(71u, peripherals.Read32(Sens + 0x70) >> 16);
        peripherals.Rtc.TouchHz = _ => ClassicRtc.TouchedTouchHz;
        // Measurements take 77 slow cycles (0x1000 cycles of 8 MHz at 150 kHz, rounded up) and start 150 after the last
        // ends, so they end at 77 + 227 k from the sleep; the one ending at 1212 is below threshold, and the wake delay
        // of 103 follows.
        peripherals.Tick(314 * SlowTick);
        Assert.True(peripherals.Rtc.Sleeping);
        peripherals.Tick(SlowTick);
        Assert.False(peripherals.Rtc.Sleeping);
        Assert.Equal(1u << 8, peripherals.Read32(Rtc + 0x38) & 0x7FF);      // WAKEUP_CAUSE: touch
        Assert.Equal(10u, peripherals.Read32(Sens + 0x70) >> 16);
        Assert.Equal(5u, peripherals.ResetRequest);
    }

    [Fact(DisplayName = "ESP32: a touch measurement started by software takes XPD_WAIT and TOUCH_MEAS_DELAY cycles of the 8 MHz clock, counts each enabled pad's cycles, and marks the pads below their thresholds")]
    public void TouchMeasurement()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        var rtc = peripherals.Rtc;
        rtc.TouchHz = gpio => 4 == gpio ? ClassicRtc.TouchedTouchHz : ClassicRtc.UntouchedTouchHz;
        const uint sens = 0x3FF4_8800;
        // 0x1000 cycles of measurement after 0xFF of power-on wait; T0 (GPIO 4) and T2 (GPIO 2), thresholds 40.
        peripherals.Write32(sens + 0x58, 0xFFu << 16 | 0x1000);
        peripherals.Write32(sens + 0x8C, 1u << 0 | 1u << 2 | (1u << 0 | 1u << 2) << 20);
        peripherals.Write32(sens + 0x5C, 40u << 16);
        peripherals.Write32(sens + 0x60, 40u << 16);
        peripherals.Write32(sens + 0x84, 1u << 13);
        peripherals.Write32(sens + 0x84, 1u << 13 | 1u << 12);
        peripherals.Write32(sens + 0x84, 1u << 13);
        Assert.Equal(0u, peripherals.Read32(sens + 0x84) & (1u << 10));
        // 4351 cycles of 8 MHz are 82 cycles of the 150 kHz slow clock.
        ulong slow = Esp32Peripherals.ReferenceHz / 150_000;
        peripherals.Tick(81 * slow);
        Assert.Equal(0u, peripherals.Read32(sens + 0x84) & (1u << 10));
        peripherals.Tick(2 * slow);
        uint ctrl2 = peripherals.Read32(sens + 0x84);
        Assert.NotEqual(0u, ctrl2 & (1u << 10));
        Assert.Equal(1u, ctrl2 & 0x3FF);                               // T0 is below its threshold
        Assert.Equal(10u, peripherals.Read32(sens + 0x70) >> 16);      // T0: 20 kHz for 512 us
        Assert.Equal(71u, peripherals.Read32(sens + 0x74) >> 16);      // T2: 140 kHz for 512 us
        peripherals.Write32(sens + 0x84, 1u << 13 | 1u << 30);         // TOUCH_MEAS_EN_CLR
        Assert.Equal(0u, peripherals.Read32(sens + 0x84) & 0x3FF);
    }

    [Fact(DisplayName = "ESP32: pads routed through the GPIO matrix carry a UART's idle TXD, an RMT channel's idle level and symbols, a LEDC channel's PWM wave, and open-drain I2C and GPIO levels")]
    public void PeripheralSignalsOnPads()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint gpio = 0x3FF4_4000, ioMux = 0x3FF4_9000;
        ulong Apb(ulong cycles) => cycles * (Esp32Peripherals.ReferenceHz / peripherals.ApbHz);
        // A pad in GPIO matrix mode (MCU_SEL 2) with its input on (FUN_IE), output enabled, carrying a signal.
        void Route(int pin, uint muxOffset, uint signal)
        {
            peripherals.Write32(ioMux + muxOffset, 2u << 12 | 1u << 9);
            peripherals.Write32(gpio + 0x24, 1u << pin);
            peripherals.Write32(gpio + 0x530 + 4 * (uint)pin, signal);
        }
        bool Pad(int pin) => 0 != (peripherals.Read32(gpio + 0x3C) & (1u << pin));

        // U1TXD idles high.
        Route(17, 0x50, Esp32Peripherals.SignalU1Txd);
        Assert.True(Pad(17));

        // RMT channel 0 on GPIO 4: low when idle, IDLE_OUT_LV with IDLE_OUT_EN, then a symbol high for 9 ticks and
        // low for 3 at DIV_CNT 8 with REF_ALWAYS_ON.
        const uint rmt = 0x3FF5_6000;
        Route(4, 0x48, Esp32Peripherals.SignalRmt0);
        Assert.False(Pad(4));
        peripherals.Write32(rmt + 0x24, 0xF20 | 1u << 17 | 1u << 18 | 1u << 19);
        Assert.True(Pad(4));
        peripherals.Write32(rmt + 0x24, 0xF20 | 1u << 17);
        peripherals.Write32(rmt + 0x20, 0x0110_0008);
        peripherals.Write32(rmt + 0xF0, 1);
        peripherals.Write32(rmt + 0x800, 9 | 1u << 15 | 3u << 16);
        peripherals.Write32(rmt + 0x804, 0);
        peripherals.Write32(rmt + 0x24, 0xF21 | 1u << 17);
        peripherals.Tick(Apb(8 * 4));
        Assert.True(Pad(4));
        peripherals.Tick(Apb(8 * 6));
        Assert.False(Pad(4));

        // LEDC low-speed channel 0 on GPIO 5: timer 0 at 10 bits from the 80 MHz APB clock divided by 1, 78125 Hz
        // (12.8 us), half duty.
        Route(5, 0x6C, ClassicLedc.LowSpeedSignal0);
        peripherals.Write32(0x3FF5_9190, 1);                  // APB_CLK_SEL
        peripherals.Write32(0x3FF5_9160, 10 | 256u << 5 | 1u << 25 | 1u << 26);  // TICK_SEL, PARA_UP
        peripherals.Write32(0x3FF5_90A8, 512 * 16);
        peripherals.Write32(0x3FF5_90AC, 1u << 31);           // DUTY_START
        peripherals.Write32(0x3FF5_90A0, 1u << 2 | 1u << 4);  // SIG_OUT_EN, PARA_UP
        Assert.False(Pad(5));
        peripherals.Tick(Apb(1024 + 256));                    // the duty comes in at the first overflow
        Assert.True(Pad(5));
        peripherals.Tick(Apb(512));
        Assert.False(Pad(5));

        // I2C0's SDA on GPIO 21 with PAD_DRIVER set: released, the pad is high unless a part outside pulls it low.
        Route(21, 0x7C, Esp32Peripherals.SignalI2c0Sda);
        peripherals.Write32(gpio + 0x88 + 4 * 21, 1u << 2);
        Assert.True(Pad(21));
        peripherals.Gpio.SetInput(21, false);
        Assert.False(Pad(21));
        peripherals.Gpio.ReleaseInput(21);
        // As a GPIO output with PAD_DRIVER: GPIO_OUT 0 drives low and 1 releases the pad.
        peripherals.Write32(gpio + 0x530 + 4 * 21, 256);
        peripherals.Write32(gpio + 0x0C, 1u << 21);
        Assert.False(Pad(21));
        peripherals.Write32(gpio + 0x08, 1u << 21);
        Assert.Null(peripherals.Gpio.Driven(21));
        Assert.True(Pad(21));
    }

    [Fact(DisplayName = "ESP32: an RMT channel plays its RAM at +0x800, raising TX_THR_EVENT at bit 24 + n and TX_END at bit 3n; I2C0 counts SCL periods in APB cycles and raises TRANS_COMPLETE and source 49")]
    public void RmtAndI2cRegisters()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        const uint rmt = 0x3FF5_6000;
        bool[]? sent = null;
        peripherals.Rmt.FrameSent = (n, bits) => sent = 5 == n ? bits : null;
        // Reference ticks for a count of APB cycles (40 MHz on the crystal, out of reset).
        ulong Apb(ulong cycles) => cycles * (Esp32Peripherals.ReferenceHz / peripherals.ApbHz);
        // Channel 5: DIV_CNT 8, two symbols and an end marker, TX_LIM 1.
        peripherals.Write32(rmt + 0x20 + 8 * 5, 0x0110_0008);
        peripherals.Write32(rmt + 0xF0, 1);
        uint memory = rmt + 0x800 + 5 * 64 * 4;
        peripherals.Write32(memory, 9 | 1u << 15 | 3u << 16);
        peripherals.Write32(memory + 4, 3 | 1u << 15 | 9u << 16);
        peripherals.Write32(memory + 8, 0);
        peripherals.Write32(rmt + 0xD0 + 4 * 5, 1);
        peripherals.Write32(rmt + 0xA8, 1u << 15 | 1u << (24 + 5));
        // TX_START with REF_ALWAYS_ON, which counts the APB clock.
        peripherals.Write32(rmt + 0x24 + 8 * 5, 0xF21 | 1u << 17);
        // 24 symbol ticks of 8 APB cycles each: 192 cycles.
        peripherals.Tick(Apb(190));
        Assert.Null(sent);
        Assert.NotEqual(0u, peripherals.Read32(rmt + 0xA0) & (1u << 29));
        Assert.Equal(1u << 24, peripherals.Read32(rmt + 0x60 + 4 * 5) & (7u << 24));  // CH5STATUS: sending
        peripherals.Tick(Apb(4));
        Assert.Equal([true, false], sent);
        Assert.NotEqual(0u, peripherals.Read32(rmt + 0xA4) & (1u << 15));
        Assert.NotEqual(0u, peripherals.SourceStatus(0)[1] & (1u << (Esp32Peripherals.SourceRmt - 32)));

        // I2C0: RSTART, WRITE of a missing device's address without the acknowledge checked, STOP. SCL low and high
        // 100 cycles each: the start takes its hold time of 8, the 9-bit byte 9 * (101 + 108) APB cycles (TRM Table 21.3-1, with
        // the filter on at a threshold of 0, as out of reset), and the stop a low time of 101 and 8 more, 1998 in all.
        const uint i2c = 0x3FF5_3000;
        peripherals.Write32(i2c + 0x00, 100);
        peripherals.Write32(i2c + 0x38, 100);
        peripherals.Write32(i2c + 0x1C, 0x50 << 1);
        peripherals.Write32(i2c + 0x58, 0 << 11);
        peripherals.Write32(i2c + 0x5C, 1u << 11 | 1);
        peripherals.Write32(i2c + 0x60, 3u << 11);
        peripherals.Write32(i2c + 0x28, I2c.TransComplete);
        peripherals.Write32(i2c + 0x04, 3 | 1u << 4 | 1u << 5);
        peripherals.Tick(Apb(1996));
        Assert.Equal(0u, peripherals.Read32(i2c + 0x20) & I2c.TransComplete);
        peripherals.Tick(Apb(4));
        Assert.NotEqual(0u, peripherals.Read32(i2c + 0x20) & I2c.TransComplete);
        Assert.NotEqual(0u, peripherals.SourceStatus(0)[1] & (1u << (Esp32Peripherals.SourceI2c0 - 32)));
    }

    [Fact(DisplayName = "ESP32: a LEDC channel's frequency and duty come from its timer and DUTY, which DUTY_START applies at the timer's overflow and then clears")]
    public void LedcChannel()
    {
        var ledc = new ClassicLedc();
        // High-speed timer 0: 13-bit duty, APB clock divided by 1.953125 (500 / 256): 80 MHz / 1.953125 / 8192 = 5000 Hz.
        ledc.Write(0x140, 13u | (500u << 5) | (1u << 25));
        ledc.Write(0x0, 1u << 2);               // channel 0 on timer 0, SIG_OUT_EN
        ledc.Write(0x8, 4096u << 4);
        Assert.Equal(0, ledc.ChannelOutput(false, 0).Duty);
        ledc.Write(0xC, 1u << 31);
        ledc.Tick(80_000_000 / 5000);
        Assert.Equal(0u, ledc.Read(0xC) & (1u << 31));
        var output = Assert.NotNull(ledc.SignalOutput(ClassicLedc.HighSpeedSignal0));
        Assert.Equal(5000, output.Hz, 6);
        Assert.Equal(0.5, output.Duty, 6);
        ledc.Write(0x0, 1u << 3);               // output off, idle level high
        Assert.Equal(1, ledc.ChannelOutput(false, 0).Duty);
        Assert.Null(ledc.SignalOutput(70));
    }

    [Fact(DisplayName = "ESP32: an SPI2 transaction takes its bits' time, sends its MOSI bytes from DMA descriptors and stores the MISO bytes through the IN link, or uses W0 to W15")]
    public void SpiTransactions()
    {
        var memory = new byte[0x10000];
        const uint Dram = 0x3FFB_0000;
        var spi = new ClassicSpi
        {
            ReadMemory = address => memory[address - Dram],
            WriteMemory = (address, value) => memory[address - Dram] = value,
            Device = mosi => mosi.Select(b => (byte)(b + 1)).ToArray(),
        };
        void Descriptor(uint at, int size, int length, bool eof, uint buffer, uint next)
        {
            BitConverter.GetBytes((uint)size | (uint)length << 12 | (eof ? 1u << 30 : 0) | 1u << 31).CopyTo(memory, at - Dram);
            BitConverter.GetBytes(buffer).CopyTo(memory, at + 4 - Dram);
            BitConverter.GetBytes(next).CopyTo(memory, at + 8 - Dram);
        }
        // Full duplex, 6 bytes: the OUT link sends them from two descriptors, the IN link stores the answer.
        new byte[] { 1, 2, 3, 4, 5, 6 }.CopyTo(memory, 0x100);
        Descriptor(Dram + 0x10, 4, 4, false, Dram + 0x100, Dram + 0x20);
        Descriptor(Dram + 0x20, 4, 2, true, Dram + 0x104, 0);
        Descriptor(Dram + 0x30, 8, 0, false, Dram + 0x200, 0);
        spi.Write(0x1C, 1 | 1u << 27 | 1u << 28);   // DOUTDIN, USR_MOSI, USR_MISO
        spi.Write(0x28, 6 * 8 - 1);
        spi.Write(0x2C, 6 * 8 - 1);
        spi.Write(0x38, 1u << 9);                   // TRANS_INTEN
        spi.Write(0x104, (Dram + 0x10) & 0xFFFFF | 1u << 29);
        spi.Write(0x108, (Dram + 0x30) & 0xFFFFF | 1u << 29);
        Assert.Equal(0ul, ((EspDevice)spi).InterruptSources);
        spi.Write(0x18, 9u << 18 | 7u << 12);       // 1 MHz
        spi.Write(0x14, 0x11);
        spi.Write(0x00, 1u << 18);
        spi.Tick(48 * 80 - 1);
        Assert.Equal(1u << 18, spi.Read(0x00));
        Assert.Equal(0ul, ((EspDevice)spi).InterruptSources);
        spi.Tick(1);
        Assert.Equal(0u, spi.Read(0x00));
        Assert.Equal(1ul, ((EspDevice)spi).InterruptSources);
        Assert.Equal(new byte[] { 2, 3, 4, 5, 6, 7 }, memory[0x200..0x206]);
        uint control = BitConverter.ToUInt32(memory, 0x30);
        Assert.Equal(6u, (control >> 12) & 0xFFF);
        Assert.NotEqual(0u, control & (1u << 30));  // EOF
        Assert.Equal(0u, control & (1u << 31));     // back to the CPU

        // Without DMA, a half-duplex read: the MOSI byte from W0, then two MISO bytes clocked with the line high,
        // stored from the start of W0.
        byte[]? sent = null;
        spi.Device = mosi =>
        {
            sent = mosi;
            return mosi.Select((_, i) => (byte)(0xA0 + i)).ToArray();
        };
        spi.Write(0x38, 0);
        spi.Write(0x1C, 1u << 27 | 1u << 28);
        spi.Write(0x28, 7);
        spi.Write(0x2C, 15);
        spi.Write(0x80, 0x41);
        spi.Write(0x00, 1u << 18);
        spi.Tick(24 * 80);
        Assert.Equal(new byte[] { 0x41, 0xFF, 0xFF }, sent);
        Assert.Equal(0xA2A1u, spi.Read(0x80));
        Assert.Equal(0ul, ((EspDevice)spi).InterruptSources);
        Assert.Equal(2ul, spi.Transfers);
    }

    [Fact(DisplayName = "ESP32: SPI2 and SPI3 read their header reset values, send phases of any length in either bit order with the dummy and chip select times, and raise their DMA interrupts at sources 53 and 54")]
    public void SpiPhases()
    {
        var peripherals = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        foreach (uint controller in new uint[] { 0x3FF6_4000, 0x3FF6_5000 })
        {
            Assert.Equal(0x0020_A400u, peripherals.Read32(controller + 0x08));
            Assert.Equal(0x8000_3043u, peripherals.Read32(controller + 0x18));
            Assert.Equal(0x5C00_0007u, peripherals.Read32(controller + 0x20));
            Assert.Equal(0x200u, peripherals.Read32(controller + 0x38));
        }
        var spi = new ClassicSpi();
        byte[] sent = [];
        spi.Device = mosi => { sent = mosi; return [0xFF, 0xF6, 0x80]; };
        // A 4-bit command, a 9-bit address, 3 dummy cycles, and 8 bits each way, with CS_SETUP, whose time in full duplex is one
        // clock before the first cycle whatever SETUP_TIME says (register 20.8), and 3 clocks of hold.
        spi.Write(0x18, 9u << 12);                                             // APB / 10
        spi.Write(0x14, 2 | 3u << 4);
        spi.Write(0x24, 3u << 28 | 0xA0);
        spi.Write(0x20, 8u << 26 | 2);
        spi.Write(0x04, 0b1100_1100_1u << 23);
        spi.Write(0x28, 7);
        spi.Write(0x2C, 7);
        spi.Write(0x80, 0x53);
        spi.Write(0x1C, 1u << 31 | 1u << 30 | 1u << 29 | 1u << 28 | 1u << 27 | 3u << 4 | 1);
        spi.Write(0x00, 1u << 18);
        Assert.Equal([0b1010_1100, 0b1100_1111, 0x53], sent);
        spi.Tick(10 * (1 + 4 + 9 + 3 + 8 + 3) - 1);
        Assert.NotEqual(0u, spi.Read(0x00));
        spi.Tick(1);
        Assert.Equal(0u, spi.Read(0x00));
        Assert.Equal(0x80u, spi.Read(0x80));
        // The least significant bit first, both ways.
        spi.Write(0x08, 1u << 26 | 1u << 25);
        spi.Write(0x1C, 1u << 28 | 1u << 27 | 1);
        spi.Write(0x80, 0x01);
        spi.Device = mosi => { sent = mosi; return [0x40]; };
        spi.Write(0x00, 1u << 18);
        spi.Tick(80);
        Assert.Equal([0x80], sent);
        Assert.Equal(0x02u, spi.Read(0x80));

        // OUT_EOF from an OUT link, at SPI2's DMA source.
        var chip = new ClassicEsp32();
        const uint Spi2 = 0x3FF6_4000, Descriptor = 0x3FFB_0000;
        chip.Bus.Write32(Descriptor, 4 | 4u << 12 | 3u << 30);
        chip.Bus.Write32(Descriptor + 4, Descriptor + 0x10);
        chip.Bus.Write32(Descriptor + 8, 0);
        chip.Bus.Write32(Spi2 + 0x1C, 1u << 27);
        chip.Bus.Write32(Spi2 + 0x18, 3u << 12);                               // APB / 4
        chip.Bus.Write32(Spi2 + 0x28, 31);
        chip.Bus.Write32(Spi2 + 0x110, 1u << 7);
        chip.Bus.Write32(0x3FF0_05A8, 1u << 2);                                // DPORT_SPI_DMA_CHAN_SEL: SPI2 has channel 1
        chip.Bus.Write32(Spi2 + 0x104, Descriptor & 0xFFFFF | 1u << 29);
        chip.Bus.Write32(Spi2, 1u << 18);
        bool Asserted() => 0 != (chip.Bus.Peripherals.SourceStatus(0)[1] & (1u << (53 - 32)));
        Assert.False(Asserted());
        chip.Bus.Peripherals.Tick(100 * 6);
        Assert.False(Asserted());
        chip.Bus.Peripherals.Tick(28 * 6);
        Assert.True(Asserted());
        Assert.Equal(1u << 7, chip.Bus.Read32(Spi2 + 0x118));
        chip.Bus.Write32(Spi2 + 0x11C, 1u << 7);
        Assert.False(Asserted());
    }

    [Fact(DisplayName = "ESP32: SPI0 and SPI1 read their header reset values; the flash is busy for a data sheet's erase and program times, and SPI1's USR stays set for its clocks")]
    public void FlashTimes()
    {
        var chip = new ClassicEsp32();
        const uint Spi1 = 0x3FF4_2000, Spi0 = 0x3FF4_3000, User = 1u << 18;
        foreach (uint controller in new[] { Spi0, Spi1 })
            foreach (var (offset, value) in SpiLayout.ClassicResetValues) Assert.Equal(value, chip.Bus.Read32(controller + offset));
        Assert.Equal(0u, chip.Bus.Read32(Spi1 + 0x10));                        // RD_STATUS
        void Microseconds(double count) => chip.Bus.Peripherals.Tick((ulong)(count * 240));
        chip.Bus.Flash[0x1000] = 0;

        void Command(byte command, uint user, uint address = 0)
        {
            chip.Bus.Write32(Spi1 + 0x1C, 1u << 31 | user);
            chip.Bus.Write32(Spi1 + 0x24, 7u << 28 | command);
            chip.Bus.Write32(Spi1 + 0x20, 23u << 26);
            chip.Bus.Write32(Spi1 + 0x04, address << 8);
            chip.Bus.Write32(Spi1, User);
        }
        uint Status()
        {
            chip.Bus.Write32(Spi1 + 0x2C, 7);
            Command(0x05, 1u << 28);
            Microseconds(1);
            return chip.Bus.Read32(Spi1 + 0x80);
        }
        chip.Bus.Write32(Spi1 + 0x18, 1u << 18 | 39u << 12);                   // 1 MHz
        Command(0x06, 0);
        Microseconds(7);
        Assert.Equal(User, chip.Bus.Read32(Spi1));
        Microseconds(2);
        Assert.Equal(0u, chip.Bus.Read32(Spi1));
        chip.Bus.Write32(Spi1 + 0x18, 1u << 31);                               // 80 MHz
        Command(0x20, 1u << 30, 0x1000);
        Microseconds(44_900);
        Assert.Equal(1u, Status() & 1);
        Microseconds(200);
        Assert.Equal(0u, Status() & 1);
        Assert.Equal(0xFF, chip.Bus.Flash[0x1000]);
    }

    [Fact(DisplayName = "SD card: a block read in SPI mode ends with its CRC-16, which ESP-IDF's sdspi driver checks")]
    public void SdCardBlockCrc()
    {
        Assert.Equal(0x31C3, SdCard.Crc16("123456789"u8));
        Assert.Equal(0x0000, SdCard.Crc16(new byte[512]));
    }

    [Fact(DisplayName = "ESP32: an application goes into app0 at 0x1000-based offsets with FluidNC's littlefs.bin, and a merged image starts with padding")]
    public void ClassicProgramFiles()
    {
        const int FlashSize = 4 << 20;
        byte[] app = FirmwareFiles.App(0), bootloader = FirmwareFiles.Bootloader(0);
        var table = FirmwareFiles.Table(("nvs", 1, 2, 0x9000, 0x5000), ("otadata", 1, 0, 0xE000, 0x2000),
            ("app0", 0, 0x10, 0x10000, 0x1E0000), ("app1", 0, 0x11, 0x1F0000, 0x1E0000), ("spiffs", 1, 0x82, 0x3D0000, 0x30000));
        var files = new Dictionary<string, byte[]>
        {
            ["bootloader.bin"] = bootloader, ["partitions.bin"] = table, ["littlefs.bin"] = new byte[0x30000],
        };
        var plan = FlashLoader.Plan("firmware.bin", app, FirmwareFiles.Folder(files), EspChip.Esp32, FlashSize);
        Assert.Equal([(0x1000u, "bootloader.bin"), (0x8000u, "partitions.bin"), (0x10000u, "firmware.bin"), (0x3D0000u, "littlefs.bin")],
            plan.Parts.Select(p => (p.Offset, p.Source)));

        var merged = FirmwareFiles.Merged((0x1000, bootloader), (0x8000, table), (0x10000, app));
        Assert.Equal(0xFF, merged[0]);
        Assert.True(FlashLoader.IsWholeFlash(merged, EspChip.Esp32));
        Assert.False(FlashLoader.IsWholeFlash(merged, EspChip.Esp32S3));
        Assert.Equal(0u, Assert.Single(FlashLoader.Plan("sketch.ino.merged.bin", merged, _ => null, EspChip.Esp32, FlashSize).Parts).Offset);

        // An image built for the ESP32-S3 is refused.
        string message = Assert.Throws<InvalidDataException>(() => FlashLoader.Plan("firmware.bin", FirmwareFiles.App(),
            FirmwareFiles.Folder(files), EspChip.Esp32, FlashSize)).Message;
        Assert.Contains("ESP32-S3", message);
    }

    [Fact(DisplayName = "DLC32: the 74HC595 shifts on BCK and latches on WS from GPIO, takes I2S0's words, and the drivers count steps while enabled")]
    public void ShiftRegisterAndDrivers()
    {
        var board = new MksDlc32(new ClassicEsp32());
        var gpio = board.Chip.Bus.Peripherals.Gpio;
        gpio.Write(0x24, (1u << MksDlc32.BckPin) | (1u << MksDlc32.WsPin) | (1u << MksDlc32.DataPin));
        void Pin(int pin, bool high) => gpio.Write(high ? 0x08u : 0x0Cu, 1u << pin);
        void ShiftOut(uint word)
        {
            Pin(MksDlc32.WsPin, false);
            for (int bit = 31; 0 <= bit; --bit)
            {
                Pin(MksDlc32.DataPin, 0 != (word & (1u << bit)));
                Pin(MksDlc32.BckPin, true);
                Pin(MksDlc32.BckPin, false);
            }
            Pin(MksDlc32.WsPin, true);
        }
        ShiftOut(0x81);                         // disabled, beeper on
        Assert.Equal(0x81, board.Outputs);
        Assert.False(board.DriversEnabled);
        Assert.True(board.BeeperOn);
        ShiftOut(0x02);                         // an X step while disabled: not counted
        Assert.Equal(0L, board.Position[0]);
        ShiftOut(0x00);
        ShiftOut(0x02 | 0x04);                  // X step with DIR high
        Assert.Equal(1L, board.Position[0]);

        // I2S0 drives the pads, as FluidNC sets it up: the latch at WS's rise between the slots takes the left slot's
        // last 8 bits, the word's low byte.
        foreach (var (pin, signal) in new[] { (MksDlc32.BckPin, 23u), (MksDlc32.WsPin, 25u), (MksDlc32.DataPin, 163u) })
            gpio.Write(0x530 + 4 * (uint)pin, signal);
        var i2s = board.Chip.Bus.Peripherals.I2s0;
        i2s.Write(0xAC, 5);
        i2s.Write(0xB0, 2 | 16u << 12);
        foreach (uint word in new uint[] { 0x00, 0x20, 0x00, 0x20, 0x08 | 0x10, 0x00 }) i2s.Write(0, word);
        i2s.Write(0x08, 1u << 4 | 1u << 16);
        ((EspDevice)i2s).Tick(6 * 160);
        Assert.Equal([1L, -2L, 1L], board.Position);
        Assert.Equal(0, board.Outputs);
    }

    [Fact(DisplayName = "DLC32: the 74HC595 follows I2S0's format: Philips 32-bit stereo latches the left word's bits 8 to 1, MSB-aligned its bits 7 to 0, and swapped BCK and WS pins latch something else")]
    public void ShiftRegisterI2sFormats()
    {
        byte Outputs(bool philips, uint left, bool swapPins = false)
        {
            var board = new MksDlc32(new ClassicEsp32());
            var gpio = board.Chip.Bus.Peripherals.Gpio;
            uint bck = swapPins ? 25u : 23u, ws = swapPins ? 23u : 25u;
            foreach (var (pin, signal) in new[] { (MksDlc32.BckPin, bck), (MksDlc32.WsPin, ws), (MksDlc32.DataPin, 163u) })
                gpio.Write(0x530 + 4 * (uint)pin, signal);
            var i2s = board.Chip.Bus.Peripherals.I2s0;
            i2s.Write(0xAC, 5);
            i2s.Write(0xB0, 2 | 32u << 12);
            i2s.Write(0x20, 2u << 13);
            for (int i = 0; 8 > i; ++i)
            {
                i2s.Write(0, left);
                i2s.Write(0, 0);
            }
            i2s.Write(0x08, 1u << 4 | (philips ? 1u << 10 : 0));
            ((EspDevice)i2s).Tick(8 * 320);
            return board.Outputs;
        }
        Assert.Equal(0x40, Outputs(true, 0x80));
        Assert.Equal(0x80, Outputs(false, 0x80));
        Assert.Equal(0x80, Outputs(true, 0x100));
        // BCK on the latch pin and WS on the shift clock: the latch copies whatever shifted in at WS's few edges.
        Assert.NotEqual(0x80, Outputs(false, 0x80, swapPins: true));
    }

    [Fact(DisplayName = "DLC32: the Dlc32I2s sketch built with Arduino-ESP32 latches 0x40 in Philips format, 0x80 MSB-aligned, 0x80 for Philips 0x100, and steps X 400 out and back through ESP-IDF's I2S DMA")]
    public void Dlc32I2sSketch()
    {
        byte[] rom = Rom();
        string? image = Environment.GetEnvironmentVariable(Dlc32SketchVariable);
        Assert.SkipUnless(null != image && File.Exists(image), $"{Dlc32SketchVariable} does not name the sketch's merged image.");
        var board = new MksDlc32(rom, File.ReadAllBytes(image));
        var console = new StringBuilder();
        // The outputs when each phase's line begins to arrive: what the phase before it left latched.
        var atPhase = new List<byte>();
        bool lineBegins = true;
        byte atLine = 0;
        board.SerialReceived += text =>
        {
            console.Append(text);
            if (lineBegins) atLine = board.Outputs;
            lineBegins = text.Contains('\n');
            if (lineBegins && console.ToString().TrimEnd('\n').Split('\n')[^1].StartsWith("Phase")) atPhase.Add(atLine);
        };
        long farthest = 0;
        board.Stepped += _ => farthest = Math.Max(farthest, board.Position[0]);
        bool disabledAtHome = false;
        // Up to 70 seconds, for a build with 20-second phases.
        for (int i = 0; 7000 > i && !disabledAtHome; ++i)
        {
            board.Run(0.01);
            disabledAtHome = console.ToString().Contains("Done") && 0x01 == board.Outputs;
        }
        Assert.Contains("Dlc32I2s: ESP-IDF", console.ToString());
        Assert.Equal(4, atPhase.Count);
        Assert.Equal(0x40, atPhase[1]);
        Assert.Equal(0x80, atPhase[2]);
        Assert.Equal(0x80, atPhase[3]);
        Assert.Equal(400, farthest);
        Assert.True(disabledAtHome);
        Assert.Equal(0, board.Position[0]);
    }

    [Fact(DisplayName = "DLC32: the logic probe draws UART0's bytes at the baud rate and the SD card's SPI bytes at SPI2's clock, which the decoders read back")]
    public void LogicProbeUartAndSpi()
    {
        var board = new MksDlc32(new ClassicEsp32());
        var peripherals = board.Chip.Bus.Peripherals;
        var probe = board.CreateLogicProbe();
        int Channel(string name) => probe.ChannelNames.ToList().IndexOf(name);
        var capture = probe.Start([Channel("GPIO1 TX"), Channel("GPIO14 SD SCK"), Channel("GPIO13 SD MOSI"), Channel("GPIO12 SD MISO")]);
        foreach (char c in "Hi") peripherals.Uart[0].Write(0, c);
        var spi = peripherals.Spi[0];
        spi.Write(0x18, 7u << 12);              // 80 MHz / 8: 10 MHz
        spi.Write(0x1C, 1u << 27);              // USR_MOSI
        spi.Write(0x28, 15);
        spi.Write(0x80, 0x5AA5);
        spi.Write(0x00, 1u << 18);
        // Two characters of 10 bits at 115200 baud (CLKDIV's reset value) on the 40 MHz clock out of reset, begun at the first round.
        board.Run(20 / peripherals.Uart[0].Baud + 1e-5);
        probe.Stop();
        var uart = LogicDecoders.Uart(capture, 0, peripherals.Uart[0].Baud);
        Assert.Equal(new long?[] { 'H', 'i' }, uart.Select(item => item.Value));
        Assert.All(uart, item => Assert.Null(item.Problem));
        // Two characters of 10 bits back to back: the line's last change is the second stop bit, 19 bits after its first.
        var line = capture.EdgesOf(0);
        Assert.Equal(19 / peripherals.Uart[0].Baud, line[^1].Seconds - line.First(edge => !edge.Level).Seconds, 7);
        var bytes = LogicDecoders.Spi(capture, 1, 2, 3);
        Assert.Equal(new long?[] { 0xA5, 0x5A }, bytes.Where(item => "MOSI" == item.Row).Select(item => item.Value));
        Assert.Equal(new long?[] { 0xFF, 0xFF }, bytes.Where(item => "MISO" == item.Row).Select(item => item.Value));
        Assert.Equal(16 * 100e-9, capture.EdgesOf(1)[^1].Seconds, 12);
    }

    [Fact(DisplayName = "DLC32: the logic probe on the Dlc32I2s sketch shows I2S0's MSB-aligned frames on the pads, which the I2S decoder reads as left 0x80, and the latched beeper output")]
    public void LogicProbeOnSketch()
    {
        byte[] rom = Rom();
        string? image = Environment.GetEnvironmentVariable(Dlc32SketchVariable);
        Assert.SkipUnless(null != image && File.Exists(image), $"{Dlc32SketchVariable} does not name the sketch's merged image.");
        var board = new MksDlc32(rom, File.ReadAllBytes(image));
        var console = new StringBuilder();
        board.SerialReceived += text => console.Append(text);
        for (int i = 0; 600 > i && !console.ToString().Contains("Phase 2"); ++i) board.Run(0.01);
        board.Run(0.5);
        var probe = board.CreateLogicProbe();
        int Channel(string name) => probe.ChannelNames.ToList().IndexOf(name);
        var capture = probe.Start([Channel("GPIO16 BCK"), Channel("GPIO17 WS"), Channel("GPIO21 DATA"), Channel("I2SO.7 Beeper")]);
        board.Run(0.002);
        probe.Stop();
        Assert.True(capture.StartLevels[3]);
        // 8000 frames per second of 64 BCK periods: 512 kHz, two edges per period.
        int bckEdges = capture.EdgesOf(0).Count;
        Assert.InRange(bckEdges, 2 * 64 * 15, 2 * 64 * 17);
        var frames = LogicDecoders.I2s(capture, 0, 1, 2, philips: false);
        var left = frames.Where(item => "Left" == item.Row && item.Text.EndsWith("(32 bits)")).ToList();
        Assert.True(10 < left.Count);
        Assert.All(left, item => Assert.Equal(0x80, item.Value));
        Assert.All(frames.Where(item => "Right" == item.Row && item.Text.EndsWith("(32 bits)")), item => Assert.Equal(0, item.Value));
    }

    [Fact(DisplayName = "DLC32: the machine's carriages follow the steps, close their limit switches at the switch, and lose steps at the hard stops")]
    public void MachineCarriages()
    {
        var axis = new MachineAxis { StepsPerMm = 10, TravelMm = 5, OvertravelMm = 0.3, DirectionHighTowardSwitch = true };
        axis.PlaceAt(0.2);
        Assert.Equal(2L, axis.Carriage);
        axis.Step(false);
        Assert.Equal(3L, axis.Carriage);
        Assert.False(axis.SwitchClosed);
        for (int i = 0; 3 > i; ++i) axis.Step(true);
        Assert.True(axis.SwitchClosed);
        for (int i = 0; 5 > i; ++i) axis.Step(true);
        Assert.Equal(-3L, axis.Carriage);   // the near hard stop, 0.3 mm past the switch
        Assert.Equal(2L, axis.LostSteps);
        for (int i = 0; 60 > i; ++i) axis.Step(false);
        Assert.Equal(50L, axis.Carriage);   // the far hard stop
        Assert.Equal(9L, axis.LostSteps);

        // On the board, the X carriage closes GPIO36 when it reaches its switch, unless the machine is disconnected.
        var board = new MksDlc32(new ClassicEsp32());
        var gpio = board.Chip.Bus.Peripherals.Gpio;
        board.Machine[0].Carriage = 1;
        gpio.Write(0x24, (1u << MksDlc32.BckPin) | (1u << MksDlc32.WsPin) | (1u << MksDlc32.DataPin));
        void ShiftOut(uint word)
        {
            gpio.Write(0x0C, 1u << MksDlc32.WsPin);
            for (int bit = 31; 0 <= bit; --bit)
            {
                gpio.Write(0 != (word & (1u << bit)) ? 0x08u : 0x0Cu, 1u << MksDlc32.DataPin);
                gpio.Write(0x08, 1u << MksDlc32.BckPin);
                gpio.Write(0x0C, 1u << MksDlc32.BckPin);
            }
            gpio.Write(0x08, 1u << MksDlc32.WsPin);
        }
        Assert.True(gpio.Level(36));
        ShiftOut(0x00);
        ShiftOut(0x02);                         // X step, DIR low: toward X's switch in the DLC32 laser configuration
        Assert.Equal(0L, board.Machine[0].Carriage);
        Assert.True(board.Limit(0));
        Assert.False(gpio.Level(36));
        board.MachineAttached = false;
        Assert.True(gpio.Level(36));
        board.MachineAttached = true;
        Assert.False(gpio.Level(36));
    }

    [Fact(DisplayName = "DLC32: a pressed limit switch or probe pulls its input low; released, the pull-up holds it high")]
    public void LimitsAndProbe()
    {
        var board = new MksDlc32(new ClassicEsp32());
        var gpio = board.Chip.Bus.Peripherals.Gpio;
        Assert.True(gpio.Level(36));
        board.SetLimit(0, true);
        Assert.False(gpio.Level(36));
        Assert.True(board.Limit(0));
        Assert.True(gpio.Level(35));
        board.Probe = true;
        Assert.False(gpio.Level(MksDlc32.ProbePin));
        board.SetLimit(0, false);
        Assert.True(gpio.Level(36));
    }

    /// <summary>FluidNC's release folder and its MKS DLC32 V2.1 laser configuration, with the Z limit input marked
    /// active low as the X and Y inputs are (the board's pull-up holds an open input high, which the official file's
    /// active-high Z input reads as a pressed switch), and X homing.</summary>
    static (string Firmware, byte[] Config) FluidNc()
    {
        string? release = Environment.GetEnvironmentVariable(FluidNcVariable);
        string? configs = Environment.GetEnvironmentVariable(ConfigsVariable);
        Assert.SkipUnless(null != release && File.Exists(Path.Combine(release, "wifi", "firmware.bin")),
            $"{FluidNcVariable} does not name FluidNC's release folder.");
        string? config = null == configs ? null : Path.Combine(configs, "official", "MKS_DLC32_v21_laser.yaml");
        Assert.SkipUnless(null != config && File.Exists(config), $"{ConfigsVariable} does not name fluidnc-config-files.");
        string text = File.ReadAllText(config).Replace("limit_neg_pin: gpio.34\n", "limit_neg_pin: gpio.34:low\n");
        // X homes in the first cycle. (The file's start section already lets FluidNC run without homing first.)
        int cycle = text.IndexOf("cycle: 0", StringComparison.Ordinal);
        text = text[..cycle] + "cycle: 1" + text[(cycle + "cycle: 0".Length)..];
        return (Path.Combine(release, "wifi", "firmware.bin"), Encoding.UTF8.GetBytes(text));
    }

    [Fact(DisplayName = "DLC32: a computer joins FluidNC's Wi-Fi access point through its symbol table, gets an address from its DHCP server, loads its web page through a forwarded port, and opens its WebSocket")]
    public void FluidNcWifi()
    {
        byte[] rom = Rom();
        var (firmware, _) = FluidNc();
        var board = new MksDlc32(rom, FlashLoader.FromFile(firmware, EspChip.Esp32, 4 << 20));
        var symbols = FirmwareSymbols.Beside(firmware);
        Assert.NotNull(symbols);
        Assert.Empty(board.EnableWifi(symbols));
        var station = board.Station!;
        for (double t = 0; 15 > t && null == station.Address; t += 0.1) board.Run(0.1);
        Assert.Equal("192.168.0.2", station.Address?.ToString());
        Assert.Equal("192.168.0.1", station.BoardAddress?.ToString());

        // Straight through the station.
        var response = new List<byte>();
        bool closed = false;
        var tcp = station.Connect(80);
        tcp.Received += bytes => response.AddRange(bytes);
        tcp.Closed += () => closed = true;
        tcp.Send(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: 192.168.0.1\r\nConnection: close\r\n\r\n"));
        for (int i = 0; 300 > i && !closed; ++i) board.Run(0.1);
        Assert.True(closed);
        string head = Encoding.ASCII.GetString(response.ToArray(), 0, Math.Min(200, response.Count));
        Assert.StartsWith("HTTP/1.1 200 OK", head);
        Assert.Contains("Content-Encoding: gzip", head);
        int length = int.Parse(System.Text.RegularExpressions.Regex.Match(head, @"Content-Length: (\d+)").Groups[1].Value);
        Assert.Equal(length, response.Count - (head.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4));

        // Through a port on this computer, as a browser would.
        using var forwarder = new PortForwarder(station, 80);
        int port = forwarder.LocalPorts[80];
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var get = client.GetByteArrayAsync($"http://127.0.0.1:{port}/");
        for (int i = 0; 600 > i && !get.IsCompleted; ++i)
        {
            board.Run(0.1);
            Thread.Sleep(1);
        }
        Assert.True(get.IsCompletedSuccessfully, get.Exception?.ToString());
        // HttpClient undoes the gzip only when asked to, so the body is the same compressed page.
        Assert.Equal(length, get.Result.Length);
        Assert.Equal(0x1F, get.Result[0]);
        Assert.Equal(0x8B, get.Result[1]);

        // FluidNC's WebUI asks for its WebSocket's port with [ESP800] ("Sync: 80"), and FluidNC greets a new socket
        // with its connection number.
        var info = client.GetStringAsync($"http://127.0.0.1:{port}/command?cmd=" + Uri.EscapeDataString("[ESP800]"));
        for (int i = 0; 600 > i && !info.IsCompleted; ++i)
        {
            board.Run(0.05);
            Thread.Sleep(1);
        }
        Assert.Contains("webcommunication: Sync: 80", info.Result);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.AddSubProtocol("arduino");
        var connect = socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
        for (int i = 0; 600 > i && !connect.IsCompleted; ++i)
        {
            board.Run(0.05);
            Thread.Sleep(1);
        }
        Assert.True(connect.IsCompletedSuccessfully, connect.Exception?.ToString());
        var greeting = new byte[256];
        var received = socket.ReceiveAsync(greeting, CancellationToken.None);
        for (int i = 0; 600 > i && !received.IsCompleted; ++i)
        {
            board.Run(0.05);
            Thread.Sleep(1);
        }
        Assert.StartsWith("currentID:", Encoding.ASCII.GetString(greeting, 0, received.Result.Count));
    }

    [Fact(DisplayName = "DLC32: FluidNC, set to Wi-Fi station mode, joins the simulated access point by DHCP and serves its web page through it")]
    public void FluidNcStation()
    {
        byte[] rom = Rom();
        var (firmware, _) = FluidNc();
        var board = new MksDlc32(rom, FlashLoader.FromFile(firmware, EspChip.Esp32, 4 << 20));
        var symbols = FirmwareSymbols.Beside(firmware);
        Assert.NotNull(symbols);
        var accessPoint = new VirtualAccessPoint { Ssid = "ClassroomNet", Password = "secret123" };
        var log = new StringBuilder();
        accessPoint.Log += text => log.AppendLine(text);
        Assert.Empty(board.EnableWifi(symbols, accessPoint));
        var serial = new StringBuilder();
        board.SerialReceived += text => serial.Append(text);
        for (double t = 0; 15 > t && !serial.ToString().Contains("Grbl"); t += 0.1) board.Run(0.1);
        Assert.Contains("Grbl", serial.ToString());
        board.Type("$Sta/SSID=ClassroomNet\n$Sta/Password=secret123\n$WiFi/Mode=STA\n");
        for (int i = 0; 20 > i; ++i) board.Run(0.1);
        board.Type("$Bye\n");
        for (double t = 0; 30 > t && null == accessPoint.BoardAddress; t += 0.1) board.Run(0.1);
        Assert.True(null != accessPoint.BoardAddress, "No address. " + log + serial);
        Assert.Equal("192.168.50.2", accessPoint.BoardAddress.ToString());
        Assert.Equal("ClassroomNet", board.Wifi!.RequestedSsid);

        // FluidNC starts its web server a moment after it has its address.
        var response = new List<byte>();
        for (int attempt = 0; 5 > attempt && 0 == response.Count; ++attempt)
        {
            bool closed = false;
            var tcp = board.ConnectToBoard(80);
            tcp.Received += bytes => response.AddRange(bytes);
            tcp.Closed += () => closed = true;
            tcp.Send(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: 192.168.50.2\r\nConnection: close\r\n\r\n"));
            for (int i = 0; 300 > i && !closed; ++i) board.Run(0.1);
            if (0 == response.Count) board.Run(2);
        }
        Assert.StartsWith("HTTP/1.1 200 OK", Encoding.ASCII.GetString(response.ToArray(), 0, Math.Min(100, response.Count)));
    }

    [Fact(DisplayName = "DLC32: FluidNC boots, takes the DLC32 configuration over XMODEM, steps the X driver through I2S, runs the laser on LEDC, reads and writes the SD card, and homes X against the machine's switch")]
    public void FluidNcRunsTheBoard()
    {
        byte[] rom = Rom();
        var (firmware, config) = FluidNc();
        var board = new MksDlc32(rom, FlashLoader.FromFile(firmware, EspChip.Esp32, 4 << 20));
        var card = new byte[64 << 20];
        var files = new FatVolume(card, 0, card.Length);
        files.FormatFat32("DLC32");
        files.WriteAllText("job.gcode", "G1 X14 F600\n");
        board.InsertCard(card);
        var serial = new StringBuilder();
        board.SerialReceived += text => serial.Append(text);
        double laserWhileStepping = 0, laserHz = 0;
        board.Stepped += _ => (laserHz, laserWhileStepping) = (board.Laser.Hz, Math.Max(laserWhileStepping, board.Laser.Duty));
        void RunUntil(string text, double seconds)
        {
            for (double t = 0; seconds > t && !serial.ToString().Contains(text); t += 0.1) board.Run(0.1);
            Assert.Contains(text, serial.ToString());
        }
        RunUntil("Grbl 4.1 [FluidNC v4.1.1", 6);

        bool? uploaded = null;
        board.Upload("config.yaml", config, done => uploaded = done);
        for (int i = 0; 100 > i && null == uploaded; ++i) board.Run(0.1);
        Assert.True(uploaded);
        RunUntil($"Received {config.Length} bytes to file /littlefs/config.yaml", 2);
        board.Run(0.5);
        serial.Clear();
        board.Type("$Bye\n");
        RunUntil("Board MKS-DLC32 V2.1", 8);
        RunUntil("Grbl 4.1 [FluidNC v4.1.1", 4);
        Assert.DoesNotContain("ALARM", serial.ToString());

        serial.Clear();
        board.Type("G0 X10\n");
        RunUntil("ok", 1);
        board.Run(2);
        Assert.Equal([1000L, 0L, 0L], board.Position);
        Assert.Equal(0, laserWhileStepping);

        // A logic probe on the laser draws its PWM: 200 µs periods, high for about 100 µs.
        var probe = board.CreateLogicProbe();
        var laserCapture = probe.Start([probe.ChannelNames.ToList().IndexOf("GPIO32 Laser"), probe.ChannelNames.ToList().IndexOf("I2SO.1 X STEP")]);
        board.Type("M3 S500\nG1 X12 F600\n");
        board.Run(1);
        probe.Stop();
        Assert.Equal(1200L, board.Position[0]);
        Assert.Equal(5000, laserHz, 6);
        Assert.InRange(laserWhileStepping, 0.499, 0.501);
        var pulses = laserCapture.EdgesOf(0);
        int rise = Enumerable.Range(1, pulses.Count - 3).First(i => pulses[i].Level && pulses[i + 2].Level);
        Assert.Equal(200e-6, pulses[rise + 2].Seconds - pulses[rise].Seconds, 9);
        // FluidNC sets a duty of 4095 / 8192 for 50%.
        Assert.Equal(200e-6 * 4095 / 8192, pulses[rise + 1].Seconds - pulses[rise].Seconds, 9);
        Assert.Equal(2 * 200, laserCapture.EdgesOf(1).Count);

        serial.Clear();
        board.Type("$SD/List\n");
        RunUntil("[FILE: job.gcode|SIZE:12]", 1);
        board.Type("$SD/Run=job.gcode\n");
        board.Run(1);
        Assert.Equal(1400L, board.Position[0]);
        uploaded = null;
        board.Upload("/sd/up.gcode", "G1 X0\n"u8.ToArray(), done => uploaded = done);
        for (int i = 0; 50 > i && null == uploaded; ++i) board.Run(0.1);
        Assert.True(uploaded);
        RunUntil("Received 6 bytes to file /sd/up.gcode", 1);
        Assert.Equal("G1 X0\n", new FatVolume(card, 0, card.Length).ReadAllText("up.gcode"));

        // Homing X: the carriage seeks its switch, pulls off 2 mm, and FluidNC sets that place as X 0.
        serial.Clear();
        board.Type("$H\n");
        RunUntil("Homed:X", 6);
        board.Run(0.5);
        Assert.InRange(board.Machine[0].CarriageMm, 1.9, 2.1);
        Assert.Equal(0L, board.Machine[0].LostSteps);

        serial.Clear();
        board.SetLimit(1, true);
        board.Type("?");
        RunUntil(">", 0.5);
        Assert.Contains("Pn:Y", serial.ToString());
    }
}
