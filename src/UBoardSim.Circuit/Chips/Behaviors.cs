// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Chips;

public enum GateKind { And, Nand, Or, Nor, Xor, Not, Buffer }

/// <summary>A package of independent gates, each an output and its inputs.</summary>
public sealed class Gates(IReadOnlyList<(string Output, string[] Inputs, GateKind Kind)> gates) : LogicChip
{
    /// <summary>The other inputs of the gate that <paramref name="pin"/> is an input of.</summary>
    public IEnumerable<string> InputsBeside(string pin) =>
        gates.First(gate => gate.Inputs.Contains(pin)).Inputs.Where(input => pin != input);

    protected override void Update()
    {
        foreach (var (output, inputs, kind) in gates)
        {
            var levels = inputs.Select(In).ToArray();
            Out(output, kind switch
            {
                GateKind.And => levels.All(level => level),
                GateKind.Nand => !levels.All(level => level),
                GateKind.Or => levels.Any(level => level),
                GateKind.Nor => !levels.Any(level => level),
                GateKind.Xor => 1 == levels.Count(level => level) % 2,
                GateKind.Not => !levels[0],
                _ => levels[0],
            });
        }
    }
}

/// <summary>
/// D flip-flops with asynchronous set and reset (preset and clear), clocked on the rising edge: the 74LS74 (set and
/// reset active low) and the CD4013B (active high). With set and reset both active, Q and Q̄ are both high.
/// </summary>
public sealed class DFlipFlops(IReadOnlyList<(string Clock, string D, string Set, string Reset, string Q, string NotQ)> sections,
    bool activeLow) : LogicChip
{
    private readonly bool[] state = new bool[sections.Count];

    protected override void Update()
    {
        for (int i = 0; sections.Count > i; ++i)
        {
            var (clock, d, set, reset, q, notQ) = sections[i];
            bool setting = activeLow ? !In(set) : In(set), resetting = activeLow ? !In(reset) : In(reset);
            if (setting || resetting)
            {
                state[i] = setting;
                Out(q, setting);
                Out(notQ, resetting);
                continue;
            }
            if (Rose(clock))
            {
                state[i] = In(d);
            }
            Out(q, state[i]);
            Out(notQ, !state[i]);
        }
    }
}

/// <summary>
/// JK flip-flops: the 74LS73 (clear only) and 74LS112 (preset and clear), clocked on the falling edge, set and reset
/// active low; and the CD4027B, clocked on the rising edge, set and reset active high. A null set has no pin.
/// </summary>
public sealed class JkFlipFlops(IReadOnlyList<(string Clock, string J, string K, string? Set, string Reset, string Q, string NotQ)> sections,
    bool activeLow, bool risingEdge) : LogicChip
{
    private readonly bool[] state = new bool[sections.Count];

    protected override void Update()
    {
        for (int i = 0; sections.Count > i; ++i)
        {
            var (clock, j, k, set, reset, q, notQ) = sections[i];
            bool setting = null != set && (activeLow ? !In(set) : In(set));
            bool resetting = activeLow ? !In(reset) : In(reset);
            if (setting || resetting)
            {
                state[i] = setting;
                Out(q, setting);
                Out(notQ, resetting);
                continue;
            }
            if (risingEdge ? Rose(clock) : Fell(clock))
            {
                bool jHigh = In(j), kHigh = In(k);
                state[i] = jHigh && kHigh ? !state[i] : jHigh || (!kHigh && state[i]);
            }
            Out(q, state[i]);
            Out(notQ, !state[i]);
        }
    }
}

/// <summary>D registers clocked on the rising edge with a common clock and an active-low clear: the 74LS174, 74LS175
/// (with Q̄ outputs), and 74LS273.</summary>
public sealed class DRegister(string clock, string clear, IReadOnlyList<(string D, string Q, string? NotQ)> bits) : LogicChip
{
    private readonly bool[] state = new bool[bits.Count];

    protected override void Update()
    {
        bool clearing = !In(clear);
        bool clocked = !clearing && Rose(clock);
        for (int i = 0; bits.Count > i; ++i)
        {
            if (clearing)
            {
                state[i] = false;
            }
            else if (clocked)
            {
                state[i] = In(bits[i].D);
            }
            Out(bits[i].Q, state[i]);
            if (bits[i].NotQ is { } notQ)
            {
                Out(notQ, !state[i]);
            }
        }
    }
}

