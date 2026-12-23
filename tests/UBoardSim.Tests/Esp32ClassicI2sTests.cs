// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's I2S transmitters on their pads (ESP32 Technical Reference Manual chapter 22): BCK on GPIO26, WS on GPIO25, and the
/// data on GPIO27, with BCK at 16 MHz and the APB clock at 80 MHz.
/// </summary>
public class Esp32ClassicI2sTests
{
    const uint Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070;
    const uint Fifo = 0x00, Conf = 0x08, FifoConf = 0x20, SendConf = 0xA0, ClockDivider = 0xAC, SampleRate = 0xB0;
    const uint Start = 1u << 4, RightInHighHalf = 1u << 16, Philips = 1u << 10;
    const int Bck = 26, Ws = 25, Data = 27;

    readonly Esp32Peripherals chip = new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
    readonly List<(double At, int Pin, bool Level)> edges = [];
    double begun;

    void Route(uint i2s, uint bck, uint ws, uint data)
    {
        chip.Write32(ClockConfig, 1u << 27);
        foreach (var (pin, mux, signal) in new[] { (Bck, 0x28u, bck), (Ws, 0x24u, ws), (Data, 0x2Cu, data) })
        {
            chip.Write32(IoMux + mux, 2u << 12 | 1u << 9);
            chip.Write32(Gpio + 0x24, 1u << pin);
            chip.Write32(Gpio + 0x530 + 4 * (uint)pin, signal);
        }
        chip.Gpio.FollowedPins = 1ul << Bck | 1ul << Ws | 1ul << Data;
        chip.Gpio.PadChanged = (pin, level) =>
            edges.Add((Math.Round(chip.Elapsed / 3.0 - chip.Gpio.EdgeAge * 80e6 - begun, 3), pin, level ?? false));
        chip.Write32(i2s + ClockDivider, 5);
        chip.Write32(i2s + SampleRate, 2 | 16u << 12);                         // 5 APB cycles a bit, 16 bits a slot
        chip.Write32(i2s + FifoConf, 2u << 6);
    }

    void Begin(uint i2s, uint conf)
    {
        edges.Clear();
        begun = chip.Elapsed / 3.0;
        chip.Write32(i2s + Conf, conf);
    }

    void Run(double cycles)
    {
        for (; 0 < cycles; cycles -= 21) chip.Tick(63);
    }

    /// <summary>What a receiver on the pads takes: the data at each rise of BCK, with WS.</summary>
    (bool Ws, bool Data)[] Sampled()
    {
        bool ws = false, data = false;
        List<(bool, bool)> bits = [];
        foreach (var (_, pin, level) in edges)
        {
            if (Ws == pin) ws = level;
            else if (Data == pin) data = level;
            else if (level) bits.Add((ws, data));
        }
        return [.. bits];
    }

    static uint Slot(IEnumerable<(bool Ws, bool Data)> bits) => bits.Aggregate(0u, (value, bit) => value << 1 | (bit.Data ? 1u : 0));

    [Theory(DisplayName = "ESP32: I2S0 and I2S1 drive BCK, WS, and the data on their pads, every edge at its own time, from the first bit of the first frame")]
    [InlineData(0x3FF4_F000u, 23u, 25u, 163u)]
    [InlineData(0x3FF6_D000u, 24u, 26u, 189u)]
    public void LinesOnThePads(uint i2s, uint bck, uint ws, uint data)
    {
        Route(i2s, bck, ws, data);
        foreach (uint word in new[] { 0xC001_9234u, 0x0F0F_5555u }) chip.Write32(i2s + Fifo, word);
        Begin(i2s, Start | RightInHighHalf);
        Run(330);
        Assert.Equal(Enumerable.Range(0, 128).Select(n => 2.5 + 2.5 * n),
            edges.Where(edge => Bck == edge.Pin).Select(edge => edge.At).Take(128));
        Assert.Equal([80, 160, 240, 320], edges.Where(edge => Ws == edge.Pin).Select(edge => edge.At));
        var bits = Sampled();
        Assert.All(bits.Take(16), bit => Assert.False(bit.Ws));
        Assert.All(bits.Skip(16).Take(16), bit => Assert.True(bit.Ws));
        Assert.Equal([0x9234u, 0xC001u, 0x5555u, 0x0F0Fu], bits.Take(64).Chunk(16).Select(Slot));
    }

