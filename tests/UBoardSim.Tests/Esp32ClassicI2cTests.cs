// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's I2C0 as a master on its pads (ESP32 Technical Reference Manual chapter 21): SCL on GPIO22 and SDA on GPIO21, open
/// drain, with the APB clock at 80 MHz and SCL at about 100 kHz.
/// </summary>
public class Esp32ClassicI2cTests
{
    const uint I2c = 0x3FF5_3000, Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070;
    const uint LowPeriod = 0x00, Control = 0x04, StatusRegister = 0x08, TimeOut = 0x0C, Fifo = 0x1C, IntRaw = 0x20, IntClear = 0x24, SdaHold = 0x30,
        SdaSample = 0x34, HighPeriod = 0x38, StartHold = 0x40, RestartSetup = 0x44, StopHold = 0x48, StopSetup = 0x4C, SclFilter = 0x50,
        Command0 = 0x58;
    const uint ByteDone = 1u << 6, TransComplete = 1u << 7, TimedOut = 1u << 8, AckError = 1u << 10;
    const uint Restart = 0, WriteBytes = 1u << 11, ReadBytes = 2u << 11, Stop = 3u << 11, CheckAck = 1u << 8, ReadNack = 1u << 10;
    const int SclPin = 22, SdaPin = 21;

    readonly Esp32Peripherals chip = new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
    int edges;
    double begun;

    public Esp32ClassicI2cTests()
    {
        chip.Write32(ClockConfig, 1u << 27);
        foreach (var (pin, mux, signal) in new[] { (SclPin, 0x80u, 29u), (SdaPin, 0x7Cu, 30u) })
        {
            chip.Write32(IoMux + mux, 2u << 12 | 1u << 9 | 1u << 8);           // the matrix, input on, pull-up
            chip.Write32(Gpio + 0x24, 1u << pin);
            chip.Write32(Gpio + 0x88 + 4 * (uint)pin, 1u << 2);                // PAD_DRIVER: open drain
            chip.Write32(Gpio + 0x530 + 4 * (uint)pin, signal);
            chip.Write32(Gpio + 0x130 + 4 * signal, (uint)pin | 1u << 7);
        }
        foreach (var (register, value) in new[] { (LowPeriod, 399u), (HighPeriod, 393u), (SdaHold, 40u), (SdaSample, 200u), (StartHold, 400u),
                     (RestartSetup, 400u), (StopHold, 300u), (StopSetup, 400u), (SclFilter, 0u) })
            chip.Write32(I2c + register, value);
        chip.Gpio.FollowedPins = 1ul << SclPin | 1ul << SdaPin;
        chip.Gpio.PadChanged = (_, _) => ++edges;
    }

    void Run(double cycles)
    {
        for (; 0 < cycles; cycles -= 21) chip.Tick(63);
    }

    void Start(byte[] fifo, params uint[] commands)
    {
        foreach (byte value in fifo) chip.Write32(I2c + Fifo, value);
        for (uint i = 0; commands.Length > i; ++i) chip.Write32(I2c + Command0 + 4 * i, commands[i]);
        chip.Write32(I2c + IntClear, ~0u);
        edges = 0;
        begun = chip.Elapsed / 3.0;
        chip.Write32(I2c + Control, 3 | 1u << 4 | 1u << 5);
    }

    uint Raw => chip.Read32(I2c + IntRaw);

    [Fact(DisplayName = "ESP32: I2C0 drives SCL and SDA on its pads by the timing registers and the manual's Table 21.3-1, and a byte without an acknowledge raises ACK_ERR and ends with a STOP")]
    public void LinesOnThePads()
    {
        List<double> falls = [], sdaTimes = [];
        var gpio = chip.Gpio;
        gpio.PadChanged = (pin, level) =>
        {
            double at = Math.Round(chip.Elapsed / 3.0 - gpio.EdgeAge * 80e6 - begun, 3);
            if (SdaPin == pin) sdaTimes.Add(at);
            else if (false == level) falls.Add(at);
        };
        foreach (var (filter, extra) in new[] { (0u, 7u), (1u << 3 | 1, 8u), (1u << 3 | 5, 11u) })
        {
            chip.Write32(I2c + SclFilter, filter);
            falls.Clear();
            sdaTimes.Clear();
            Start([0xA0], Restart, WriteBytes | CheckAck | 1, WriteBytes | CheckAck | 1, Stop);
            Run(16_000);
            Assert.Equal(AckError | TransComplete, Raw & (AckError | TransComplete));
            Assert.Equal(0u, chip.Read32(I2c + StatusRegister) & 1u << 4);     // BUS_BUSY
            double period = 400 + 393 + extra;
            // The START's fall of SCL, one after each of the byte's nine bits, and none after the STOP's rise.
            Assert.Equal(10, falls.Count);
            Assert.Equal(400, falls[0], 0);
            for (int bit = 1; 10 > bit; ++bit) Assert.Equal(400 + bit * period, falls[bit], 0);
            // SDA falls for the START, and changes 40 cycles after SCL's falls: 1, 0, 1, 0 (five times), then the acknowledge's release
            // and the STOP's low, and it rises 400 cycles after the wait for SCL's rise.
            Assert.Equal([0, 440, 440 + period, 440 + 2 * period, 440 + 3 * period, 440 + 8 * period, 440 + 9 * period,
                400 + 9 * period + 400 + extra + 400], sdaTimes);
        }
    }

