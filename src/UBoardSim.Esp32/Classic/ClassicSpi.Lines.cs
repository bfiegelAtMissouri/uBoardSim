// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, chapter 20 (SPI Controller): 20.3 (the phases), 20.4 (clock control, polarity, and
// phase), and registers 20.6 to 20.8 and 20.14; register fields from ESP-IDF v4.4.7 components/soc/esp32/include/soc/spi_reg.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic chip's transactions on their lines. Chip select falls as the transaction starts. Each clock cycle begins with the
/// change of the data, MOSI's delayed by CTRL2's MOSI_DELAY_MODE and MOSI_DELAY_NUM, and the data is taken as the cycle ends, as it was
/// MISO_DELAY_MODE and MISO_DELAY_NUM before: half a cycle in Table 20.4-1, which is the cycle's other clock edge. CK_IDLE_EDGE and
/// CK_OUT_EDGE give the clock its polarity and phase. With CS_SETUP a cycle comes between chip select and the first
/// one, and in half duplex SETUP_TIME more; with CS_HOLD, HOLD_TIME cycles come between the last and chip select's rise. In a dual
/// or quad phase, D, Q, WP, and HD carry a cycle's bits, HD or Q the first. The controller lets go of the lines it reads, and of all
/// data lines in a dummy phase, as the ESP32-S3's was measured to (tools/measurements/s3_spi).
/// </summary>
public sealed partial class ClassicSpi
{
    const uint ClockRegister = 0x18, ControlRegister = 0x08, Control2 = 0x14, Pin = 0x34;
    const uint SelectSetup = 1u << 5, SelectHold = 1u << 4, ClockOutEdge = 1u << 7, ReadsOnMosi = 1u << 16, DummyIdle = 1u << 26;
    const uint ClockIdleHigh = 1u << 29, KeepsSelected = 1u << 30, ClockOff = 1u << 5;
    const int Selects = 3, SelectPolarity = 6;

    enum PhaseKind { Out, Dummy, In, Both }

    /// <summary>A phase of a transaction: its clock cycles, its data lines, and its first bit in <see cref="sent"/>.</summary>
    readonly record struct Phase(PhaseKind Kind, int Start, int Cycles, int Width, int FirstBit);

    // Times are in APB ticks since the transaction started, when chip select falls: the first cycle begins at firstCycle and the last
    // ends at lastEnd, and the transaction ends as chip select rises at deselectAt.
    readonly List<Phase> phases = [];
    readonly List<bool> sent = [];
    double period, otherEdge, dataDelay, firstCycle, lastEnd, deselectAt;
    int cycles, nextStep;

    /// <summary>What comes in each cycle, by its time since the cycle began: edges on the lines, or the sample of the inputs, which goes
    /// before edges at the same time.</summary>
    readonly List<(double After, bool Samples)> cycleSteps = [];
    // The times after the last cycle at which delayed data still changes.
    readonly List<double> tailSteps = [];
    ulong passed;
    double? stepAt;
    bool onLines, keptSelected;
    uint lastLevels;
    // The bits the lines brought, in the order they came; null while the answer is the device's.
    bool[]? sampled;

    /// <summary>The GPIO matrix's signals of the lines, in the order of <see cref="SpiLine"/>, or none for a controller without lines.
    /// </summary>
    int[] signals = [];
    ClassicGpio? gpio;

    /// <summary>Puts the lines on the GPIO matrix's signals.</summary>
    /// <param name="signals">CLK, D, Q, WP, HD, CS0, CS1, and CS2.</param>
    /// <param name="apbHz">The APB clock's frequency.</param>
    public void Connect(ClassicGpio gpio, int[] signals, Func<double> apbHz)
    {
        (this.gpio, this.signals, this.apbHz) = (gpio, signals, apbHz);
        for (int n = 0; signals.Length > n; ++n)
        {
            var line = (SpiLine)n;
            gpio.ConnectSignal(signals[n], () => Level(line), null, () => Drives(line));
        }
        slaveListeners = [(SpiLine.Select0, SelectHeard), (SpiLine.Clock, ClockHeard), (SpiLine.Mosi, DataHeard)];
        lastLevels = Levels();
    }

