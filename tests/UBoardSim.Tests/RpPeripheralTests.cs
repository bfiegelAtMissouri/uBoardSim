// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Arm;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The peripheral models the RP2040 and RP2350 share, driven through their registers without a program: PWM, ADC,
/// SPI, I2C, DMA, PIO, the UART's TX pin, and the USB controller.
/// </summary>
public class RpPeripheralTests
{
    /// <summary>A flat 64 KB of memory at 0x20000000, with each peripheral write going nowhere.</summary>
    sealed class Memory : IArmBus
    {
        public readonly byte[] Bytes = new byte[0x10000];
        public readonly Dictionary<uint, IRpDevice> Devices = [];

        IRpDevice? Device(uint address) => Devices.GetValueOrDefault(address & 0xFFFF_F000);

        public byte Read8(uint address) => Device(address) is { } d ? (byte)d.Read(address & 0xFFF) : Bytes[address - 0x2000_0000];
        public ushort Read16(uint address) => Device(address) is { } d ? (ushort)d.Read(address & 0xFFF) : BitConverter.ToUInt16(Bytes, (int)(address - 0x2000_0000));
        public uint Read32(uint address)
        {
            if (Device(address) is { } d) return d.Read(address & 0xFFF);
            if (0x2000_0000 > address || 0x2001_0000 <= address) throw new ArmBusException(address);
            return BitConverter.ToUInt32(Bytes, (int)(address - 0x2000_0000));
        }

        public void Write8(uint address, byte value)
        {
            if (Device(address) is { } d) d.Write(address & 0xFFF, value * 0x0101_0101u);
            else Bytes[address - 0x2000_0000] = value;
        }

        public void Write16(uint address, ushort value)
        {
            if (Device(address) is { } d) d.Write(address & 0xFFF, value * 0x0001_0001u);
            else BitConverter.TryWriteBytes(Bytes.AsSpan((int)(address - 0x2000_0000)), value);
        }

        public void Write32(uint address, uint value)
        {
            if (Device(address) is { } d) d.Write(address & 0xFFF, value);
            else if (0x2000_0000 > address || 0x2001_0000 <= address) throw new ArmBusException(address, true);
            else BitConverter.TryWriteBytes(Bytes.AsSpan((int)(address - 0x2000_0000)), value);
        }
    }

    sealed class Pulses : IDreqSink
    {
        public readonly int[] Counts = new int[64];
        public void Pulse(int dreq) => ++Counts[dreq];
    }

    [Fact(DisplayName = "PWM: a free-running slice wraps at TOP, raising its interrupt and DREQ, with CC taking effect at the wrap")]
    public void PwmWraps()
    {
        var gpio = new Gpio();
        var pwm = new Pwm(gpio, false);
        gpio.FunctionOutput = (pin, function) => Pwm.Function == function ? pwm.Output(pin) : null;
        var pulses = new Pulses();
        pwm.Dreq = pulses;
        gpio.Control[0] = Pwm.Function;
        gpio.Control[1] = Pwm.Function;
        pwm.Write(0x10, 9);                 // TOP: a period of 10 counts
        pwm.Write(0x0C, 3 | 7u << 16);      // CC: A high for 3 counts, B for 7
        pwm.Write(0x04, 1 << 4);            // DIV: 1
        pwm.Write(0xA8, 1);                 // INTE
        pwm.Write(0x00, 1);                 // CSR: EN
        pwm.Tick(2);
        Assert.Equal(2u, pwm.Read(0x08));
        Assert.True(gpio.Level(0));
        Assert.True(gpio.Level(1));
        pwm.Tick(2);
        Assert.False(gpio.Level(0));
        Assert.True(gpio.Level(1));
        Assert.False(pwm.Interrupt(0));
        pwm.Write(0x0C, 5);
        pwm.Tick(5);
        Assert.Equal(9u, pwm.Read(0x08));
        // The new CC waits for the wrap.
        Assert.Equal(0.3, pwm.DutyCycle(0, 0), 3);
        pwm.Tick(1);
        Assert.Equal(0u, pwm.Read(0x08));
        Assert.True(pwm.Interrupt(0));
        Assert.Equal(1, pulses.Counts[24]);
        Assert.Equal(0.5, pwm.DutyCycle(0, 0), 3);
        pwm.Tick(100);
        Assert.Equal(11, pulses.Counts[24]);
        pwm.Write(0xA4, 1);
        Assert.False(pwm.Interrupt(0));
    }

