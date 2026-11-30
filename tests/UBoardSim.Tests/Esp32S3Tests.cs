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

    [Fact(DisplayName = "ESP32-S3: hello_world boots from the mask ROM and prints what esp32sim prints")]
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
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Esp32Golden", "hello-s3.console.txt"));
        Assert.Equal(expected, chip.Console.ToString());
    }

    [Fact(DisplayName = "ESP32-S3: an RMT channel plays its symbols, reports them as WS2812 bits, and raises TX_END")]
    public void RmtTransmits()
    {
        var rmt = new Rmt();
        var frames = new List<(int Channel, bool[] Bits)>();
        rmt.FrameSent = (channel, bits) => frames.Add((channel, bits));
        IEspDevice device = rmt;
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
        IEspDevice device = i2c;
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
        Assert.Equal(0u, i2c.Read(0x08) & 1);
    }

    [Fact(DisplayName = "ESP32-S3: an LEDC channel's wave on its pin, with a new duty taking effect at the timer overflow")]
    public void LedcWave()
    {
        var gpio = new Gpio();
        var ledc = new Ledc();
        IEspDevice device = ledc;
        ledc.Write(0xD0, 1);                                   // LEDC_CONF: APB clock
        // Timer 0: 10-bit resolution, divider 80 (80 MHz / 80 / 1024 = 976.5625 Hz), PARA_UP.
        ledc.Write(0xA0, 10 | (80u * 256) << 4 | 1u << 25);
        ledc.Write(0x08, 256u << 4);                          // duty 256 of 1024
        ledc.Write(0x0C, 1u << 31);                           // DUTY_START
        ledc.Write(0x00, 4 | 1u << 4);                        // timer 0, SIG_OUT_EN, PARA_UP
        gpio.Write(0x20, 1u << 13);                            // enable GPIO13 as an output
        gpio.Write(0x554 + 13 * 4, Ledc.Signal0);              // route channel 0 to it
        Assert.Equal((976.5625, 0), ledc.Output(gpio, 13));  // the duty waits for an overflow
        device.Tick(80 * 1024);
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
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Read8(0x60000000));   // peripherals: 32-bit only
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
        ((IEspDevice)systimer).Tick(100);
        systimer.Write(0x20, 50);                    // target 50, behind the counter
        systimer.Write(0x50, 1);                     // load: arm
        Assert.Equal(0ul, ((IEspDevice)systimer).InterruptSources);
        ((IEspDevice)systimer).Tick(1);
        Assert.Equal(1ul, ((IEspDevice)systimer).InterruptSources);

        var group = new TimerGroup();
        group.Write(0x0, (1u << 31) | (1u << 30) | (2u << 13) | (1u << 10));   // enabled, counting up, divider 2, alarm on
        group.Write(0x10, 10);                       // alarm at 10
        group.Write(0x70, 1);
        ((IEspDevice)group).Tick(19);                // 9 counts
        Assert.Equal(0ul, ((IEspDevice)group).InterruptSources);
        ((IEspDevice)group).Tick(1);                 // 10
        Assert.Equal(1ul, ((IEspDevice)group).InterruptSources);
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