/// <summary>
/// The 74LS173 4-bit register: CLR (high) clears; on CLK's rising edge with G1 and G2 low the D inputs are stored;
/// with M or N high the outputs are off (high impedance) while the register keeps working.
/// </summary>
public sealed class Register173 : LogicChip
{
    private readonly bool[] state = new bool[4];

    protected override void Update()
    {
        if (In("CLR"))
        {
            Array.Clear(state);
        }
        else if (Rose("CLK") && !In("G1") && !In("G2"))
        {
            for (int i = 0; 4 > i; ++i)
            {
                state[i] = In($"{i + 1}D");
            }
        }
        bool enabled = !In("M") && !In("N");
        for (int i = 0; 4 > i; ++i)
        {
            Out($"{i + 1}Q", enabled ? state[i] : null);
        }
    }
}

/// <summary>
/// The 74LS90 decade counter: a divide-by-2 section (CKA to QA) and a divide-by-5 section (CKB to QB, QC, QD), each
/// counting on the falling edge. R0(1) and R0(2) both high reset it to 0, and R9(1) and R9(2) both high set it to 9,
/// which takes priority.
/// </summary>
public sealed class Counter90 : LogicChip
{
    private bool qa;
    private int five;

    protected override void Update()
    {
        if (In("R9(1)") && In("R9(2)"))
        {
            qa = true;
            five = 4;
        }
        else if (In("R0(1)") && In("R0(2)"))
        {
            qa = false;
            five = 0;
        }
        else
        {
            if (Fell("CKA"))
            {
                qa = !qa;
            }
            if (Fell("CKB"))
            {
                five = (five + 1) % 5;
            }
        }
        Out("QA", qa);
        Out("QB", 0 != (five & 1));
        Out("QC", 0 != (five & 2));
        Out("QD", 0 != (five & 4));
    }
}

/// <summary>
/// The CD4017B decade counter: counts on CLK's rising edge while CLK INH is low (or on CLK INH's falling edge while CLK
/// is high); RST high holds it at 0. One of Q0 to Q9 is high; CO is high for counts 0 to 4.
/// </summary>
public sealed class Counter4017 : LogicChip
{
    private int count;

    protected override void Update()
    {
        if (In("RST"))
        {
            count = 0;
        }
        else if ((Rose("CLK") && !In("CLKINH")) || (Fell("CLKINH") && In("CLK")))
        {
            count = (count + 1) % 10;
        }
        for (int i = 0; 10 > i; ++i)
        {
            Out($"Q{i}", i == count);
        }
        Out("CO", 5 > count);
    }
}

/// <summary>A ripple-carry binary counter counting on the clock's falling edge, RST high holding it at 0: the CD4020B
/// (14 stages, Q2 and Q3 not brought out) and CD4040B (12 stages).</summary>
public sealed class RippleCounter(int stages, IReadOnlyList<int> outputs) : LogicChip
{
    private int count;

    protected override void Update()
    {
        if (In("RST"))
        {
            count = 0;
        }
        else if (Fell("CLK"))
        {
            count = (count + 1) & ((1 << stages) - 1);
        }
        foreach (int stage in outputs)
        {
            Out($"Q{stage}", 0 != (count & 1 << (stage - 1)));
        }
    }
}

/// <summary>The 74LS138 3-to-8 decoder: with G1 high and ~G2A and ~G2B low, the output numbered by C, B, A is low;
/// every other output is high.</summary>
public sealed class Decoder138 : LogicChip
{
    protected override void Update()
    {
        bool enabled = In("G1") && !In("~G2A") && !In("~G2B");
        int selected = Number("A", "B", "C");
        for (int i = 0; 8 > i; ++i)
        {
            Out($"~Y{i}", !(enabled && i == selected));
        }
    }
}

/// <summary>The 74LS139 dual 2-to-4 decoder, outputs active low, each half enabled by its ~G low.</summary>
public sealed class Decoder139 : LogicChip
{
    protected override void Update()
    {
        foreach (string half in new[] { "1", "2" })
        {
            bool enabled = !In($"~{half}G");
            int selected = Number($"{half}A", $"{half}B");
            for (int i = 0; 4 > i; ++i)
            {
                Out($"~{half}Y{i}", !(enabled && i == selected));
            }
        }
    }
}