    [Fact(DisplayName = "PWM: phase-correct counting, the fractional divider, and a slice gated by its B input")]
    public void PwmPhaseCorrectAndGated()
    {
        var gpio = new Gpio();
        var pwm = new Pwm(gpio, true);
        var pulses = new Pulses();
        pwm.Dreq = pulses;
        pwm.Write(0x10, 4);
        pwm.Write(0x04, 2 << 4 | 8);        // DIV 2.5: 2 counts each 5 cycles
        pwm.Write(0x00, 3);                 // EN and PH_CORRECT
        // Phase-correct with TOP 4 counts 0, 1, 2, 3, 4, 4, 3, 2, 1, 0: a period of 2 (TOP + 1) counts.
        pwm.Tick(10);
        Assert.Equal(4u, pwm.Read(0x08));
        pwm.Tick(5);
        Assert.Equal(3u, pwm.Read(0x08));
        pwm.Tick(5);
        Assert.Equal(1u, pwm.Read(0x08));
        Assert.Equal(0, pulses.Counts[32]);
        pwm.Tick(5);
        Assert.Equal(0u, pwm.Read(0x08));
        Assert.Equal(1, pulses.Counts[32]);
        // Slice 1 counts each cycle only while GPIO 3 (its B pin) is high.
        pwm.Write(0x14 + 0x10, 0xFFFF);
        pwm.Write(0x14 + 0x04, 1 << 4);
        pwm.Write(0x14, 1 | 1 << 4);
        pwm.Tick(64);
        Assert.Equal(0u, pwm.Read(0x14 + 0x08));
        gpio.Pad[3] = 0x40;
        gpio.Control[3] = Pwm.Function;
        gpio.CycleCount = 25 + 64;
        gpio.Drive(3, true);
        pwm.Tick(64);
        Assert.Equal(64u, pwm.Read(0x14 + 0x08));
    }

    [Fact(DisplayName = "ADC: a conversion takes 96 cycles; round robin, the FIFO with its shift, threshold, interrupt, and DREQ")]
    public void AdcConverts()
    {
        var gpio = new Gpio();
        var adc = new Adc(gpio, false);
        adc.SetVoltage(0, 1.65);
        adc.SetVoltage(1, 0.825);
        adc.Write(0x00, 1);
        Assert.Equal(0x100u, adc.Read(0x00) & 0x100);
        adc.Write(0x00, 1 | 4);
        adc.Tick(95);
        Assert.Equal(0u, adc.Read(0x00) & 0x100);
        adc.Tick(1);
        Assert.Equal(0x100u, adc.Read(0x00) & 0x100);
        Assert.Equal(0x800u, adc.Read(0x04));
        // Free-running over channels 0 and 1 into the FIFO, 8-bit samples, interrupt at 2 samples, DMA requests.
        adc.Write(0x08, 1 | 2 | 8 | 2u << 24);
        adc.Write(0x18, 1);
        adc.Write(0x00, 1 | 8 | 3u << 16);
        Assert.False(adc.DreqReady);
        adc.Tick(96);
        Assert.True(adc.DreqReady);
        Assert.False(adc.Interrupt);
        adc.Tick(96);
        Assert.True(adc.Interrupt);
        Assert.Equal(2u, (adc.Read(0x08) >> 16) & 0xF);
        uint first = adc.Read(0x0C), second = adc.Read(0x0C);
        Assert.Equal(new[] { 0x40u, 0x80u }, new[] { first, second }.Order());
        // The temperature sensor: 0.706 V at 27 °C.
        adc.Write(0x00, 0);
        adc.Write(0x00, 1 | 2 | 4 | 4u << 12);
        adc.Tick(96);
        Assert.Equal((uint)Math.Round(0.706 / 3.3 * 4096), adc.Read(0x04));
    }

    [Fact(DisplayName = "SPI: frames take their bit time, go to the selected device, loop back with LBM, and shift out on the pins")]
    public void SpiFrames()
    {
        var gpio = new Gpio();
        var exchanged = new List<ushort>();
        var device = new SpiDevice(gpio, 17, (value, bits) =>
        {
            exchanged.Add(value);
            return (ushort)(value ^ 0xFF);
        });
        var spi = new Spi(0, false, [device], gpio);
        gpio.FunctionOutput = (pin, function) => Spi.Function == function ? spi.Output(pin) : null;
        gpio.Control[18] = Spi.Function;
        gpio.Control[19] = Spi.Function;
        gpio.Control[17] = Gpio.FunctionSio;
        gpio.SioOutputEnable = 1u << 17;
        spi.Write(0x00, 7 | 1 << 8);        // 8 bits, SCR 1: 2 × CPSDVSR cycles a bit
        spi.Write(0x10, 2);
        spi.Write(0x04, 2);                 // SSE
        spi.Write(0x08, 0xA5);
        Assert.True(spi.Busy);
        // GPIO 17 (the device's chip select) is low: selected. The frame takes half a bit of 4 cycles before
        // its 8 bits, and half a bit with the select low and one with it high after them.
        var clock = new List<bool>();
        gpio.PinChanged = (pin, level) =>
        {
            if (18 == pin) clock.Add(level);
        };
        spi.Tick(33);
        Assert.Empty(exchanged);
        spi.Tick(1);
        Assert.Equal([(ushort)0xA5], exchanged);
        Assert.Equal(0x5Au, spi.Read(0x08));
        spi.Tick(3);
        Assert.True(spi.Busy);
        spi.Tick(1);
        Assert.False(spi.Busy);
        Assert.Equal(16, clock.Count);
        // Deselected (GPIO 17 high) and not looped back: the answer is read from the RX pin (low).
        gpio.SioOut = 1u << 17;
        gpio.Update();
        spi.Write(0x08, 0x3C);
        spi.Tick(38);
        Assert.Equal(0u, spi.Read(0x08));
        spi.Write(0x04, 3);                 // LBM
        spi.Write(0x08, 0x3C);
        spi.Tick(38);
        Assert.Equal(0x3Cu, spi.Read(0x08));
    }

    sealed class Target(int address, bool acknowledge = true) : II2cTarget
    {
        public readonly List<byte> Written = [];
        public int Stops;

