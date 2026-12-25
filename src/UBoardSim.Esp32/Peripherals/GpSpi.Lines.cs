// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 30 (SPI Controller): 30.5.3 (the states of a transaction), 30.6
// (clock control), and 30.7 (clock phase and polarity); register fields from ESP-IDF soc/esp32s3/register/soc/spi_reg.h, the
// ESP32-C3's and C6's alike but for the bit order's. Times, levels, and which lines are driven: tools/measurements/s3_spi, on a
// Feather ESP32-S3 TFT.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>An SPI controller's lines. Mosi, Miso, Protect, and Hold are FSPID, Q, WP, and HD: the data lines 0 to 3 of a dual or
/// quad phase.</summary>
public enum SpiLine { Clock, Mosi, Miso, Protect, Hold, Select0, Select1, Select2, Select3, Select4, Select5 }

/// <summary>The GPIO matrix's signals of an SPI controller.</summary>
public sealed record SpiSignals(uint Clock, uint Miso, uint Mosi, uint[] Selects, uint Hold, uint Protect);

/// <summary>
/// The time a transaction takes, and its bits on the lines. The clock divider's counter starts with the transaction: chip select
/// falls and each clock cycle begins as it passes CLKCNT_H, and the cycle's other clock edge comes as it passes CLKCNT_L. The
/// data changes as a cycle begins and is sampled at the other edge. CS_SETUP_TIME + 1 cycles come before the first clock and
/// CS_HOLD_TIME after the last, and the controller is busy for one more once the chip select has risen.
/// </summary>
public sealed partial class GpSpi
{
    const uint ClockRegister = 0x0C, UserRegister = 0x10, User1Register = 0x14, MiscRegister = 0x20, ControlRegister = 0x08, ClockGate = 0xE8;

    /// <summary>SPI_CTRL's D_POL, Q_POL, WP_POL, and HOLD_POL, by data line.</summary>
    static readonly int[] IdleLevelBits = [19, 18, 21, 20];

    /// <summary>Whether a transaction takes its time; else it completes as it is started.</summary>
    public bool Timed { get; init; }

    /// <summary>SPI_CTRL's bits for the least significant bit first, writing and reading.</summary>
    public (uint Write, uint Read) LeastBitFirst { get; init; } = (1u << 25, 1u << 23);

    /// <summary>SPI_CTRL's bits that swap the lines of a dual or quad phase end for end, writing and reading: the second bits of
    /// the ESP32-S3's and C6's order fields.</summary>
    public (uint Write, uint Read) LinesSwapped { get; init; } = (1u << 26, 1u << 24);

    /// <summary>Whether something follows the lines now, so that each edge has to appear on them.</summary>
    public Func<bool>? LinesWatched { get; set; }

    /// <summary>Called with each line that changes and how many APB ticks ago it did.</summary>
    public Action<SpiLine, double>? LineChanged { get; set; }

    /// <summary>The level on a data line, or null if its signal comes from no pin.</summary>
    public Func<SpiLine, bool?>? DataLine { get; set; }

    /// <summary>Whether a data line's input is a constant or a pin that the chip itself drives, rather than something outside.</summary>
    public Func<SpiLine, bool>? DrivenInside { get; set; }

    /// <summary>The source clock's period in ticks of 80 MHz, on a chip that does not choose it by MST_CLK_SEL.</summary>
    public Func<double>? SourceTicks { get; init; }

    public override ClockDomain? Clock => Timed ? ClockDomain.Apb : null;

    /// <summary>Puts the lines on the GPIO matrix, by its signal numbers.</summary>
    /// <param name="apbHz">The rate of the ticks the controller counts.</param>
    internal void Connect(Gpio gpio, SpiSignals signals, double apbHz)
    {
        uint[] numbers = [signals.Clock, signals.Mosi, signals.Miso, signals.Protect, signals.Hold, .. signals.Selects];
        for (int n = 0; numbers.Length > n; ++n)
        {
            var line = (SpiLine)n;
            gpio.ConnectSignal(numbers[n], () => Level(line), () => Drives(line));
        }
        slavePins = gpio;
        slaveInputs = [.. numbers[..6].Select(number => (int)number)];
        LinesWatched = () => numbers.Any(gpio.Watched);
        LineChanged = (line, age) =>
        {
            if (numbers.Length > (int)line) gpio.Report(numbers[(int)line], age / apbHz);
        };
        DataLine = line =>
        {
            uint signal = numbers[(int)line];
            return gpio.Signal((int)signal) is (_, bool level) ? level : null != gpio.DirectInput?.Invoke(signal) ? gpio.InputSignal(signal) : null;
        };
        DrivenInside = line => gpio.Signal((int)numbers[(int)line]) is (int pin, _) && (0 > pin || (null != gpio.DrivenLevel(pin) && null == gpio.OutsideLevel(pin)));
    }

