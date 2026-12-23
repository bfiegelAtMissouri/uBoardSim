// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-S3 chip: peripheral models through their registers, the memory map and cache MMU, and ESP-IDF's
/// hello_world booting from the mask ROM. The boot test needs Espressif's ROM ELF file and the firmware, which are not in
/// this repository: set UBOARDSIM_ESP32S3_ROM_ELF to esp32s3_rev0_rom.elf (espressif/esp-rom-elfs) and
/// UBOARDSIM_ESP32S3_HELLO to a folder that holds hello-bootloader.bin, hello-ptable.bin, and hello_world.bin
/// (esp32sim's web/wasm/fw/public). Without them it is skipped.
/// </summary>
public class Esp32S3Tests
{
    const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32S3_HELLO";

    [Fact(DisplayName = "ESP32-S3: hello_world boots from the mask ROM and prints what esp32sim prints, log times aside")]
    public void HelloWorldBoots()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        var chip = new Esp32S3();
        chip.LoadRom(File.ReadAllBytes(rom));
        chip.LoadFlash(Esp32S3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "hello-bootloader.bin")));
        chip.LoadFlash(Esp32S3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "hello-ptable.bin")));
        chip.LoadFlash(Esp32S3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "hello_world.bin")));
        chip.RunSeconds(3);
        // esp32sim's strapping register holds 0xf; here it follows the pins, and GPIO0 alone is high.
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Esp32Golden", "hello-s3.console.txt"))
            .Replace("boot:0xf ", "boot:0x8 ", StringComparison.Ordinal)
            // Its eFuse names pins for the flash, where a chip with the flash in its package has none.
            .Replace("configspi:0x00000008\r\nSPIWP:0x00", "SPIWP:0xee", StringComparison.Ordinal)
            .Replace("chip revision: v0.0", "chip revision: v0.2", StringComparison.Ordinal)
            .Replace("Chip rev:         v0.0", "Chip rev:         v0.2", StringComparison.Ordinal)
            .Replace("efuse block revision: v1.0", "efuse block revision: v1.4", StringComparison.Ordinal)
            .Replace("silicon revision v0.0", "silicon revision v0.2", StringComparison.Ordinal);
        // esp32sim's log times are not compared: it sends the ROM's messages at once, and here they take their time at
        // 115200 baud (GAPS.md, S3-6, for the times' scale).
        static string WithoutTimes(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^([EWID]) \(\d+\)", "$1 ()");
        Assert.Equal(WithoutTimes(expected), WithoutTimes(chip.Console.ToString()));
    }

    [Fact(DisplayName = "ESP32-S3: an RMT channel plays its symbols, reports them as WS2812 bits, and raises TX_END")]
    public void RmtTransmits()
    {
        var rmt = new Rmt();
        var frames = new List<(int Channel, bool[] Bits)>();
        rmt.FrameSent = (channel, bits) => frames.Add((channel, bits));
        EspDevice device = rmt;
        // A WS2812 1 (long high, short low), a 0 (short high, long low), and the end marker.
        rmt.Write(0x800, 0x0010_8030);
        rmt.Write(0x804, 0x0030_8010);
        rmt.Write(0x808, 0);
        rmt.Write(0x78, 1);
        rmt.Write(0x20, 1u << 8 | 1u << 16 | 1);    // divider 1, one memory block, TX_START
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(0x40);
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(0x41);
        Assert.Equal(1ul, device.InterruptSources);
        Assert.Equal([true, false], Assert.Single(frames).Bits);
        rmt.Write(0x7C, 1);
        Assert.Equal(0ul, device.InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S3: the I2C controller runs a register read from its command list; a missing device NACKs")]
    public void I2cRegisterRead()
    {
        var i2c = new I2c();
        EspDevice device = i2c;
        i2c.Devices.Add(new UBoardSim.Components.Lsm6dsox());
        i2c.Write(0x28, I2c.TransComplete | I2c.Nack);
        // RSTART; WRITE 2 (address and register, checking the acknowledge); RSTART; WRITE 1 (address, read);
        // READ 1 with NACK; STOP. Opcodes in bits 11 to 13, ACK_CHECK_EN bit 8, ACK_VALUE bit 10.
        uint[] commands = [6u << 11, 1u << 11 | 1u << 8 | 2, 6u << 11, 1u << 11 | 1u << 8 | 1, 3u << 11 | 1u << 10 | 1, 2u << 11];
        for (int i = 0; commands.Length > i; ++i) i2c.Write(0x58 + 4 * (uint)i, commands[i]);
        foreach (byte b in new byte[] { 0x6A << 1, 0x0F, 0x6A << 1 | 1 }) i2c.Write(0x1C, b);
        i2c.Write(0x04, 1u << 5);
        Assert.NotNull(device.NextDeadline);
        device.Tick(100_000);
        Assert.Null(device.NextDeadline);
        Assert.Equal(1ul, device.InterruptSources);
        Assert.Equal(I2c.TransComplete, i2c.Read(0x2C));
        Assert.Equal(0x6Cu, i2c.Read(0x1C));
        i2c.Write(0x24, I2c.TransComplete);

        // No device at 0x50: the address byte is not acknowledged.
        for (int i = 0; commands.Length > i; ++i) i2c.Write(0x58 + 4 * (uint)i, commands[i]);
        foreach (byte b in new byte[] { 0x50 << 1, 0x0F, 0x50 << 1 | 1 }) i2c.Write(0x1C, b);
        i2c.Write(0x04, 1u << 5);
        device.Tick(100_000);
        Assert.Equal(I2c.Nack, i2c.Read(0x2C));
        Assert.Equal(1u, i2c.Read(0x08) & 1);
    }

    [Fact(DisplayName = "ESP32-S3: an LEDC channel's wave on its pin, with a new duty taking effect at the timer overflow")]
    public void LedcWave()
    {
        var gpio = new Gpio();
        var ledc = new Ledc();
        EspDevice device = ledc;
        ledc.Write(0xD0, 1);                                   // LEDC_CONF: APB clock
        // Timer 0: 10-bit resolution, divider 80 (80 MHz / 80 / 1024 = 976.5625 Hz), PARA_UP.
        ledc.Write(0xA0, 10 | (80u * 256) << 4 | 1u << 25);
        ledc.Write(0x08, 256u << 4);                          // duty 256 of 1024
        ledc.Write(0x0C, 1u << 31);                           // DUTY_START
        ledc.Write(0x00, 4 | 1u << 4);                        // timer 0, SIG_OUT_EN, PARA_UP
        gpio.Write(0x20, 1u << 13);                            // enable GPIO13 as an output
        gpio.Write(0x554 + 13 * 4, Ledc.Signal0);              // route channel 0 to it
        Assert.Equal((976.5625, 0), ledc.Output(gpio, 13));  // the duty waits for an overflow
        Assert.Equal(80ul * 1024, device.NextDeadline);
        device.Tick(80 * 1024);
        Assert.Null(device.NextDeadline);
        Assert.Equal((976.5625, 16384), ledc.Output(gpio, 13));
        Assert.Null(ledc.Output(gpio, 12));
    }

    [Fact(DisplayName = "ESP32-S3: the ADC code for a voltage reads back through ESP-IDF's calibration to within a code")]
    public void AdcCodes()
    {
        foreach (bool adc2 in new[] { false, true })
        {
            for (double volts = 0.1; 3.1 > volts; volts += 0.25)
            {
                uint code = SarAdc.Code(volts, 3, adc2);
                int millivolts = SarAdc.Millivolts(code, 3, adc2);
                Assert.InRange(millivolts, volts * 1000 - 2, volts * 1000 + 2);
            }
        }
    }

    [Fact(DisplayName = "ESP32-S3: the pulse counter counts a pin's rising edges, reversed by its control signal, and stops at the high limit")]
    public void PulseCounter()
    {
        var gpio = new Gpio();
        var pcnt = new Pcnt();
        gpio.InputChanged = (pin, level) => pcnt.Edge(gpio, pin, level);
        gpio.Write(0x154 + 33 * 4, 0x80 | 5);              // unit 0 channel 0 pulse: GPIO5
        gpio.Write(0x154 + 35 * 4, 0x80 | 6);              // its control: GPIO6
        // Count up on rising edges (POS_MODE 1); a low control reverses the direction (LCTRL_MODE 1); high limit 3.
        pcnt.Write(0x00, 1u << 18 | 1u << 22 | 1u << 12);
        pcnt.Write(0x08, 3);
        gpio.SetInput(6, true);
        void Pulse()
        {
            gpio.SetInput(5, false);
            gpio.SetInput(5, true);
        }
        Pulse();
        Pulse();
        Assert.Equal(2u, pcnt.Read(0x30));
        gpio.SetInput(6, false);
        Pulse();
        Assert.Equal(1u, pcnt.Read(0x30));
        gpio.SetInput(6, true);
        Pulse();
        Pulse();
        Assert.Equal(0u, pcnt.Read(0x30));                // reached the high limit of 3
        Assert.Equal(1u, pcnt.Read(0x40) & 1);             // unit 0's interrupt
        Assert.Equal(1u << 5, pcnt.Read(0x50));            // status: high limit
    }

    [Fact(DisplayName = "ESP32-S3: an RMT receive channel records a pin's levels as symbols and ends the frame after the idle threshold")]
    public void RmtReceive()
    {
        var gpio = new Gpio();
        var rmt = new Rmt();
        gpio.InputChanged = (pin, level) => rmt.Edge(gpio, pin, level);
        gpio.Write(0x154 + Rmt.RxSignal0 * 4, 0x80 | 5);  // receive channel 0 (CH4): GPIO5
        gpio.SetInput(5, true);
        // DIV_CNT 80 (1 MHz from the 80 MHz APB clock), IDLE_THRES 100 ticks, one memory block; RX_EN.
        rmt.Write(0x30, 80 | 100u << 8 | 1u << 24);
        rmt.Write(0x34, 1);
        const ulong ApbPerMicrosecond = 80;
        gpio.SetInput(5, false);
        rmt.Tick(30 * ApbPerMicrosecond);
        gpio.SetInput(5, true);
        rmt.Tick(20 * ApbPerMicrosecond);
        gpio.SetInput(5, false);
        rmt.Tick(10 * ApbPerMicrosecond);
        gpio.SetInput(5, true);
        rmt.Tick(99 * ApbPerMicrosecond);
        Assert.Equal(0u, rmt.Read(0x70) & (1u << 16));     // not idle long enough yet
        rmt.Tick(1 * ApbPerMicrosecond);
        Assert.Equal(1u << 16, rmt.Read(0x70) & (1u << 16)); // RX_END for CH4
        const uint Channel4Ram = 0x800 + 4 * Rmt.MemoryWords * 4;
        Assert.Equal(30u | (0x8000u | 20) << 16, rmt.Read(Channel4Ram));      // low 30, high 20
        Assert.Equal(10u | 0x8000u << 16, rmt.Read(Channel4Ram + 4));         // low 10, then the end marker
        Assert.Equal((uint)(4 * Rmt.MemoryWords + 2), rmt.Read(0x60) & 0x3FF); // two symbols written
    }

    [Fact(DisplayName = "ESP32-S3: an I2S transmitter sends stereo frames from DMA at the rate its clock dividers give, then signals TX_DONE")]
    public void I2sTransmit()
    {
        var i2s = new I2s();
        var memory = new Queue<byte>();
        foreach (short sample in new short[] { 100, -100, 2000, -2000, 30000, -30000 })
        {
            memory.Enqueue((byte)sample);
            memory.Enqueue((byte)(sample >> 8));
        }
        i2s.PullTx = wanted =>
        {
            var bytes = new List<byte>();
            while (wanted > bytes.Count && 0 < memory.Count) bytes.Add(memory.Dequeue());
            return bytes.ToArray();
        };
        var frames = new List<int[]>();
        i2s.FrameSent = frames.Add;
        // MCLK: PLL_F160M (CLK_SEL 2, CLK_ACTIVE) divided by 78 1/8 (Z 1, X 7: denominator 8, numerator 1) = 2.048 MHz;
        // the bit clock divides by 8 (BCK_DIV_NUM 7); two 16-bit slots a frame: 8000 frames a second.
        i2s.Write(0x34, 1u << 26 | 2u << 27 | 78);
        i2s.Write(0x3C, 1 | 7u << 18);
        i2s.Write(0x2C, 7u << 7 | 15u << 13 | 15u << 18 | 15u << 24);
        i2s.Write(0x54, 1u << 16 | 3);
        Assert.Equal(8000, i2s.TxSampleRate, 6);
        i2s.Write(0x14, I2s.TxDone);
        i2s.Write(0x24, 1u << 2);                         // TX_START
        const ulong ApbPerFrame = 80_000_000 / 8000;
        i2s.Tick(3 * ApbPerFrame);
        Assert.Equal([[100, -100], [2000, -2000], [30000, -30000]], frames);
        Assert.Equal(0u, ((EspDevice)i2s).InterruptSources);
        i2s.Tick(ApbPerFrame);                            // the DMA has no more data
        Assert.Equal(4, frames.Count);
        Assert.Equal(1u, ((EspDevice)i2s).InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S3: a peripheral's bit in SYSTEM_PERIP_RST_EN0 returns its registers to their reset values and ends its output")]
    public void PeripheralResets()
    {
        const uint ResetEnable = 0x600C_0020, Ledc = 0x6001_9000, I2c0 = 0x6001_3000, Spi2 = 0x6002_4000, Counter = 0x6001_7000;
        var chip = new Esp32S3();
        var bus = chip.Bus;
        Assert.Equal(0x0080_0000u, bus.Read32(Ledc + 0xA0)); // a timer starts held in reset
        bus.Write32(Ledc + 0x04, 0x1234);                    // LEDC_CH0_HPOINT
        bus.Write32(I2c0 + 0x40, 99);                        // SCL_START_HOLD_TIME
        bus.Write32(Spi2 + 0x98, 0x5555_AAAA);               // W0
        bus.Write32(Counter + 0x00, 1);                      // PCNT_U0_CONF0
        bus.Write32(ResetEnable, 1u << 11 | 1u << 7);        // LEDC and I2C0
        bus.Write32(ResetEnable, 0);
        Assert.Equal(0u, bus.Read32(Ledc + 0x04));
        Assert.Equal(8u, bus.Read32(I2c0 + 0x40));
        Assert.Equal(0x5555_AAAAu, bus.Read32(Spi2 + 0x98));
        bus.Write32(ResetEnable, 1u << 6 | 1u << 10);        // SPI2 and PCNT
        Assert.Equal(0u, bus.Read32(Spi2 + 0x98));
        Assert.Equal(0x3C10u, bus.Read32(Counter + 0x00));
    }

    [Fact(DisplayName = "ESP32-S3: an MCPWM generator's actions give its PWM, a timer raises TEZ, and a capture channel latches an edge")]
    public void McpwmGeneratorsAndCapture()
    {
        var gpio = new Gpio();
        var pwm = new Mcpwm(0);
        gpio.InputChanged = (pin, level) => pwm.Edge(gpio, pin, level);
        gpio.FunctionOutSelect[4] = pwm.OutputSignal0;     // operator 0 generator A on GPIO4
        gpio.FunctionOutSelect[6] = pwm.OutputSignal0 + 1; // operator 0 generator B on GPIO6
        pwm.Write(0x00, 15);                               // 160 MHz / 16 = 10 MHz
        pwm.Write(0x04, 9 | 999u << 8);                    // timer 0: 1 MHz, period 999: 1 kHz counting up
        pwm.Write(0x40, 250);                              // comparator A
        pwm.Write(0x50, 2 | 1u << 4);                      // A: high on UTEZ, low on UTEA
        pwm.Write(0x54, 3);                                // B: toggle on UTEZ
        Assert.Null(pwm.Output(gpio, 4));                  // the timer is stopped
        pwm.Write(0x08, 2 | 1u << 3);                      // run, counting up
        Assert.Equal((1000.0, 16384), pwm.Output(gpio, 4));
        Assert.Equal((500.0, 32768), pwm.Output(gpio, 6)); // a toggle a cycle: half the frequency
        pwm.Write(0x4C, 2u << 6);                          // force A high
        Assert.Equal(65535, pwm.Output(gpio, 4)!.Value.Duty);

        pwm.Write(0x110, 1u << 3);                         // TIMER0_TEZ interrupt
        const ulong ApbPerTimerTick = 80;
        EspDevice device = pwm;
        device.Tick(500 * ApbPerTimerTick);
        Assert.Equal(500u, pwm.Read(0x10) & 0xFFFF);       // TIMER0_STATUS value
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(500 * ApbPerTimerTick);
        Assert.Equal(1ul, device.InterruptSources);

        gpio.Write(0x154 + (uint)pwm.CaptureSignal0 * 4, 0x80 | 5); // capture channel 0: GPIO5
        gpio.SetInput(5, false);
        pwm.Write(0xE8, 1);                                // capture timer on
        pwm.Write(0xF0, 1 | 1u << 2);                      // channel 0, rising edges
        device.Tick(1234);
        gpio.SetInput(5, true);
        Assert.Equal(1234u, pwm.Read(0xFC));
        Assert.Equal(1u << 27, pwm.Read(0x114) & (1u << 27));
        Assert.Equal(0u, pwm.Read(0x108) & 1);             // a rising edge
    }

    // An MCPWM unit at 10 MHz, 8 APB ticks a count, whose generators' lines are all followed: each edge as (generator, level,
    // APB ticks since the start).
    static (Mcpwm Pwm, List<(int Line, bool Level, long At)> Edges, Action<ulong> Run) FollowedPwm()
    {
        var pwm = new Mcpwm(0);
        var edges = new List<(int, bool, long)>();
        ulong time = 0;
        pwm.Watched = () => 0x3F;
        pwm.LineChanged = (line, age) => edges.Add((line, pwm.Level(line), (long)Math.Round(time - age * 80_000_000)));
        pwm.Write(0x00, 15);
        return (pwm, edges, ticks =>
        {
            time += ticks;
            pwm.Tick(ticks);
        });
    }

    [Fact(DisplayName = "ESP32-S3: MCPWM's lines change at each action's time, a new compare value waits for zero, and a force holds the line")]
    public void McpwmLines()
    {
        var (pwm, edges, run) = FollowedPwm();
        pwm.Write(0x04, 999u << 8);                        // timer 0: 1000 counts
        pwm.Write(0x3C, 1);                                // comparator A loads at TEZ
        pwm.Write(0x10C, 0x55 | 2);                        // a toggle loads all shadow registers
        pwm.Write(0x40, 250);
        pwm.Write(0x10C, 0x55);
        pwm.Write(0x50, 2 | 1u << 4);                      // A: high on UTEZ, low on UTEA
        pwm.Write(0x08, 2 | 1u << 3);
        run(20_000);
        Assert.Equal([(0, true, 8000L), (0, false, 10_000L), (0, true, 16_000L), (0, false, 18_000L)], edges);
        edges.Clear();
        pwm.Write(0x40, 500);
        Assert.NotEqual(0u, pwm.Read(0x3C) & 1u << 8);     // it waits
        run(10_000);
        Assert.Equal([(0, true, 24_000L), (0, false, 28_000L)], edges);
        Assert.Equal(0u, pwm.Read(0x3C) & 1u << 8);
        edges.Clear();
        pwm.Write(0x4C, 2u << 6);                          // held high
        run(16_000);
        Assert.Equal([(0, true, 30_000L)], edges);
    }

    [Fact(DisplayName = "ESP32-S3: MCPWM's dead time delays a half bridge's rising edges by RED + 1 and FED + 1 ticks")]
    public void McpwmDeadTime()
    {
        var (pwm, edges, run) = FollowedPwm();
        pwm.Write(0x04, 500u << 8);
        pwm.Write(0x40, 100);
        pwm.Write(0x50, 2u << 4 | 1u << 16);               // A: high on UTEA, low on DTEA
        pwm.Write(0x58, 1u << 14);                         // A delayed rising, B the delayed falling edge inverted
        pwm.Write(0x60, 9);                                // RED and FED, in ticks of the 10 MHz clock
        pwm.Write(0x5C, 29);
        pwm.Write(0x08, 2 | 3u << 3);                      // up and down, 1000 counts
        edges.Clear();
        run(8_000);
        Assert.Equal([(1, false, 800L), (0, true, 880L), (0, false, 7200L), (1, true, 7440L)], edges);
    }

    [Fact(DisplayName = "ESP32-S3: an MCPWM timer takes its phase from another's TEZ")]
    public void McpwmSync()
    {
        var (pwm, _, run) = FollowedPwm();
        pwm.Write(0x04, 999u << 8);
        pwm.Write(0x14, 999u << 8);
        pwm.Write(0x0C, 1u << 2);                          // timer 0 sends TEZ
        pwm.Write(0x34, 1u << 3);                          // timer 1 takes timer 0's sync
        pwm.Write(0x1C, 1 | 250u << 4);
        pwm.Write(0x18, 2 | 1u << 3);
        pwm.Write(0x08, 2 | 1u << 3);
        run(8_000 + 80);
        Assert.Equal(10u, pwm.Read(0x10) & 0xFFFF);
        Assert.Equal(260u, pwm.Read(0x20) & 0xFFFF);
    }

    static void WriteWords(EspDevice device, uint offset, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; bytes.Length > i; i += 4) device.Write(offset + (uint)i, BitConverter.ToUInt32(bytes[i..]));
    }

    static byte[] ReadWords(EspDevice device, uint offset, int count)
    {
        var bytes = new byte[count];
        for (int i = 0; count > i; i += 4) BitConverter.TryWriteBytes(bytes.AsSpan(i), device.Read(offset + (uint)i));
        return bytes;
    }

    [Fact(DisplayName = "ESP32-S3: the AES accelerator encrypts and decrypts a block (FIPS-197 C.1) and chains CBC and CTR in DMA mode")]
    public void AesAccelerator()
    {
        var aes = new Aes();
        byte[] key = Convert.FromHexString("000102030405060708090a0b0c0d0e0f");
        byte[] plain = Convert.FromHexString("00112233445566778899aabbccddeeff");
        byte[] cipher = Convert.FromHexString("69c4e0d86a7b0430d8cdb78070b4c55a");
        WriteWords(aes, 0x00, key);
        WriteWords(aes, 0x20, plain);
        aes.Write(0x40, 0);                                // AES-128 encrypt
        aes.Write(0x48, 1);
        Assert.Equal(cipher, ReadWords(aes, 0x30, 16));
        WriteWords(aes, 0x20, cipher);
        aes.Write(0x40, 4);                                // AES-128 decrypt
        aes.Write(0x48, 1);
        Assert.Equal(plain, ReadWords(aes, 0x30, 16));

        byte[] iv = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
        byte[] message = Enumerable.Range(0, 48).Select(i => (byte)(7 * i)).ToArray();
        using var reference = System.Security.Cryptography.Aes.Create();
        reference.Key = key;
        aes.Write(0x40, 0);
        aes.Write(0x90, 1);                                // DMA mode
        aes.Write(0x94, 1);                                // CBC
        aes.Write(0x98, 3);
        WriteWords(aes, 0x50, iv);
        aes.Write(0x48, 1);
        Assert.Equal(3, aes.DmaBlocksPending);
        byte[] cbc = aes.RunDma(message);
        Assert.Equal(reference.EncryptCbc(message, iv, System.Security.Cryptography.PaddingMode.None), cbc);
        Assert.Equal(cbc[32..], ReadWords(aes, 0x50, 16)); // the IV memory holds the last ciphertext block
        Assert.Equal(Aes.StateDone, aes.Read(0x4C));
        aes.Write(0xB8, 1);                                // DMA_EXIT
        Assert.Equal(Aes.StateIdle, aes.Read(0x4C));

        aes.Write(0x94, 3);                                // CTR, 32-bit counter
        byte[] counter = Convert.FromHexString("000102030405060708090a0bfffffffe");
        WriteWords(aes, 0x50, counter);
        aes.Write(0x48, 1);
        byte[] ctr = aes.RunDma(message);
        for (int b = 0; 3 > b; ++b)
        {
            var block = (byte[])counter.Clone();
            uint low = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(12)) + (uint)b;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(12), low);
            byte[] keystream = reference.EncryptEcb(block, System.Security.Cryptography.PaddingMode.None);
            for (int i = 0; 16 > i; ++i) Assert.Equal((byte)(message[16 * b + i] ^ keystream[i]), ctr[16 * b + i]);
        }
    }

    [Fact(DisplayName = "ESP32-S3: the RSA accelerator computes modular exponentiation, modular multiplication, and multiplication")]
    public void RsaAccelerator()
    {
        var rsa = new Rsa();
        const uint Modulus = 4294967291;                   // the largest 32-bit prime
        var r = System.Numerics.BigInteger.One << 32;
        uint rinv = (uint)(r * r % Modulus);
        rsa.Write(0x804, 0);                               // one word
        rsa.Write(0x000, Modulus);
        rsa.Write(0x600, 12345);                           // X
        rsa.Write(0x400, 65537);                           // Y
        rsa.Write(0x200, rinv);                            // Z: R ** 2 mod M
        rsa.Write(0x80C, 1);                               // MODEXP_START
        Assert.Equal(1u, rsa.Read(0x818));
        Assert.Equal((uint)System.Numerics.BigInteger.ModPow(12345, 65537, Modulus), rsa.Read(0x200));
        rsa.Write(0x81C, 1);
        Assert.Equal(0u, rsa.Read(0x818));
        rsa.Write(0x600, 4000000000);
        rsa.Write(0x400, 3000000000);
        rsa.Write(0x200, rinv);
        rsa.Write(0x810, 1);                               // MOD_MULT_START
        Assert.Equal((uint)((System.Numerics.BigInteger)4000000000 * 3000000000 % Modulus), rsa.Read(0x200));
        rsa.Write(0x804, 1);                               // two words: one-word operands
        rsa.Write(0x600, 0xFFFF_FFFF);                     // X low half
        rsa.Write(0x204, 0xFFFF_FFFF);                     // Z high half
        rsa.Write(0x814, 1);                               // MULT_START
        Assert.Equal(0x0000_0001u, rsa.Read(0x200));
        Assert.Equal(0xFFFF_FFFEu, rsa.Read(0x204));
    }

    [Fact(DisplayName = "ESP32-S3: a general-purpose SPI controller in slave mode answers an armed transaction from its buffer")]
    public void SpiSlave()
    {
        var spi = new GpSpi();
        spi.Write(0xE0, 1u << 26);                         // SLAVE_MODE
        spi.Write(0x98, 0x4433_2211);                      // W0: the reply
        Assert.Equal(new byte[] { 0xFF, 0xFF }, spi.SlaveExchange([1, 2])); // not armed
        spi.Write(0x34, 1u << 12);                         // TRANS_DONE interrupt
        spi.Write(0x00, 1u << 24);                         // USR: arm
        Assert.Equal(1u << 24, spi.Read(0x00) & (1u << 24));
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, spi.SlaveExchange([0xA1, 0xB2, 0xC3]));
        Assert.Equal(0u, spi.Read(0x00) & (1u << 24));
        Assert.Equal(0x00C3_B2A1u, spi.Read(0x98) & 0x00FF_FFFF); // received into W0
        Assert.Equal(24u, spi.Read(0xE4) & 0x3FFFF);       // SLAVE1 DATA_BITLEN
        Assert.Equal(1ul, ((EspDevice)spi).InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S3: a timer group watchdog interrupts, then resets unless fed, and takes writes only when unlocked")]
    public void TimerGroupWatchdog()
    {
        var group = new TimerGroup();
        EspDevice device = group;
        var resets = new List<uint>();
        group.ResetRequested = resets.Add;
        // TIMG_WDTWPROTECT resets to the key (TRM register 12.17), so the watchdog is unlocked after a reset.
        Assert.Equal(0x50D8_3AA1u, group.Read(0x64));
        group.Write(0x64, 0);                              // lock
        group.Write(0x48, 1u << 31);                       // locked: ignored
        Assert.Equal(0x0004_C000u, group.Read(0x48));
        group.Write(0x64, 0x50D8_3AA1);                    // unlock
        group.Write(0x4C, 1u << 16);                       // prescaler 1: a watchdog tick per APB tick
        group.Write(0x50, 100);                            // stage 0: 100 ticks
        group.Write(0x54, 50);                             // stage 1: 50 ticks
        group.Write(0x70, 1u << 2);                        // the watchdog interrupt
        group.Write(0x48, 1u << 31 | 1u << 29 | 2u << 27); // on; stage 0 interrupts, stage 1 resets the CPU
        device.Tick(99);
        Assert.Equal(0ul, device.InterruptSources);
        Assert.Equal(1ul, device.NextDeadline);
        device.Tick(1);
        Assert.Equal(4ul, device.InterruptSources);
        group.Write(0x7C, 1u << 2);
        group.Write(0x60, 1);                              // feed: back to stage 0
        device.Tick(99);
        Assert.Empty(resets);
        device.Tick(51);
        Assert.Equal([11u], resets);                       // TG0WDT_CPU_RESET
    }

    [Fact(DisplayName = "ESP32-S3: a timer on the crystal counts 40 MHz, and one on the APB clock 80 MHz")]
    public void TimerOnCrystal()
    {
        var group = new TimerGroup();
        EspDevice device = group;
        ulong apb = 80_000_000;
        group.ApbHz = () => apb;
        const uint CountUp = 1u << 31 | 1u << 30 | 1u << 10 | 40u << 13;
        group.Write(0x10, 1000);                 // timer 0's alarm
        group.Write(0x00, CountUp | 1u << 9);    // on the crystal over 40: 1 MHz
        group.Write(0x24, CountUp);              // timer 1 on the APB clock over 40: 2 MHz
        uint Count(uint timer)
        {
            group.Write(timer + 0x0C, 1);
            return group.Read(timer + 0x04);
        }
        device.Tick(40_000);
        Assert.Equal(500u, Count(0));
        Assert.Equal(1000u, Count(0x24));
        group.Write(0x24, 0);
        Assert.Equal(40_000ul, device.NextDeadline);
        device.Tick(39_999);
        Assert.Equal(0u, group.Read(0x74) & 1);
        device.Tick(1);
        Assert.Equal(1u, group.Read(0x74) & 1);
        apb = 20_000_000;                        // the CPU on the crystal over 2
        device.Tick(20_000);
        Assert.Equal(2000u, Count(0));
    }

    [Fact(DisplayName = "ESP32-S3: the slow clock and the calibration follow their selections, and a missing 32 kHz crystal times out")]
    public void SlowClock()
    {
        var peripherals = new Esp32S3Peripherals([0x24, 0x0A, 0xC4, 0x00, 0x00, 0x01]);
        var group = peripherals.TimerGroup[0];
        double Calibrate(uint selection)
        {
            group.Write(0x68, 1u << 31 | 1024u << 16 | selection << 13);
            Assert.Equal(0u, group.Read(0x68) & 1u << 15);
            peripherals.Tick(Esp32S3Peripherals.CpuHz / 50);     // more than 1024 cycles
            Assert.Equal(1u << 15, group.Read(0x68) & 1u << 15); // RTC_CALI_RDY
            Assert.Equal(0u, group.Read(0x80) & 1);
            return 1024 * 40e6 / (group.Read(0x6C) >> 7);
        }
        ulong Ticks(double seconds)
        {
            ulong Count()
            {
                peripherals.Rtc.Write(0x0C, 1u << 31); // RTC_CNTL_TIME_UPDATE
                return (ulong)peripherals.Rtc.Read(0x14) << 32 | peripherals.Rtc.Read(0x10);
            }
            ulong before = Count();
            peripherals.Tick((ulong)(seconds * Esp32S3Peripherals.CpuHz));
            return Count() - before;
        }
        Assert.InRange(Calibrate(0), 135_900, 136_100);
        Assert.InRange(Ticks(0.1), 13_590ul, 13_610ul);
        Assert.InRange(Calibrate(1), 68_300, 68_400);          // the fast RC oscillator / 256
        peripherals.Rtc.Write(0x74, 2u << 30);                 // and as the slow clock
        Assert.InRange(Calibrate(0), 68_300, 68_400);
        Assert.InRange(Ticks(0.1), 6_830ul, 6_842ul);
        group.Write(0x68, 1u << 31 | 1024u << 16 | 2u << 13);  // the crystal, which the boards do not have
        group.Write(0x80, 100_000u << 7);                      // RTC_CALI_TIMEOUT_THRES
        Assert.Equal(0u, group.Read(0x80) & 1);
        peripherals.Tick(Esp32S3Peripherals.CpuHz / 100);
        Assert.Equal(0u, group.Read(0x68) & 1u << 15);
        Assert.Equal(1u, group.Read(0x80) & 1);                // RTC_CALI_TIMEOUT
        peripherals.Rtc.Write(0x74, 1u << 30);
        Assert.Equal(0ul, Ticks(0.1));
    }

    [Fact(DisplayName = "ESP32-S3: the RTC watchdog's write protection resets unlocked and locks on another key")]
    public void RtcWatchdogWriteProtection()
    {
        var rtc = new RtcControl();
        // RTC_CNTL_WDTWPROTECT (0xB0) resets to 0x50D83AA1 (ESP-IDF rtc_cntl_reg.h), so WDTCONFIG1 (0x9C) takes a write.
        Assert.Equal(0x50D8_3AA1u, rtc.Read(0xB0));
        rtc.Write(0x9C, 1234);
        Assert.Equal(1234u, rtc.Read(0x9C));
        rtc.Write(0xB0, 0);                                // lock
        rtc.Write(0x9C, 5678);
        Assert.Equal(1234u, rtc.Read(0x9C));
    }

    [Fact(DisplayName = "ESP32-S3: RTC sleep wakes on its timer (light: an interrupt; deep: a reset) and on an EXT1 pin")]
    public void RtcSleep()
    {
        var rtc = new RtcControl();
        EspDevice device = rtc;
        bool pin3 = false;
        rtc.PinLevel = pin => 3 == pin && pin3;
        // Light sleep with the timer: wake at slow clock tick 1000.
        rtc.Write(0x3C, 1u << (15 + 3));                  // WAKEUP_ENA: timer
        rtc.Write(0x04, 1000);
        rtc.Write(0x08, 1u << 16);                         // MAIN_TIMER_ALARM_EN
        rtc.Write(0x18, 1u << 31);                         // SLEEP_EN
        Assert.True(rtc.Sleeping);
        Assert.Equal(1000ul, device.NextDeadline);
        device.Tick(999);
        Assert.True(rtc.Sleeping);
        device.Tick(1);
        Assert.False(rtc.Sleeping);
        Assert.Equal(1u, rtc.Read(0x44) & 1);              // SLP_WAKEUP_INT_RAW
        Assert.Equal(1u << 3, rtc.Read(0x130));            // wakeup cause: timer
        Assert.Null(rtc.ResetRequest);
        rtc.Write(0x4C, 1);
        Assert.Equal(0u, rtc.Read(0x44) & 1);

        // With the waits that ESP-IDF sets, the chip runs 51 cycles after the wakeup.
        foreach (var (offset, value) in new (uint, uint)[] { (0x1C, 0x0108_8103), (0x24, 0x0201_0201), (0x28, 0x0201_0201), (0x30, 0x0201_0201) })
            rtc.Write(offset, value);
        rtc.Write(0x04, 2000);
        rtc.Write(0x18, 1u << 31);
        device.Tick(1000);
        Assert.True(rtc.Sleeping);
        Assert.Equal(51ul, device.NextDeadline);
        device.Tick(50);
        Assert.True(rtc.Sleeping);
        device.Tick(1);
        Assert.False(rtc.Sleeping);
        foreach (uint offset in new uint[] { 0x1C, 0x24, 0x28, 0x30 }) rtc.Write(offset, 0);

        // Deep sleep with EXT1 on GPIO3, any high.
        rtc.Write(0x90, 1u << 31);                         // DG_WRAP_PD_EN
        rtc.Write(0x3C, 1u << (15 + 1));                   // WAKEUP_ENA: EXT1
        rtc.Write(0xE0, 1u << 3);
        rtc.Write(0x64, 1u << 31);
        rtc.Write(0x18, 1u << 31);
        Assert.True(rtc.DeepSleep);
        device.Tick(5000);
        Assert.True(rtc.Sleeping);
        pin3 = true;
        rtc.PinChanged();
        Assert.False(rtc.Sleeping);
        Assert.Equal(RtcControl.ResetDeepSleep, rtc.ResetRequest);
        Assert.Equal(1u << 1, rtc.Read(0x130));
        Assert.Equal(1u << 3, rtc.Read(0xE4));
    }

    [Fact(DisplayName = "ESP32-S3: a core that software stalls stands still while the other runs, until it is released")]
    public void SoftwareStall()
    {
        const uint Code = 0x4038_0000, Options0 = 0x6000_8000, StallC1 = 0x6000_80BC;
        var chip = new Esp32S3(flashSize: 1 << 20);
        // addi a2, a2, 1; j back to it
        chip.Bus.Load(Code, [0x22, 0xC2, 0x01, 0x46, 0xFE, 0xFF]);
        chip.Bus.Write32(0x600C_0000, 2); // SYSTEM_CORE_1_CONTROL_0: core 1's clock on, out of reset
        foreach (var core in chip.Cores)
        {
            core.InvalidateCode();
            core.Pc = Code;
            core.SetA(2, 0);
        }
        (bool, bool) Run()
        {
            uint[] before = [chip.Cores[0].GetA(2), chip.Cores[1].GetA(2)];
            for (int i = 0; 10 > i; ++i) chip.RunRound();
            return (before[0] != chip.Cores[0].GetA(2), before[1] != chip.Cores[1].GetA(2));
        }
        Assert.Equal((true, true), Run());
        chip.Bus.Write32(Options0, 2);           // SW_STALL_APPCPU_C0
        Assert.Equal((true, true), Run());       // half of the key
        chip.Bus.Write32(StallC1, 0x21 << 20);   // SW_STALL_APPCPU_C1
        Assert.Equal((true, false), Run());
        chip.Bus.Write32(Options0, 2 << 2);
        chip.Bus.Write32(StallC1, 0x21u << 26);  // the PRO CPU's
        Assert.Equal((false, true), Run());
        chip.Bus.Write32(Options0, 0);
        Assert.Equal((true, true), Run());
    }

    [Fact(DisplayName = "ESP32-S3: the cache MMU maps flash pages into the data and instruction buses")]
    public void MmuMapsFlash()
    {
        var chip = new Esp32S3(flashSize: 1 << 20);
        var page = new byte[0x10000];
        page[0x1234] = 0x5A;
        page[0x1235] = 0xA5;
        chip.LoadFlash(0x30000, page);
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Read8(0x3C001234));
        chip.Bus.Write32(Esp32S3Bus.MmuTable + 0 * 4, 3);        // data bus page 0 -> flash page 3
        chip.Bus.Write32(Esp32S3Bus.MmuTable + 5 * 4, 3);        // instruction bus page 5 (0x42050000) -> flash page 3
        Assert.Equal(0x5A, chip.Bus.Read8(0x3C001234));
        Assert.Equal(0xA55Au, chip.Bus.Read16(0x42051234));
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Write8(0x3C001234, 0));
        Assert.Equal(0, chip.Bus.Read8(0x60000000));   // a part of a peripheral register reads 0
    }

    [Fact(DisplayName = "ESP32-S3: the SHA accelerator gives the SHA-256 of \"abc\"")]
    public void Sha256OfAbc()
    {
        var sha = new Sha();
        sha.Write(0x0, 2);
        var block = new byte[64];
        Encoding.ASCII.GetBytes("abc").CopyTo(block, 0);
        block[3] = 0x80;
        block[63] = 24;
        for (int i = 0; 16 > i; ++i) sha.Write(0x80 + 4 * (uint)i, BitConverter.ToUInt32(block, 4 * i));
        sha.Write(0x10, 1);
        var digest = new StringBuilder();
        for (uint i = 0; 8 > i; ++i)
            foreach (byte b in BitConverter.GetBytes(sha.Read(0x40 + 4 * i))) digest.Append(b.ToString("x2"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", digest.ToString());
    }

    [Fact(DisplayName = "ESP32-S3: a system timer alarm armed behind the counter fires at once; a timer group alarm fires on time")]
    public void TimerAlarms()
    {
        var systimer = new Systimer();
        systimer.Write(0x0, 0x4100_0000);            // unit 0 and comparator 0 on
        systimer.Write(0x64, 1);                     // interrupt enable
        ((EspDevice)systimer).Tick(100);
        systimer.Write(0x20, 50);                    // target 50, behind the counter
        systimer.Write(0x50, 1);                     // load: arm
        Assert.Equal(1ul, ((EspDevice)systimer).InterruptSources);
        systimer.Write(0x6C, 1);
        systimer.Write(0x50, 1);                     // still behind: it fires no second time
        ((EspDevice)systimer).Tick(1);
        Assert.Equal(0ul, ((EspDevice)systimer).InterruptSources);

        var group = new TimerGroup();
        group.Write(0x0, (1u << 31) | (1u << 30) | (2u << 13) | (1u << 10));   // enabled, counting up, divider 2, alarm on
        group.Write(0x10, 10);                       // alarm at 10
        group.Write(0x70, 1);
        ((EspDevice)group).Tick(19);                // 9 counts
        Assert.Equal(0ul, ((EspDevice)group).InterruptSources);
        ((EspDevice)group).Tick(1);                 // 10
        Assert.Equal(1ul, ((EspDevice)group).InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S3: SPI1 reads the flash's JEDEC ID and data with user commands")]
    public void SpiFlashCommands()
    {
        var spi = new SpiMemory(true);
        spi.SetFlashSize(4 << 20);
        var flash = new byte[4 << 20];
        flash[0x100] = 0x12;
        flash[0x101] = 0x34;
        var psram = Array.Empty<byte>();
        spi.Write(0x18, (1u << 31) | (1u << 30) | (1u << 28));   // USER: command, address, MISO
        spi.Write(0x1C, 23u << 26);                              // 24 address bits
        spi.Write(0x28, 15);                                     // 16 MISO bits
        spi.Write(0x20, (7u << 28) | 0x03);                      // READ
        spi.Write(0x4, 0x100);
        Assert.Equal(WriteEffect.SpiExecute, spi.Write(0x0, 1u << 18));
        spi.Execute(flash, psram);
        Assert.Equal(0x3412u, spi.Read(0x58) & 0xFFFF);
        spi.Write(0x20, (7u << 28) | 0x9F);                      // RDID
        spi.Write(0x0, 1u << 18);
        spi.Execute(flash, psram);
        Assert.Equal(0x16_40_20u, spi.Read(0x58) & 0xFF_FFFF);
    }
}
