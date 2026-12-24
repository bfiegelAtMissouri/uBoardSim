// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The LCD's half, one LCD_PCLK cycle at a time. In i80 mode a transaction is the setup cycles (with LCD_BK_EN), the command's one or two,
/// the dummy cycles, the data's (LCD_DOUT_CYCLELEN + 1, or up to the DMA's EOF with LCD_ALWAYS_OUT_EN), and the hold cycles. In RGB mode
/// (LCD_RGB_MODE_EN) it is a frame of LCD_HT_WIDTH + 1 by LCD_VT_HEIGHT + 1 cycles, or frame after frame with LCD_NEXT_FRAME_EN.
/// </summary>
public sealed partial class LcdCam
{
    const int FifoBytes = 64, FrameEndCycles = 1;

    // LCD_START takes 3 to 4 cycles of LCD_CLK, by its place in the clock.
    const double StartClocks = 3.5;

    // The parts of a cycle in which LCD_START's end takes effect.
    const double StopCycles = 0.5;

    // restClock: LCD_PCLK's level at rest, low after LCD_RESET until a start takes LCD_CK_IDLE_EDGE.
    bool running, stopping, rgb, listEnded, restClock;
    double cycleAt, endAt;
    int cycle, hold;
    byte[] fifo = [];
    int fifoAt;
    byte lastByte;
    ColorConverter? lcdConverter;
    readonly List<byte> sent = [];
    uint? command;

    /// <summary>Takes up to the given number of bytes from the LCD's GDMA OUT channel, only to the next EOF if the second argument is true;
    /// returns them, and whether they end with an EOF.</summary>
    public Func<int, bool, (byte[] Data, bool EndOfFrame)>? PullDma { get; set; }

    /// <summary>An i80 transaction, at its end: the command (null without a command phase) and the data bytes as they were on the lines.</summary>
    public Action<uint?, byte[]>? Transaction { get; set; }

    /// <summary>An RGB frame, at its end: its bytes, width, and height in pixels.</summary>
    public Action<byte[], int, int>? FrameSent { get; set; }

    int Width => Field(LcdControl1, 8, 12) + 1;

    int Height => Field(LcdControl, 11, 10) + 1;

    int LineCycles => Field(LcdControl1, 20, 12) + 1;

    int FrameCycles => LineCycles * (Field(LcdControl, 21, 10) + 1);

    int BytesPerCycle => Has(LcdUser, 23) ? 2 : 1;

    int SetupCycles => Has(LcdMisc, 26) ? Field(LcdMisc, 6, 6) + 1 : 0;

    int CommandCycles => !Has(LcdUser, 26) ? 0 : Has(LcdUser, 31) ? 2 : 1;

    int DummyCycles => Has(LcdUser, 25) ? Field(LcdUser, 29, 2) + 1 : 0;

    void ClearFifo()
    {
        fifo = [];
        fifoAt = 0;
        listEnded = false;
        lcdConverter = null;
    }

    void ClearLcd()
    {
        running = stopping = restClock = false;
        DropEdges();
        ClearFifo();
        RestLines(now);
    }

    void StartLcd()
    {
        if (stopping) Finish(now);
        if (0 >= PixelClock) return;
        running = true;
        rgb = Has(LcdControl, 31);
        cycle = hold = 0;
        cycleAt = now + StartClocks * ApbHz / ModuleClock(LcdClock);
        sent.Clear();
        command = null;
        // Only an EOF after the start ends an LCD_ALWAYS_OUT_EN transaction.
        if (fifo.Length <= fifoAt) listEnded = false;
        uint setting = registers.Read(LcdRgbYuv);
        lcdConverter = !ColorConverter.Enabled(setting) ? null : lcdConverter ?? new ColorConverter(setting, 0 != (setting & 1u << 20));
    }

    /// <summary>LCD_START cleared by the program: the LCD stops within a cycle, with LCD_TRANS_DONE.</summary>
    void StopLcd()
    {
        if (running && !stopping) End(now + StopCycles * ApbHz / PixelClock);
    }

    void End(double at) => (stopping, endAt) = (true, at);

    void Finish(double at)
    {
        running = stopping = false;
        interruptRaw |= LcdTransDone;
        DropEdges();
        RestLines(at);
        if (rgb) return;
        Change(ChipSelect, true, at + ApbHz / ModuleClock(LcdClock));
        ClearFifo();
    }