    enum PhaseKind { Out, Dummy, In, Both }

    /// <summary>A phase of a transaction: its clock cycles, its data lines, and the first of its bytes in Transfer.Tx.</summary>
    readonly record struct Phase(PhaseKind Kind, int Start, int Cycles, int Width, int Bits, int FirstByte);

    // A transaction's times are in APB ticks. Chip select falls at selectAt, the first cycle begins at firstCycle and the last ends
    // at lastEnd, chip select rises at deselectAt, and SPI_USR clears at endsAt.
    Transfer? running;
    readonly List<Phase> phases = [];
    double selectAt, firstCycle, lastEnd, deselectAt, endsAt, period, otherEdge, sampleAfter;
    int cycles, nextStep;
    ulong ticks;
    double? stepAt;
    bool onLines, keptSelected;
    byte[] sampled = [];
    uint lastLevels;

    static byte Reversed(byte value)
    {
        int result = 0;
        for (int i = 0; 8 > i; ++i) result |= (value >> i & 1) << (7 - i);
        return (byte)result;
    }

    /// <summary>A byte as it goes out, its first bit the most significant.</summary>
    byte Sent(byte value) => 0 != (registers.Read(ControlRegister) & LeastBitFirst.Write) ? Reversed(value) : value;

    bool ReadsLeastBitFirst => 0 != (registers.Read(ControlRegister) & LeastBitFirst.Read);

    bool IdleHigh => 0 != (registers.Read(MiscRegister) & 1u << 29);

    /// <summary>The clock's phase: 1 when its leading edge begins a cycle, with the change of the data.</summary>
    bool LeadsCycle => IdleHigh != (0 != (registers.Read(UserRegister) & 1u << 9));

    /// <summary>The lines of a phase, from the bits that make it quad and dual.</summary>
    static int Width(uint value, int quadBit, int dualBit) => 0 != (value & 1u << quadBit) ? 4 : 0 != (value & 1u << dualBit) ? 2 : 1;

    /// <summary>The bit of a byte that data line <paramref name="line"/> carries in the byte's cycle <paramref name="cycle"/>.
    /// </summary>
    static int BitOf(int cycle, int line, int width, bool leastFirst, bool swapped)
    {
        int group = leastFirst ? cycle : 8 / width - 1 - cycle;
        return group * width + (swapped ? width - 1 - line : line);
    }

    /// <summary>Starts clocking the waiting transaction.</summary>
    void StartClock()
    {
        var transfer = pending!;
        pending = null;
        LayPhases(transfer);
        if (!Timed)
        {
            Finish(transfer, null);
            return;
        }
        uint user = registers.Read(UserRegister), user1 = registers.Read(User1Register), clock = registers.Read(ClockRegister);
        // The source is the 80 MHz PLL clock or, with MST_CLK_SEL clear, the 40 MHz crystal.
        double source = SourceTicks?.Invoke() ?? (0 != (registers.Read(ClockGate) & 1u << 2) ? 1 : 2), toSelect;
        if (0 != (clock & 1u << 31))
        {
            period = source;
            otherEdge = sampleAfter = toSelect = source / 2;
        }
        else
        {
            double step = source * ((clock >> 18 & 0xF) + 1);
            int count = (int)(clock >> 12 & 0x3F) + 1, high = (int)(clock >> 6 & 0x3F), low = (int)(clock & 0x3F);
            period = step * count;
            toSelect = step * (high + 1);
            // Where both edges fall together the clock keeps the level it has as a cycle begins.
            int apart = ((low - high) % count + count) % count;
            otherEdge = 0 == apart ? period : step * apart;
            sampleAfter = 0 == apart ? period / 2 : otherEdge;
        }
        running = transfer;
        selectAt = ticks + toSelect;
        firstCycle = selectAt + (0 != (user & 1u << 7) ? ((user1 >> 17 & 0x1F) + 1) * period : 0);
        lastEnd = firstCycle + cycles * period;
        deselectAt = lastEnd + (0 != (user & 1u << 6) ? (user1 >> 22 & 0x1F) * period : 0);
        endsAt = deselectAt + period;
        nextStep = 0;
        sampled = new byte[transfer.RxLength];
        // What a byte-wise Device answers does not reach an input that comes from inside the chip.
        bool samples = phases.Exists(phase => PhaseKind.In <= phase.Kind && Enumerable.Range(0, phase.Width).Any(n => null == Device ? null != DataLine?.Invoke(InputLine(phase, n)) : true == DrivenInside?.Invoke(InputLine(phase, n))));
        onLines = samples || true == LinesWatched?.Invoke();
        lastLevels = Levels();
    }