/// <summary>
/// The 74LS47 BCD-to-7-segment decoder with open-collector outputs that sink current (a low output lights a segment
/// of a common-anode display). ~BI low blanks; ~LT low lights every segment; ~RBI low blanks a 0. Inputs 10 to 15 show
/// the datasheet's symbols (15 is blank), and 6 and 9 have no tails. ~BI/~RBO is used as the blanking input only.
/// </summary>
public sealed class Decoder47 : LogicChip
{
    /// <summary>Lit segments a (bit 0) to g (bit 6) for each input value.</summary>
    private static readonly int[] Patterns =
    [
        0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7C, 0x07, 0x7F, 0x67, 0x58, 0x4C, 0x62, 0x69, 0x78, 0x00,
    ];

    protected override void Update()
    {
        int value = Number("A", "B", "C", "D");
        int lit = !In("~BI/~RBO") ? 0
            : !In("~LT") ? 0x7F
            : !In("~RBI") && 0 == value ? 0
            : Patterns[value];
        string segments = "abcdefg";
        for (int i = 0; 7 > i; ++i)
        {
            // Low lights the segment; an open collector off is released.
            Out(segments[i].ToString(), 0 == (lit & 1 << i));
        }
    }
}

/// <summary>The 74LS151 8-to-1 selector: Y is the data input numbered by C, B, A and W its complement; ~G high forces
/// Y low.</summary>
public sealed class Selector151 : LogicChip
{
    protected override void Update()
    {
        bool y = !In("~G") && In($"D{Number("A", "B", "C")}");
        Out("Y", y);
        Out("W", !y);
    }
}

/// <summary>The 74LS157 and 74LS257 quad 2-to-1 selectors: S low selects A, high selects B. With ~G high the 157's
/// outputs are low and the 257's are off (high impedance).</summary>
public sealed class Selector157(bool threeState) : LogicChip
{
    protected override void Update()
    {
        bool enabled = !In("~G");
        bool selectB = In("S");
        for (int i = 1; 4 >= i; ++i)
        {
            Out($"{i}Y", enabled ? In(selectB ? $"{i}B" : $"{i}A") : threeState ? null : false);
        }
    }
}

/// <summary>The 74LS85 4-bit magnitude comparator with cascade inputs, as its function table gives.</summary>
public sealed class Comparator85 : LogicChip
{
    protected override void Update()
    {
        int a = Number("A0", "A1", "A2", "A3"), b = Number("B0", "B1", "B2", "B3");
        bool greater, less, equal;
        if (a != b)
        {
            (greater, less, equal) = (a > b, a < b, false);
        }
        else if (In("IA=B"))
        {
            (greater, less, equal) = (false, false, true);
        }
        else
        {
            (greater, less, equal) = (!In("IA<B"), !In("IA>B"), false);
        }
        Out("OA>B", greater);
        Out("OA<B", less);
        Out("OA=B", equal);
    }
}

/// <summary>Three-state buffers, each with its own or a shared active-low enable: the 74LS125, 74LS240 (inverting),
/// and 74LS244.</summary>
public sealed class Buffers(IReadOnlyList<(string Input, string Output, string Enable)> buffers, bool inverting) : LogicChip
{
    protected override void Update()
    {
        foreach (var (input, output, enable) in buffers)
        {
            Out(output, In(enable) ? null : In(input) != inverting);
        }
    }
}

/// <summary>The 74LS245 bus transceiver: with ~G low, DIR high drives B from A and DIR low drives A from B; with ~G high
/// both sides are off.</summary>
public sealed class Transceiver245 : LogicChip
{
    protected override void Update()
    {
        bool enabled = !In("~G"), aToB = In("DIR");
        for (int i = 1; 8 >= i; ++i)
        {
            string a = $"A{i}", b = $"B{i}";
            if (!enabled)
            {
                Out(a, null);
                Out(b, null);
            }
            else if (aToB)
            {
                Out(a, null);
                Out(b, In(a));
            }
            else
            {
                Out(b, null);
                Out(a, In(b));
            }
        }
    }
}

/// <summary>Analog switches: the CD4066B's four, each closed while its control input is high.</summary>
public sealed class QuadSwitch(IReadOnlyList<string> controls) : LogicChip
{
    protected override void Update()
    {
        for (int i = 0; controls.Count > i; ++i)
        {
            Switch(i, In(controls[i]));
        }
    }
}

