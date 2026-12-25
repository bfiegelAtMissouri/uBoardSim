// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>Bytes UHCI's decoder hands to DMA: <paramref name="EndOfFrame"/> closes the frame (an EOF descriptor), and
/// <paramref name="Error"/> closes it as a bad packet (a descriptor with its error flag, IN_ERR_EOF).</summary>
public readonly record struct UhciFrame(byte[] Data, bool EndOfFrame, bool Error = false);

/// <summary>
/// UHCI0, the bridge between a UART and the general DMA controller (GDMA peripheral selection 2), with the register
/// map of ESP-IDF's soc/esp32s3/register/soc/uhci_reg.h, or with <see cref="NoSetRegister"/> the ESP32-C3's and C6's. CONF0 UART0_CE, UART1_CE, or UART2_CE links it to a UART.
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
/// (LEN_EOF_EN); when the UART has been idle for its RX_IDLE_THRHD bit times (UART_IDLE_EOF_EN); or at a break (UART_RX_BRK_EOF_EN). Separators delimit frames and are not stored; empty frames are not
/// written.
/// </para>
/// <para>
/// With HEAD_EN and LEN_EOF_EN, frames are packets (see <see cref="EncodePackets"/> and <see cref="Decode"/>); ESP-IDF does not
/// document this mode, and it follows measurements on a Feather ESP32-S3 TFT. The decoder takes a packet's header,
/// checks its checksum (CHECK_SUM_EN) and sequence number (CHECK_SEQ_EN: a reliable packet must carry the number it
/// expects, an unreliable one 0), writes the header (SAVE_HEAD) and payload, checks the CRC (CRC_REC_EN), and at the
/// closing separator ends the frame good (a reliable packet then advances the expected number) or with the
/// descriptor's error flag: for a bad checksum or sequence number, a packet with a CRC when CRC_DISABLE is set, bytes
/// past the packet's end, a separator before it, or a bad CRC. RX_HEAD holds each header received. Without LEN_EOF_EN every packet with a
/// payload ends as one cut short (measured on an ESP32-C3 and C6, tools/measurements/c3_c6_uhci).
/// </para>
/// <para>
/// Interrupts: RX_START when the encoder begins a frame or sends a separator, TX_START when the decoder takes bytes (measured on an
/// ESP32-C3 and C6, tools/measurements/c3_c6_uhci), SEND_S_REG_Q and SEND_A_REG_Q from the quick-send registers, OUTLINK_EOF_ERR and RX_HUNG for a
/// packet its DMA data ended inside, and APP_CTRL0 and APP_CTRL1 from APP_INT_SET. The FIFO timeouts (HUNG_CONF) are
/// not modeled.
/// </para>
/// </summary>
public sealed class Uhci : EspDevice
{
    // CONF0.
    const uint TxReset = 1u << 0, RxReset = 1u << 1, SeparatorEnable = 1u << 5, HeadEnable = 1u << 6, IdleEof = 1u << 8,
        CrcReceive = 1u << 7, LengthEof = 1u << 9, EncodeCrc = 1u << 10, BreakEof = 1u << 12;

    // CONF1.
    const uint CheckSum = 1u << 0, CheckSequence = 1u << 1, CrcDisable = 1u << 2, SaveHead = 1u << 3,
        TxChecksum = 1u << 4, TxAckNumber = 1u << 5;

    // STATE0 values the packet decoder leaves, measured on a Feather ESP32-S3 TFT: 0 after a good packet, 4 after a
    // separator before the packet's end, 6 after a bad CRC, and 0x08 after the other rejected packets (a bad header
    // checksum, an unexpected sequence number, bytes past the packet's end). The chip showed other values for headers
    // giving lengths near 3000 bytes, which are not modeled.
    const uint StateEndedEarly = 4, StateCrcError = 6, StateDropped = 0x08;

    // Packet decoder state.
    enum RxStage { Idle, Header, Payload, Crc, Complete, Discard }
    RxStage rxStage;
    readonly byte[] rxHeader = new byte[4];
    int rxCount, rxRemaining;
    ushort? rxCrc;
    ushort rxCrcReceived;
    uint state0;
    bool rxCrcBad, rxExtra;