    Func<double> apbHz = () => 80_000_000;

    bool Watched => null != gpio && signals.Any(gpio.Watched);

    /// <summary>The level that reaches a data line's input, or null if nothing is routed to it.</summary>
    bool? InputLevel(SpiLine line) => gpio?.SignalInput(signals[(int)line]);

    /// <summary>Lays out the phases' cycles and times.</summary>
    void LayPhases(uint user, int commandBits, int addressBits, int dummyBits, int mosiBits, int misoBits)
    {
        phases.Clear();
        cycles = 0;
        int bit = 0;
        void Add(PhaseKind kind, int bits, int width)
        {
            if (0 == bits) return;
            phases.Add(new(kind, cycles, (bits + width - 1) / width, width, bit));
            cycles += (bits + width - 1) / width;
            bit += bits;
        }
        Add(PhaseKind.Out, commandBits, 1);
        Add(PhaseKind.Out, addressBits, AddressLines(user));
        Add(PhaseKind.Dummy, dummyBits, 1);
        bool fullDuplex = 0 != (user & 1);
        if (fullDuplex && 0 < misoBits) Add(PhaseKind.Both, Math.Max(mosiBits, misoBits), 1);
        else
        {
            Add(PhaseKind.Out, mosiBits, OutputLines(user));
            Add(PhaseKind.In, misoBits, InputLines());
        }

        uint clock = ram.Read(ClockRegister), control2 = ram.Read(Control2);
        period = ClockDivider(clock);
        if (0 != (clock & 1u << 31)) otherEdge = period / 2;
        else
        {
            int count = (int)(clock >> 12 & 0x3F) + 1, high = (int)(clock >> 6 & 0x3F), low = (int)(clock & 0x3F);
            int apart = ((low - high) % count + count) % count;
            // Where both edges fall together the clock keeps the level it has as a cycle begins.
            otherEdge = 0 == apart ? period : period / count * apart;
        }
        firstCycle = 0 == (user & SelectSetup) ? 0 : (1 + (fullDuplex ? 0 : control2 & 0xF)) * period;
        lastEnd = firstCycle + cycles * period;
        deselectAt = lastEnd + (0 == (user & SelectHold) ? 0 : (control2 >> 4 & 0xF) * period);
        LaySteps(user, control2);
    }

    /// <summary>The half cycles by which a delay mode of CTRL2 (MISO_DELAY_MODE or MOSI_DELAY_MODE) delays its signal, which depend on
    /// CK_OUT_EDGE in a master and CK_I_EDGE in a slave.</summary>
    static int HalfCycles(uint mode, bool edge) => (mode & 3) switch { 0 => 0, 1 => edge ? 1 : 2, 2 => edge ? 2 : 1, _ => 2 };

    void LaySteps(uint user, uint control2)
    {
        bool outEdge = 0 != (user & ClockOutEdge);
        dataDelay = HalfCycles(control2 >> 21, outEdge) * period / 2 + (control2 >> 23 & 7);
        double sampleAfter = Math.Max(0, period - HalfCycles(control2 >> 16, outEdge) * period / 2 - (control2 >> 18 & 7));
        cycleSteps.Clear();
        cycleSteps.Add((0, false));
        if (period > otherEdge) cycleSteps.Add((otherEdge, false));
        if (dataDelay % period is var data && 0 < data && data != otherEdge) cycleSteps.Add((data, false));
        cycleSteps.Add((sampleAfter, true));
        cycleSteps.Sort((a, b) => a.After != b.After ? a.After.CompareTo(b.After) : b.Samples.CompareTo(a.Samples));
        tailSteps.Clear();
        tailSteps.Add(lastEnd);
        if (0 == dataDelay) return;
        for (int cycle = Math.Max(0, cycles - (int)(dataDelay / period) - 1); cycles >= cycle; ++cycle)
            if (firstCycle + cycle * period + dataDelay is var at && lastEnd < at && deselectAt > at) tailSteps.Add(at);
    }