        public bool Start(int value, bool read) => address == value;
        public I2cReply Write(byte value)
        {
            Written.Add(value);
            return acknowledge ? I2cReply.Ack : I2cReply.Nack;
        }

        public I2cReply Read(out byte value)
        {
            value = (byte)(0x40 + Written.Count);
            return I2cReply.Ack;
        }

        public void Stop() => ++Stops;
    }

    [Fact(DisplayName = "I2C: a write, a read with a repeated start, and an address nobody acknowledges aborting with a STOP")]
    public void I2cTransfers()
    {
        var i2c = new I2c(0, false);
        var target = new Target(0x3C);
        i2c.Bus.Targets.Add(target);
        i2c.Write(0x04, 0x3C);
        i2c.Write(0x6C, 1);
        i2c.Write(0x10, 0x12);
        i2c.Write(0x10, 0x34);
        i2c.Write(0x10, 0x100 | 0x400);     // read, with a repeated start
        i2c.Write(0x10, 0x100 | 0x200);     // read, then STOP
        i2c.Tick(100_000);
        Assert.Equal([(byte)0x12, (byte)0x34], target.Written);
        Assert.Equal(2u, i2c.Read(0x78));
        Assert.Equal(0x42u, i2c.Read(0x10) & 0xFF);
        Assert.Equal(1, target.Stops);
        Assert.Equal(0x200u, i2c.Read(0x34) & 0x200);
        Assert.Equal(1u, i2c.Read(0x60));
        // Nobody at 0x50: TX_ABRT with ABRT_7B_ADDR_NOACK, the FIFO flushed, and a STOP.
        i2c.Write(0x6C, 0);
        i2c.Write(0x04, 0x50);
        i2c.Write(0x6C, 1);
        i2c.Write(0x10, 0x55);
        i2c.Write(0x10, 0x66 | 0x200);
        i2c.Tick(100_000);
        Assert.Equal(0x40u, i2c.Read(0x34) & 0x40);
        Assert.Equal(1u, i2c.Read(0x80) & 1);
        Assert.Equal(0u, i2c.Read(0x74));
        Assert.Equal(0x200u, i2c.Read(0x34) & 0x200);
        Assert.Equal(1u, i2c.Read(0x54));
        Assert.Equal(0u, i2c.Read(0x80));
    }

    [Fact(DisplayName = "I2C: one controller reaches another as a target on a shared bus, which answers reads from its FIFO")]
    public void I2cControllerToTarget()
    {
        var controller = new I2c(1, true);
        var peripheral = new I2c(0, true) { Bus = controller.Bus };
        peripheral.Write(0x00, 0);          // target mode
        peripheral.Write(0x08, 0x17);
        peripheral.Write(0x6C, 1);
        controller.Write(0x04, 0x17);
        controller.Write(0x6C, 1);
        controller.Write(0x10, 0xAB | 0x200);
        controller.Tick(100_000);
        Assert.Equal(0xABu, peripheral.Read(0x10) & 0xFF);
        Assert.Equal(0x200u, peripheral.Read(0x34) & 0x200);
        controller.Write(0x10, 0x100 | 0x200);
        controller.Tick(100_000);
        // The target has nothing to send: RD_REQ, and the controller waits.
        Assert.Equal(0x20u, peripheral.Read(0x34) & 0x20);
        Assert.Equal(0u, controller.Read(0x78));
        peripheral.Write(0x10, 0xCD);
        controller.Tick(100_000);
        Assert.Equal(0xCDu, controller.Read(0x10) & 0xFF);
    }

    [Fact(DisplayName = "DMA: a copy with chaining, a write ring, byte swapping, IRQ_QUIET, and a timer pacing transfers")]
    public void DmaCopies()
    {
        var memory = new Memory();
        var dma = new Dma(memory, false);
        for (int i = 0; 16 > i; ++i) memory.Bytes[i] = (byte)(i + 1);
        // Channel 0 copies 4 words to 0x20000100 with bytes swapped, then chains to channel 1.
        dma.Write(0x00, 0x2000_0000);
        dma.Write(0x04, 0x2000_0100);
        dma.Write(0x08, 4);
        uint control0 = 1 | 2u << 2 | 1 << 4 | 1 << 5 | 1u << 11 | 0x3Fu << 15 | 1u << 22;
        // Channel 1 copies 8 bytes into a 4-byte ring at 0x20000200.
        dma.Write(0x40, 0x2000_0000);
        dma.Write(0x44, 0x2000_0200);
        dma.Write(0x48, 8);
        dma.Write(0x50, 1 | 0 << 2 | 1 << 4 | 1 << 5 | 2u << 6 | 1u << 10 | 1u << 11 | 0x3Fu << 15);
        dma.Write(0x404, 3);
        dma.Write(0x0C, control0);
        dma.Tick(100);
        Assert.Equal(new byte[] { 4, 3, 2, 1, 8, 7, 6, 5 }, memory.Bytes[0x100..0x108]);
        Assert.Equal(new byte[] { 5, 6, 7, 8 }, memory.Bytes[0x200..0x204]);
        Assert.Equal(0u, memory.Bytes[0x204]);
        Assert.Equal(3u, dma.Read(0x400));
        Assert.True(dma.Interrupt(0));
        dma.Write(0x40C, 3);
        Assert.False(dma.Interrupt(0));
        // IRQ_QUIET: no interrupt at the end, but a null trigger raises one.
        dma.Write(0x80, 0x2000_0000);
        dma.Write(0x84, 0x2000_0300);
        dma.Write(0x88, 1);
        dma.Write(0x8C, 1 | 2u << 2 | 2u << 11 | 0x3Fu << 15 | 1u << 21);
        dma.Tick(10);
        Assert.Equal(0u, dma.Read(0x400) & 4);
        dma.Write(0xBC, 0);
        Assert.Equal(4u, dma.Read(0x400) & 4);
        // TIMER0 at 1/4: the eighth transfer reads in cycle 32 and writes in cycle 34.
        dma.Write(0x420, 1u << 16 | 4);
        dma.Write(0xC0, 0x2000_0000);
        dma.Write(0xC4, 0x2000_0400);
        dma.Write(0xC8, 8);
        dma.Write(0xCC, 1 | 0 << 2 | 1 << 4 | 1 << 5 | 3u << 11 | 0x3Bu << 15);
        dma.Tick(34);
        Assert.True(dma.Busy(3));
        dma.Tick(1);
        Assert.False(dma.Busy(3));
    }