    [Fact(DisplayName = "ESP32: I2S0's data comes a BCK period after WS on the pads with TX_MSB_SHIFT, and with TX_STOP_EN BCK waits for a word")]
    public void PhilipsAndStop()
    {
        const uint I2s = 0x3FF4_F000;
        Route(I2s, 23, 25, 163);
        chip.Write32(I2s + SendConf, 1u << 8);
        Begin(I2s, Start | RightInHighHalf | Philips);
        Run(500);
        Assert.Empty(edges);
        begun = chip.Elapsed / 3.0;
        chip.Write32(I2s + Fifo, 0x0000_8001);
        Run(500);
        Assert.Equal([5, 10, 80, 85], edges.Where(edge => Data == edge.Pin).Select(edge => edge.At));
        Assert.Equal(63, edges.Count(edge => Bck == edge.Pin));                // 32 rises, and BCK stays high after the last
        Assert.Equal(157.5, edges.Last().At);
    }

    const uint Loopback = 1u << 18, ReceiverStart = 1u << 5, ReceiverSlave = 1u << 7, ReceiverRightHigh = 1u << 17, ReceiverPhilips = 1u << 11;
    const uint SenderSlave = 1u << 6;

    void Pad(int pin, uint mux, uint? output, params uint[] inputs)
    {
        chip.Write32(IoMux + mux, 2u << 12 | 1u << 9);
        if (output is uint signal)
        {
            chip.Write32(Gpio + 0x24, 1u << pin);
            chip.Write32(Gpio + 0x530 + 4 * (uint)pin, signal);
        }
        foreach (uint input in inputs) chip.Write32(Gpio + 0x130 + 4 * input, 1u << 7 | (uint)pin);
    }

    void Clocks(uint i2s, uint slotBits, uint fifoConf)
    {
        chip.Write32(i2s + ClockDivider, 5);
        chip.Write32(i2s + SampleRate, 2 | 2 << 6 | slotBits << 12 | slotBits << 18);
        chip.Write32(i2s + FifoConf, fifoConf);
    }

    uint[] Received(uint i2s) => [.. Enumerable.Range(0, (int)Count(i2s)).Select(_ => chip.Read32(i2s + 4))];

    int Count(uint i2s) => I2s1 == i2s ? chip.I2s1.ReceivedCount : chip.I2s0.ReceivedCount;

    const uint I2s0 = 0x3FF4_F000, I2s1 = 0x3FF6_D000;

    [Theory(DisplayName = "ESP32: I2S1's slave receiver takes from its pads what I2S0 sends, in MSB-aligned and Philips format")]
    [InlineData(false)]
    [InlineData(true)]
    public void SlaveReceiver(bool philips)
    {
        chip.Write32(ClockConfig, 1u << 27);
        Pad(Bck, 0x28, 23, 164);
        Pad(Ws, 0x24, 25, 165);
        Pad(Data, 0x2C, 163, 181);
        Clocks(I2s0, 16, 0);
        Clocks(I2s1, 16, 0);
        foreach (uint word in new[] { 0x1111_2222u, 0xC001_9234u, 0x0F0F_5555u, 0x8000_0001u }) chip.Write32(I2s0 + Fifo, word);
        chip.Write32(I2s1 + Conf, ReceiverStart | ReceiverSlave | ReceiverRightHigh | (philips ? ReceiverPhilips : 0));
        chip.Write32(I2s0 + Conf, Start | RightInHighHalf | (philips ? Philips : 0));
        Run(4 * 160 + 6);
        // The first frame's left slot begins without a change of WS.
        Assert.Equal([0xC001_9234u, 0x0F0F_5555u, 0x8000_0001u], Received(I2s1).Take(3));
    }