    /// <summary>The transaction starts on the lines: chip select falls, before a device is asked for its answer.</summary>
    void StartOnLines()
    {
        passed = 0;
        nextStep = 0;
        sampled = null;
        // What a device answers does not reach an input that comes from inside the chip.
        bool samples = null != gpio && phases.Exists(phase => PhaseKind.In <= phase.Kind && Enumerable.Range(0, phase.Width).Any(index =>
            InputLine(phase, index) is var line && null != InputLevel(line) && (null == Device || gpio.ComesFromInside(signals[(int)line]))));
        if (samples) sampled = new bool[phases[^1].Cycles * phases[^1].Width];
        onLines = samples || Watched;
        if (onLines) TakeStepsTo(0);
    }

    /// <summary>The time the lines are asked for: a step's own while it is carried out.</summary>
    double Now => stepAt ?? passed;

    bool LeadsCycle => (0 != (ram.Read(Pin) & ClockIdleHigh)) != (0 != (ram.Read(layout.User) & ClockOutEdge));

    /// <summary>The phase that has the lines at a time: the last keeps them until the transaction ends. Null before the first cycle, and
    /// without one.</summary>
    Phase? Current(double at, out int cycle)
    {
        cycle = 0;
        if (!Running || firstCycle > at || 0 == phases.Count) return null;
        cycle = lastEnd <= at ? cycles : (int)((at - firstCycle) / period);
        for (int n = phases.Count - 1; 0 < n; --n)
            if (phases[n].Start <= cycle) return phases[n];
        return phases[0];
    }

    /// <summary>The level of an output line. CS_POL makes a chip select active high; a data line that carries no bit is high, but WP
    /// by CTRL's WP bit (21).</summary>
    bool Level(SpiLine line)
    {
        uint pin = ram.Read(Pin);
        if (SpiLine.Select0 <= line)
        {
            int n = line - SpiLine.Select0;
            bool selected = Running ? deselectAt > Now || 0 != (pin & KeepsSelected) : keptSelected;
            return (selected && 0 == (pin & 1u << n)) == (0 != (pin >> SelectPolarity & 1u << n));
        }
        if (SlaveMode) return SpiLine.Miso != line || SlaveLevel;
        var current = Current(SpiLine.Clock == line ? Now : Now - dataDelay, out int cycle);
        bool clocks = current is not null && cycles > cycle;
        if (SpiLine.Clock == line)
        {
            bool idle = 0 != (pin & ClockIdleHigh);
            if (!clocks || 0 != (pin & ClockOff) || (PhaseKind.Dummy == current!.Value.Kind && 0 != (ram.Read(layout.User) & DummyIdle))) return idle;
            return idle != (LeadsCycle != (firstCycle + cycle * period + otherEdge <= Now));
        }
        int index = line - SpiLine.Mosi;
        if (clocks && current!.Value is { Kind: PhaseKind.Out or PhaseKind.Both } sending && sending.Width > index)
        {
            int bit = BitOf(sending, cycle, index, 0 != (ram.Read(ControlRegister) & LeastBitFirstOut));
            return sent.Count <= bit || sent[bit];
        }
        return SpiLine.Protect != line || 0 != (ram.Read(ControlRegister) & 1u << 21);
    }

    /// <summary>The place in <see cref="sent"/> of the bit that a phase's data line <paramref name="index"/> carries in a cycle: the
    /// highest line has a cycle's most significant bit.</summary>
    static int BitOf(Phase phase, int cycle, int index, bool leastFirst) =>
        phase.FirstBit + (cycle - phase.Start) * phase.Width + (leastFirst ? index : phase.Width - 1 - index);