    [Fact(DisplayName = "DMA: the sniffer's bit-reversed CRC-32 of \"123456789\" is the standard check value, 0xCBF43926")]
    public void DmaSniffsCrc32()
    {
        var memory = new Memory();
        var dma = new Dma(memory, false);
        Encoding.ASCII.GetBytes("123456789").CopyTo(memory.Bytes, 0);
        dma.Write(0x434, 1 | 0 << 1 | 1u << 5 | 1u << 10 | 1u << 11);
        dma.Write(0x438, 0xFFFF_FFFF);
        dma.Write(0x00, 0x2000_0000);
        dma.Write(0x04, 0x2000_0100);
        dma.Write(0x08, 9);
        dma.Write(0x0C, 1 | 0 << 2 | 1 << 4 | 0x3Fu << 15 | 1u << 23);
        dma.Tick(20);
        Assert.Equal(0xCBF4_3926u, dma.Read(0x438));
    }

    [Fact(DisplayName = "DMA (RP2350): TRANS_COUNT's ENDLESS mode never ends and TRIGGER_SELF starts the channel again")]
    public void DmaModes()
    {
        var memory = new Memory();
        var dma = new Dma(memory, true);
        dma.Write(0x00, 0x2000_0000);
        dma.Write(0x04, 0x2000_0100);
        dma.Write(0x08, 0xF000_0001);
        dma.Write(0x0C, 1 | 2u << 2 | 0x3Fu << 17);
        dma.Tick(50);
        Assert.True(dma.Busy(0));
        dma.Write(0x464, 1);
        Assert.False(dma.Busy(0));
        dma.Write(0x40, 0x2000_0000);
        dma.Write(0x44, 0x2000_0100);
        dma.Write(0x48, 0x1000_0002);
        dma.Write(0x4C, 1 | 2u << 2 | 1 << 6 | 1u << 13 | 0x3Fu << 17);
        dma.Write(0x404, 2);
        dma.Tick(52);
        // Twenty transfers: ten runs of two, each starting the next in its fifth cycle, with the write address moving on.
        Assert.True(dma.Busy(1));
        Assert.Equal(2u, dma.Read(0x400) & 2);
        Assert.Equal(0x2000_0100u + 20 * 4, dma.Read(0x44));
        Assert.Equal(0xF000_0001u, dma.Read(0x08));
    }

    static void Load(Pio pio, params ushort[] program)
    {
        for (int i = 0; program.Length > i; ++i) pio.Write(0x48 + 4 * (uint)i, program[i]);
    }

    [Fact(DisplayName = "PIO: SET with side-set and delays toggles pins on time, and JMP X-- loops take a cycle each")]
    public void PioTiming()
    {
        var gpio = new Gpio();
        var pio = new Pio(0, gpio, false);
        gpio.FunctionOutput = (pin, function) => 6 == function ? pio.Output(pin) : null;
        gpio.Control[2] = 6;
        gpio.Control[3] = 6;
        // 0: set pins, 1 side 1 [3]; 1: set x, 4 side 1; 2: jmp x-- 2 side 1; 3: set pins, 0 side 0; 4: jmp 0 side 1
        Load(pio, 0xF301, 0xF024, 0x1042, 0xE000, 0x1000);
        pio.Write(0xDC, 2u << 5 | 2u << 26);                       // SET: GPIO 2 and 3
        pio.Write(0xD8, 0xE083);                                    // set pindirs, 3
        pio.Write(0xDC, 2u << 5 | 1u << 26 | 3u << 10 | 1u << 29);  // SET: GPIO 2; side-set: GPIO 3, 1 bit
        pio.Write(0xCC, 0x1F << 12);
        pio.Write(0xD8, 0x1000);                                    // jmp 0 side 1, run while disabled
        Assert.True(gpio.Level(3));
        Assert.False(gpio.Level(2));
        pio.Write(0x00, 1);
        pio.Tick(1);
        Assert.True(gpio.Level(2));
        // set pins, 1 takes 4 cycles with its delay, set x 1, then 5 cycles of jmp x--: the pin falls at cycle 11.
        pio.Tick(9);
        Assert.True(gpio.Level(2));
        pio.Tick(1);
        Assert.False(gpio.Level(2));
        Assert.False(gpio.Level(3));
        pio.Tick(1);
        Assert.True(gpio.Level(3));
        // The loop again: the pin rises at cycle 13 and falls at cycle 23.
        pio.Tick(1);
        Assert.True(gpio.Level(2));
        pio.Tick(9);
        Assert.True(gpio.Level(2));
        pio.Tick(1);
        Assert.False(gpio.Level(2));
    }