/// <summary>
/// The CD4051B (one 8-channel multiplexer: COM to the channel numbered by C, B, A) and the CD4053B (three 2-channel
/// switches, each common to its X channel while its select input is low, to Y while high). INH high opens every
/// switch.
/// </summary>
public sealed class AnalogMultiplexer(IReadOnlyList<(int Switch, Func<AnalogMultiplexer, bool> Closed)> switches) : LogicChip
{
    public bool Input(string pin) => In(pin);

    public int Select(params string[] pins) => Number(pins);

    protected override void Update()
    {
        foreach (var (index, closed) in switches)
        {
            Switch(index, closed(this));
        }
    }
}

/// <summary>
/// The 74LS75 4-bit latch: while an enable (1C2C for latches 1 and 2, 3C4C for 3 and 4) is high, its latches' Q
/// outputs follow their D inputs; when it goes low, they keep the last level. Each latch also has a Q̄ output.
/// </summary>
public sealed class Latch75 : LogicChip
{
    private readonly bool[] state = new bool[4];

    protected override void Update()
    {
        for (int i = 0; 4 > i; ++i)
        {
            if (In(2 > i ? "1C2C" : "3C4C"))
            {
                state[i] = In($"{i + 1}D");
            }
            Out($"{i + 1}Q", state[i]);
            Out($"~{i + 1}Q", !state[i]);
        }
    }
}

/// <summary>
/// The CD4029B presettable up/down counter: PRESET ENABLE high loads JAM1 to JAM4 at once; otherwise the count
/// advances on CLOCK's rising edge while CARRY IN is low, up while UP/DOWN is high and down while it is low, in
/// binary (0 to 15) while BINARY/DECADE is high and in decades (0 to 9) while it is low. CARRY OUT goes low at the
/// last count (15 or 9 counting up, 0 counting down) while CARRY IN is low. A decade count preset to 10 to 15 counts
/// on as a binary count until it reaches 0 or 9; the datasheet's sequence for those states is not modeled.
/// </summary>
public sealed class Counter4029 : LogicChip
{
    private int count;

    protected override void Update()
    {
        bool up = In("UP/~DOWN"), binary = In("BIN/~DEC");
        int last = binary ? 15 : 9;
        if (In("PE"))
        {
            count = Number("JAM1", "JAM2", "JAM3", "JAM4");
        }
        else if (Rose("CLK") && !In("~CI"))
        {
            count = up
                ? (last == count ? 0 : (count + 1) & 15)
                : (0 == count ? last : count - 1);
        }
        for (int i = 0; 4 > i; ++i)
        {
            Out($"Q{i + 1}", 0 != (count & (1 << i)));
        }
        Out("~CO", !(!In("~CI") && (up ? last == count : 0 == count)));
    }
}

/// <summary>
/// The CD4015B's two 4-stage shift registers, A and B: on a rising edge of its clock, a register's Q1 takes its data
/// input and each later stage takes the one before it; its reset high clears it and holds it clear.
/// </summary>
public sealed class ShiftRegister4015 : LogicChip
{
    private readonly int[] stages = new int[2];

    protected override void Update()
    {
        for (int register = 0; 2 > register; ++register)
        {
            char name = "AB"[register];
            if (In($"RST{name}"))
            {
                stages[register] = 0;
            }
            else if (Rose($"CLK{name}"))
            {
                stages[register] = (stages[register] << 1 | (In($"D{name}") ? 1 : 0)) & 0xF;
            }
            for (int stage = 0; 4 > stage; ++stage)
            {
                Out($"Q{stage + 1}{name}", 0 != (stages[register] >> stage & 1));
            }
        }
    }
}

/// <summary>
/// The CD4511B BCD to 7-segment latch, decoder, and driver: LT low lights every segment; otherwise BL low blanks the
/// display. With LE low the latch passes the BCD code through; with LE high it holds the code it had. Codes 10 to 15
/// are blank, and 6 is shown without segment a and 9 without segment d.
/// </summary>
public sealed class Decoder4511 : LogicChip
{
    /// <summary>Segments a (bit 0) to g (bit 6) for BCD 0 to 9.</summary>
    private static readonly byte[] DigitSegments = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7C, 0x07, 0x7F, 0x67];

    private int code;

    protected override void Update()
    {
        if (!In("LE"))
        {
            code = Number("A", "B", "C", "D");
        }
        int segments = !In("LT") ? 0x7F : !In("BL") || 9 < code ? 0 : DigitSegments[code];
        for (int segment = 0; 7 > segment; ++segment)
        {
            Out("abcdefg"[segment].ToString(), 0 != (segments >> segment & 1));
        }
    }
}