    void LayPhases(Transfer transfer)
    {
        uint user = registers.Read(UserRegister), control = registers.Read(ControlRegister);
        phases.Clear();
        cycles = 0;
        int firstByte = 0;
        void Add(PhaseKind kind, int bits, int width, bool sends)
        {
            if (0 == bits) return;
            int length = (bits + width - 1) / width;
            phases.Add(new(kind, cycles, length, width, bits, firstByte));
            cycles += length;
            if (sends) firstByte += (bits + 7) / 8;
        }
        Add(PhaseKind.Out, transfer.CommandBits, Width(control, 9, 8), true);
        Add(PhaseKind.Out, transfer.AddressBits, Width(control, 6, 5), true);
        Add(PhaseKind.Dummy, transfer.DummyBits, 1, false);
        int outWidth = Width(user, 13, 12), inWidth = Width(control, 15, 14);
        if (transfer.FullDuplex && 0 < transfer.OutBits && 0 < transfer.InBits) Add(PhaseKind.Both, transfer.OutBits, 1, true);
        else
        {
            Add(PhaseKind.Out, transfer.OutBits, outWidth, true);
            Add(PhaseKind.In, transfer.InBits, inWidth, false);
        }
    }

    /// <summary>The time the lines are asked for: a step's own while it is carried out.</summary>
    double Now => stepAt ?? ticks;

    /// <summary>The phase that has the lines now: the last keeps them until the transaction ends. Null before the first cycle, and
    /// without one.</summary>
    Phase? Current(out int cycle)
    {
        cycle = 0;
        if (null == running || firstCycle > Now || 0 == phases.Count) return null;
        cycle = lastEnd <= Now ? cycles : (int)((Now - firstCycle) / period);
        for (int n = phases.Count - 1; 0 < n; --n)
            if (phases[n].Start <= cycle) return phases[n];
        return phases[0];
    }

    /// <summary>The level of an output line. SPI_MASTER_CS_POL makes a chip select active high; a data line that carries no bit
    /// has the level of SPI_CTRL's D_POL, Q_POL, WP_POL, or HOLD_POL.</summary>
    public bool Level(SpiLine line)
    {
        if (SlaveMode) return SlaveLevel(line);
        uint misc = registers.Read(MiscRegister);
        if (SpiLine.Select0 <= line)
        {
            int n = line - SpiLine.Select0;
            bool selected = null == running ? keptSelected : (keptSelected || selectAt <= Now) && (deselectAt > Now || KeepsSelected);
            return (selected && 0 == (misc & 1u << n)) == (0 != (misc >> 7 & 1u << n));
        }
        var phase = Current(out int cycle);
        bool clocks = phase is not null && cycles > cycle;
        if (SpiLine.Clock == line)
        {
            // CK_DIS keeps the clock still, and USR_DUMMY_IDLE does in a dummy phase.
            if (!clocks || 0 != (misc & 1u << 6) || (PhaseKind.Dummy == phase!.Value.Kind && 0 != (registers.Read(UserRegister) & 1u << 26))) return IdleHigh;
            bool passed = firstCycle + cycle * period + otherEdge <= Now;
            return IdleHigh != (LeadsCycle != passed);
        }
        int index = line - SpiLine.Mosi;
        uint control = registers.Read(ControlRegister);
        if (clocks && phase!.Value is { Kind: PhaseKind.Out or PhaseKind.Both } sending && sending.Width > index)
        {
            int at = (cycle - sending.Start) * sending.Width, number = sending.FirstByte + at / 8;
            // Transfer.Tx has the first bit of a byte as the most significant; the order within a wide cycle is the register's.
            bool leastFirst = 0 != (control & LeastBitFirst.Write);
            int bit = BitOf(at % 8 / sending.Width, index, sending.Width, leastFirst, 0 != (control & LinesSwapped.Write));
            return running!.Tx.Count > number && 0 != (running.Tx[number] >> (leastFirst ? 7 - bit : bit) & 1);
        }
        return 0 != (control & 1u << IdleLevelBits[index]);
    }

    bool KeepsSelected => 0 != (registers.Read(MiscRegister) & 1u << 30);

    bool ReadsOnMosi => 0 != (registers.Read(UserRegister) & 1u << 17);

