// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components.Instruments;
using UBoardSim.Esp32.Classic;

namespace UBoardSim.Esp32.Boards;

public sealed partial class MksDlc32
{
    /// <summary>The channels <see cref="CreateLogicProbe"/> offers, in order.</summary>
    public static readonly string[] ProbeChannels =
    [
        "GPIO16 BCK", "GPIO17 WS", "GPIO21 DATA",
        "I2SO.0 EN", "I2SO.1 X STEP", "I2SO.2 X DIR", "I2SO.3 Z STEP", "I2SO.4 Z DIR", "I2SO.5 Y STEP",
        "I2SO.6 Y DIR", "I2SO.7 Beeper",
        "GPIO32 Laser", "GPIO1 TX", "GPIO3 RX",
        "GPIO36 X limit", "GPIO35 Y limit", "GPIO34 Z limit", "GPIO22 Probe",
        "GPIO15 SD CS", "GPIO14 SD SCK", "GPIO13 SD MOSI", "GPIO12 SD MISO",
    ];

    const int ChannelBck = 0, ChannelWs = 1, ChannelData = 2, ChannelOutput0 = 3, ChannelLaser = 11, ChannelTx = 12,
        ChannelRx = 13, ChannelLimit0 = 14, ChannelProbe = 17, ChannelCardSelect = 18, ChannelSck = 19,
        ChannelMosi = 20, ChannelMiso = 21;

    /// <summary>The highest PWM frequency drawn as a waveform; above it, the laser channel shows its average level.
    /// </summary>
    const double MaxDrawnPwmHz = 1e6;

    BoardProbe? probe;
    double i2sFrameStart, i2sPeriodSeconds;

    /// <summary>
    /// A logic analyzer on the board's signals (<see cref="ProbeChannels"/>). Times are the emulated time in seconds
    /// (<see cref="Seconds"/>); a change the program makes is placed at the start of the 64-instruction slice that
    /// makes it. Some signals are drawn from what the peripherals send rather than from pad levels: I2S0's BCK, WS,
    /// and DATA one BCK period at a time from each frame; the laser's LEDC PWM from its frequency and duty (as a level
    /// above 1 MHz); the bytes from the USB converter on RX as their frames end (8 data bits, no parity, one stop bit); and the SD card's SPI bytes in mode 0 at SPI2's clock, each transfer starting when the
    /// program starts it or when the transfer before it ends. Only one probe records at a time.
    /// </summary>
    public ILogicProbe CreateLogicProbe() => new BoardProbe(this);

    sealed class BoardProbe(MksDlc32 board) : ILogicProbe
    {
        LogicCapture? capture;
        int[] slotOf = [];
        double rxFree, spiFree, laserDrawn;
        ClassicLedc.Output laserOutput;
        bool sckLevel, mosiLevel = true, misoLevel = true;

        public IReadOnlyList<string> ChannelNames => ProbeChannels;

        public double Now => board.Seconds;

        public bool LevelOf(int channel)
        {
            var gpio = board.Peripherals.Gpio;
            return channel switch
            {
                ChannelBck => board.lastBck,
                ChannelWs => board.lastWs,
                ChannelData => gpio.Level(DataPin),
                < ChannelLaser => 0 != (board.Outputs & (1 << (channel - ChannelOutput0))),
                ChannelLaser => LaserLevel(new(board.Laser.Hz, board.Laser.Duty), Now),
                ChannelTx => gpio.Level(TxPin),
                ChannelRx => true,
                ChannelProbe => gpio.Level(ProbePin),
                < ChannelProbe => gpio.Level(LimitPins[channel - ChannelLimit0]),
                ChannelCardSelect => gpio.Level(CardSelectPin),
                ChannelSck => sckLevel,
                ChannelMosi => mosiLevel,
                _ => misoLevel,
            };
        }

        public LogicCapture Start(IReadOnlyList<int> channels)
        {
            Stop();
            double now = Now;
            capture = new LogicCapture(channels.Select(c => ProbeChannels[c]).ToArray(),
                channels.Select(LevelOf).ToArray(), now);
            slotOf = Enumerable.Repeat(-1, ProbeChannels.Length).ToArray();
            for (int slot = 0; channels.Count > slot; ++slot) slotOf[channels[slot]] = slot;
            rxFree = spiFree = laserDrawn = now;
            laserOutput = new(board.Laser.Hz, board.Laser.Duty);
            board.probe = this;
            board.FollowPads();
            return capture;
        }

        public void Stop()
        {
            if (null == capture) return;
            DrawLaser();
            // Bytes drawn ahead of time end after now.
            capture.Extend(Math.Max(Now, Math.Max(rxFree, spiFree)));
            capture = null;
            if (!ReferenceEquals(board.probe, this)) return;
            board.probe = null;
            board.FollowPads();
        }

        public bool Records(int channel) => null != capture && 0 <= slotOf[channel];

        public void Record(int channel, double seconds, bool level)
        {
            if (null != capture && 0 <= slotOf[channel]) capture.Add(slotOf[channel], seconds, level);
        }

        static bool LaserLevel(ClassicLedc.Output output, double seconds)
        {
            if (0 >= output.Duty) return false;
            if (1 <= output.Duty) return true;
            if (0 >= output.Hz || MaxDrawnPwmHz < output.Hz) return 0.5 <= output.Duty;
            double phase = seconds * output.Hz;
            return phase - Math.Floor(phase) < output.Duty;
        }