/// <summary>
/// The CD4543B BCD to 7-segment latch, decoder, and driver: with LD high the latch passes the BCD code through; with
/// LD low it holds the code it had. BI high blanks the display, as do codes 10 to 15. 6 is shown with segment a and 9
/// with segment d. PH high complements every output (for a common-anode display, or the square wave of a liquid-crystal
/// display's backplane).
/// </summary>
public sealed class Decoder4543 : LogicChip
{
    /// <summary>Segments a (bit 0) to g (bit 6) for BCD 0 to 9.</summary>
    private static readonly byte[] DigitSegments =
    [
        0b0111111, // 0: a b c d e f
        0b0000110, // 1: b c
        0b1011011, // 2: a b d e g
        0b1001111, // 3: a b c d g
        0b1100110, // 4: b c f g
        0b1101101, // 5: a c d f g
        0b1111101, // 6: a c d e f g
        0b0000111, // 7: a b c
        0b1111111, // 8: all
        0b1101111, // 9: a b c d f g
    ];

    private static readonly string[] SegmentPins = ["a", "b", "c", "d", "e", "f", "g"];

    private int code;

    protected override void Update()
    {
        if (In("LD"))
        {
            code = Number("A", "B", "C", "D");
        }
        int segments = In("BI") || 9 < code ? 0 : DigitSegments[code];
        bool complement = In("PH");
        for (int segment = 0; 7 > segment; ++segment)
        {
            Out(SegmentPins[segment], complement != (0 != (segments & (1 << segment))));
        }
    }
}

/// <summary>
/// The 74HC595 (and the NLSF595, with its own pin names): an 8-bit shift register that takes the serial input on the
/// shift clock's rising edge (QA's stage first) and is cleared while its clear input is low, and an 8-bit storage
/// register that takes the shift register on the storage clock's rising edge. The outputs QA to QH are the storage
/// register while output enable is low, else off (high impedance; an open-drain output off); the serial output is the
/// last shift stage, whatever output enable is.
/// </summary>
public sealed class ShiftLatch595(string serial, string shiftClock, string clear, string storageClock, string enable,
    string serialOut) : LogicChip
{
    private static readonly string[] Outputs = ["QA", "QB", "QC", "QD", "QE", "QF", "QG", "QH"];
    private int shift, storage;

    public int Storage => storage;

    protected override void Update()
    {
        bool shifting = Rose(shiftClock), storing = Rose(storageClock);
        int before = shift;
        if (!In(clear))
        {
            shift = 0;
        }
        else if (shifting)
        {
            shift = ((shift << 1) | (In(serial) ? 1 : 0)) & 0xFF;
        }
        // Both clocks rising together: the storage register takes the shift register as it was (datasheet note).
        if (storing)
        {
            storage = shifting ? before : shift;
        }
        bool enabled = !In(enable);
        for (int i = 0; 8 > i; ++i)
        {
            Out(Outputs[i], enabled ? 0 != (storage & (1 << i)) : null);
        }
        Out(serialOut, 0 != (shift & 0x80));
    }
}

/// <summary>
/// The 74HC165: while SH/~LD is low, A to H load the register at once (H the stage at QH); while it is high, a rising
/// edge of CLK with CLK INH low (or of CLK INH with CLK low: the two are ORed) shifts toward QH, SER entering A's
/// stage. QH is the last stage and ~QH its complement.
/// </summary>
public sealed class ParallelLoad165 : LogicChip
{
    private static readonly string[] Inputs = ["A", "B", "C", "D", "E", "F", "G", "H"];
    private int stages;
    private bool lastClock;

    protected override void Update()
    {
        bool clock = In("CLK") || In("CLK INH");
        if (!In("SH/~LD"))
        {
            stages = 0;
            for (int i = 0; 8 > i; ++i)
            {
                stages |= In(Inputs[i]) ? 0x80 >> i : 0;
            }
        }
        else if (clock && !lastClock)
        {
            stages = (stages >> 1) | (In("SER") ? 0x80 : 0);
        }
        lastClock = clock;
        Out("QH", 0 != (stages & 1));
        Out("~QH", 0 == (stages & 1));
    }
}
