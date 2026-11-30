// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// UHCI0, the bridge between a UART and the general DMA controller (GDMA peripheral selection 2), with the register
/// map of ESP-IDF's soc/esp32s3/register/soc/uhci_reg.h. CONF0 UART0_CE, UART1_CE, or UART2_CE links it to a UART.
/// <para>
/// Toward the UART, the encoder takes bytes from the OUT channel and sends them through the UART; an OUT descriptor
/// marked EOF ends a frame. With SEPER_EN each frame goes out between two separators (ESC_CONF0 SEPER_CHAR, 0xC0 by
/// default), and, as ESCAPE_CONF enables them, a separator in the data is sent as the two bytes ESC_CONF0 gives, and
/// the bytes ESC_CONF1 to ESC_CONF3 name (0xDB, 0x11, 0x13 by default) as their two-byte sequences.
/// </para>
/// <para>
/// From the UART, the decoder takes the bytes the UART receives while an IN channel is running (until then they wait
/// in the UART's receive FIFO), undoes the escape sequences ESCAPE_CONF enables, and writes them to the IN channel. A
/// frame ends, with an EOF descriptor, at a separator (SEPER_EN, with LEN_EOF_EN clear); after PKT_THRS bytes
/// (LEN_EOF_EN); when the UART goes idle (UART_IDLE_EOF_EN), which here is after each burst of bytes the UART
/// receives; or at a break (UART_RX_BRK_EOF_EN). Separators delimit frames and are not stored; empty frames are not
/// written.
/// </para>
/// <para>
/// Interrupts, as the register descriptions name them: RX_START when the encoder sends a separator, TX_START when the
/// decoder detects one, and APP_CTRL0 and APP_CTRL1 from APP_INT_SET. The formatted packet header (HEAD_EN), its CRC
/// (CRC_REC_EN, ENCODE_CRC_EN), sequence and acknowledgment numbers, the single and always send registers
/// (QUICK_SENT, Qn_WORDn), and the hung timeouts are not modeled: the header's layout is not given in ESP-IDF's
/// headers.
/// </para>
/// </summary>
public sealed class Uhci : IEspDevice
{
    // CONF0.
    const uint TxReset = 1u << 0, RxReset = 1u << 1, SeparatorEnable = 1u << 5, IdleEof = 1u << 8, LengthEof = 1u << 9,
        BreakEof = 1u << 12;

    // Interrupts.
    public const uint RxStart = 1u << 0, TxStart = 1u << 1, AppControl0 = 1u << 7, AppControl1 = 1u << 8;

    readonly RegRam ram = new();
    uint interruptRaw, interruptEnable;

    // Encoder: inside a frame that has had its opening separator.
    bool encoding;

    // Decoder: the first byte of an escape sequence, when one has been seen; bytes of the current frame so far.
    byte? escapeFirst;
    int frameLength;

    public Uhci() => Reset();

    void Reset()
    {
        ram.Set(0x00, 0x6E0);
        ram.Set(0x18, 0x33);
        ram.Set(0x24, 0x33);
        ram.Set(0x28, 0x81_0810);
        ram.Set(0x70, 0xDC_DBC0);
        ram.Set(0x74, 0xDD_DBDB);
        ram.Set(0x78, 0xDE_DB11);
        ram.Set(0x7C, 0xDF_DB13);
        ram.Set(0x80, 0x80);
        ram.Set(0x84, 0x0201_0090);
    }

    uint Conf0 => ram.Read(0x00);

    /// <summary>The UART CONF0 links (0, 1, or 2), or -1 for none.</summary>
    public int LinkedUart
    {
        get
        {
            uint conf0 = Conf0;
            for (int n = 0; 3 > n; ++n)
                if (0 != (conf0 & (1u << (2 + n)))) return n;
            return -1;
        }
    }

    /// <summary>The escape sequences in force: the byte each replaces, and its two bytes. TX picks ESCAPE_CONF bits 0
    /// to 3, RX bits 4 to 7.</summary>
    IEnumerable<(byte Value, byte First, byte Second)> Escapes(bool transmit)
    {
        uint enables = ram.Read(0x24) >> (transmit ? 0 : 4);
        for (int n = 0; 4 > n; ++n)
        {
            if (0 == (enables & (1u << n))) continue;
            uint conf = ram.Read(0x70 + 4 * (uint)n);
            yield return ((byte)conf, (byte)(conf >> 8), (byte)(conf >> 16));
        }
    }