    // Interrupts.
    public const uint RxStart = 1u << 0, TxStart = 1u << 1, RxHung = 1u << 2, SendSingle = 1u << 4, SendAlways = 1u << 5,
        OutlinkEofError = 1u << 6,
        AppControl0 = 1u << 7, AppControl1 = 1u << 8;

    readonly RegRam ram = new();
    uint interruptRaw, interruptEnable;

    // Encoder: inside a frame that has had its opening separator.
    bool encoding;

    // Packet encoder (HEAD_EN): the header so far, payload bytes still to come, and the CRC when the packet has one.
    readonly byte[] txHeader = new byte[4];
    int txHeaderCount, txRemaining;
    bool txInPacket;
    ushort? txCrc;

    /// <summary>The sequence number the decoder expects next, which the encoder puts in a header's acknowledgment
    /// field when TX_ACK_NUM_RE is set.</summary>
    public int ReceiveSequence { get; private set; }

    // Decoder: the first byte of an escape sequence, when one has been seen; bytes of the current frame so far.
    byte? escapeFirst;
    int frameLength;

    // The last of the bytes that waited for a channel, which goes ahead of the next ones.
    byte? waiting;

    /// <summary>Sends bytes through the linked UART (the quick-send registers' packets).</summary>
    public Action<byte[]>? Transmit { get; set; }

    /// <summary>The linked UART's time for one character, for always_send's pace.</summary>
    public Func<double> CharacterSeconds { get; set; } = () => 10.0 / 115_200;

    double alwaysOwed;

    /// <summary>Whether the block has no APP_INT_SET, as on the ESP32-C3 and C6: the registers after it are 4 bytes lower.</summary>
    public bool NoSetRegister { get; init; }

    /// <summary>A register's place in the ESP32-S3's layout.</summary>
    uint Place(uint offset) => NoSetRegister && 0x14 <= offset ? offset + 4 : offset;

    public Uhci() => Reset();

    /// <summary>A module reset (SYSTEM_PERIP_RST_EN0 UHCI0_RST): registers to their reset values, and the encoder and
    /// decoder cleared, including the sequence number the decoder expects, as measured on a Feather ESP32-S3 TFT.
    /// </summary>
    protected override void Clear()
    {
        for (uint offset = 0; 0x84 >= offset; offset += 4) ram.Set(offset, 0);
        Reset();
        interruptRaw = interruptEnable = state0 = 0;
        encoding = txInPacket = false;
        txCrc = null;
        escapeFirst = waiting = null;
        partWord.Clear();
        moved = null;
        frameLength = 0;
        rxStage = RxStage.Idle;
        ReceiveSequence = 0;
        alwaysOwed = 0;
    }

    /// <summary>
    /// The short packet the quick-send registers Qn WORD0 and WORD1 make, as measured on a Feather ESP32-S3 TFT. With
    /// HEAD_EN, WORD0 is the header (with the acknowledgment number and checksum replaced as for DMA data) and the
    /// payload, as long as the header says, repeats WORD1 then 8 zero bytes then WORD0 then WORD1; otherwise the packet
    /// is WORD0's first byte alone. It is encoded as DMA data is (separators, escapes, and the CRC).
    /// </summary>
    byte[] QuickPacket(int n)
    {
        uint word0 = ram.Read(0x38 + 8 * (uint)n), word1 = ram.Read(0x3C + 8 * (uint)n);
        byte Source(int i) => (i % 16) switch
        {
            < 4 and var j => (byte)(word0 >> (8 * j)),
            < 8 and var j => (byte)(word1 >> (8 * (j - 4))),
            _ => 0,
        };
        if (0 == (Conf0 & HeadEnable)) return Encode([(byte)word0], true);
        int length = (int)((word0 >> 12) & 0xF) | (int)((word0 >> 16) & 0xFF) << 4;
        var raw = new byte[4 + length];
        for (int i = 0; raw.Length > i; ++i) raw[i] = Source(i);
        txInPacket = false;
        return EncodePackets(raw, true);
    }

    public override ClockDomain? Clock => ClockDomain.Apb;