        /// <summary>Draws the laser's PWM from where it was drawn to now with the output it had, then takes its
        /// output now. Called after each write to the LEDC or GPIO registers.</summary>
        public void DrawLaser()
        {
            if (!Records(ChannelLaser)) return;
            double now = Now;
            var output = laserOutput;
            if (0 < output.Duty && 1 > output.Duty && 0 < output.Hz && MaxDrawnPwmHz >= output.Hz)
            {
                double period = 1 / output.Hz;
                for (double start = Math.Floor(laserDrawn * output.Hz) * period; now > start; start += period)
                {
                    if (start >= laserDrawn) Record(ChannelLaser, start, true);
                    double fall = start + output.Duty * period;
                    if (fall >= laserDrawn && now > fall) Record(ChannelLaser, fall, false);
                }
            }
            else Record(ChannelLaser, laserDrawn, LaserLevel(output, laserDrawn));
            laserDrawn = now;
            var (hz, duty) = board.Laser;
            laserOutput = new(hz, duty);
            Record(ChannelLaser, now, LaserLevel(laserOutput, now));
        }

        /// <summary>A UART byte on <paramref name="channel"/> starting at <paramref name="start"/>; returns its end.
        /// </summary>
        public double Uart(int channel, double start, byte value, double baud)
        {
            double bit = 1 / baud;
            Record(channel, start, false);
            for (int k = 0; 8 > k; ++k) Record(channel, start + (1 + k) * bit, 0 != ((value >> k) & 1));
            Record(channel, start + 9 * bit, true);
            return start + 10 * bit;
        }

        public void Received(byte value, double lagApbTicks)
        {
            if (!Records(ChannelRx)) return;
            double baud = board.Peripherals.Uart[0].Baud;
            double end = Now - lagApbTicks / board.Peripherals.ApbHz;
            rxFree = Uart(ChannelRx, Math.Max(rxFree, end - 10 / baud), value, baud);
        }

        /// <summary>The bytes of an SPI2 transfer in mode 0, most significant bit first.</summary>
        public void Spi(byte[] mosi, byte[] miso)
        {
            if (!Records(ChannelSck) && !Records(ChannelMosi) && !Records(ChannelMiso)) return;
            uint clock = board.Peripherals.Spi[0].Read(0x18);
            double hz = 0 != (clock & (1u << 31)) ? 80e6
                : 80e6 / ((((clock >> 18) & 0x1FFF) + 1) * (((clock >> 12) & 0x3F) + 1));
            double half = 0.5 / hz, at = Math.Max(Now, spiFree);
            for (int i = 0; mosi.Length > i; ++i)
            {
                for (int k = 7; 0 <= k; --k)
                {
                    mosiLevel = 0 != ((mosi[i] >> k) & 1);
                    misoLevel = 0 != ((miso[i] >> k) & 1);
                    Record(ChannelMosi, at, mosiLevel);
                    Record(ChannelMiso, at, misoLevel);
                    Record(ChannelSck, at + half, true);
                    Record(ChannelSck, at + 2 * half, false);
                    at += 2 * half;
                }
            }
            spiFree = at;
        }
    }

    /// <summary>Notes where the frame I2S0 just sent lies in time, for the probe: it ended
    /// <paramref name="lagApbTicks"/> APB ticks ago and took <paramref name="frameApbTicks"/>. With a probe
    /// recording the pads that carry I2S0's signals, draws the frame on them.</summary>
    void OnI2sTimed(I2sFrame frame, double lagApbTicks, double frameApbTicks)
    {
        if (null == probe) return;
        double apb = Peripherals.ApbHz;
        i2sFrameStart = Seconds - (lagApbTicks + frameApbTicks) / apb;
        i2sPeriodSeconds = frameApbTicks / apb / frame.Length;
        bool bckWanted = probe.Records(ChannelBck), wsWanted = probe.Records(ChannelWs),
            dataWanted = probe.Records(ChannelData);
        if (!bckWanted && !wsWanted && !dataWanted) return;
        int[] pins = [BckPin, WsPin, DataPin];
        for (int line = 0; 3 > line; ++line)
        {
            if (!probe.Records(line)) continue;
            int pin = pins[line], signal = SignalAt(pin);
            if (!IsI2sSignal(signal)) continue;
            bool invert = InvertedAt(pin);
            for (int period = 0; frame.Length > period; ++period)
            {
                double at = i2sFrameStart + period * i2sPeriodSeconds;
                switch (signal)
                {
                    case I2sBckSignal:
                        probe.Record(line, at, invert);
                        probe.Record(line, at + i2sPeriodSeconds / 2, !invert);
                        break;
                    case I2sWsSignal:
                        probe.Record(line, at, frame.WsAt(period) ^ invert);
                        break;
                    default:
                        probe.Record(line, at, frame.DataAt(period) ^ invert);
                        break;
                }
            }
        }
    }

    /// <summary>The time of half <paramref name="half"/> of BCK period <paramref name="period"/> in the frame being
    /// clocked into the shift register.</summary>
    double I2sTime(int period, int half) => i2sFrameStart + (period + 0.5 * half) * i2sPeriodSeconds;

    void RecordPad(int pin, bool? level)
    {
        if (null == probe) return;
        // A pad the chip releases has the level of its pull resistor or of what drives it outside.
        bool high = level ?? Peripherals.Gpio.Level(pin);
        int channel = pin switch
        {
            BckPin => ChannelBck,
            WsPin => ChannelWs,
            DataPin => ChannelData,
            CardSelectPin => ChannelCardSelect,
            TxPin => ChannelTx,
            _ => -1,
        };
        if (0 <= channel && !IsI2sSignal(SignalAt(pin))) probe.Record(channel, Seconds - Peripherals.Gpio.EdgeAge, high);
    }

    void RecordOutputs(byte before, byte after, double seconds)
    {
        if (null == probe) return;
        for (int bit = 0; 8 > bit; ++bit)
            if (0 != ((before ^ after) & (1 << bit))) probe.Record(ChannelOutput0 + bit, seconds, 0 != (after & (1 << bit)));
    }
}
