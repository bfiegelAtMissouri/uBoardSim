// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 30 (SPI Controller): 30.5.3 (the states of a transaction), 30.6
// (clock control), and 30.7 (clock phase and polarity); register fields from ESP-IDF soc/esp32s3/register/soc/spi_reg.h, the
// ESP32-C3's and C6's alike but for the bit order's.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>An SPI controller's output lines.</summary>
public enum SpiLine { Clock, Mosi, Select0, Select1, Select2, Select3, Select4, Select5 }

/// <summary>The GPIO matrix's signals of an SPI controller.</summary>
public sealed record SpiSignals(uint Clock, uint Miso, uint Mosi, uint[] Selects);

/// <summary>
/// The time a transaction takes, and its bits on the lines: chip select, then a clock with SPI_CK_IDLE_EDGE's polarity, MOSI
/// changing at the clock edge that SPI_CK_OUT_EDGE chooses and MISO sampled at the other. One data line each way: a dual or
/// quad phase takes its shorter time, and is not on the lines.
/// </summary>
public sealed partial class GpSpi
{
    const uint ClockRegister = 0x0C, UserRegister = 0x10, User1Register = 0x14, MiscRegister = 0x20, ControlRegister = 0x08, ClockGate = 0xE8;

    /// <summary>Whether a transaction takes its time; else it completes as it is started.</summary>
    public bool Timed { get; init; }

    /// <summary>SPI_CTRL's bits for the least significant bit first, writing and reading.</summary>
    public (uint Write, uint Read) LeastBitFirst { get; init; } = (3u << 25, 3u << 23);

    /// <summary>Whether something follows the lines now, so that each edge has to appear on them.</summary>
    public Func<bool>? LinesWatched { get; set; }

    /// <summary>Called with each line that changes and how many APB ticks ago it did.</summary>
    public Action<SpiLine, double>? LineChanged { get; set; }

    /// <summary>The level on MISO, or null if the signal comes from no pin.</summary>
    public Func<bool?>? MisoLine { get; set; }

    public override ClockDomain? Clock => Timed ? ClockDomain.Apb : null;

    /// <summary>Puts the lines on the GPIO matrix, by its signal numbers.</summary>
    /// <param name="apbHz">The rate of the ticks the controller counts.</param>
    internal void Connect(Gpio gpio, SpiSignals signals, double apbHz)
    {
        uint SignalOf(SpiLine line) => SpiLine.Clock == line ? signals.Clock : SpiLine.Mosi == line ? signals.Mosi : signals.Selects[line - SpiLine.Select0];
        foreach (var line in Enum.GetValues<SpiLine>())
            if (SpiLine.Select0 > line || signals.Selects.Length > line - SpiLine.Select0) gpio.ConnectSignal(SignalOf(line), () => Level(line));
        LinesWatched = () => gpio.Watched(signals.Clock) || gpio.Watched(signals.Mosi) || signals.Selects.Any(gpio.Watched);
        LineChanged = (line, age) =>
        {
            if (SpiLine.Select0 > line || signals.Selects.Length > line - SpiLine.Select0) gpio.Report(SignalOf(line), age / apbHz);
        };
        MisoLine = () => gpio.Signal((int)signals.Miso) is (_, bool level) ? level
            : null != gpio.DirectInput?.Invoke(signals.Miso) ? gpio.InputSignal(signals.Miso) : null;
    }

    Transfer? running;
    double startedAt, endsAt, halfPeriod;
    ulong ticks;
    bool onLines, selecting, clockLevel, mosiLevel;
    int nextEdge, edges;
    bool[] outgoing = [];
    bool[] samplesAt = [];
    readonly List<bool> sampledBits = [];

    static byte Reversed(byte value)
    {
        int result = 0;
        for (int i = 0; 8 > i; ++i) result |= (value >> i & 1) << (7 - i);
        return (byte)result;
    }

    /// <summary>A data byte as it goes out, its first bit the most significant.</summary>
    byte Sent(byte value) => 0 != (registers.Read(ControlRegister) & LeastBitFirst.Write) ? Reversed(value) : value;

    bool ReadsLeastBitFirst => 0 != (registers.Read(ControlRegister) & LeastBitFirst.Read);

    bool IdleHigh => 0 != (registers.Read(MiscRegister) & 1u << 29);

    /// <summary>The clock's phase: 1 when MOSI changes at the leading edge.</summary>
    bool Phase => IdleHigh != (0 != (registers.Read(UserRegister) & 1u << 9));

    /// <summary>A clock period in APB ticks: the source over (CLKDIV_PRE + 1)(CLKCNT_N + 1), or the source itself with
    /// CLK_EQU_SYSCLK. The source is the 80 MHz PLL clock or, with MST_CLK_SEL clear, the 40 MHz crystal.</summary>
    double PeriodTicks
    {
        get
        {
            uint clock = registers.Read(ClockRegister);
            double source = 0 != (registers.Read(ClockGate) & 1u << 2) ? 1 : 2;
            return 0 != (clock & 1u << 31) ? source : source * (((clock >> 18) & 0xF) + 1) * (((clock >> 12) & 0x3F) + 1);
        }
    }

    /// <summary>The data lines each way: SPI_FWRITE_QUAD and SPI_FWRITE_DUAL, SPI_FREAD_QUAD and SPI_FREAD_DUAL.</summary>
    static int Width(uint value, int quadBit, int dualBit) => 0 != (value & 1u << quadBit) ? 4 : 0 != (value & 1u << dualBit) ? 2 : 1;

