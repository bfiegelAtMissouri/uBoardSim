// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

[Flags]
public enum Hc11Ccr : byte { C = 0x01, V = 0x02, Z = 0x04, N = 0x08, I = 0x10, H = 0x20, X = 0x40, S = 0x80 }

public enum Hc11StepOutcome { Executed, Stopped, Waiting }

/// <summary>Information about the instruction a call to <see cref="Hc11Cpu.Step"/> executed.</summary>
public readonly record struct Hc11StepInfo(Hc11StepOutcome Outcome, ushort Address, Hc11Opcode? Instruction, int Cycles, string? Interrupt);

/// <summary>
/// 68HC11 CPU core. Opcode decoding, instruction lengths, and cycle counts come from <see cref="OpcodeTable"/>,
/// which is generated from the Freescale M68HC11E Programming Reference Guide.
/// </summary>
public sealed partial class Hc11Cpu
{
    public const ushort VectorIllegalOpcode = 0xFFF8, VectorSwi = 0xFFF6, VectorIrq = 0xFFF2, VectorXirq = 0xFFF4, VectorReset = 0xFFFE;

    /// <summary>
    /// True in the 68HC11's special bootstrap mode (Wookie's Rug Warrior Bootstrap mode), where the vectors are read
    /// from $BFC0-$BFFF instead of $FFC0-$FFFF (M68HC11 Reference Manual, section 3, bootstrap mode).
    /// </summary>
    public bool BootstrapVectors { get; set; }

    /// <summary>Where the CPU reads a vector: $FFxx normally, $BFxx in bootstrap mode.</summary>
    public ushort VectorAddress(ushort vector) => BootstrapVectors ? (ushort)(vector - 0x4000) : vector;

    private static readonly Hc11Mnemonic[] mnemonicOf = BuildMnemonicMap();

    public byte A, B, CCR;
    public ushort X, Y, SP, PC;
    /// <summary>The E-clock cycles since reset. Settable, so that a simulator can step back.</summary>
    public ulong Cycles { get; set; }

    /// <summary>The cycles of the instruction being executed (0 between instructions), so a TCNT read counts them.</summary>
    public int InstructionCycles { get; private set; }

    /// <summary>IRQ pin pulled low (level-sensitive, as in Wookie's IRQ button).</summary>
    public bool IrqAsserted;

    /// <summary>Interrupt requests from on-chip sources that share the IRQ vector (for example STAF with STAI set).</summary>
    public Func<bool>? InternalIrq { get; set; }

    /// <summary>
    /// The highest-priority on-chip interrupt with its own vector (the timer), or null. These rank below IRQ.
    /// </summary>
    public Func<(ushort Vector, string Name)?>? InternalInterrupt { get; set; }

    /// <summary>True if any IRQ source is requesting an interrupt (the pin or an on-chip source).</summary>
    public bool IrqPending => IrqAsserted || (InternalIrq?.Invoke() ?? false);

    /// <summary>XIRQ pin pulled low.</summary>
    public bool XirqAsserted;

    /// <summary>Registers are stacked by WAI and the CPU is waiting for an interrupt.</summary>
    public bool Waiting;

    /// <summary>Follow the Motorola documents (the default) or Wookie 2.3.6 where they disagree (tools/measurements/wookie/WookieQuirks.md).</summary>
    public Hc11Behavior Behavior { get; set; } = Hc11Behavior.Specification;

    private bool WookieMode => Hc11Behavior.Wookie == Behavior;

    /// <summary>
    /// True (the default, as in Wookie): STOP ends the program whatever the S bit, and reset leaves S clear. False: as
    /// on the chip, reset sets S and STOP does nothing while S is set; it halts once the program clears S. Takes effect
    /// for the reset at the next <see cref="Reset"/>.
    /// </summary>
    public bool StopEndsProgram { get; set; } = true;

    public IHc11Bus Bus { get; set; }

    /// <summary>What a simulator learns besides memory accesses, for its run-time checks: stack use and the illegal
    /// opcode trap's vector; null for none.</summary>
    public IHc11ExecutionObserver? Observer { get; set; }

    /// <summary>What the last <see cref="Step"/> did: the instruction or interrupt, its address, and its outcome.</summary>
    public Hc11StepInfo StepResult { get; private set; }

    public Hc11Cpu(IHc11Bus bus)
    {
        Bus = bus;
        Reset();
    }

    public ushort D
    {
        get => (ushort)((A << 8) | B);
        set { A = (byte)(value >> 8); B = (byte)value; }
    }