    bool Drives(SpiLine line)
    {
        if (SlaveMode) return SpiLine.Miso == line && SlaveDrives;
        if (SpiLine.Clock == line || SpiLine.Select0 <= line) return true;
        if (Current(Now - dataDelay, out _) is not { } phase) return SpiLine.Miso != line;
        uint user = ram.Read(layout.User);
        return phase.Kind switch
        {
            PhaseKind.Dummy => false,
            PhaseKind.In when 1 == phase.Width => SpiLine.Miso != line && !(0 != (user & ReadsOnMosi) && SpiLine.Mosi == line),
            PhaseKind.In => phase.Width <= line - SpiLine.Mosi,
            _ => !(0 != (user & 1) && SpiLine.Miso == line),
        };
    }

    /// <summary>The line that brings bit <paramref name="index"/> of a cycle: Q for a single line, or D with SPI_SIO.</summary>
    SpiLine InputLine(Phase phase, int index) => 1 < phase.Width ? SpiLine.Mosi + index
        : PhaseKind.In == phase.Kind && 0 != (ram.Read(layout.User) & ReadsOnMosi) ? SpiLine.Mosi : SpiLine.Miso;

    // Two bits for each line, its level and whether it is driven.
    uint Levels()
    {
        uint levels = 0;
        for (int n = 0; signals.Length > n; ++n)
            levels |= (Level((SpiLine)n) ? 1u : 0) << (2 * n) | (Drives((SpiLine)n) ? 2u : 0) << (2 * n);
        return levels;
    }

    void ReportLines(double age)
    {
        uint levels = Levels(), changed = levels ^ lastLevels;
        lastLevels = levels;
        for (int n = 0; signals.Length > n; ++n)
            if (0 != (changed >> (2 * n) & 3)) gpio!.Report(signals[n], age / apbHz());
    }

    const double JustBefore = 1.0 / 1024;

    /// <summary>The steps of the transaction: chip select, those of each cycle, those after the last, and chip select.</summary>
    int LastStep => cycles * cycleSteps.Count + tailSteps.Count + 1;

    double TimeOf(int step)
    {
        if (0 == step) return 0;
        if (LastStep == step) return deselectAt;
        var (cycle, place) = Math.DivRem(step - 1, cycleSteps.Count);
        return cycles > cycle ? firstCycle + cycle * period + cycleSteps[place].After : tailSteps[step - 1 - cycles * cycleSteps.Count];
    }

    void TakeStepsTo(double end)
    {
        for (; LastStep >= nextStep && TimeOf(nextStep) <= end; ++nextStep)
        {
            stepAt = TimeOf(nextStep);
            var (cycle, place) = Math.DivRem(nextStep - 1, cycleSteps.Count);
            if (0 < nextStep && cycles > cycle && cycleSteps[place].Samples)
            {
                // The level before any change at the same time.
                stepAt -= JustBefore;
                Sample(cycle);
            }
            else ReportLines(end - stepAt.Value);
        }
        stepAt = null;
    }

    void Sample(int cycle)
    {
        if (null == sampled || phases[^1] is not { Kind: PhaseKind.In or PhaseKind.Both } phase || phase.Start > cycle) return;
        for (int index = 0; phase.Width > index; ++index)
            sampled[BitOf(phase, cycle, index, 0 != (ram.Read(ControlRegister) & LeastBitFirstIn)) - phase.FirstBit] =
                InputLevel(InputLine(phase, index)) ?? true;
    }

    /// <summary>The transaction has ended: the lines go back to their levels and drives between transactions.</summary>
    void EndOnLines(double age)
    {
        keptSelected = 0 != (ram.Read(Pin) & KeepsSelected);
        if (onLines) ReportLines(age);
        onLines = false;
    }
}
