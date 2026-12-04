// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components.Instruments;

/// <summary>
/// One thing a protocol decoder found in a recording: a byte, a word, an address, a start or stop condition. It spans
/// <see cref="Start"/> to <see cref="End"/> (seconds) on the decoder's row <see cref="Row"/> (such as "TX", "MOSI",
/// "MISO", "I2C", "Left"); <see cref="Value"/> is the number it carries, if any, and <see cref="Problem"/> says what was
/// wrong with it (a framing error, a missing acknowledgment).
/// </summary>
public sealed record DecodedItem(double Start, double End, string Row, string Text, long? Value = null, string? Problem = null);

/// <summary>The serial protocols a logic analyzer decodes from a <see cref="LogicCapture"/>.</summary>
public static class LogicDecoders
{
    public enum Parity { None, Even, Odd }

    static double NextEdgeAfter(IReadOnlyList<(double Seconds, bool Level)> edges, double seconds, bool level,
        ref int index)
    {
        while (index < edges.Count && (edges[index].Seconds <= seconds || edges[index].Level != level)) ++index;
        return index < edges.Count ? edges[index].Seconds : double.NaN;
    }

    /// <summary>
    /// Asynchronous serial (a UART's TX or RX line): idle high, a low start bit, <paramref name="dataBits"/> data
    /// bits least significant first, an optional parity bit, and a high stop bit, each 1 / <paramref name="baud"/>
    /// seconds long, sampled in the middle of each bit. A low stop bit is a framing error. <paramref name="inverted"/>
    /// reads a line that idles low.
    /// </summary>
    public static List<DecodedItem> Uart(LogicCapture capture, int channel, double baud, int dataBits = 8,
        Parity parity = Parity.None, string row = "UART", bool inverted = false)
    {
        var items = new List<DecodedItem>();
        double bit = 1 / baud;
        var edges = capture.EdgesOf(channel);
        bool Level(double seconds) => capture.LevelAt(channel, seconds) ^ inverted;
        int index = 0;
        double searchFrom = double.NegativeInfinity;
        while (true)
        {
            // A start bit: the line leaving its idle level.
            double start = NextEdgeAfter(edges, searchFrom, inverted, ref index);
            if (double.IsNaN(start)) break;
            double end = start + bit * (1 + dataBits + (Parity.None == parity ? 0 : 1) + 1);
            if (end > capture.EndSeconds + bit / 2) break;
            // A glitch shorter than half a bit is not a start bit.
            if (Level(start + bit / 2))
            {
                searchFrom = start;
                continue;
            }
            long value = 0;
            int ones = 0;
            for (int i = 0; dataBits > i; ++i)
            {
                if (!Level(start + bit * (1.5 + i))) continue;
                value |= 1L << i;
                ++ones;
            }
            string? problem = null;
            int stopIndex = 1 + dataBits;
            if (Parity.None != parity)
            {
                bool parityBit = Level(start + bit * (1.5 + dataBits));
                if (parityBit) ++ones;
                bool good = Parity.Even == parity ? 0 == ones % 2 : 1 == ones % 2;
                if (!good) problem = "parity error";
                ++stopIndex;
            }
            if (!Level(start + bit * (stopIndex + 0.5))) problem = "framing error";
            items.Add(new DecodedItem(start, start + bit * (stopIndex + 1), row, Describe(value), value, problem));
            searchFrom = start + bit * (stopIndex + 0.5);
        }
        return items;
    }

    /// <summary>A byte as hex, with its character when printable.</summary>
    public static string Describe(long value) =>
        32 <= value && 127 > value ? $"0x{value:X2} '{(char)value}'" : $"0x{value:X2}";

    /// <summary>
    /// SPI: data bits sampled on one edge of <paramref name="sck"/>, the rising edge in modes 0 and 3 and the falling
    /// edge in modes 1 and 2, while <paramref name="cs"/> is low (or always, when <paramref name="cs"/> is -1), in
    /// words of <paramref name="bits"/> bits, most significant first unless <paramref name="lsbFirst"/>. A falling
    /// edge of CS starts a new word. <paramref name="miso"/> may be -1.
    /// </summary>
    public static List<DecodedItem> Spi(LogicCapture capture, int sck, int mosi, int miso = -1, int cs = -1, int mode = 0,
        int bits = 8, bool lsbFirst = false)
    {
        var items = new List<DecodedItem>();
        bool sampleRising = 0 == mode || 3 == mode;
        long mosiWord = 0, misoWord = 0;
        int count = 0;
        double wordStart = 0;
        double lastSelect = double.NegativeInfinity;
        var selects = 0 <= cs ? capture.EdgesOf(cs).Where(e => !e.Level).Select(e => e.Seconds).ToList() : [];
        int selectIndex = 0;
        foreach (var (seconds, level) in capture.EdgesOf(sck))
        {
            if (level != sampleRising) continue;
            if (0 <= cs && capture.LevelAt(cs, seconds)) continue;
            while (selectIndex < selects.Count && selects[selectIndex] <= seconds) lastSelect = selects[selectIndex++];
            if (0 < count && lastSelect > wordStart)
            {
                count = 0;
                mosiWord = misoWord = 0;
            }
            if (0 == count) wordStart = seconds;
            int shift = lsbFirst ? count : 0;
            if (lsbFirst)
            {
                if (0 <= mosi && capture.LevelAt(mosi, seconds)) mosiWord |= 1L << shift;
                if (0 <= miso && capture.LevelAt(miso, seconds)) misoWord |= 1L << shift;
            }
            else
            {
                mosiWord = (mosiWord << 1) | (0 <= mosi && capture.LevelAt(mosi, seconds) ? 1 : 0);
                misoWord = (misoWord << 1) | (0 <= miso && capture.LevelAt(miso, seconds) ? 1 : 0);
            }
            if (++count < bits) continue;
            if (0 <= mosi) items.Add(new DecodedItem(wordStart, seconds, "MOSI", Describe(mosiWord), mosiWord));
            if (0 <= miso) items.Add(new DecodedItem(wordStart, seconds, "MISO", Describe(misoWord), misoWord));
            count = 0;
            mosiWord = misoWord = 0;
        }
        return items;
    }