    byte Separator => (byte)ram.Read(0x70);

    /// <summary>
    /// Encodes bytes from the OUT channel for the UART. <paramref name="endOfFrame"/>: they end with an EOF
    /// descriptor.
    /// </summary>
    public byte[] Encode(ReadOnlySpan<byte> data, bool endOfFrame)
    {
        var output = new List<byte>(data.Length + 2);
        bool separators = 0 != (Conf0 & SeparatorEnable);
        if (separators && !encoding && (0 < data.Length || endOfFrame))
        {
            output.Add(Separator);
            interruptRaw |= RxStart;
            encoding = true;
        }
        var escapes = Escapes(true).ToArray();
        foreach (byte b in data)
        {
            int match = Array.FindIndex(escapes, e => b == e.Value);
            if (0 <= match)
            {
                output.Add(escapes[match].First);
                output.Add(escapes[match].Second);
            }
            else output.Add(b);
        }
        if (separators && endOfFrame && encoding)
        {
            output.Add(Separator);
            interruptRaw |= RxStart;
            encoding = false;
        }
        return output.ToArray();
    }

    /// <summary>
    /// Decodes bytes from the UART into frames for the IN channel: each item is a run of bytes and whether it ends its
    /// frame. <paramref name="idle"/>: the UART is idle after them; <paramref name="lineBreak"/>: a break follows them.
    /// </summary>
    public List<(byte[] Data, bool EndOfFrame)> Decode(ReadOnlySpan<byte> received, bool idle, bool lineBreak)
    {
        var frames = new List<(byte[], bool)>();
        var current = new List<byte>();
        uint conf0 = Conf0;
        bool byLength = 0 != (conf0 & LengthEof);
        bool bySeparator = !byLength && 0 != (conf0 & SeparatorEnable);
        int threshold = (int)Math.Max(1, ram.Read(0x80) & 0x1FFF);
        var escapes = Escapes(false).ToArray();
        void Close()
        {
            if (0 == current.Count && 0 == frameLength) return;
            frames.Add((current.ToArray(), true));
            current.Clear();
            frameLength = 0;
        }
        void Store(byte b)
        {
            current.Add(b);
            ++frameLength;
            if (byLength && threshold <= frameLength) Close();
        }
        foreach (byte b in received)
        {
            if (escapeFirst is byte first)
            {
                escapeFirst = null;
                int match = Array.FindIndex(escapes, e => first == e.First && b == e.Second);
                if (0 <= match)
                {
                    Store(escapes[match].Value);
                    continue;
                }
                Store(first);
            }
            if (0 != (conf0 & SeparatorEnable) && Separator == b)
            {
                interruptRaw |= TxStart;
                if (bySeparator) Close();
                continue;
            }
            if (escapes.Any(e => b == e.First))
            {
                escapeFirst = b;
                continue;
            }
            Store(b);
        }
        if ((idle && 0 != (conf0 & IdleEof)) || (lineBreak && 0 != (conf0 & BreakEof))) Close();
        if (0 < current.Count) frames.Add((current.ToArray(), false));
        return frames;
    }

    public uint Read(uint offset) => offset switch
    {
        0x04 => interruptRaw,
        0x08 => interruptRaw & interruptEnable,
        0x0C => interruptEnable,
        _ => ram.Read(offset),
    };

    public WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                if (0 != (value & TxReset)) encoding = false;
                if (0 != (value & RxReset))
                {
                    escapeFirst = null;
                    frameLength = 0;
                }
                ram.Set(offset, value);
                break;
            case 0x0C: interruptEnable = value & 0x1FF; break;
            case 0x10: interruptRaw &= ~value; break;
            case 0x14:
                if (0 != (value & 1)) interruptRaw |= AppControl0;
                if (0 != (value & 2)) interruptRaw |= AppControl1;
                break;
            // ACK_NUM_LOAD is write-only.
            case 0x2C: ram.Set(offset, value & 7); break;
            case 0x04 or 0x08 or 0x1C or 0x20 or 0x30: break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;
}
