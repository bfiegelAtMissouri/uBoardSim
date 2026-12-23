// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Classic;

namespace UBoardSim.Tests;

/// <summary>
/// The classic ESP32's UARTs (ESP32 Technical Reference Manual chapter 19) through their registers, with their lines on pads: UART1
/// sends on GPIO17, UART2 on GPIO18, and each receives from the pad a test routes to it. The APB clock is 80 MHz, and CLKDIV 80 makes
/// 1 Mbaud, 80 cycles a bit.
/// </summary>
public class Esp32ClassicUartTests
{
    const uint Uart1 = 0x3FF5_0000, Uart2 = 0x3FF6_E000, Gpio = 0x3FF4_4000, IoMux = 0x3FF4_9000, ClockConfig = 0x3FF4_8070;
    const uint IntRaw = 0x04, IntClear = 0x10, Divider = 0x14, Autobaud = 0x18, Status = 0x1C, Conf0 = 0x20, Conf1 = 0x24, FlowConf = 0x34,
        SwfcConf = 0x3C, IdleConf = 0x40, Rs485Conf = 0x44, CommandPre = 0x48, CommandPost = 0x4C, CommandGap = 0x50, CommandChar = 0x54,
        MemConf = 0x58, MemTxStatus = 0x5C, MemRxStatus = 0x60, MemCounts = 0x64;
    const uint RxFull = 1, TxEmpty = 1u << 1, ParityError = 1u << 2, FrameError = 1u << 3, Overflow = 1u << 4, DsrChange = 1u << 5,
        CtsChange = 1u << 6, Break = 1u << 7, RxTimeout = 1u << 8, XonSeen = 1u << 9, XoffSeen = 1u << 10, BreakDone = 1u << 12,
        TxDone = 1u << 14, CommandSeen = 1u << 18;
    const uint EightBits = 3u << 2, OneStop = 1u << 4, OnApb = 1u << 27, Plain = EightBits | OneStop | OnApb, Loopback = 1u << 14;
    const int Tx1Pin = 17, Tx2Pin = 18, SignalU1Rxd = 17, SignalU1Cts = 18, SignalU2Rxd = 198;

    static readonly Dictionary<int, uint> PadRegisters = new() { [4] = 0x48, [5] = 0x6C, [17] = 0x50, [18] = 0x70 };