    [Theory(DisplayName = "ESP32: I2S1's slave transmitter answers I2S0's master receiver on the clocks that I2S0 drives")]
    [InlineData(false)]
    [InlineData(true)]
    public void SlaveTransmitter(bool philips)
    {
        chip.Write32(ClockConfig, 1u << 27);
        Pad(Bck, 0x28, 27, 24);
        Pad(Ws, 0x24, 28, 26);
        Pad(Data, 0x2C, 189, 155);
        Clocks(I2s0, 32, 2u << 16);
        Clocks(I2s1, 32, 2u << 13);
        foreach (uint word in new[] { 0x8000_0003u, 0x1234_5678u, 0xFFFF_0001u, 0x0000_FFFFu }) chip.Write32(I2s1 + Fifo, word);
        chip.Write32(I2s1 + Conf, Start | SenderSlave | (philips ? Philips : 0));
        chip.Write32(I2s0 + Conf, ReceiverStart | (philips ? ReceiverPhilips : 0));
        Run(3 * 320 + 6);
        // The slave begins at WS's first fall, the master's second frame.
        Assert.Equal([0u, 0u, 0x8000_0003u, 0x1234_5678u, 0xFFFF_0001u, 0x0000_FFFFu], Received(I2s0).Take(6));
        Assert.Equal(0, chip.I2s1.Count);
    }

    [Fact(DisplayName = "ESP32: one-channel 16-bit samples come in ESP-IDF's order, and I2S_SIG_LOOPBACK gives the receiver the transmitter's clocks")]
    public void OneChannelAndSharedClocks()
    {
        chip.Write32(ClockConfig, 1u << 27);
        Pad(Data, 0x2C, 163, 155);
        Clocks(I2s0, 16, 1u << 16);
        chip.Write32(I2s0 + 0x2C, 2u << 3);
        for (uint n = 0; 6 > n; ++n) chip.Write32(I2s0 + Fifo, 2 * n + 2 << 16 | 2 * n + 1);
        chip.Write32(I2s0 + Conf, Start | RightInHighHalf | Loopback | ReceiverStart | ReceiverSlave | ReceiverRightHigh);
        Run(6 * 160 + 6);
        // The left samples 3, 5, 7, 9, 11: the first alone in its word, then the earlier of two in the high half.
        Assert.Equal([0x0000_0003u, 0x0005_0007u, 0x0009_000Bu], Received(I2s0));
    }

    [Fact(DisplayName = "ESP32: I2S's receive DMA fills a descriptor ring and ends one with IN_SUC_EOF at each RXEOF_NUM words")]
    public void ReceiveDma()
    {
        const uint Dram = 0x3FFB_0000;
        var memory = new byte[0x1000];
        (chip.I2s0.ReadMemory, chip.I2s0.WriteMemory) = (at => memory[at - Dram], (at, value) => memory[at - Dram] = value);
        void Put(uint at, uint value) => BitConverter.GetBytes(value).CopyTo(memory, at - Dram);
        uint Get(uint at) => BitConverter.ToUInt32(memory, (int)(at - Dram));
        for (uint n = 0; 2 > n; ++n)
        {
            Put(Dram + 0x10 * n, 1u << 31 | 32);
            Put(Dram + 0x10 * n + 4, Dram + 0x100 + 0x40 * n);
            Put(Dram + 0x10 * n + 8, Dram + 0x10 * (1 - n));
        }
        chip.Write32(ClockConfig, 1u << 27);
        Pad(Data, 0x2C, 163, 155);
        Clocks(I2s0, 16, 1u << 12);
        for (uint n = 1; 13 > n; ++n) chip.Write32(I2s0 + Fifo, 0x1_0001 * n);
        chip.Write32(I2s0 + 0x24, 5);
        chip.Write32(I2s0 + 0x34, 1u << 29 | Dram & 0xFFFFF);
        chip.Write32(I2s0 + Conf, Start | RightInHighHalf | Loopback | ReceiverStart | ReceiverSlave | ReceiverRightHigh);
        Run(6 * 160 + 6);
        const uint Done = 1u << 8, SucEof = 1u << 9;
        Assert.Equal(Done | SucEof, chip.Read32(I2s0 + 0x0C) & (Done | SucEof));
        Assert.Equal(Dram, chip.Read32(I2s0 + 0x3C));
        Assert.Equal(1u << 30 | 20u << 12 | 32, Get(Dram));
        Assert.Equal([0x2_0002u, 0x3_0003u, 0x4_0004u, 0x5_0005u, 0x6_0006u], Enumerable.Range(0, 5).Select(n => Get(Dram + 0x100 + 4 * (uint)n)));
        chip.Write32(I2s0 + 0x18, Done | SucEof);
        Run(5 * 160);
        Assert.Equal(Dram + 0x10, chip.Read32(I2s0 + 0x3C));
        Assert.Equal(0x7_0007u, Get(Dram + 0x140));
        Assert.Equal(0, chip.I2s0.ReceivedCount);
    }