    // The work that waits for the DMA to have moved the bytes it found, and the ticks left.
    Action? moved;
    ulong moving;

    /// <summary>Runs <paramref name="then"/> when the DMA has moved <paramref name="bytes"/> bytes that waited, for which one byte in 4 APB
    /// clock cycles is taken (not measured; a program's interrupt comes after the start that caused it).</summary>
    public void AfterMoving(int bytes, Action then) => (moved, moving) = (then, 4 * (ulong)Math.Max(1, bytes));

    public override ulong? NextDeadline => null == moved ? null : moving;

    /// <summary>always_send (QUICK_SENT ALWAYS_SEND_EN) sends its packet again each time the last has gone out.</summary>
    public override void Tick(ulong ticks)
    {
        if (null != moved)
        {
            moving -= Math.Min(moving, ticks);
            if (0 == moving)
            {
                Action then = moved;
                moved = null;
                then();
            }
        }
        uint quick = ram.Read(0x34);
        if (0 == (quick & (1u << 7)))
        {
            alwaysOwed = 0;
            return;
        }
        alwaysOwed += ticks / 80_000_000.0;
        for (int guard = 0; 64 > guard; ++guard)
        {
            byte[] packet = QuickPacket((int)((quick >> 4) & 7));
            double seconds = Math.Max(1e-9, packet.Length * CharacterSeconds());
            if (alwaysOwed < seconds) break;
            alwaysOwed -= seconds;
            Transmit?.Invoke(packet);
            interruptRaw |= SendAlways;
        }
    }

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
        if (0 != (Conf0 & HeadEnable)) return EncodePackets(data, endOfFrame);
        var output = new List<byte>(data.Length + 2);
        bool separators = 0 != (Conf0 & SeparatorEnable);
        if (!encoding && (0 < data.Length || endOfFrame))
        {
            if (separators) output.Add(Separator);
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
        if (endOfFrame && encoding)
        {
            if (separators)
            {
                output.Add(Separator);
                interruptRaw |= RxStart;
            }
            encoding = false;
        }
        return output.ToArray();
    }

    /// <summary>
    /// CRC-16/CCITT as UHCI computes it, measured on a Feather ESP32-S3 TFT: polynomial 0x1021, initial value 0xFFFF,
    /// each byte taken least significant bit first, the result not reflected. It is sent high byte first.
    /// </summary>
    public static ushort Crc(ushort crc, byte value)
    {
        uint reversed = 0;
        for (int k = 0; 8 > k; ++k)
            if (0 != (value & (1 << k))) reversed |= 0x80u >> k;
        crc ^= (ushort)(reversed << 8);
        for (int k = 0; 8 > k; ++k) crc = 0 != (crc & 0x8000) ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        return crc;
    }