    readonly Esp32Peripherals chip = new([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);

    public Esp32ClassicUartTests()
    {
        chip.Write32(ClockConfig, 1u << 27);                                   // the PLL: an 80 MHz APB clock
        foreach (uint uart in new[] { Uart1, Uart2 })
        {
            chip.Write32(uart + Divider, 80);
            chip.Write32(uart + Conf0, Plain);
        }
        Carry(Tx1Pin, Esp32Peripherals.SignalU1Txd);
        Carry(Tx2Pin, Esp32Peripherals.SignalU2Txd);
    }

    void Carry(int pin, int signal)
    {
        chip.Write32(IoMux + PadRegisters[pin], 2u << 12 | 1u << 9);
        chip.Write32(Gpio + 0x24, 1u << pin);
        chip.Write32(Gpio + 0x530 + 4 * (uint)pin, (uint)signal);
    }

    void Listen(int signal, int pin) => chip.Write32(Gpio + 0x130 + 4 * (uint)signal, (uint)pin | 1u << 7);

    /// <summary>Runs for a time in APB cycles, in stretches of <paramref name="round"/>.</summary>
    void Run(double cycles, int round = 21)
    {
        for (; 0 < cycles; cycles -= round) chip.Tick(3 * (ulong)Math.Min(round, Math.Ceiling(cycles)));
    }

    double Now => chip.Elapsed / 3.0;

    /// <summary>Notes the edges on the TX pads, in APB cycles from now.</summary>
    List<(double At, bool High)> Follow(int pin)
    {
        var edges = new List<(double, bool)>();
        double start = Now;
        chip.Gpio.FollowedPins |= 1ul << pin;
        chip.Gpio.PadChanged += (changed, level) =>
        {
            if (pin == changed) edges.Add((Math.Round(Now - start - chip.Gpio.EdgeAge * 80e6, 3), level!.Value));
        };
        return edges;
    }

    uint Raw(uint uart) => chip.Read32(uart + IntRaw);

    byte[] Take(uint uart)
    {
        var bytes = new List<byte>();
        while (0 != (chip.Read32(uart + Status) & 0xFF)) bytes.Add((byte)chip.Read32(uart));
        return [.. bytes];
    }

    void Send(uint uart, params byte[] bytes)
    {
        foreach (byte value in bytes) chip.Write32(uart, value);
    }

    [Fact(DisplayName = "ESP32: a UART's INT_RAW is 0 after a reset until its clock runs, DATE reads 0x15122500, and writes to the counters do nothing")]
    public void ResetState()
    {
        var fresh = new Esp32Peripherals([0x24, 0x0A, 0xC4, 0, 0, 1], 4 << 20);
        Assert.Equal(0u, fresh.Read32(Uart1 + IntRaw));
        Assert.Equal(0x1512_2500u, fresh.Read32(Uart1 + 0x78));
        fresh.Write32(Uart1 + 0x28, 5);
        Assert.Equal(0xF_FFFFu, fresh.Read32(Uart1 + 0x28));
        fresh.Tick(6);
        Assert.Equal(TxEmpty, fresh.Read32(Uart1 + IntRaw));
        Assert.Equal(0xE000_E000u, fresh.Read32(Uart1 + Status) & 0xE000_E000);   // TXD, RTSN, DTRN, RXD, CTSN, and DSRN are high
        // DPORT_PERIP_RST_EN's bit empties the FIFOs.
        for (int i = 0; 3 > i; ++i) fresh.Write32(Uart1, 0);
        Assert.Equal(3u << 16, fresh.Read32(Uart1 + Status) & 0xFF_0000);
        fresh.Write32(0x3FF0_00C4, 1u << 5);
        fresh.Write32(0x3FF0_00C4, 0);
        Assert.Equal(0u, fresh.Read32(Uart1 + Status) & 0xFF_0000);
        Assert.Equal(0u, fresh.Read32(Uart1 + IntRaw));
    }

    [Fact(DisplayName = "ESP32: a UART's frame goes out on its pad bit by bit, each edge at its time, with even parity and DL1_EN's second stop bit, and TX_DONE comes after the last")]
    public void FramesOnThePad()
    {
        var edges = Follow(Tx1Pin);
        chip.Write32(Uart1 + Conf0, Plain | 1u << 1);                          // PARITY_EN, even
        chip.Write32(Uart1 + Rs485Conf, 1u << 2);                              // DL1_EN
        Send(Uart1, 0x01, 0x0F);
        Assert.Equal(2u << 16, chip.Read32(Uart1 + Status) & 0xFF_0000);
        Run(40);
        Assert.Equal(1u, (chip.Read32(Uart1 + Status) >> 24) & 0xF);           // ST_UTX_OUT: the start bit
        Assert.Equal(1u << 16, chip.Read32(Uart1 + Status) & 0xFF_0000);
        Assert.Empty(chip.Uart[1].Transmitted);
        Run(12 * 80 * 2 - 50);
        Assert.Equal([0x01], chip.Uart[1].Transmitted);
        Assert.Equal(0u, Raw(Uart1) & TxDone);
        Run(30);
        Assert.Equal([0x01, 0x0F], chip.Uart[1].Transmitted);
        Assert.NotEqual(0u, Raw(Uart1) & TxDone);
        // 0x01 has odd parity, so its parity bit (bit 9) is 1; 0x0F's is 0. Two stop bits make a frame of 12 bits.
        const double second = 12 * 80;
        Assert.Equal([(0, false), (80, true), (160, false), (9 * 80, true),
            (second, false), (second + 80, true), (second + 5 * 80, false), (second + 10 * 80, true)], edges);
    }

    [Fact(DisplayName = "ESP32: UART2 receives what UART1 sends on a pad, at 115200 baud and at 5 Mbaud, with RXFIFO_FULL at its threshold and RXFIFO_TOUT after RX_TOUT_THRHD times 8 bits")]
    public void ReceivesFromAPad()
    {
        Listen(SignalU2Rxd, Tx1Pin);
        foreach (uint divider in new uint[] { 694 | 7u << 20, 16 })
        {
            foreach (uint uart in new[] { Uart1, Uart2 }) chip.Write32(uart + Divider, divider);
            double bit = (divider & 0xFFFFF) + (divider >> 20) / 16.0;
            chip.Write32(Uart2 + Conf1, 3 | 2u << 24 | 1u << 31);
            chip.Write32(Uart2 + IntClear, ~0u);
            Send(Uart1, 0x55, 0x80);
            Run(20.5 * bit);
            Assert.Equal(0u, Raw(Uart2) & (RxFull | RxTimeout));
            Run(15 * bit - 42);
            Assert.Equal(0u, Raw(Uart2) & RxTimeout);                          // 16 bits after the last stop bit's middle, at 19.5
            Run(84);
            Assert.NotEqual(0u, Raw(Uart2) & RxTimeout);
            Send(Uart1, 0x00);
            Run(11 * bit);
            Assert.NotEqual(0u, Raw(Uart2) & RxFull);
            Assert.Equal([0x55, 0x80, 0x00], Take(Uart2));
            Assert.Equal(0u, Raw(Uart2) & (ParityError | FrameError | Break | Overflow));
        }
    }

    [Fact(DisplayName = "ESP32: a UART's receiver flags a wrong parity bit, a low stop bit, and a break, and its full FIFO an overflow, with the FIFO's places in the shared memory")]
    public void ReceiveErrors()
    {
        Listen(SignalU2Rxd, Tx1Pin);
        chip.Write32(Uart2 + Conf0, Plain | 1u << 1 | 1);                      // odd parity where the sender has even
        chip.Write32(Uart1 + Conf0, Plain | 1u << 1);
        Send(Uart1, 0x21);
        Run(12 * 80);
        Assert.Equal(ParityError, Raw(Uart2) & (ParityError | FrameError | Break));
        chip.Write32(Uart2 + Conf0, Plain);
        chip.Write32(Uart2 + IntClear, ~0u);
        Send(Uart1, 0x21);                                                     // even parity's 0 where a stop bit should be
        Run(12 * 80);
        Assert.Equal(FrameError, Raw(Uart2) & (ParityError | FrameError | Break));
        chip.Write32(Uart1 + Conf0, Plain | 1u << 8);                          // TXD_BRK
        chip.Write32(Uart1 + IdleConf, 14u << 20);                             // TX_BRK_NUM
        chip.Write32(Uart2 + IntClear, ~0u);
        Send(Uart1, 0x42);
        Run(26 * 80);
        Assert.Equal(Break, Raw(Uart2) & (ParityError | FrameError | Break));
        Assert.NotEqual(0u, Raw(Uart1) & BreakDone);
        Assert.Equal([0x21, 0x21, 0x42, 0x00], Take(Uart2));

        chip.Write32(Uart1 + Conf0, Plain);
        uint places = chip.Read32(Uart2 + MemRxStatus);
        Assert.Equal((640u + 4) << 13 | (640u + 4) << 2, places);
        Assert.Equal((128u + 3) << 13 | (128u + 3) << 2, chip.Read32(Uart1 + MemTxStatus));
        for (int i = 0; 128 > i; ++i) Send(Uart1, (byte)i);
        Send(Uart1, 0xEE);                                                     // the FIFO is full: dropped
        Assert.Equal(128u, (chip.Read32(Uart1 + Status) >> 16) & 0xFF);
        Run(128 * 800 + 100);
        Assert.Equal(128u, chip.Read32(Uart2 + Status) & 0xFF);
        Assert.Equal(places, chip.Read32(Uart2 + MemRxStatus));                // both pointers have come round
        Assert.Equal(0u, Raw(Uart2) & Overflow);
        Send(Uart1, 0xEE);
        Run(900);
        Assert.NotEqual(0u, Raw(Uart2) & Overflow);
        Assert.Equal(128u, chip.Read32(Uart2 + Status) & 0xFF);
    }

    [Fact(DisplayName = "ESP32: MEM_CONF gives a UART's FIFOs more blocks, MEM_CNT_STATUS the counts' high bits, and UART1's FIFO resets empty UART2's too, whose own do nothing")]
    public void FifoMemory()
    {
        chip.Write32(Uart1 + MemConf, 1u << 3 | 3u << 7);                      // TX_SIZE 3
        for (int i = 0; 400 > i; ++i) Send(Uart1, 0);
        Assert.Equal(384u & 0xFF, (chip.Read32(Uart1 + Status) >> 16) & 0xFF);
        Assert.Equal(1u << 3, chip.Read32(Uart1 + MemCounts));
        chip.Write32(Uart1 + Conf0, Plain | 1u << 18);
        Assert.Equal(0u, chip.Read32(Uart1 + MemCounts));
        chip.Write32(Uart1 + Conf0, Plain);

        Send(Uart2, 1, 2);
        chip.Write32(Uart2 + Conf0, Plain | 1u << 18);
        Assert.Equal(2u, (chip.Read32(Uart2 + Status) >> 16) & 0xFF);
        chip.Write32(Uart1 + Conf0, Plain | 1u << 18);
        Assert.Equal(0u, (chip.Read32(Uart2 + Status) >> 16) & 0xFF);

        // TXFIFO_EMPTY_THRHD's high bits, from MEM_CONF bits 28 to 30: below 0x80 + 2.
        chip.Write32(Uart1 + Conf0, Plain);
        chip.Write32(Uart1 + MemConf, 1u << 3 | 3u << 7 | 1u << 28);
        chip.Write32(Uart1 + Conf1, 0x60 | 2u << 8);
        for (int i = 0; 131 > i; ++i) Send(Uart1, 0);
        chip.Write32(Uart1 + IntClear, ~0u);
        Run(21);                                                               // the first byte goes to the transmitter
        Assert.Equal(0u, Raw(Uart1) & TxEmpty);
        Run(800);
        Assert.NotEqual(0u, Raw(Uart1) & TxEmpty);
    }

    [Fact(DisplayName = "ESP32: a UART on REF_TICK divides 1 MHz, and its receive timeout counts tenths of a bit")]
    public void ReferenceTick()
    {
        var edges = Follow(Tx1Pin);
        Listen(SignalU2Rxd, Tx1Pin);
        foreach (uint uart in new[] { Uart1, Uart2 })
        {
            chip.Write32(uart + Conf0, EightBits | OneStop);
            chip.Write32(uart + Divider, 104 | 3u << 20);                      // 9600 baud: 104.1875 us a bit
        }
        chip.Write32(Uart2 + Conf1, 0x60 | 50u << 24 | 1u << 31);              // 5 bits
        double bit = 104.1875 * 80;
        Send(Uart1, 0xFE);
        Run(14 * bit, 210);
        Assert.Equal([(0, false), (Math.Ceiling(2 * bit), true)], edges);
        Assert.Equal(0u, Raw(Uart2) & RxTimeout);
        Run(bit, 210);
        Assert.NotEqual(0u, Raw(Uart2) & RxTimeout);
        Assert.Equal([0xFE], Take(Uart2));
        Assert.Equal(1e6 / 104.1875, chip.Uart[1].Baud, 6);
    }

    [Fact(DisplayName = "ESP32: RTS rises with RX_FLOW_THRHD bytes in the FIFO, CTS holds the transmitter and raises CTS_CHG, and LOOPBACK joins them and DTR to DSR")]
    public void HardwareFlowControl()
    {
        Listen(SignalU2Rxd, Tx1Pin);
        Carry(5, 199);                                                         // U2RTS
        Listen(SignalU1Cts, 5);
        chip.Write32(Uart1 + Conf0, Plain | 1u << 15);                         // TX_FLOW_EN
        chip.Write32(Uart2 + Conf1, 0x60 | 2u << 16 | 1u << 23);               // RX_FLOW_EN at 2 bytes
        Run(21);
        chip.Write32(Uart1 + IntClear, ~0u);
        Send(Uart1, 1, 2, 3, 4, 5, 6);
        Run(8 * 800);
        // The third byte was taken for the transmitter before RTS rose, and waits there.
        Assert.NotEqual(0u, Raw(Uart1) & CtsChange);
        Assert.NotEqual(0u, chip.Read32(Uart2 + Status) & 1u << 30);
        Assert.NotEqual(0u, chip.Read32(Uart1 + Status) & 1u << 14);
        uint held = chip.Read32(Uart2 + Status) & 0xFF;
        Assert.InRange(held, 2u, 3u);
        Take(Uart2);
        Run(3 * 800);
        Assert.InRange(chip.Read32(Uart2 + Status) & 0xFF, 2u, 3u);

        chip.Write32(Uart1 + Conf0, Plain | Loopback);
        Run(21);
        chip.Write32(Uart1 + IntClear, ~0u);
        chip.Write32(Uart1 + Conf0, Plain | Loopback | 1u << 6 | 1u << 7);     // SW_RTS and SW_DTR
        Run(21);
        Assert.Equal(CtsChange | DsrChange, Raw(Uart1) & (CtsChange | DsrChange));
        Assert.Equal(0u, chip.Read32(Uart1 + Status) & (3u << 13 | 3u << 29));
    }

    [Fact(DisplayName = "ESP32: with SW_FLOW_CON_EN a UART sends XOFF and XON by its FIFO's count and stops at the ones it receives, and SEND_XOFF sends one at once")]
    public void SoftwareFlowControl()
    {
        Listen(SignalU2Rxd, Tx1Pin);
        Listen(SignalU1Rxd, Tx2Pin);
        const uint characters = 0x13u << 24 | 0x11u << 16;
        chip.Write32(Uart2 + SwfcConf, characters | 3u << 8 | 1);              // XOFF above 3 bytes, XON below 1
        chip.Write32(Uart1 + SwfcConf, characters | 0x40u << 8);
        chip.Write32(Uart1 + FlowConf, 1 | 1u << 1);                           // XONOFF_DEL
        Send(Uart2, 0xAA);                                                     // so that the first XON follows a byte
        chip.Write32(Uart2 + FlowConf, 1);
        Run(3 * 800);
        chip.Write32(Uart1 + IntClear, ~0u);
        Send(Uart1, 1, 2, 3, 4, 5, 6, 7, 8);
        Run(12 * 800);
        Assert.Equal(XoffSeen, Raw(Uart1) & (XonSeen | XoffSeen));
        Assert.Contains((byte)0x13, chip.Uart[2].Transmitted);
        uint held = chip.Read32(Uart2 + Status) & 0xFF;
        Assert.InRange(held, 5u, 6u);
        byte[] first = Take(Uart2);
        Run(6 * 800);
        Assert.NotEqual(0u, Raw(Uart1) & XonSeen);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], [.. first, .. Take(Uart2)]);
        Assert.Equal([0xAA], Take(Uart1));                                     // the flow control characters were left out
        int sent = chip.Uart[1].Transmitted.Count;
        chip.Write32(Uart1 + FlowConf, 1u << 5);
        Assert.Equal(0u, chip.Read32(Uart1 + FlowConf));
        Run(900);
        Assert.Equal((byte)0x13, chip.Uart[1].Transmitted[^1]);
        Assert.Equal(sent + 1, chip.Uart[1].Transmitted.Count);
    }

    [Fact(DisplayName = "ESP32: AT_CMD_CHAR_DET finds its characters with silences counted in APB cycles before, after, and between them")]
    public void CommandDetection()
    {
        Listen(SignalU2Rxd, Tx1Pin);
        chip.Write32(Uart2 + CommandPre, 4000);
        chip.Write32(Uart2 + CommandPost, 5000);
        chip.Write32(Uart2 + CommandGap, 900);
        chip.Write32(Uart2 + CommandChar, 3u << 8 | '+');
        bool Found(string text, int gapAfterFirst = 0)
        {
            Run(20_000);
            chip.Write32(Uart2 + IntClear, ~0u);
            Send(Uart1, (byte)text[0]);
            Run(800 + gapAfterFirst);
            foreach (char c in text[1..]) Send(Uart1, (byte)c);
            Run((text.Length - 1) * 800 + 4500);
            Assert.Equal(0u, Raw(Uart2) & CommandSeen);
            Run(1000);
            return 0 != (Raw(Uart2) & CommandSeen);
        }
        Assert.True(Found("+++"));
        Assert.True(Found("+++", 800));                                        // 800 cycles between the frames, and the gap's limit is 900
        Assert.False(Found("+++", 1200));
        Assert.False(Found("++"));
        Assert.False(Found("++++"));
        Assert.False(Found("a+++"));
    }

    [Fact(DisplayName = "ESP32: AUTOBAUD_EN counts the edges and measures the shortest pulses in up to 20 bits, without those shorter than GLITCH_FILT")]
    public void BaudDetection()
    {
        Listen(SignalU2Rxd, Tx1Pin);
        foreach (uint divider in new uint[] { 80, 8333 })
        {
            chip.Write32(Uart1 + Divider, divider);
            chip.Write32(Uart2 + Autobaud, 0);
            chip.Write32(Uart2 + Autobaud, 16u << 8 | 1);
            Send(Uart1, 0x55, 0x55);
            Run(21 * divider, 210);
            Assert.InRange(chip.Read32(Uart2 + 0x28), divider - 1, divider);
            Assert.InRange(chip.Read32(Uart2 + 0x2C), divider - 1, divider);
            Assert.InRange(chip.Read32(Uart2 + 0x68), 2 * divider - 1, 2 * divider);
            Assert.InRange(chip.Read32(Uart2 + 0x6C), 2 * divider - 1, 2 * divider);
            Assert.Equal(18u, chip.Read32(Uart2 + 0x30));
        }
        // A pulse of 12 cycles at the line's idle level is a glitch to a filter of 16, and none to one of 8.
        foreach (var (filter, seen) in new[] { (16u, false), (8u, true) })
        {
            chip.Write32(Uart1 + Divider, 80);
            chip.Write32(Uart2 + Autobaud, 0);
            chip.Write32(Uart2 + Autobaud, filter << 8 | 1);
            Send(Uart1, 0x55);
            Run(1000);
            chip.Write32(Uart1 + Conf0, Plain | 1u << 22);                     // TXD_INV: low
            Run(12, 12);
            chip.Write32(Uart1 + Conf0, Plain);
            Run(100);
            Assert.Equal(seen, 40 > chip.Read32(Uart2 + 0x28));
        }
    }

    [Fact(DisplayName = "ESP32: bytes from the host come on UART0's line at the programmed baud rate, one frame after another, and overflow a full FIFO")]
    public void HostBytes()
    {
        var uart = chip.Uart[0];
        const uint Uart0 = 0x3FF4_0000;
        var arrived = new List<(byte Value, double At)>();
        double start = Now;
        uart.HostByteReceived = (value, lag) => arrived.Add((value, Now - start - lag));
        chip.Write32(Uart0 + Divider, 160);
        uart.HostInput("AZ"u8);
        Run(9 * 160);
        Assert.Equal(0u, chip.Read32(Uart0 + Status) & 0xFF);
        Run(1.2 * 160);
        Assert.Equal(1u, chip.Read32(Uart0 + Status) & 0xFF);
        Run(10 * 160);
        Assert.Equal("AZ"u8.ToArray(), Take(Uart0));
        Assert.Equal([((byte)'A', 1600), ((byte)'Z', 3200)], arrived);
        uart.HostInput(new byte[130]);
        Run(130 * 1600 + 21);
        Assert.Equal(128, uart.Pending);
        Assert.NotEqual(0u, chip.Read32(Uart0 + IntRaw) & Overflow);
        // While the chip waits, its next moment is the stop bit's sample.
        chip.Write32(Uart0 + Conf0, 0x0800_001C | 1u << 17);
        uart.HostInput([1]);
        Assert.InRange(chip.CyclesUntilDeadline()!.Value, 3 * 9.5 * 160 - 6, 3 * 9.5 * 160 + 6);
    }

    [Fact(DisplayName = "ESP32: an empty transmit FIFO raises TXFIFO_EMPTY with its threshold at 0, as Arduino's Serial counts on")]
    public void EmptyAtThresholdZero()
    {
        chip.Write32(Uart1 + Conf1, 0x78);
        chip.Write32(Uart1, 0x55);
        chip.Write32(Uart1, 0x55);
        chip.Write32(Uart1 + IntClear, TxEmpty);
        Assert.Equal(0u, Raw(Uart1) & TxEmpty);
        Run(1000);
        Assert.Equal(TxEmpty, Raw(Uart1) & TxEmpty);
    }
}