    /// <summary>The lines at the levels that they have between transactions and frames.</summary>
    void RestLines(double at)
    {
        Change(WriteClock, restClock, at);
        Change(DataOrCommand, Has(LcdMisc, 31), at);
        Change(FrameSync, Has(LcdControl2, 7), at);
        Change(LineSync, Has(LcdControl2, 23), at);
        Change(DataEnable, Has(LcdControl2, 8), at);
        SetData(0, at);
    }

    void SetData(uint value, double at)
    {
        for (int bit = 0; 16 > bit; ++bit) ChangeLater(FirstData + bit, 0 != (value & 1u << bit), at, Field(LcdDataDelays, 2 * bit, 2));
    }

    /// <summary>Changes a signal by its delay mode: 1 one LCD_CLK later, at its rising edge, and 2 half of one, at its falling edge.</summary>
    void ChangeLater(int signal, bool level, double at, int mode)
    {
        if (level == planned[signal]) return;
        Change(signal, level, at + mode switch { 1 => 1, 2 => 0.5, _ => 0 } * ApbHz / Math.Max(1, ModuleClock(LcdClock)));
    }

    void Clocked(double at, double length)
    {
        bool first = Has(LcdClock, 8);
        Change(WriteClock, first, at);
        Change(WriteClock, !first, at + length / 2);
    }

    void MoveLcd()
    {
        while (running && Math.Min(cycleAt, stopping ? endAt : cycleAt) <= now)
        {
            if (stopping && endAt <= cycleAt)
            {
                MakeEdges(endAt);
                Finish(endAt);
                return;
            }
            double at = cycleAt, length = ApbHz / PixelClock;
            if (!double.IsFinite(length)) return;
            MakeEdges(at);
            cycleAt += length;
            restClock = Has(LcdClock, 7);
            if (rgb) FrameCycle(at, length);
            else TransactionCycle(at, length);
        }
    }

    void TransactionCycle(double at, double length)
    {
        int place = cycle++, setup = SetupCycles;
        if (0 == place) Change(ChipSelect, false, at);
        if (place < setup) return;
        bool first = 0 == place;
        place -= setup;
        if (0 == hold)
        {
            if (place < CommandCycles)
            {
                // Two command cycles send the low bits of each half of LCD_CMD_VALUE.
                uint value = registers.Read(LcdCommand);
                command = 2 == CommandCycles ? value : value & (2 == BytesPerCycle ? 0xFFFFu : 0xFFu);
                Phase(30, value >> 16 * place & (2 == BytesPerCycle ? 0xFFFFu : 0xFFu));
                return;
            }
            place -= CommandCycles;
            if (place < DummyCycles)
            {
                Phase(29, 0);
                return;
            }
            place -= DummyCycles;
            if (Has(LcdUser, 24) && (Has(LcdUser, 13) ? !DataEnded() : place <= Field(LcdUser, 0, 13)))
            {
                uint value = NextData();
                // Data that no cycle comes before is late: the first cycle has none.
                if (first) value = 0;
                Record(value);
                Phase(28, value);
                return;
            }
            RestLines(at);
        }
        if (hold++ <= Field(LcdMisc, 12, 13)) return;
        Finish(at);
        Transaction?.Invoke(command, sent.ToArray());

        void Phase(int inversion, uint value)
        {
            Clocked(at, length);
            ChangeLater(DataOrCommand, Has(LcdMisc, 31) ^ Has(LcdMisc, inversion), at, Field(LcdDelays, 0, 2));
            SetData(value, at);
        }
    }