    /// <summary>A register file at address 0x50 that works on the pads: it answers its address, takes a register number, and sends the
    /// registers from there.</summary>
    sealed class WiredRegisters(Esp32Peripherals chip)
    {
        bool scl = true, sda = true, active, sending, answers;
        int bit;
        byte shift, place;
        public readonly List<byte> Received = [];

        public void Look()
        {
            bool nowScl = chip.Gpio.Level(SclPin), nowSda = chip.Gpio.Level(SdaPin);
            if (scl && nowScl && sda != nowSda)
            {
                (active, bit, sending, answers) = (!nowSda, -1, false, false);
                if (nowSda) chip.Gpio.ReleaseInput(SdaPin);
            }
            else if (active && nowScl && !scl) Rise(nowSda);
            else if (active && !nowScl && scl) Fall();
            (scl, sda) = (nowScl, nowSda);
        }

        void Rise(bool level)
        {
            if (8 > bit) shift = (byte)(shift << 1 | (level ? 1 : 0));
            else if (sending && level) active = false;
        }

        void Fall()
        {
            if (9 == ++bit)
            {
                chip.Gpio.ReleaseInput(SdaPin);
                bit = 0;
            }
            if (8 == bit)
            {
                if (sending)
                {
                    chip.Gpio.ReleaseInput(SdaPin);
                    ++place;
                    return;
                }
                Received.Add(shift);
                if (!answers) answers = 0x50 == shift >> 1;
                else place = shift;
                if (answers) chip.Gpio.SetInput(SdaPin, false);
                next = answers && 1 == (shift & 1) && 0xA1 == shift;
                return;
            }
            if (0 == bit && next) (sending, next) = (true, false);
            if (!sending) return;
            if (0 != ((byte)(0x30 + place) >> (7 - bit) & 1)) chip.Gpio.ReleaseInput(SdaPin);
            else chip.Gpio.SetInput(SdaPin, false);
        }

        bool next;
    }

    [Fact(DisplayName = "ESP32: I2C0 writes to and reads from a part that works on the SCL and SDA pads, with a repeated START between")]
    public void PartOnThePads()
    {
        var part = new WiredRegisters(chip);
        chip.Gpio.PadChanged = null;
        Start([0xA0, 0x07, 0xA1], Restart, WriteBytes | CheckAck | 2, Restart, WriteBytes | CheckAck | 1, ReadBytes | 1, ReadBytes | ReadNack | 1, Stop);
        for (int round = 0; 3000 > round && 0 == (Raw & TransComplete); ++round)
        {
            chip.Tick(63);
            part.Look();
        }
        Assert.Equal(ByteDone | TransComplete, Raw & (ByteDone | TransComplete | AckError));
        Assert.Equal([0xA0, 0x07, 0xA1], part.Received);
        Assert.Equal(2u, (chip.Read32(I2c + StatusRegister) >> 8) & 0x3F);
        Assert.Equal(0x37u, chip.Read32(I2c + Fifo));
        Assert.Equal(0x38u, chip.Read32(I2c + Fifo));
    }

    [Fact(DisplayName = "ESP32: a part that holds SCL low makes I2C0 wait, and TIME_OUT comes after TIME_OUT_REG cycles")]
    public void StretchAndTimeOut()
    {
        chip.Write32(I2c + TimeOut, 5000);
        Start([0xA0], Restart, WriteBytes | 1, Stop);
        Run(3000);                                                             // SCL fell at 2,800
        chip.Gpio.SetInput(SclPin, false);
        Run(4700);
        Assert.Equal(0u, Raw & (TimedOut | TransComplete));
        Run(1000);
        Assert.Equal(TimedOut, Raw & (TimedOut | TransComplete));
        // Let go, the clock goes on from there.
        chip.Gpio.ReleaseInput(SclPin);
        Run(9 * 800);
        Assert.Equal(TransComplete, Raw & TransComplete);
    }

    [Fact(DisplayName = "ESP32: I2C0 lets go of the bus with ARBITRATION_LOST when another controller holds SDA low under a 1")]
    public void Arbitration()
    {
        Start([0xF0], Restart, WriteBytes | 1, Stop);
        Run(1400);                                                             // SCL is low between the first two bits
        chip.Gpio.SetInput(SdaPin, false);
        Run(1200);
        Assert.Equal(1u << 5, Raw & (1u << 5));
        Assert.True(chip.Gpio.Level(SclPin));
        chip.Gpio.ReleaseInput(SdaPin);
        Run(100);
        Assert.True(chip.Gpio.Level(SdaPin));
        Assert.Equal(TransComplete, Raw & (TransComplete | ByteDone));
    }

    [Fact(DisplayName = "ESP32: devices connected to I2C0 directly answer while the lines follow the acknowledgments")]
    public void AttachedDevice()
    {
        chip.I2c[0].Devices.Add(new Bme280(0x76));
        Start([0xEC, 0xD0, 0xED], Restart, WriteBytes | CheckAck | 2, Restart, WriteBytes | CheckAck | 1, ReadBytes | ReadNack | 1, Stop);
        Run(5 * 9 * 800 + 5000);
        Assert.Equal(TransComplete, Raw & (TransComplete | AckError));
        Assert.Equal(0x60u, chip.Read32(I2c + Fifo));
        Assert.True(40 < edges);
    }
}