    /// <summary>
    /// The packet encoder (HEAD_EN), as measured on a Feather ESP32-S3 TFT. The DMA data holds packets one after
    /// another, each a 4-byte header followed by its payload; the header has the Bluetooth three-wire UART layout:
    /// byte 0 the sequence number (bits 0 to 2), the acknowledgment number (3 to 5), data integrity check present (6),
    /// and reliable (7); byte 1 the packet type (bits 0 to 3) and the payload length's low 4 bits; byte 2 the length's
    /// high 8 bits; byte 3 the header checksum. TX_ACK_NUM_RE replaces the acknowledgment number with the sequence
    /// number the decoder expects next, and TX_CHECK_SUM_RE replaces the checksum with 0xFF minus the sum of bytes 0 to
    /// 2. A packet with data integrity check present, with ENCODE_CRC_EN set, ends with the CRC of its header and payload
    /// (CRC_DISABLE does not affect the encoder). With SEPER_EN each packet goes between two separators. An EOF
    /// descriptor before a packet is complete raises OUTLINK_EOF_ERR and RX_HUNG and drops the rest of that packet,
    /// without the closing separator.
    /// </summary>
    byte[] EncodePackets(ReadOnlySpan<byte> data, bool endOfFrame)
    {
        var output = new List<byte>(data.Length + 8);
        bool separators = 0 != (Conf0 & SeparatorEnable);
        var escapes = Escapes(true).ToArray();
        void Emit(byte b)
        {
            int match = Array.FindIndex(escapes, e => b == e.Value);
            if (0 > match) output.Add(b);
            else
            {
                output.Add(escapes[match].First);
                output.Add(escapes[match].Second);
            }
            if (txCrc is ushort crc) txCrc = Crc(crc, b);
        }
        void Finish()
        {
            if (txCrc is ushort crc)
            {
                txCrc = null;
                Emit((byte)(crc >> 8));
                Emit((byte)crc);
            }
            if (separators)
            {
                output.Add(Separator);
                interruptRaw |= RxStart;
            }
            txInPacket = false;
        }
        foreach (byte b in data)
        {
            if (!txInPacket)
            {
                if (separators)
                {
                    output.Add(Separator);
                    interruptRaw |= RxStart;
                }
                txInPacket = true;
                txHeaderCount = 0;
                txCrc = null;
            }
            if (4 > txHeaderCount)
            {
                // Header bytes go out as they come: byte 0 with the acknowledgment number replaced, byte 3 replaced
                // by the checksum.
                uint conf1 = ram.Read(0x18);
                byte h = b;
                if (0 == txHeaderCount)
                {
                    if (0 != (conf1 & TxAckNumber)) h = (byte)((h & ~0x38) | (ReceiveSequence & 7) << 3);
                    if (0 != (h & 0x40) && 0 != (Conf0 & EncodeCrc)) txCrc = 0xFFFF;
                }
                if (3 == txHeaderCount && 0 != (conf1 & TxChecksum))
                    h = (byte)(0xFF - (byte)(txHeader[0] + txHeader[1] + txHeader[2]));
                txHeader[txHeaderCount++] = h;
                Emit(h);
                if (4 > txHeaderCount) continue;
                txRemaining = txHeader[1] >> 4 | txHeader[2] << 4;
                if (0 == txRemaining) Finish();
                continue;
            }
            Emit(b);
            if (0 == --txRemaining) Finish();
        }
        if (endOfFrame && txInPacket)
        {
            interruptRaw |= OutlinkEofError | RxHung;
            txInPacket = false;
            txCrc = null;
        }
        return output.ToArray();
    }

    /// <summary>Decodes bytes from the UART into frames for the IN channel; <paramref name="starting"/>: they waited in its FIFO when the
    /// channel started.</summary>
    public List<UhciFrame> Decode(ReadOnlySpan<byte> received, bool idle, bool lineBreak, bool starting)
    {
        if (starting) partWord.Clear();
        var frames = new List<UhciFrame>();
        // Memory gets whole words, and what is left at a frame's end.
        foreach (var frame in DecodeAll(received, idle, lineBreak, starting))
        {
            partWord.AddRange(frame.Data);
            int whole = frame.EndOfFrame || frame.Error ? partWord.Count : partWord.Count & ~3;
            if (0 == whole && !frame.EndOfFrame && !frame.Error) continue;
            frames.Add(frame with { Data = [.. partWord[..whole]] });
            partWord.RemoveRange(0, whole);
        }
        return frames;
    }

    // Decoded bytes that have not reached memory.
    readonly List<byte> partWord = [];

    List<UhciFrame> DecodeAll(ReadOnlySpan<byte> received, bool idle, bool lineBreak, bool starting)
    {
        if (starting) return DecodeWaiting(received, idle);
        if (!lineBreak || 0 == received.Length || 0 != received[^1]) return Decode(received, idle, lineBreak);
        // The break ends the frame before the 0 that it leaves in the FIFO.
        var frames = Decode(received[..^1], idle, true);
        frames.AddRange(Decode(received[^1..], false, false));
        return frames;
    }

    /// <summary>Decodes the bytes that waited in the UART's FIFO when an IN channel starts. If the line has been <paramref name="idle"/>
    /// long enough, all but the last of them are a frame at once (measured). The last goes on with the bytes that follow, or is lost if the
    /// channel starts anew before any.</summary>
    List<UhciFrame> DecodeWaiting(ReadOnlySpan<byte> received, bool idle)
    {
        waiting = null;
        if (!idle || 0 == received.Length) return Decode(received, false, false);
        var frames = Decode(received[..^1], true, false);
        waiting = received[^1];
        return frames;
    }