    void FrameCycle(double at, double length)
    {
        int place = cycle++, x = place % LineCycles, y = place / LineCycles;
        // Without LCD_BK_EN the LCD gives up after 2 cycles.
        if (!Has(LcdMisc, 26) && 2 <= place)
        {
            Finish(at);
            return;
        }
        Clocked(at, length);
        ChangeLater(FrameSync, Has(LcdControl2, 7) ^ y <= Field(LcdControl2, 0, 7), at, Field(LcdDelays, 6, 2));
        int firstLine = Field(LcdControl1, 0, 8) + 1, firstPixel = Field(LcdControl, 0, 11) + 1, sync = Field(LcdControl2, 24, 8);
        bool activeLine = firstLine <= y && firstLine + Height > y, active = activeLine && firstPixel <= x && firstPixel + Width > x;
        bool lineSync = sync <= x && sync + Field(LcdControl2, 16, 7) >= x && (activeLine || Has(LcdControl2, 9));
        ChangeLater(LineSync, Has(LcdControl2, 23) ^ lineSync, at, Field(LcdDelays, 4, 2));
        ChangeLater(DataEnable, Has(LcdControl2, 8) ^ active, at, Field(LcdDelays, 2, 2));
        uint value = 0;
        if (active && Has(LcdUser, 24))
        {
            // When the list runs out, the last byte comes once more in each line.
            bool missing = fifo.Length <= fifoAt && !Refill();
            value = missing ? firstPixel == x ? lastByte : 0u : NextData();
            Record(value);
        }
        SetData(value, at);
        if (FrameCycles - FrameEndCycles > place) return;
        interruptRaw |= LcdVsync;
        if (Has(LcdMisc, 25)) cycle = 0;
        else End(at + ApbHz / ModuleClock(LcdClock));
        FrameSent?.Invoke(sent.ToArray(), Width, Height);
        sent.Clear();
    }

    void Record(uint value)
    {
        if (null == (rgb ? FrameSent : (Delegate?)Transaction)) return;
        sent.Add((byte)value);
        if (2 == BytesPerCycle) sent.Add((byte)(value >> 8));
    }

    /// <summary>Whether an LCD_ALWAYS_OUT_EN transaction has sent all up to its EOF.</summary>
    bool DataEnded() => fifo.Length <= fifoAt && (listEnded || (!Refill() && listEnded));

    /// <summary>Takes the next bytes from DMA, through the converter and LCD_8BITS_ORDER, which swaps bytes in pairs, or 16-bit words.</summary>
    bool Refill()
    {
        if (null == PullDma || (listEnded && !rgb && Has(LcdUser, 13))) return false;
        var (data, end) = PullDma(FifoBytes, !rgb && Has(LcdUser, 13));
        listEnded = end;
        if (null != lcdConverter) data = lcdConverter.Convert(data);
        int part = BytesPerCycle;
        if (Has(LcdUser, 19))
            for (int pair = 0; pair + 2 * part <= data.Length; pair += 2 * part)
                for (int n = 0; part > n; ++n) (data[pair + n], data[pair + part + n]) = (data[pair + part + n], data[pair + n]);
        (fifo, fifoAt) = (data, 0);
        return 0 < data.Length;
    }

    byte NextByte() => fifo.Length > fifoAt || Refill() ? lastByte = fifo[fifoAt++] : (byte)0;

    uint NextData()
    {
        uint value = NextByte();
        if (2 == BytesPerCycle)
        {
            uint second = NextByte();
            value = Has(LcdUser, 22) ? value << 8 | second : second << 8 | value;
        }
        return Has(LcdUser, 21) ? Reversed(value, 8 * BytesPerCycle) : value;
    }

    static uint Reversed(uint value, int bits)
    {
        uint reversed = 0;
        for (int bit = 0; bits > bit; ++bit) reversed |= (value >> bit & 1) << bits - 1 - bit;
        return reversed;
    }

    /// <summary>The cycles after which the LCD may raise an interrupt or empty its FIFO.</summary>
    int CyclesAhead()
    {
        int buffered = Math.Max(1, (fifo.Length - fifoAt) / BytesPerCycle);
        if (rgb) return Math.Min(FrameCycles - cycle, buffered);
        if (0 < hold) return Math.Max(1, Field(LcdMisc, 12, 13) + 2 - hold);
        int before = SetupCycles + CommandCycles + DummyCycles - cycle;
        if (0 < before) return before;
        int left = Field(LcdUser, 0, 13) + 1 + before;
        return Math.Max(1, Has(LcdUser, 13) ? buffered : Math.Min(left, buffered));
    }

    public override ulong? NextDeadline => !running || 0 >= PixelClock ? null
        : (ulong)Math.Max(1, Math.Ceiling((stopping ? endAt : cycleAt + (CyclesAhead() - 1) * ApbHz / PixelClock) - now));
}