    /// <summary>
    /// I2C: a start condition (SDA falling while SCL is high), bytes of 8 bits sampled at SCL's rising edges, most
    /// significant first, each followed by an acknowledgment bit (low: ACK), and a stop condition (SDA rising while SCL
    /// is high). The first byte after a start is the address and the read/write bit.
    /// </summary>
    public static List<DecodedItem> I2c(LogicCapture capture, int scl, int sda)
    {
        var items = new List<DecodedItem>();
        var events = capture.EdgesOf(scl).Select(e => (e.Seconds, Clock: true, e.Level))
            .Concat(capture.EdgesOf(sda).Select(e => (e.Seconds, Clock: false, e.Level)))
            .OrderBy(e => e.Seconds).ThenBy(e => e.Clock ? 1 : 0).ToList();
        bool inFrame = false, firstByte = false;
        int bitCount = 0;
        long value = 0;
        double byteStart = 0;
        foreach (var (seconds, clock, level) in events)
        {
            if (!clock)
            {
                if (!capture.LevelAt(scl, seconds)) continue;
                // SDA changing while SCL is high: a start (falling) or a stop (rising).
                if (!level)
                {
                    items.Add(new DecodedItem(seconds, seconds, "I2C", inFrame ? "Sr" : "S"));
                    inFrame = true;
                    firstByte = true;
                }
                else if (inFrame)
                {
                    items.Add(new DecodedItem(seconds, seconds, "I2C", "P"));
                    inFrame = false;
                }
                bitCount = 0;
                value = 0;
                continue;
            }
            if (!level || !inFrame) continue;
            bool bit = capture.LevelAt(sda, seconds);
            if (0 == bitCount) byteStart = seconds;
            if (8 > bitCount)
            {
                value = (value << 1) | (bit ? 1 : 0);
                ++bitCount;
                continue;
            }
            string ack = bit ? "NACK" : "ACK";
            string text = firstByte
                ? $"Address 0x{value >> 1:X2} {(0 != (value & 1) ? "read" : "write")} {ack}"
                : $"{Describe(value)} {ack}";
            items.Add(new DecodedItem(byteStart, seconds, "I2C", text, value));
            firstByte = false;
            bitCount = 0;
            value = 0;
        }
        return items;
    }

    /// <summary>
    /// I2S: data bits sampled at BCK's rising edges, most significant first, in channel slots marked by WS (low: left,
    /// high: right). In the Philips format (<paramref name="philips"/>), a slot's data starts one BCK period after WS
    /// changes, so the bit sampled at the first rising edge after the change still belongs to the slot before.
    /// </summary>
    public static List<DecodedItem> I2s(LogicCapture capture, int bck, int ws, int data, bool philips)
    {
        var items = new List<DecodedItem>();
        bool? channel = null;
        long value = 0;
        int count = 0;
        double wordStart = 0, last = 0;
        void Emit()
        {
            if (channel is bool right && 0 < count)
                items.Add(new DecodedItem(wordStart, last, right ? "Right" : "Left", $"0x{value:X} ({count} bits)", value));
            value = 0;
            count = 0;
        }
        foreach (var (seconds, level) in capture.EdgesOf(bck))
        {
            if (!level) continue;
            bool wsNow = capture.LevelAt(ws, seconds), bit = capture.LevelAt(data, seconds);
            if (channel != wsNow && null != channel)
            {
                if (philips)
                {
                    value = (value << 1) | (bit ? 1 : 0);
                    ++count;
                    last = seconds;
                    Emit();
                    channel = wsNow;
                    wordStart = seconds;
                    continue;
                }
                Emit();
            }
            if (channel != wsNow)
            {
                channel = wsNow;
                wordStart = seconds;
                if (philips) continue;
            }
            if (0 == count) wordStart = seconds;
            value = (value << 1) | (bit ? 1 : 0);
            ++count;
            last = seconds;
        }
        return items;
    }
}