    /// <summary>
    /// Decodes bytes from the UART into frames for the IN channel. <paramref name="idle"/>: the UART is idle after
    /// them; <paramref name="lineBreak"/>: a break follows them.
    /// </summary>
    public List<UhciFrame> Decode(ReadOnlySpan<byte> received, bool idle, bool lineBreak)
    {
        var frames = new List<UhciFrame>();
        var current = new List<byte>();
        uint conf0 = Conf0;
        if (0 < received.Length) interruptRaw |= TxStart;
        if (waiting is byte held && (0 < received.Length || lineBreak))
        {
            waiting = null;
            received = (byte[])[held, .. received];
        }
        bool packets = 0 != (conf0 & HeadEnable);
        bool byLength = 0 != (conf0 & LengthEof);
        bool bySeparator = !byLength && 0 != (conf0 & SeparatorEnable);
        int threshold = (int)Math.Max(1, ram.Read(0x80) & 0x1FFF);
        var escapes = Escapes(false).ToArray();
        void Close()
        {
            if (0 == current.Count && 0 == frameLength) return;
            frames.Add(new(current.ToArray(), true));
            current.Clear();
            frameLength = 0;
        }
        void Store(byte b)
        {
            if (packets)
            {
                Packet(b);
                return;
            }
            current.Add(b);
            // RX_HEAD takes each frame's first four bytes, packet or not.
            if (4 > frameLength) rxHeader[frameLength] = b;
            if (3 == frameLength && 0 != (conf0 & SeparatorEnable)) ram.Set(0x30, BitConverter.ToUInt32(rxHeader));
            ++frameLength;
            if (byLength && threshold <= frameLength) Close();
        }
        void Write(byte b)
        {
            current.Add(b);
            ++frameLength;
        }
        void End(bool error, uint state)
        {
            frames.Add(new(current.ToArray(), !error, error));
            current.Clear();
            frameLength = 0;
            state0 = state;
            rxStage = RxStage.Discard;
        }
        // At the closing separator a complete packet is accepted, unless its CRC was bad or bytes came past its end.
        void ClosePacket()
        {
            if (rxCrcBad) End(true, StateCrcError);
            else if (rxExtra) End(true, StateDropped);
            else
            {
                if (0 != (rxHeader[0] & 0x80)) ReceiveSequence = (ReceiveSequence + 1) & 7;
                End(false, 0);
            }
        }
        void Packet(byte b)
        {
            switch (rxStage)
            {
                case RxStage.Idle:
                    if (0 != (conf0 & SeparatorEnable)) return;
                    rxStage = RxStage.Header;
                    rxCount = 0;
                    goto case RxStage.Header;
                case RxStage.Header:
                {
                    rxHeader[rxCount++] = b;
                    if (4 > rxCount) return;
                    uint conf1 = ram.Read(0x18);
                    ram.Set(0x30, BitConverter.ToUInt32(rxHeader));
                    if (0 != (conf1 & SaveHead)) foreach (byte h in rxHeader) Write(h);
                    bool reliable = 0 != (rxHeader[0] & 0x80), integrity = 0 != (rxHeader[0] & 0x40);
                    if (0 != (conf1 & CheckSum) && (byte)(0xFF - (byte)(rxHeader[0] + rxHeader[1] + rxHeader[2])) != rxHeader[3])
                    {
                        End(true, StateDropped);
                        return;
                    }
                    // A reliable packet must carry the expected sequence number, an unreliable one 0.
                    if (0 != (conf1 & CheckSequence) && (rxHeader[0] & 7) != (reliable ? ReceiveSequence : 0))
                    {
                        End(true, StateDropped);
                        return;
                    }
                    if (integrity && 0 != (conf1 & CrcDisable))
                    {
                        End(true, StateDropped);
                        return;
                    }
                    rxCrc = integrity && 0 != (conf0 & CrcReceive) ? HeaderCrc() : null;
                    rxCrcBad = rxExtra = false;
                    rxRemaining = rxHeader[1] >> 4 | rxHeader[2] << 4;
                    // Without LEN_EOF_EN the header's length does not count: the separator always comes before the end.
                    if (!byLength && 0 < rxRemaining) rxRemaining = int.MaxValue;
                    rxStage = RxStage.Payload;
                    if (0 == rxRemaining) PayloadDone();
                    return;
                }
                case RxStage.Payload:
                    Write(b);
                    if (rxCrc is ushort crc) rxCrc = Crc(crc, b);
                    if (0 == --rxRemaining) PayloadDone();
                    return;
                case RxStage.Crc:
                    rxCrcReceived = (ushort)(rxCrcReceived << 8 | b);
                    if (2 > ++rxCount) return;
                    rxCrcBad = rxCrc != rxCrcReceived;
                    rxStage = RxStage.Complete;
                    return;
                case RxStage.Complete:
                    rxExtra = true;
                    return;
                default:
                    return;
            }
        }
        ushort HeaderCrc()
        {
            ushort crc = 0xFFFF;
            foreach (byte h in rxHeader) crc = Crc(crc, h);
            return crc;
        }
        void PayloadDone()
        {
            if (null == rxCrc)
            {
                rxStage = RxStage.Complete;
                return;
            }
            rxStage = RxStage.Crc;
            rxCount = 0;
            rxCrcReceived = 0;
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
                if (packets)
                {
                    // A separator inside a packet ends it early; one after a packet, or a run of them, starts the next.
                    if (RxStage.Complete == rxStage) ClosePacket();
                    else if (RxStage.Payload == rxStage || RxStage.Crc == rxStage || (RxStage.Header == rxStage && 0 < rxCount))
                        End(true, StateEndedEarly);
                    rxStage = RxStage.Header;
                    rxCount = 0;
                }
                else if (bySeparator) Close();
                continue;
            }
            if (escapes.Any(e => b == e.First))
            {
                escapeFirst = b;
                continue;
            }
            Store(b);
        }
        if (!packets && ((idle && 0 != (conf0 & IdleEof)) || (lineBreak && 0 != (conf0 & BreakEof)))) Close();
        if (0 < current.Count) frames.Add(new(current.ToArray(), false));
        return frames;
    }

    public override uint Read(uint offset) => ReadPlace(Place(offset));

    uint ReadPlace(uint offset) => offset switch
    {
        0x04 => interruptRaw,
        0x1C => state0,
        0x08 => interruptRaw & interruptEnable,
        0x0C => interruptEnable,
        _ => ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        offset = Place(offset);
        switch (offset)
        {
            case 0x00:
                if (0 != (value & TxReset))
                {
                    encoding = false;
                    txInPacket = false;
                }
                if (0 != (value & RxReset))
                {
                    escapeFirst = null;
                    frameLength = 0;
                    rxStage = RxStage.Idle;
                }
                ram.Set(offset, value);
                break;
            case 0x0C: interruptEnable = value & 0x1FF; break;
            case 0x10: interruptRaw &= ~value; break;
            case 0x14:
                if (0 != (value & 1)) interruptRaw |= AppControl0;
                if (0 != (value & 2)) interruptRaw |= AppControl1;
                break;
            // ACK_NUM_LOAD (bit 3, write-only) sets the sequence number the decoder expects to the ACK_NUM value from
            // before this write, as measured on a Feather ESP32-S3 TFT.
            case 0x2C:
                if (0 != (value & (1u << 3))) ReceiveSequence = (int)(ram.Read(offset) & 7);
                ram.Set(offset, value & 7);
                break;
            // QUICK_SENT: SINGLE_SEND_EN (bit 3) sends Q(SINGLE_SEND_NUM) once and clears itself.
            case 0x34:
                if (0 != (value & (1u << 3)))
                {
                    Transmit?.Invoke(QuickPacket((int)(value & 7)));
                    interruptRaw |= SendSingle;
                }
                ram.Set(offset, value & ~(1u << 3));
                break;
            case 0x04 or 0x08 or 0x1C or 0x20 or 0x30: break;
            default: ram.Set(offset, value); break;
        }
        return WriteEffect.None;
    }

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1ul : 0ul;
}