    /// <summary>
    /// Register state after reset: X and I set and the other registers cleared. With <see cref="StopEndsProgram"/>
    /// (the default), S is clear as in Wookie 2.3.6 (CCR = $50); without it, S is set as on the chip (CCR = $D0).
    /// </summary>
    public void Reset()
    {
        A = B = 0;
        X = Y = SP = PC = 0;
        CCR = (byte)(Hc11Ccr.X | Hc11Ccr.I | (StopEndsProgram ? 0 : Hc11Ccr.S));
        Cycles = 0;
        Waiting = false;
    }

    public bool Flag(Hc11Ccr f) => 0 != (CCR & (byte)f);

    public void SetFlag(Hc11Ccr f, bool on)
    {
        if (on) CCR |= (byte)f; else CCR &= (byte)~f;
    }

    // ------------------------------------------------------------------ step

    /// <summary>Runs one instruction, takes an interrupt, or waits one E cycle in WAI, and returns the E cycles that
    /// took; <see cref="StepResult"/> says which.</summary>
    public int Step()
    {
        ulong before = Cycles;
        StepResult = StepOnce();
        return (int)(Cycles - before);
    }

    private Hc11StepInfo StepOnce()
    {
        // Interrupts are recognized between instructions.
        if (XirqAsserted && !Flag(Hc11Ccr.X)) return TakeInterrupt(VectorXirq, "XIRQ", setX: true);
        if (!Flag(Hc11Ccr.I))
        {
            if (IrqPending) return TakeInterrupt(VectorIrq, "IRQ", setX: false);
            if (InternalInterrupt?.Invoke() is { } source) return TakeInterrupt(source.Vector, source.Name, setX: false);
        }
        if (Waiting)
        {
            // The E clock keeps running during WAI, so the timer can wake the CPU.
            Cycles += 1;
            return new Hc11StepInfo(Hc11StepOutcome.Waiting, PC, null, 0, null);
        }

        ushort start = PC;
        byte pre = 0, op;
        try
        {
            byte first = Bus.Fetch8(PC);
            op = first;
            if (Hc11OpcodeTable.IsPrebyte(first))
            {
                pre = first;
                op = Bus.Fetch8((ushort)(PC + 1));
            }
        }
        catch (Hc11BusException ex) when (ex.IllegalOpcode)
        {
            return IllegalOpcodeTrap(start, ex);
        }
        var info = Hc11OpcodeTable.Decode(pre, op);
        if (null == info)
        {
            // An unknown opcode after a prebyte is illegal too; report the address of the first byte.
            return IllegalOpcodeTrap(start, new Hc11BusException($"Illegal opcode fetched at {start:x}", start, illegalOpcode: true));
        }
        PC = (ushort)(PC + (0 != pre ? 2 : 1));

        int cycles = CyclesOf(info);
        InstructionCycles = cycles;
        var outcome = Execute(info, start);
        InstructionCycles = 0;
        Cycles += (ulong)cycles;
        return new Hc11StepInfo(outcome, start, info, cycles, null);
    }

    /// <summary>
    /// The illegal opcode trap (M68HC11 Reference Manual, section 5.6.2): a non-maskable interrupt through the vector
    /// at $FFF8,FFF9 that stacks the registers, with the address of the illegal opcode's first byte as the return
    /// address, and sets I. If the program never set the vector, the trap would jump to an arbitrary address, so the
    /// simulation stops with the error instead (as Wookie does) and leaves the CPU unchanged.
    /// </summary>
    private Hc11StepInfo IllegalOpcodeTrap(ushort start, Hc11BusException error)
    {
        if (false == Observer?.TrapVectorSet(VectorAddress(VectorIllegalOpcode))) throw error;
        PC = start;
        Observer?.StackInstruction(start);
        StackAll();
        SetFlag(Hc11Ccr.I, true);
        PC = Read16(VectorAddress(VectorIllegalOpcode));
        Cycles += (ulong)14;
        return new Hc11StepInfo(Hc11StepOutcome.Executed, start, null, 14, "Illegal opcode trap");
    }

    private Hc11StepInfo TakeInterrupt(ushort vector, string name, bool setX)
    {
        ushort at = PC;
        bool wasWaiting = Waiting;
        if (!Waiting)
        {
            Observer?.StackInstruction(PC);
            StackAll();
        }
        Waiting = false;
        SetFlag(Hc11Ccr.I, true);
        if (setX) SetFlag(Hc11Ccr.X, true);
        PC = Read16(VectorAddress(vector));
        // Motorola: 12 E cycles to stack the registers and fetch the vector. Wookie 2.3.6 (measured with TCNT,
        // tests/Hc11Quirks/W15): 11 cycles, and 2 cycles to leave WAI, whose registers are already stacked.
        int cycles = WookieMode ? (wasWaiting ? 2 : 11) : 12;
        Cycles += (ulong)cycles;
        return new Hc11StepInfo(Hc11StepOutcome.Executed, at, null, cycles, name);
    }