    [Fact(DisplayName = "ESP32: with CLKA_ENA, I2S0's clock is the audio PLL's, at the frequency its registers set, and stands still without its power")]
    public void AudioPll()
    {
        const uint AnalogHost3 = 0x3FF4_E00C, AnalogPower = 0x3FF4_8030;
        Route(I2s0, 23, 25, 163);
        // SDM2 5, SDM1 2, SDM0 0, and ODIV 3: 40 MHz * (4 + 5 + 2 / 256) / 10.
        foreach (var (register, value) in new[] { (7u, 5u), (8u, 2u), (9u, 0u), (4u, 3u) }) chip.Write32(AnalogHost3, 1u << 24 | value << 16 | register << 8 | 0x6D);
        chip.Write32(I2s0 + ClockDivider, 1u << 21 | 2);
        chip.Write32(I2s0 + SampleRate, 4 | 16u << 12);
        Begin(I2s0, Start);
        Run(2000);
        Assert.Empty(edges);
        chip.Write32(AnalogPower, 1u << 24);
        begun = chip.Elapsed / 3.0;
        Run(2000);
        double[] rises = [.. edges.Where(edge => Bck == edge.Pin && edge.Level).Select(edge => edge.At)];
        Assert.Equal(80 * 8 / (40 * (9 + 2 / 256.0) / 10), (rises[100] - rises[0]) / 100, 1e-3);
    }

    const uint Pdm = 0xB4, PdmRates = 0xB8, NoScaling = 0x55u << 16;

    [Theory(DisplayName = "ESP32: I2S0's PDM bits have the samples' mean on each channel's half of the clock, and its PDM receiver gets the samples back")]
    [InlineData(480u, false)]
    [InlineData(240u, true)]
    public void PulseDensity(uint fs, bool by128)
    {
        chip.Write32(ClockConfig, 1u << 27);
        // The transmitter's clock goes to the receiver, a slave.
        Pad(Ws, 0x24, 25, 28);
        Pad(Data, 0x2C, 163, 155);
        chip.Gpio.FollowedPins = 1ul << Ws | 1ul << Data;
        chip.Gpio.PadChanged = (pin, level) => edges.Add((chip.Elapsed / 3.0 - chip.Gpio.EdgeAge * 80e6, pin, level ?? false));
        chip.Write32(I2s0 + ClockDivider, 10);
        chip.Write32(I2s0 + SampleRate, 2 | 2 << 6 | 16u << 12 | 16u << 18);   // 8 MHz
        chip.Write32(I2s0 + FifoConf, 0);
        chip.Write32(I2s0 + Pdm, 0b1111 | NoScaling | (by128 ? 1u << 24 : 0));
        chip.Write32(I2s0 + PdmRates, 960u << 10 | fs);
        chip.Write32(I2s0 + Fifo, 0xE000_4000);                                // left 0.5, right -0.25, and again as the FIFO is empty
        chip.Write32(I2s0 + Conf, Start | ReceiverStart | ReceiverSlave);
        Run(10 * 64 * 960 / fs * 10);
        var rises = edges.Where(edge => Ws == edge.Pin && edge.Level).Select(edge => edge.At).ToArray();
        Assert.Equal(10, (rises[^1] - rises[0]) / (rises.Length - 1), 1e-6);
        Assert.InRange(chip.I2s0.FramesSent, 8ul, 10ul);
        foreach (uint word in Received(I2s0).Skip(5))
        {
            Assert.InRange((short)word, 0x4000 - 100, 0x4000 + 100);
            Assert.InRange((short)(word >> 16), -0x2000 - 100, -0x2000 + 100);
        }
        Assert.InRange(rises.Length / (by128 ? 128 : 64), 6, 40);
    }