    /// <summary>Starts clocking the waiting transaction.</summary>
    void StartClock()
    {
        var transfer = pending!;
        pending = null;
        if (!Timed)
        {
            Finish(transfer, null);
            return;
        }
        uint user = registers.Read(UserRegister), user1 = registers.Read(User1Register), misc = registers.Read(MiscRegister);
        int outWidth = Width(user, 13, 12), inWidth = Width(registers.Read(ControlRegister), 15, 14);
        int before = transfer.CommandBits + transfer.AddressBits + transfer.DummyBits;
        int outCycles = transfer.OutBits / outWidth, inCycles = transfer.InBits / inWidth;
        int data = transfer.FullDuplex ? Math.Max(outCycles, inCycles) : outCycles + inCycles;
        double period = PeriodTicks;
        halfPeriod = period / 2;
        // CS_SETUP and CS_HOLD keep the chip selected before the first clock and after the last.
        double setup = 0 != (user & 1u << 7) ? (((user1 >> 17) & 0x1F) + 1) * period : 0;
        double hold = 0 != (user & 1u << 6) ? ((user1 >> 22) & 0x1F) * period : 0;
        running = transfer;
        startedAt = ticks + setup;
        edges = 2 * (before + data);
        endsAt = startedAt + edges * halfPeriod + hold;
        nextEdge = 0;
        sampledBits.Clear();
        onLines = 1 == outWidth && 1 == inWidth && true == LinesWatched?.Invoke();
        if (!onLines) return;
        Lay(transfer, before, before + data);
        selecting = true;
        ReportSelect(misc);
        SetClock(IdleHigh, 0);
        if (!Phase) SetMosi(0, 0);
    }

    // The bits in the order they go: the command's low byte first, the address, and the data, from Tx, whose bytes have their
    // first bit the most significant. MOSI is high where nothing goes out.
    void Lay(Transfer transfer, int before, int cycles)
    {
        outgoing = new bool[cycles];
        Array.Fill(outgoing, true);
        samplesAt = new bool[cycles];
        int at = 0, fromByte = 0;
        void Phase(int bits)
        {
            for (int i = 0; bits > i && cycles > at; ++i, ++at)
                outgoing[at] = transfer.Tx.Count > fromByte + i / 8 && 0 != (transfer.Tx[fromByte + i / 8] >> (7 - i % 8) & 1);
            fromByte += (bits + 7) / 8;
        }
        Phase(transfer.CommandBits);
        Phase(transfer.AddressBits);
        at += transfer.DummyBits;
        Phase(transfer.OutBits);
        int first = transfer.FullDuplex ? before : before + transfer.OutBits;
        for (int i = 0; transfer.InBits > i && cycles > first + i; ++i) samplesAt[first + i] = true;
    }

    void ReportSelect(uint misc, double age = 0)
    {
        for (int n = 0; 6 > n; ++n)
            if (0 == (misc & 1u << n)) LineChanged?.Invoke(SpiLine.Select0 + n, age);
    }

    void SetClock(bool level, double age)
    {
        if (level == clockLevel) return;
        clockLevel = level;
        LineChanged?.Invoke(SpiLine.Clock, age);
    }

    void SetMosi(int cycle, double age)
    {
        if (outgoing.Length <= cycle || outgoing[cycle] == mosiLevel) return;
        mosiLevel = outgoing[cycle];
        LineChanged?.Invoke(SpiLine.Mosi, age);
    }

    /// <summary>The level of an output line. SPI_MASTER_CS_POL makes a chip select active high.</summary>
    public bool Level(SpiLine line)
    {
        if (SpiLine.Clock == line) return null != running && onLines ? clockLevel : IdleHigh;
        if (SpiLine.Mosi == line) return mosiLevel;
        uint misc = registers.Read(MiscRegister);
        int n = line - SpiLine.Select0;
        return (selecting && 0 == (misc & 1u << n)) == (0 != (misc >> 7 & 1u << n));
    }

    public override void Tick(ulong elapsed)
    {
        ticks += elapsed;
        if (running is not { } transfer) return;
        while (onLines && edges > nextEdge && startedAt + (nextEdge + 1) * halfPeriod <= ticks)
        {
            double age = ticks - (startedAt + (nextEdge + 1) * halfPeriod);
            int cycle = nextEdge / 2;
            bool leading = 0 == nextEdge % 2, changes = leading == Phase;
            if (!changes && samplesAt[cycle]) sampledBits.Add(MisoLine?.Invoke() ?? true);
            SetClock(leading != IdleHigh, age);
            if (changes) SetMosi(leading ? cycle : cycle + 1, age);
            ++nextEdge;
        }
        if (endsAt > ticks) return;
        byte[]? sampled = null;
        if (onLines && null != MisoLine?.Invoke())
        {
            sampled = new byte[transfer.RxLength];
            for (int i = 0; sampledBits.Count > i; ++i)
                if (sampledBits[i]) sampled[i / 8] |= (byte)(1 << (7 - i % 8));
        }
        // SPI_CS_KEEP_ACTIVE leaves the chip selected for the next transaction.
        if (onLines && 0 == (registers.Read(MiscRegister) & 1u << 30))
        {
            selecting = false;
            ReportSelect(registers.Read(MiscRegister), ticks - endsAt);
        }
        onLines = false;
        running = null;
        Finish(transfer, sampled);
    }

    public override ulong? NextDeadline => null == running ? null : (ulong)Math.Max(1, Math.Ceiling(endsAt - ticks));
}