    /// <summary>Whether the controller drives a line now. Between transactions it drives all but MISO; in half duplex it drives MISO
    /// too while it sends; and it lets go of the lines it reads and, without SPI_DUMMY_OUT, of all of them in a dummy phase.</summary>
    public bool Drives(SpiLine line)
    {
        if (SlaveMode) return SlaveDrives(line);
        if (SpiLine.Clock == line || SpiLine.Select0 <= line) return true;
        if (Current(out _) is not { } phase) return SpiLine.Miso != line;
        bool fullDuplex = running!.FullDuplex;
        return phase.Kind switch
        {
            PhaseKind.Dummy => 0 != (registers.Read(ControlRegister) & 1u << 3) && !(fullDuplex && SpiLine.Miso == line),
            PhaseKind.In when 1 == phase.Width => SpiLine.Miso != line && !(ReadsOnMosi && SpiLine.Mosi == line),
            PhaseKind.In => phase.Width <= line - SpiLine.Mosi,
            _ => !(fullDuplex && SpiLine.Miso == line),
        };
    }

    /// <summary>The line that brings bit <paramref name="index"/> of a cycle: MISO for a single line, or MOSI with SPI_SIO.</summary>
    SpiLine InputLine(Phase phase, int index) => 1 < phase.Width ? SpiLine.Mosi + index : ReadsOnMosi && PhaseKind.In == phase.Kind ? SpiLine.Mosi : SpiLine.Miso;

    // Two bits for each line but the chip selects, its level and whether it is driven, and one for the selection.
    uint Levels()
    {
        uint levels = 0;
        for (var line = SpiLine.Clock; SpiLine.Hold >= line; ++line)
            levels |= (Level(line) ? 1u : 0) << (2 * (int)line) | (Drives(line) ? 2u : 0) << (2 * (int)line);
        return levels;
    }

    /// <summary>When a step of the transaction comes: chip select, two for each cycle, the end of the last, and chip select.</summary>
    double TimeOf(int step) => 0 == step ? selectAt : 2 * cycles + 2 == step ? deselectAt
        : firstCycle + (step - 1) / 2 * period + (0 == step % 2 ? sampleAfter : 0);

    void Step(int step)
    {
        double age = ticks - stepAt!.Value;
        if (0 < step && 2 * cycles >= step && 0 == step % 2) Sample(step / 2 - 1);
        uint levels = Levels(), changed = levels ^ lastLevels;
        lastLevels = levels;
        // Without a setup time chip select falls as the first cycle begins: the device is selected for that edge.
        if (0 == step && !keptSelected) ReportSelects(age);
        for (var line = SpiLine.Clock; SpiLine.Hold >= line; ++line)
            if (0 != (changed >> (2 * (int)line) & 3)) LineChanged?.Invoke(line, age);
        if (2 * cycles + 2 == step && !KeepsSelected) ReportSelects(age);
    }

    void ReportSelects(double age)
    {
        uint misc = registers.Read(MiscRegister);
        for (int n = 0; 6 > n; ++n)
            if (0 == (misc & 1u << n)) LineChanged?.Invoke(SpiLine.Select0 + n, age);
    }

    void Sample(int cycle)
    {
        foreach (var phase in phases)
        {
            if (PhaseKind.In > phase.Kind || phase.Start > cycle || phase.Start + phase.Cycles <= cycle) continue;
            uint control = registers.Read(ControlRegister);
            int at = (cycle - phase.Start) * phase.Width;
            for (int index = 0; phase.Width > index; ++index)
            {
                int bit = BitOf(at % 8 / phase.Width, index, phase.Width, ReadsLeastBitFirst, 0 != (control & LinesSwapped.Read));
                if (sampled.Length > at / 8 && (DataLine?.Invoke(InputLine(phase, index)) ?? true)) sampled[at / 8] |= (byte)(1 << bit);
            }
        }
    }

    public override void Tick(ulong elapsed)
    {
        ticks += elapsed;
        if (running is not { } transfer) return;
        for (; onLines && 2 * cycles + 2 >= nextStep && TimeOf(nextStep) <= ticks; ++nextStep)
        {
            stepAt = TimeOf(nextStep);
            Step(nextStep);
        }
        stepAt = null;
        if (endsAt > ticks) return;
        bool fromLines = onLines && phases.Exists(phase => PhaseKind.In <= phase.Kind && null != DataLine?.Invoke(InputLine(phase, 0)));
        keptSelected = KeepsSelected;
        running = null;
        if (onLines)
        {
            // The lines go back to their levels and drives between transactions.
            uint levels = Levels(), changed = levels ^ lastLevels;
            for (var line = SpiLine.Clock; SpiLine.Hold >= line; ++line)
                if (0 != (changed >> (2 * (int)line) & 3)) LineChanged?.Invoke(line, ticks - endsAt);
        }
        onLines = false;
        Finish(transfer, fromLines ? sampled : null);
    }

    public override bool KeepsDeadline => !onLines;

    public override ulong? NextDeadline => null == running ? null : (ulong)Math.Max(1, Math.Ceiling(endsAt - ticks));
}