    [Fact(DisplayName = "ESP32: I2S0 gives the DACs a value each period of WS in its DAC mode: both DACs one channel's, or each in turn")]
    public void DacMode()
    {
        const uint LcdMode = 0xA8, LcdEnable = 1u << 5, RightFirst = 1u << 8, PadDac1 = 0x3FF4_8484, PadDac2 = 0x3FF4_8488, DacControl = 0x3FF4_8898;
        chip.Write32(ClockConfig, 1u << 27);
        List<(int Dac, byte Code, double At)> codes = [];
        chip.I2s0.DacChanged = (dac, code, age) => codes.Add((dac, code, Math.Round(chip.Elapsed / 3.0 - age * 80e6 - begun)));
        chip.Write32(PadDac1, 1u << 18 | 1u << 10);
        chip.Write32(PadDac2, 1u << 18 | 1u << 10);
        chip.Write32(DacControl, 1u << 22);
        chip.Write32(I2s0 + LcdMode, LcdEnable);
        chip.Write32(I2s0 + ClockDivider, 5);
        chip.Write32(I2s0 + SampleRate, 16 | 16u << 12);                       // a period of WS each 80 cycles
        chip.Write32(I2s0 + FifoConf, 1u << 13);
        chip.Write32(I2s0 + Fifo, 0x4000_2000);
        chip.Write32(I2s0 + Fifo, 0x8000_6000);
        Begin(I2s0, Start | RightFirst);
        Run(4 * 80 - 10);
        Assert.Equal([(0, 0x20, 0), (1, 0x20, 0), (0, 0x40, 80), (1, 0x40, 80), (0, 0x60, 160), (1, 0x60, 160), (0, 0x80, 240), (1, 0x80, 240)], codes);
        Assert.Equal(3.3 * 0x80 / 255, chip.Dac.Volts(25)!.Value, 6);

        chip.Write32(I2s0 + Conf, 0b101);
        codes.Clear();
        chip.Write32(I2s0 + FifoConf, 0);
        chip.Write32(I2s0 + Fifo, 0x4000_2000);
        chip.Write32(I2s0 + Fifo, 0x8000_6000);
        Begin(I2s0, Start | RightFirst);
        Run(4 * 80 - 10);
        Assert.Equal([(0, 0x20, 0), (1, 0x40, 80), (0, 0x60, 160), (1, 0x80, 240)], codes);
    }

    [Fact(DisplayName = "ESP32: I2S0's receiver takes the ADCs' results in its ADC mode, by the rules of their pattern tables")]
    public void AdcMode()
    {
        const uint LcdMode = 0xA8, LcdEnable = 1u << 5, Syscon = 0x3FF6_6000, ToI2s = 1u << 26, TypeTwo = 1u << 25, NotInverted = 3u << 9;
        chip.Write32(ClockConfig, 1u << 27);
        var volts = new Dictionary<int, double> { [36] = 0.5, [39] = 1.5, [4] = 1.0 };
        chip.Rtc.PinVolts = pin => volts.GetValueOrDefault(pin);
        // ADC1: channel 0 and channel 3, both 12 bits at 12 dB. ADC2: channel 0.
        chip.Write32(Syscon + 0x1C, 0x0F3F_0000);
        chip.Write32(Syscon + 0x2C, 0x0F00_0000);
        chip.Write32(Syscon + 0x14, NotInverted);
        chip.Write32(Syscon + 0x10, ToI2s | 1u << 15);
        chip.Write32(I2s0 + LcdMode, LcdEnable);
        chip.Write32(I2s0 + ClockDivider, 5);
        chip.Write32(I2s0 + SampleRate, 16 << 6 | 16u << 18);
        chip.Write32(I2s0 + FifoConf, 1u << 16);
        chip.Write32(I2s0 + 0x2C, 1u << 3);
        chip.Write32(I2s0 + Conf, ReceiverStart | ReceiverRightHigh);
        Run(4 * 80 + 6);
        uint first = ClassicAdc.Code(0.5, 3, false), second = 3u << 12 | ClassicAdc.Code(1.5, 3, false);
        Assert.Equal([first << 16 | second, first << 16 | second], Received(I2s0));

        // Both ADCs at once, with 11 bits and the ADC's number.
        chip.Write32(I2s0 + Conf, 0b1010);
        chip.Write32(Syscon + 0x10, ToI2s | TypeTwo | 1u << 3 | 3u << 23);
        chip.Write32(I2s0 + Conf, ReceiverStart | ReceiverRightHigh);
        Run(80 + 6);
        Assert.Equal([ClassicAdc.Code(0.5, 3, false) >> 1 << 16 | 1u << 15 | ClassicAdc.Code(1.0, 3, true) >> 1], Received(I2s0));
    }
}