    // ------------------------------------------------------------------ cycle counts

    /// <summary>The E-clock cycles of an instruction: the reference guide's count, or Wookie's where it differs.</summary>
    public int CyclesOf(Hc11Opcode info) => WookieMode ? WookieCycles(info) : info.Cycles;

    /// <summary>The E-clock cycles Wookie 2.3.6 counts for an instruction (the guide's count for most).</summary>
    public static int WookieCycles(Hc11Opcode info) =>
        WookieCycleChange.TryGetValue((info.Mnemonic, info.Mode), out int change) ? info.Cycles + change : info.Cycles;

    /// <summary>
    /// Instructions whose cycle count in Wookie 2.3.6 differs from the M68HC11ERG table, with the difference.
    /// Measured in Wookie by reading TCNT before and after each instruction for every instruction and addressing mode
    /// (tests/Hc11Golden/cpu); tools/measurements/wookie/WookieQuirks.md lists them.
    /// </summary>
    private static readonly Dictionary<(string, Hc11AddressingMode), int> WookieCycleChange = new()
    {
        [("ASLD", Hc11AddressingMode.Inherent)] = -1, [("LSLD", Hc11AddressingMode.Inherent)] = -1,
        [("BCLR", Hc11AddressingMode.Direct)] = -3,
        [("BSET", Hc11AddressingMode.Direct)] = -1,
        [("CPD", Hc11AddressingMode.Direct)] = -1,
        [("CPX", Hc11AddressingMode.Immediate)] = -1, [("CPX", Hc11AddressingMode.Direct)] = -1, [("CPX", Hc11AddressingMode.Extended)] = -1,
        [("CPX", Hc11AddressingMode.IndexedX)] = -1, [("CPX", Hc11AddressingMode.IndexedY)] = -1,
        [("CPY", Hc11AddressingMode.Immediate)] = -1, [("CPY", Hc11AddressingMode.Direct)] = -1, [("CPY", Hc11AddressingMode.Extended)] = -1,
        [("CPY", Hc11AddressingMode.IndexedX)] = -1, [("CPY", Hc11AddressingMode.IndexedY)] = -1,
        [("MUL", Hc11AddressingMode.Inherent)] = +1,
        [("SBCA", Hc11AddressingMode.Direct)] = -1, [("SBCB", Hc11AddressingMode.Direct)] = -1,
        [("TST", Hc11AddressingMode.IndexedY)] = -1,
    };

    // ------------------------------------------------------------------ memory helpers

    private byte Fetch8() => Bus.Fetch8(PC++);

    private ushort Fetch16()
    {
        byte hi = Bus.Fetch8(PC++);
        byte lo = Bus.Fetch8(PC++);
        return (ushort)((hi << 8) | lo);
    }

    /// <summary>
    /// Added to the cycle count while a byte is read, so a timer register read sees the right moment. Wookie 2.3.6
    /// reads the high byte of a 16-bit operand one E cycle before the low byte, so LDD TCNT gives a value $100 too
    /// low whenever the low byte has just rolled over to $00 (tools/measurements/wookie/WookieQuirks.md). The Motorola 68HC11 latches both
    /// bytes of TCNT together for a 16-bit read.
    /// </summary>
    public int ReadCycleAdjust { get; private set; }

    private ushort Read16(ushort addr)
    {
        if (WookieMode) ReadCycleAdjust = -1;
        byte hi;
        try { hi = Bus.Read8(addr); }
        finally { ReadCycleAdjust = 0; }
        return (ushort)((hi << 8) | Bus.Read8((ushort)(addr + 1)));
    }

    private void Write16(ushort addr, ushort v)
    {
        Bus.Write8(addr, (byte)(v >> 8));
        Bus.Write8((ushort)(addr + 1), (byte)v);
    }

    private void Push8(byte v, string tag)
    {
        Observer?.Pushing(SP, tag);
        Bus.Write8(SP, v);
        --SP;
    }

    /// <summary>Pushes low byte first, so the high byte ends up at the lower address (big-endian on the stack).</summary>
    private void Push16(ushort v, string tagHigh, string tagLow)
    {
        Push8((byte)v, tagLow);
        Push8((byte)(v >> 8), tagHigh);
    }

    private byte Pull8()
    {
        ++SP;
        Observer?.Pulling(SP);
        return Bus.Read8(SP);
    }

    private ushort Pull16()
    {
        byte hi = Pull8();
        byte lo = Pull8();
        return (ushort)((hi << 8) | lo);
    }

    private void StackAll()
    {
        Push16(PC, "RetH", "RetL");
        Push16(Y, "YH", "YL");
        Push16(X, "XH", "XL");
        Push8(A, "A");
        Push8(B, "B");
        Push8(CCR, "CCR");
    }
}