    [Fact(DisplayName = "PIO: JMP PIN sees an input 2 cycles after it changes, or in the next cycle with INPUT_SYNC_BYPASS")]
    public void PioInputSynchronizer()
    {
        foreach (bool bypass in new[] { false, true })
        {
            var gpio = new Gpio();
            var pio = new Pio(0, gpio, false);
            gpio.Control[6] = Gpio.FunctionSio;
            gpio.SioOutputEnable = 1u << 6;
            gpio.Update();
            // 0: mov x, ~null; 1: jmp pin 3; 2: jmp x-- 1; 3: mov isr, x; 4: push block; 5: jmp 5
            Load(pio, 0xA02B, 0x00C3, 0x0041, 0xA0C1, 0x8020, 0x0005);
            pio.Write(0xCC, 6u << 24 | 0x1Fu << 12);                // EXECCTRL: JMP_PIN 6
            if (bypass) pio.Write(0x38, 1u << 6);
            pio.Write(0x00, 1);
            // JMP PIN runs in cycles 1, 3, 5, and so on, after mov x, ~null in cycle 0. The pin rises in cycle 20.
            pio.Tick(20);
            gpio.CycleCount = 20;
            gpio.SioOut |= 1u << 6;
            gpio.Update();
            pio.Tick(20);
            Assert.Equal(bypass ? 10u : 11u, ~pio.Read(0x20));
        }
    }

    [Fact(DisplayName = "PIO: OUT with autopull drives pins, and a machine waiting on an IRQ flag samples them with autopush")]
    public void PioShiftsAndSignals()
    {
        var gpio = new Gpio();
        var pio = new Pio(0, gpio, false);
        gpio.FunctionOutput = (pin, function) => 6 == function ? pio.Output(pin) : null;
        for (int pin = 0; 8 > pin; ++pin) gpio.Control[pin] = 6;
        // SM1 runs: 1: wait 1 irq 0; 2: in pins, 8; 3: jmp 1. SM0 is driven by executed instructions.
        Load(pio, 0x0000, 0x20C0, 0x4008, 0x0001);
        const uint sm0 = 0xC8, sm1 = 0xC8 + 0x18;
        pio.Write(sm0 + 0x14, 5u << 26);                    // SET: GPIO 0 to 4
        pio.Write(sm0 + 0x10, 0xE09F);                      // set pindirs, 31
        pio.Write(sm0 + 0x14, 5u << 5 | 3u << 26);          // SET: GPIO 5 to 7
        pio.Write(sm0 + 0x10, 0xE087);                      // set pindirs, 7
        pio.Write(sm0 + 0x14, 8u << 20);                    // OUT: GPIO 0 to 7
        pio.Write(sm0 + 0x08, 1u << 17 | 1u << 19);         // autopull, shift right
        pio.Write(0x10, 0x4433_2211);
        pio.Write(sm0 + 0x10, 0x6008);                      // out pins, 8
        Assert.Equal(0x11u, pio.Read(0x3C) & 0xFF);
        Assert.True(gpio.Level(0));
        Assert.True(gpio.Level(4));
        Assert.False(gpio.Level(1));
        pio.Write(sm1 + 0x04, 3u << 12 | 1u << 7);          // wrap 3 to 1
        pio.Write(sm1 + 0x08, 1u << 16 | 8u << 20);         // autopush at 8 bits, shift left
        pio.Write(sm1 + 0x10, 0x0001);                      // jmp 1
        pio.Write(0x00, 2);
        pio.Tick(10);
        Assert.Equal(1u, pio.Read(sm1 + 0x0C));
        Assert.True(0 != (pio.Read(sm1 + 0x04) & 0x8000_0000));
        pio.Write(0x34, 1);
        pio.Tick(2);
        Assert.Equal(0u, pio.Read(0x30) & 1);
        Assert.Equal(1u, (pio.Read(0x0C) >> 12) & 0xF);
        Assert.Equal(0x11u, pio.Read(0x24));
    }

    [Fact(DisplayName = "PIO: SM_RESTART clears the input shift register's contents as well as its count")]
    public void PioRestartClearsIsr()
    {
        var gpio = new Gpio();
        var pio = new Pio(0, gpio, false);
        const uint sm0 = 0xC8;
        pio.Write(sm0 + 0x10, 0xE03F);                      // set x, 31
        pio.Write(sm0 + 0x10, 0x4025);                      // in x, 5: ISR = 0x1F
        pio.Write(0x00, 1u << 4);                           // CTRL: SM0_RESTART
        pio.Write(sm0 + 0x10, 0x8000);                      // push noblock
        Assert.Equal(0u, pio.Read(0x20));
    }

    [Fact(DisplayName = "PIO (RP2350): MOV to and from the RX FIFO's storage, and the RXF_PUTGET registers")]
    public void PioRxStorage()
    {
        var gpio = new UBoardSim.Rp2350.Peripherals.Gpio();
        var pio = new Pio(1, gpio, true);
        pio.Write(0xD0, 1u << 15 | 1u << 14);              // FJOIN_RX_PUT and FJOIN_RX_GET
        pio.Write(0xD8, 0xE027);                            // set x, 7
        pio.Write(0xD8, 0xA0C1);                            // mov isr, x
        pio.Write(0xD8, 0x801A);                            // mov rxfifo[2], isr
        Assert.Equal(7u, pio.Read(0x128 + 8));
        pio.Write(0x128 + 4, 0x1234);
        pio.Write(0xD8, 0x8099);                            // mov osr, rxfifo[1]
        pio.Write(0xD8, 0xA0C7);                            // mov isr, osr
        pio.Write(0xD8, 0x801B);                            // mov rxfifo[3], isr
        Assert.Equal(0x1234u, pio.Read(0x128 + 12));
        Assert.Equal(0x1020_0404u, pio.Read(0x44));
    }

    [Fact(DisplayName = "UART: a byte written to UARTDR appears on the TX pin bit by bit at the baud rate, and decodes back")]
    public void UartTxPin()
    {
        var uart = new Uart();
        uart.Write(0x24, 67);               // 125 MHz / (16 × 67.8) ≈ 115200 baud
        uart.Write(0x28, 52);
        uart.Write(0x2C, 3u << 5);
        uart.Write(0x30, 0x301);
        var decoder = new UartPinDecoder(115200);
        var text = new StringBuilder();
        decoder.Received = value => text.Append((char)value);
        foreach (char c in "Hi") uart.Write(0x00, c);
        ulong cycle = 0;
        for (int step = 0; 3000 > step; ++step)
        {
            cycle += 64;
            if (uart.Tick(64)) decoder.Level(uart.TxLine, cycle, 125_000_000);
        }
        decoder.Advance(cycle, 125_000_000);
        Assert.Equal("Hi", text.ToString());
        Assert.False(uart.Shifting);
    }

    /// <summary>UART1 set up as pico-sdk's <c>uart_init(uart1, 115200)</c> leaves it at clk_peri 125 MHz: IBRD 67 and
    /// FBRD 52 (a baud16 tick of 67.8125 cycles), 8N1 with the FIFOs on.</summary>
    static Uart PicoUart1(Gpio gpio)
    {
        var uart = new Uart(1, gpio);
        uart.Write(0x24, 67);
        uart.Write(0x28, 52);
        uart.Write(0x2C, 3u << 5 | 0x10);
        uart.Write(0x30, 0x301);
        return uart;
    }

    /// <summary>Ticks the UART a cycle at a time until UARTFR.BUSY clears; returns the cycles that took.</summary>
    static int CyclesUntilIdle(Uart uart)
    {
        int cycles = 0;
        while (0 != (uart.Read(0x18) & 0x08))
        {
            uart.Tick(1);
            ++cycles;
        }
        return cycles;
    }

    [Fact(DisplayName = "UART: BUSY lasts 163 baud16 ticks for one 8N1 character from idle, 16 more per bit of each next one, as a Pico measured")]
    public void UartBusyTime()
    {
        var uart = PicoUart1(new Gpio());
        uart.Write(0x00, 0x55);
        // 10 bits of 16 ticks, plus 3 ticks from idle: 163 × 67.8125 = 11053.4 cycles (11053 measured).
        Assert.InRange(CyclesUntilIdle(uart), 11053, 11054);
        Assert.Equal([0x55], uart.Transmitted);
        uart.Write(0x00, 0x55);
        uart.Write(0x00, 0x55);
        // Back to back: 3 + 2 × 160 ticks = 21903.4 cycles.
        Assert.InRange(CyclesUntilIdle(uart), 21903, 21904);
        // 7 data bits, even parity, and 2 stop bits: 3 + 11 × 16 ticks = 12138.4 cycles.
        uart.Write(0x2C, 2u << 5 | 0x10 | 0x08 | 0x04 | 0x02);
        uart.Write(0x00, 0x55);
        Assert.InRange(CyclesUntilIdle(uart), 12138, 12139);
    }

    [Fact(DisplayName = "UART: with only TX on a pin, UARTFR reads 0x10F after 32 back-to-back writes and 0x12F after 2 more, as a Pico measured")]
    public void UartFlagsWithFullFifo()
    {
        var gpio = new Gpio();
        gpio.Control[4] = Gpio.FunctionUart;
        var uart = PicoUart1(gpio);
        uart.Write(0x00, 0x55);
        CyclesUntilIdle(uart);
        for (int i = 0; 32 > i; ++i) uart.Write(0x00, 0x55);
        // RI, DCD, DSR, and CTS asserted (no pin carries them), BUSY, and the break character in the receive FIFO:
        // one character in the shift register and 31 in the FIFO.
        Assert.Equal(0x10Fu, uart.Read(0x18));
        Assert.Equal(31, uart.TransmitCount);
        uart.Write(0x00, 0x55);
        uart.Write(0x00, 0x55);
        Assert.Equal(0x12Fu, uart.Read(0x18));
        Assert.Equal(32, uart.TransmitCount);
        // The transmit DREQ waits for room in the FIFO.
        uart.Write(0x48, 2);
        Assert.False(uart.TransmitDreqReady);
        uart.Tick(11_100);
        Assert.True(uart.TransmitDreqReady);
    }

    [Fact(DisplayName = "UART: an RX input no pin selects is a break that loads one 0 character with BE and FE, and CTS follows its pin")]
    public void UartBreakAndModemInputs()
    {
        var gpio = new Gpio();
        var uart = PicoUart1(gpio);
        uart.Tick(10_000);
        Assert.Equal(0, uart.ReceiveCount);
        uart.Tick(1_000);
        Assert.Equal(1, uart.ReceiveCount);
        uart.Tick(100_000);
        Assert.Equal(1, uart.ReceiveCount);
        Assert.Equal(0x280u, uart.Read(0x3C) & 0x280);
        Assert.Equal(0x500u, uart.Read(0x00));
        Assert.Equal(0x5u, uart.Read(0x04));
        uart.Tick(100_000);
        Assert.Equal(0, uart.ReceiveCount);
        // With GPIO 5 on the UART function and driven high, the line idles, and a terminal's characters come through Receive.
        gpio.Control[5] = Gpio.FunctionUart;
        gpio.Drive(5, true);
        uart.Tick(100);
        uart.Receive((byte)'A');
        Assert.Equal((uint)'A', uart.Read(0x00));
        Assert.Equal(0u, uart.Read(0x04));
        // The RX input low again: one more break character.
        gpio.Control[5] = 0x1F;
        uart.Tick(100_000);
        Assert.Equal(1, uart.ReceiveCount);
        // CTS on GPIO 6: its pull-down asserts nUARTCTS; driven high, CTS reads clear.
        gpio.Control[6] = Gpio.FunctionUart;
        Assert.Equal(1u, uart.Read(0x18) & 1);
        gpio.Drive(6, true);
        Assert.Equal(0u, uart.Read(0x18) & 1);
        Assert.Equal(0x106u, uart.Read(0x18) & 0x107);
    }

    /// <summary>Drives GPIO 5 as a serial line would: each bit for <paramref name="bitCycles"/> cycles, and the UART with it.</summary>
    static void SendBits(Uart uart, Gpio gpio, string bits, double bitCycles = 1085)
    {
        double at = 0;
        ulong passed = 0;
        foreach (char bit in bits)
        {
            gpio.Drive(5, '1' == bit);
            at += bitCycles;
            while (passed < (ulong)at)
            {
                ulong step = Math.Min(64, (ulong)at - passed);
                gpio.CycleCount += step;
                uart.Tick(step);
                passed += step;
            }
        }
    }

    static (Gpio Gpio, Uart Uart) Uart1OnGpio5()
    {
        var gpio = new Gpio();
        gpio.Control[5] = Gpio.FunctionUart;
        gpio.Drive(5, true);
        return (gpio, PicoUart1(gpio));
    }

    [Fact(DisplayName = "UART: the RX pin's bits make characters, at a baud rate a few percent off, with parity, framing, and break errors")]
    public void UartReceivesFromPin()
    {
        var (gpio, uart) = Uart1OnGpio5();
        foreach (double bitCycles in new[] { 1085, 1085 * 0.97, 1085 * 1.03 })
        {
            // 'K' (0x4B) and 0xF0, back to back; the least significant bit goes first.
            SendBits(uart, gpio, "1" + "0110100101" + "0000011111" + "11", bitCycles);
            Assert.Equal((0x4Bu, 0xF0u), (uart.Read(0), uart.Read(0)));
        }
        Assert.Equal(0x10u, uart.Read(0x18) & 0x10);
        // A short pulse is no start bit.
        SendBits(uart, gpio, "01111", 300);
        Assert.Equal(0, uart.ReceiveCount);
        // A low stop bit, then a break of three characters' time, then 'K'.
        SendBits(uart, gpio, "0110100100" + "111" + new string('0', 30) + "11" + "0110100101" + "1");
        Assert.Equal((0x14Bu, 0x500u, 0x4Bu), (uart.Read(0), uart.Read(0), uart.Read(0)));
        Assert.Equal(0x280u, uart.Read(0x3C) & 0x780);
        // 7 data bits and even parity: 0x4B has four 1s, so its parity bit is 0.
        uart.Write(0x2C, 2u << 5 | 0x10 | 0x04 | 0x02);
        SendBits(uart, gpio, "1" + "0110100101" + "1" + "0110100111" + "1");
        Assert.Equal((0x4Bu, 0x24Bu), (uart.Read(0), uart.Read(0)));
        Assert.Equal(2u, uart.Read(0x04));
        uart.Write(0x04, 0);
        Assert.Equal(0u, uart.Read(0x04));
    }

    [Fact(DisplayName = "UART: RXRIS follows UARTIFLS's level, RTRIS 32 bit times of silence, and a character for a full FIFO is an overrun")]
    public void UartReceiveInterrupts()
    {
        var (gpio, uart) = Uart1OnGpio5();
        const string character = "01010101011";
        const uint received = 0x10, timeout = 0x40;
        uart.Write(0x34, 0);                                // 4 characters
        for (int i = 0; 3 > i; ++i) SendBits(uart, gpio, character);
        Assert.Equal(0u, uart.Read(0x3C) & (received | timeout));
        SendBits(uart, gpio, character);
        Assert.Equal(received, uart.Read(0x3C) & (received | timeout));
        uart.Read(0);
        Assert.Equal(0u, uart.Read(0x3C) & received);
        SendBits(uart, gpio, new string('1', 29));
        Assert.Equal(0u, uart.Read(0x3C) & timeout);
        SendBits(uart, gpio, "1111");
        Assert.Equal(timeout, uart.Read(0x3C) & timeout);
        for (int i = 0; 3 > i; ++i) uart.Read(0);
        Assert.Equal(0u, uart.Read(0x3C) & timeout);
        // With the FIFOs off, the second of two characters is lost, and the next says so.
        uart.Write(0x2C, 3u << 5);
        SendBits(uart, gpio, character + "0110100101" + "1");
        Assert.Equal(0x400u, uart.Read(0x3C) & 0x400);
        Assert.Equal(8u, uart.Read(0x04));
        Assert.Equal(0x55u, uart.Read(0));
        SendBits(uart, gpio, character);
        Assert.Equal(0x855u, uart.Read(0));
    }

    [Fact(DisplayName = "UART: loopback carries characters and the modem outputs to the inputs, RTSEN drops RTS at the FIFO's level, and a break waits its turn")]
    public void UartLoopbackAndFlow()
    {
        var (gpio, uart) = Uart1OnGpio5();
        uart.Write(0x30, 0x381);                            // UARTEN, LBE, TXE, RXE
        uart.Write(0x44, 0x7FF);
        uart.Write(0x00, 0x5A);
        uart.Tick(12_000);
        Assert.Equal(0x5Au, uart.Read(0));
        Assert.Equal(0u, uart.Read(0x18) & 0x107);
        uart.Write(0x30, 0xB81);                            // and RTS, which is CTS now
        Assert.Equal((1u, 2u), (uart.Read(0x18) & 0x107, uart.Read(0x3C) & 0xF));
        // RTSEN: RTS goes high with 4 characters waiting, and low again below that.
        uart.Write(0x34, 0);
        uart.Write(0x30, 0x4301);
        for (int i = 0; 3 > i; ++i) uart.Receive(1);
        Assert.False(uart.RtsLine);
        uart.Receive(1);
        Assert.True(uart.RtsLine);
        uart.Read(0);
        Assert.False(uart.RtsLine);
        // BRK during a character: its stop bit still comes, then the line goes low until BRK is cleared.
        uart.Write(0x00, 0xFF);
        uart.Tick(3 * 68 + 2 * 1085);
        uart.Write(0x2C, 3u << 5 | 0x11);
        Assert.False(uart.Tick(64));
        Assert.True(uart.TxLine);
        uart.Tick(9 * 1085);
        Assert.False(uart.TxLine);
        uart.Write(0x2C, 3u << 5 | 0x10);
        uart.Tick(64);
        Assert.True(uart.TxLine);
    }

    [Fact(DisplayName = "USB: the controller takes IN and OUT transactions from available buffers, NAKs otherwise, and STALLs")]
    public void UsbBuffers()
    {
        var dpram = new byte[0x1000];
        var usb = new UsbController(dpram, false);
        void Word(int at, uint value) => BitConverter.TryWriteBytes(dpram.AsSpan(at), value);
        uint Read(int at) => BitConverter.ToUInt32(dpram, at);
        usb.Write(0x90, 1u << 4 | 1u << 16);
        Assert.Equal(UsbController.Handshake.Nak, usb.In(0, out _));
        // EP0 IN: 3 bytes, full and available.
        dpram[0x100] = 1;
        dpram[0x101] = 2;
        dpram[0x102] = 3;
        Word(0x80, 0x8000 | 0x0400 | 3);
        Assert.Equal(UsbController.Handshake.Ack, usb.In(0, out byte[] data));
        Assert.Equal(new byte[] { 1, 2, 3 }, data);
        Assert.Equal(0u, Read(0x80) & 0x8400);
        Assert.Equal(1u, usb.Read(0x58));
        Assert.True(usb.Interrupt);
        usb.Write(0x58, 1);
        // EP1 OUT at 0x180, single-buffered: 4 bytes into a 64-byte buffer.
        Word(0x0C, 0x8000_0000 | 1u << 29 | 0x180);
        Assert.Equal(UsbController.Handshake.Nak, usb.Out(1, new byte[] { 9, 8, 7, 6 }));
        Word(0x8C, 0x0400 | 64);
        Assert.Equal(UsbController.Handshake.Ack, usb.Out(1, new byte[] { 9, 8, 7, 6 }));
        Assert.Equal(0x8000u | 4, Read(0x8C) & 0xFFFF);
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, dpram[0x180..0x184]);
        Assert.Equal(1u << 3, usb.Read(0x58));
        // A stalled EP1 IN.
        Word(0x08, 0x8000_0000 | 0x1C0);
        Word(0x88, 0x0800);
        Assert.Equal(UsbController.Handshake.Stall, usb.In(1, out _));
        // A setup packet raises SETUP_REQ.
        usb.Setup(new byte[] { 0x80, 6, 0, 1, 0, 0, 18, 0 });
        Assert.Equal(1u << 16, usb.Read(0x8C) & 1u << 16);
        Assert.Equal(0x80u, dpram[0]);
        usb.Write(0x50, 1u << 17);
        Assert.Equal(0u, usb.Read(0x8C) & 1u << 16);
    }
}
