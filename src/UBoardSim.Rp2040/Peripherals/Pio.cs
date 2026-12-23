// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, chapter 3 (PIO); RP2350 Datasheet, chapter 11 (PIO).

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// A PIO block: 32 instructions of shared memory, four state machines with their clock dividers, FIFOs (4 deep each
/// way, or 8 one way when joined), shift registers with autopush and autopull, scratch registers, side-set, and the 8
/// shared IRQ flags, driving and reading the GPIOs whose function selects this block. All nine instructions are
/// executed with their delays, stalls, and wrap; on the RP2350 also its additions (MOV to PINDIRS, WAIT JMPPIN, IRQ
/// PREV and NEXT, MOV between ISR or OSR and the RX FIFO's storage, the STATUS IRQ source, IN_COUNT, GPIOBASE, and the
/// RXF_PUTGET registers). The state machines step together one cycle of clk_sys at a time. Each input passes through
/// a 2-flip-flop synchronizer, so an instruction reads the level the pin had 2 cycles before, unless the pin's bit in
/// INPUT_SYNC_BYPASS is set (bit n for the block's pin n, GPIO n + GPIOBASE). An output changed in a cycle is seen by
/// the other state machines in the next (2 cycles later through the synchronizer), and the GPIOs see it at once
/// (reported as it happens when something watches every change, otherwise at the end of the step). Higher-numbered
/// state machines win when two write the same pin in one cycle.
/// </summary>
public sealed class Pio : IRpDevice, IRpReadEffects
{
    public bool ReadHasEffects(uint offset) => 0x20 <= offset && 0x30 > offset;

    public const int StateMachines = 4;
    readonly bool rp2350;
    readonly IPinBank pins;
    readonly ushort[] memory = new ushort[32];
    readonly StateMachine[] machines;
    uint enabled, flags, inputSyncBypass, gpioBase;
    readonly uint[] interruptEnable = new uint[2], interruptForce = new uint[2];
    uint fifoDebug;
    uint pinValues, pinDirections;
    bool pinsChanged;
    uint changedPins, unrecordedPins;

    /// <summary>The clk_sys cycle being run (counted since power-on), and the cycle the next step starts at when its
    /// caller gives none.</summary>
    ulong now, nextCycle;

    /// <summary>The block's number (0 to 2), whose GPIO function is 6 + the number.</summary>
    public int Index { get; }

    /// <summary>The GPIO function that selects this block.</summary>
    public uint Function => 6 + (uint)Index;

    /// <summary>The DREQ number of state machine 0's TX FIFO; its RX FIFO's is 4 more.</summary>
    public int FirstDreq { get; }

    /// <summary>The blocks before and after this one, for IRQ PREV and NEXT (RP2350).</summary>
    public Pio? Previous { get; set; }

    public Pio? Next { get; set; }

    // Whether the Non-secure state may use the block, and the GPIOs the block can read.
    bool nonSecure;
    ulong readablePins = ulong.MaxValue;

    /// <summary>Takes the RP2350's permissions: a block that the Non-secure state may use reads the Secure state's GPIOs as 0,
    /// and works together only with blocks that the Non-secure state may use too (datasheet section 10.6.2.2).</summary>
    public void SetSecurity(bool nonSecureMayUse, ulong nonSecurePins)
    {
        nonSecure = nonSecureMayUse;
        readablePins = nonSecureMayUse ? nonSecurePins : ulong.MaxValue;
    }

    /// <summary>A neighbor that this block can work together with, or null.</summary>
    Pio? Partner(Pio? neighbor) => null != neighbor && nonSecure == neighbor.nonSecure ? neighbor : null;

    public Pio(int index, IPinBank pins, bool rp2350)
    {
        Index = index;
        this.pins = pins;
        this.rp2350 = rp2350;
        FirstDreq = 8 * index;
        machines = new StateMachine[StateMachines];
        for (int sm = 0; StateMachines > sm; ++sm) machines[sm] = new StateMachine(this, sm);
    }

    /// <summary>The output of a pin with this block's function.</summary>
    public (bool Output, bool Enable)? Output(int pin)
    {
        int local = pin - (int)gpioBase;
        if (0 > local || 32 <= local) return (false, false);
        uint bit = 1u << local;
        return (0 != (pinValues & bit), 0 != (pinDirections & bit));
    }

    public bool TransmitDreqReady(int sm) => !machines[sm].TxFull;
    public bool ReceiveDreqReady(int sm) => !machines[sm].RxEmpty;

    /// <summary>Whether any state machine is enabled.</summary>
    public bool Active => 0 != enabled;

    uint RawInterrupts
    {
        get
        {
            uint value = 0;
            for (int sm = 0; StateMachines > sm; ++sm)
            {
                if (!machines[sm].RxEmpty) value |= 1u << sm;
                if (!machines[sm].TxFull) value |= 0x10u << sm;
            }
            return value | ((flags & (rp2350 ? 0xFFu : 0xFu)) << 8);
        }
    }

    public bool Interrupt(int line) =>
        0 != interruptEnable[line] && 0 != ((RawInterrupts | interruptForce[line]) & interruptEnable[line]);

    /// <summary>Runs the enabled state machines for <paramref name="systemCycles"/> cycles of clk_sys, starting at cycle
    /// <paramref name="firstCycle"/> (counted since power-on), or where the last step ended. Pin changes are reported
    /// as they happen, each with its cycle.</summary>
    public void Tick(ulong systemCycles, ulong? firstCycle = null)
    {
        ulong start = firstCycle ?? nextCycle;
        nextCycle = start + systemCycles;
        if (0 == enabled) return;
        Run(systemCycles, start);
    }

    void Run(ulong systemCycles, ulong firstCycle)
    {
        uint watched = (uint)(pins.WatchedPins >> (int)gpioBase);
        for (ulong cycle = 0; systemCycles > cycle; ++cycle)
        {
            // Skip the cycles in which every enabled machine only counts down a delay or waits for its divider.
            // A sticky output can be asserted again in any of them.
            bool sticky = false;
            for (int sm = 0; StateMachines > sm; ++sm)
                if (0 != (enabled & (1u << sm)) && machines[sm].Sticky) sticky = true;
            ulong skip = sticky ? 0 : systemCycles - cycle;
            for (int sm = 0; StateMachines > sm && 0 < skip; ++sm)
                if (0 != (enabled & (1u << sm))) skip = Math.Min(skip, machines[sm].IdleCycles);
            if (0 < skip)
            {
                for (int sm = 0; StateMachines > sm; ++sm)
                    if (0 != (enabled & (1u << sm))) machines[sm].Advance(skip);
                cycle += skip - 1;
                continue;
            }
            bool anyRan = false;
            now = firstCycle + cycle;
            pins.CycleCount = now;
            for (int sm = 0; StateMachines > sm; ++sm)
            {
                if (0 == (enabled & (1u << sm))) continue;
                machines[sm].AssertStickyOutputs();
                if (machines[sm].Clock()) anyRan = true;
            }
            if (0 != unrecordedPins)
            {
                // The new outputs reach the inputs in the next cycle.
                pins.CycleCount = now + 1;
                pins.RecordInputs((ulong)unrecordedPins << (int)gpioBase);
                unrecordedPins = 0;
                pins.CycleCount = now;
            }
            if (pinsChanged && 0 != (changedPins & watched)) ReportPins();
            if (!anyRan && !sticky && AllIdle() && pins.LastInputChange + 2 <= now)
            {
                // Every enabled machine is stalled. Only this block could release one within the step (a FIFO, an IRQ
                // flag, or a pin it drives), and none of its machines moved, so nothing changes before the step ends:
                // skip ahead, once the synchronizers hold the inputs' last change. A pin another peripheral changes is
                // seen at the next step.
                for (int sm = 0; StateMachines > sm; ++sm)
                    if (0 != (enabled & (1u << sm))) machines[sm].SkipClock(systemCycles - cycle - 1);
                break;
            }
        }
        if (pinsChanged)
        {
            pins.CycleCount = firstCycle + systemCycles;
            ReportPins();
        }
    }

    /// <summary>Has the GPIOs recompute the pins this block changed.</summary>
    void ReportPins()
    {
        pinsChanged = false;
        ulong mask = (ulong)changedPins << (int)gpioBase;
        changedPins = 0;
        pins.Update(mask);
    }

    bool AllIdle()
    {
        for (int sm = 0; StateMachines > sm; ++sm)
            if (0 != (enabled & (1u << sm)) && !machines[sm].StalledWaiting) return false;
        return true;
    }

    uint PinInputs()
    {
        uint value = 0;
        int count = pins.Count;
        for (int i = 0; 32 > i; ++i)
        {
            int gpio = i + (int)gpioBase;
            if (count > gpio && pins.Input(gpio)) value |= 1u << i;
        }
        return Synchronized(value) & (uint)(readablePins >> (int)gpioBase);
    }

    bool PinInput(int index)
    {
        int gpio = (index & 31) + (int)gpioBase;
        bool level = pins.Count > gpio && pins.Input(gpio);
        uint bit = 1u << (index & 31);
        if (0 == (readablePins >> gpio & 1)) return false;
        return 0 != (Synchronized(level ? bit : 0) & bit);
    }

    /// <summary>The inputs <paramref name="current"/> (bit n for the block's pin n) as the state machines see them in
    /// this cycle: those not bypassed as they were 2 cycles before.</summary>
    uint Synchronized(uint current)
    {
        if (0xFFFF_FFFF == inputSyncBypass || pins.LastInputChange + 2 <= now) return current;
        ulong delayed = pins.InputsAt(2 <= now ? now - 2 : 0, (ulong)current << (int)gpioBase) >> (int)gpioBase;
        return (current & inputSyncBypass) | ((uint)delayed & ~inputSyncBypass);
    }

    void WritePins(uint values, uint mask, bool directions)
    {
        if (directions)
        {
            uint next = (pinDirections & ~mask) | (values & mask);
            changedPins |= next ^ pinDirections;
            pinDirections = next;
        }
        else
        {
            uint next = (pinValues & ~mask) | (values & mask);
            changedPins |= next ^ pinValues;
            pinValues = next;
        }
        if (0 != changedPins)
        {
            pinsChanged = true;
            unrecordedPins |= changedPins;
        }
    }

    static uint Rotate(uint value, int shift) => (value << (shift & 31)) | (0 == (shift & 31) ? 0 : value >> (32 - (shift & 31)));

    /// <summary>Writes <paramref name="count"/> pins from <paramref name="pinBase"/> (wrapping at 32) with the low bits
    /// of <paramref name="value"/>.</summary>
    void WritePinRange(uint value, int pinBase, int count, bool directions)
    {
        if (0 == count) return;
        uint mask = 32 <= count ? 0xFFFF_FFFF : (1u << count) - 1;
        WritePins(Rotate(value & mask, pinBase), Rotate(mask, pinBase), directions);
    }

    /// <summary>The IRQ flag index and block an IRQ or WAIT IRQ instruction addresses; no block for a neighbor
    /// that this one is separated from.</summary>
    (Pio? Block, int Flag) IrqTarget(uint index, int sm)
    {
        if (!rp2350)
        {
            int flag = (int)(index & 7);
            if (0 != (index & 0x10)) flag = (flag & 4) | ((flag + sm) & 3);
            return (this, flag);
        }
        int value = (int)(index & 7);
        return ((index >> 3) & 3) switch
        {
            1 => (Partner(Previous), value),
            2 => (this, (value & 4) | ((value + sm) & 3)),
            3 => (Partner(Next), value),
            _ => (this, value),
        };
    }

    sealed class StateMachine(Pio pio, int index)
    {
        public uint ClockDivider = 0x0001_0000, ExecControl = 0x0001_F000, ShiftControl = 0x000C_0000, PinControl = 0x1400_0000;
        public uint Pc, X, Y, Isr, Osr;
        public int IsrCount, OsrCount = 32;
        readonly uint[] tx = new uint[8], rx = new uint[8];
        int txHead, txCount, rxHead, rxCount;
        int delay;
        uint fraction;
        ushort? pendingExec;
        ushort current;
        bool stalled, executingFromMemory;
        int loopCycles;

        public int TxDepth => 0 != (ShiftControl & 0x8000_0000) ? 0 : 0 != (ShiftControl & 0x4000_0000) ? 8 : 4;
        public int RxDepth => 0 != (ShiftControl & 0x4000_0000) ? 0 : 0 != (ShiftControl & 0x8000_0000) ? 8 : 4;
        public bool TxFull => txCount >= TxDepth;
        public bool TxEmpty => 0 == txCount;
        public bool RxFull => rxCount >= RxDepth;
        public bool RxEmpty => 0 == rxCount;
        public int TxLevel => txCount;
        public int RxLevel => rxCount;
        public uint Address => Pc;
        public ushort CurrentInstruction => current;

        /// <summary>Stalled on a FIFO, an IRQ flag, or a pin, with no delay or pending instruction.</summary>
        public bool StalledWaiting => stalled && 0 == delay && null == pendingExec;

        public bool Push(uint value)
        {
            if (TxFull) return false;
            tx[(txHead + txCount) % 8] = value;
            ++txCount;
            return true;
        }

        public bool Pop(out uint value)
        {
            value = 0;
            if (0 == rxCount) return false;
            value = rx[rxHead];
            rxHead = (rxHead + 1) % 8;
            --rxCount;
            return true;
        }

        bool TakeTx(out uint value)
        {
            value = 0;
            if (0 == txCount) return false;
            value = tx[txHead];
            txHead = (txHead + 1) % 8;
            --txCount;
            return true;
        }

        bool GiveRx(uint value)
        {
            if (RxFull) return false;
            rx[(rxHead + rxCount) % 8] = value;
            ++rxCount;
            return true;
        }

        public uint RxStorage(int entry) => rx[entry & 7];
        public void SetRxStorage(int entry, uint value) => rx[entry & 7] = value;

        public void ClearFifos()
        {
            txHead = txCount = rxHead = rxCount = 0;
        }

        public void Restart()
        {
            Isr = 0;
            IsrCount = 0;
            OsrCount = 32;
            delay = 0;
            stalled = false;
            pendingExec = null;
            lastLevels = lastDirections = default;
        }

        /// <summary>The last OUT or SET to the pins' levels, and to their directions, that EXECCTRL.OUT_STICKY asserts
        /// again: Count is 0 with none.</summary>
        (uint Data, int Base, int Count) lastLevels, lastDirections;

        const uint OutSticky = 0x2_0000, InlineOutEnable = 0x4_0000;

        /// <summary>Whether the machine asserts its last OUT or SET in every cycle.</summary>
        public bool Sticky => 0 != (ExecControl & OutSticky) && (0 != lastLevels.Count || 0 != lastDirections.Count);

        /// <summary>With OUT_STICKY, writes the last OUT or SET to the pins again. The machine's own writes in this
        /// cycle, and those of higher-numbered machines, come after it and win. SM_RESTART ends it (all measured on a
        /// Pico 2 W, tools/measurements/rp2350_shared).</summary>
        public void AssertStickyOutputs()
        {
            if (!Sticky) return;
            pio.WritePinRange(lastLevels.Data, lastLevels.Base, lastLevels.Count, false);
            pio.WritePinRange(lastDirections.Data, lastDirections.Base, lastDirections.Count, true);
        }

        void WriteOutputs(uint data, int pinBase, int count, bool directions)
        {
            pio.WritePinRange(data, pinBase, count, directions);
            if (directions) lastDirections = (data, pinBase, count);
            else lastLevels = (data, pinBase, count);
        }

        public void RestartClock() => fraction = 0;

        uint Divisor
        {
            get
            {
                uint whole = ClockDivider >> 16;
                if (0 == whole) whole = 65536;
                return whole * 256 + ((ClockDivider >> 8) & 0xFF);
            }
        }

        /// <summary>Advances the machine's clock divider by one cycle of clk_sys, running a cycle of the machine when
        /// it ticks. Returns whether the machine did anything but wait.</summary>
        public bool Clock()
        {
            fraction += 256;
            uint divisor = Divisor;
            if (fraction < divisor) return 0 != delay;
            fraction -= divisor;
            return Step();
        }

        public void SkipClock(ulong cycles)
        {
            ulong total = fraction + 256 * cycles;
            fraction = (uint)(total % Divisor);
        }

        /// <summary>The cycles of clk_sys before the machine next executes or retries an instruction.</summary>
        public ulong IdleCycles => ((ulong)(delay + 1) * Divisor - 1 - fraction) / 256;

        /// <summary>Advances the machine by <paramref name="cycles"/> cycles of clk_sys that hold only delay
        /// (at most <see cref="IdleCycles"/>).</summary>
        public void Advance(ulong cycles)
        {
            ulong total = fraction + 256 * cycles;
            uint divisor = Divisor;
            delay -= (int)(total / divisor);
            fraction = (uint)(total % divisor);
        }

        int SideSetCount => (int)(PinControl >> 29);
        bool SideSetOptional => 0 != (ExecControl & 0x4000_0000);
        uint PullThreshold => ((ShiftControl >> 25) & 31) is var t && 0 == t ? 32u : t;
        uint PushThreshold => ((ShiftControl >> 20) & 31) is var t && 0 == t ? 32u : t;
        bool OsrEmpty => OsrCount >= PullThreshold;

        bool Step()
        {
            if (0 < delay)
            {
                --delay;
                return true;
            }
            bool fromMemory = null == pendingExec;
            executingFromMemory = fromMemory;
            ushort instruction = pendingExec ?? pio.memory[Pc];
            current = instruction;
            bool wasExec = !fromMemory;
            pendingExec = null;
            var outcome = Execute(instruction, out bool jumped);
            // Side-set takes effect whether or not the instruction stalls, and wins over OUT or SET to the same pin.
            ApplySideSet(instruction);
            if (Outcome.Stall == outcome)
            {
                stalled = true;
                if (wasExec) pendingExec = instruction;
                return false;
            }
            stalled = false;
            if (!jumped && fromMemory) AdvancePc();
            // OUT EXEC and MOV EXEC ignore their own delay; the instruction they run keeps its own.
            delay = Outcome.Exec == outcome ? 0 : DelayOf(instruction) + loopCycles;
            loopCycles = 0;
            return true;
        }

        void AdvancePc()
        {
            uint top = (ExecControl >> 12) & 31, bottom = (ExecControl >> 7) & 31;
            Pc = Pc == top ? bottom : (Pc + 1) & 31;
        }

        int DelayOf(ushort instruction)
        {
            int delayBits = 5 - SideSetCount;
            return (int)((instruction >> 8) & ((1u << delayBits) - 1));
        }

        void ApplySideSet(ushort instruction)
        {
            int count = SideSetCount;
            if (0 == count) return;
            uint field = (uint)(instruction >> 8) & 31;
            uint side = field >> (5 - count);
            int valueBits = count;
            if (SideSetOptional)
            {
                if (0 == (side & (1u << (count - 1)))) return;
                --valueBits;
                side &= (1u << valueBits) - 1;
            }
            if (0 == valueBits) return;
            int sideBase = (int)((PinControl >> 10) & 31);
            pio.WritePinRange(side, sideBase, valueBits, 0 != (ExecControl & 0x2000_0000));
        }

        enum Outcome { Done, Stall, Exec }

        Outcome Execute(ushort instruction, out bool jumped)
        {
            jumped = false;
            uint args = instruction & 0xFFu;
            switch (instruction >> 13)
            {
                case 0: // JMP
                {
                    uint condition = (args >> 5) & 7;
                    if (executingFromMemory && (2 == condition || 4 == condition) && (args & 31) == Pc)
                    {
                        // A JMP X-- (or Y--) to itself counts the register down to 0 and falls through: do all of it at
                        // once, holding the machine for the cycles it takes.
                        ref uint counter = ref 2 == condition ? ref X : ref Y;
                        if (0 != counter)
                        {
                            ulong iterations = counter;
                            counter = 0xFFFF_FFFF;
                            ulong cycles = iterations * (ulong)(1 + DelayOf(instruction));
                            loopCycles = (int)Math.Min(int.MaxValue / 2, (long)cycles);
                            return Outcome.Done;
                        }
                    }
                    bool take = ((args >> 5) & 7) switch
                    {
                        0 => true,
                        1 => 0 == X,
                        2 => 0 != X--,
                        3 => 0 == Y,
                        4 => 0 != Y--,
                        5 => X != Y,
                        6 => pio.PinInput((int)((ExecControl >> 24) & 31)),
                        _ => !OsrEmpty,
                    };
                    if (take)
                    {
                        Pc = args & 31;
                        jumped = true;
                    }
                    return Outcome.Done;
                }
                case 1: // WAIT
                {
                    bool polarity = 0 != (args & 0x80);
                    uint idx = args & 31;
                    switch ((args >> 5) & 3)
                    {
                        case 0:
                            return pio.PinInput((int)idx) == polarity ? Outcome.Done : Outcome.Stall;
                        case 1:
                            return pio.PinInput((int)(((PinControl >> 15) & 31) + idx)) == polarity ? Outcome.Done : Outcome.Stall;
                        case 2:
                        {
                            var (block, flag) = pio.IrqTarget(idx, index);
                            bool set = null != block && 0 != (block.flags & (1u << flag));
                            if (set != polarity) return Outcome.Stall;
                            if (polarity) block!.flags &= ~(1u << flag);
                            return Outcome.Done;
                        }
                        default:
                            if (!pio.rp2350) return Outcome.Done;
                            return pio.PinInput((int)(((ExecControl >> 24) & 31) + (idx & 3))) == polarity ? Outcome.Done : Outcome.Stall;
                    }
                }
                case 2: // IN
                {
                    int bits = 0 == (args & 31) ? 32 : (int)(args & 31);
                    uint data = ((args >> 5) & 7) switch
                    {
                        0 => Rotate(pio.PinInputs(), -(int)((PinControl >> 15) & 31)),
                        1 => X,
                        2 => Y,
                        6 => Isr,
                        7 => Osr,
                        _ => 0,
                    };
                    // With autopush, an IN that reaches the threshold while the RX FIFO is full waits without shifting.
                    bool push = 0 != (ShiftControl & 0x1_0000) && Math.Min(32, IsrCount + bits) >= PushThreshold;
                    if (push && RxFull)
                    {
                        pio.fifoDebug |= 1u << index;
                        return Outcome.Stall;
                    }
                    uint mask = 32 == bits ? 0xFFFF_FFFF : (1u << bits) - 1;
                    data &= mask;
                    if (0 != (ShiftControl & 0x4_0000)) Isr = 32 == bits ? data : (Isr >> bits) | (data << (32 - bits));
                    else Isr = 32 == bits ? data : (Isr << bits) | data;
                    IsrCount = Math.Min(32, IsrCount + bits);
                    if (push)
                    {
                        GiveRx(Isr);
                        Isr = 0;
                        IsrCount = 0;
                    }
                    return Outcome.Done;
                }
                case 3: // OUT
                {
                    int bits = 0 == (args & 31) ? 32 : (int)(args & 31);
                    bool autopull = 0 != (ShiftControl & 0x2_0000);
                    if (autopull && OsrEmpty)
                    {
                        if (!TakeTx(out uint fresh))
                        {
                            pio.fifoDebug |= 0x100_0000u << index;
                            return Outcome.Stall;
                        }
                        Osr = fresh;
                        OsrCount = 0;
                    }
                    uint data;
                    if (0 != (ShiftControl & 0x8_0000))
                    {
                        data = 32 == bits ? Osr : Osr & ((1u << bits) - 1);
                        Osr = 32 == bits ? 0 : Osr >> bits;
                    }
                    else
                    {
                        data = 32 == bits ? Osr : Osr >> (32 - bits);
                        Osr = 32 == bits ? 0 : Osr << bits;
                    }
                    OsrCount = Math.Min(32, OsrCount + bits);
                    var outcome = Outcome.Done;
                    switch ((args >> 5) & 7)
                    {
                        case 0: WriteOutPins(data, false); break;
                        case 1: X = data; break;
                        case 2: Y = data; break;
                        case 4: WriteOutPins(data, true); break;
                        case 5:
                            Pc = data & 31;
                            jumped = true;
                            break;
                        case 6:
                            Isr = data;
                            IsrCount = bits;
                            break;
                        case 7:
                            pendingExec = (ushort)data;
                            outcome = Outcome.Exec;
                            break;
                    }
                    return outcome;
                }
                case 4: // PUSH, PULL, and (RP2350) MOV to and from the RX FIFO storage
                {
                    bool pull = 0 != (args & 0x80);
                    if (pio.rp2350 && 0 != (args & 0x10))
                    {
                        int entry = 0 != (args & 8) ? (int)(args & 3) : (int)(Y & 3);
                        if (pull)
                        {
                            if (0 != (ShiftControl & 0x4000)) Osr = RxStorage(entry);
                            OsrCount = 0;
                        }
                        else if (0 != (ShiftControl & 0x8000)) SetRxStorage(entry, Isr);
                        if (!pull)
                        {
                            Isr = 0;
                            IsrCount = 0;
                        }
                        return Outcome.Done;
                    }
                    bool conditional = 0 != (args & 0x40), block = 0 != (args & 0x20);
                    if (pull)
                    {
                        if (conditional && !OsrEmpty) return Outcome.Done;
                        if (TakeTx(out uint value))
                        {
                            Osr = value;
                            OsrCount = 0;
                            return Outcome.Done;
                        }
                        if (block)
                        {
                            pio.fifoDebug |= 0x100_0000u << index;
                            return Outcome.Stall;
                        }
                        Osr = X;
                        OsrCount = 0;
                        return Outcome.Done;
                    }
                    if (conditional && IsrCount < PushThreshold) return Outcome.Done;
                    if (RxFull)
                    {
                        if (block)
                        {
                            pio.fifoDebug |= 1u << index;
                            return Outcome.Stall;
                        }
                    }
                    else GiveRx(Isr);
                    Isr = 0;
                    IsrCount = 0;
                    return Outcome.Done;
                }
                case 5: // MOV
                {
                    uint source = (args & 7) switch
                    {
                        0 => MovPins(),
                        1 => X,
                        2 => Y,
                        5 => Status(),
                        6 => Isr,
                        7 => Osr,
                        _ => 0,
                    };
                    source = ((args >> 3) & 3) switch
                    {
                        1 => ~source,
                        2 => ReverseBits(source),
                        _ => source,
                    };
                    switch ((args >> 5) & 7)
                    {
                        case 0: WriteOutPins(source, false); break;
                        case 1: X = source; break;
                        case 2: Y = source; break;
                        case 3:
                            if (pio.rp2350) WriteOutPins(source, true);
                            break;
                        case 4:
                            pendingExec = (ushort)source;
                            return Outcome.Exec;
                        case 5:
                            Pc = source & 31;
                            jumped = true;
                            break;
                        case 6:
                            Isr = source;
                            IsrCount = 0;
                            break;
                        case 7:
                            Osr = source;
                            OsrCount = 0;
                            break;
                    }
                    return Outcome.Done;
                }
                case 6: // IRQ
                {
                    var (block, flag) = pio.IrqTarget(args & 31, index);
                    if (null == block) return Outcome.Done;
                    uint bit = 1u << flag;
                    if (0 != (args & 0x40))
                    {
                        block.flags &= ~bit;
                        return Outcome.Done;
                    }
                    if (0 != (args & 0x20))
                    {
                        // IRQ WAIT: raise the flag once, then wait for it to be cleared.
                        if (!stalled) block.flags |= bit;
                        return 0 != (block.flags & bit) ? Outcome.Stall : Outcome.Done;
                    }
                    block.flags |= bit;
                    return Outcome.Done;
                }
                default: // SET
                {
                    uint data = args & 31;
                    int setBase = (int)((PinControl >> 5) & 31), setCount = (int)((PinControl >> 26) & 7);
                    switch ((args >> 5) & 7)
                    {
                        case 0: WriteOutputs(data, setBase, setCount, false); break;
                        case 1: X = data; break;
                        case 2: Y = data; break;
                        case 4: WriteOutputs(data, setBase, setCount, true); break;
                    }
                    return Outcome.Done;
                }
            }
        }

        uint MovPins()
        {
            uint value = Rotate(pio.PinInputs(), -(int)((PinControl >> 15) & 31));
            if (pio.rp2350)
            {
                uint count = ShiftControl & 31;
                if (0 != count) value &= (1u << (int)count) - 1;
            }
            return value;
        }

        uint Status()
        {
            uint n = ExecControl & (pio.rp2350 ? 31u : 15u);
            uint select = pio.rp2350 ? (ExecControl >> 5) & 3 : (ExecControl >> 4) & 1;
            bool all = select switch
            {
                0 => txCount < n,
                1 => rxCount < n,
                _ => IrqStatus(n),
            };
            return all ? 0xFFFF_FFFF : 0;
        }

        bool IrqStatus(uint n)
        {
            var (block, flag) = pio.IrqTarget(n & 0x1F, index);
            return null != block && 0 != (block.flags & (1u << flag));
        }

        void WriteOutPins(uint data, bool directions)
        {
            if (0 != (ExecControl & InlineOutEnable) && 0 == (data & (1u << (int)((ExecControl >> 19) & 31))))
            {
                // An OUT that is not enabled also ends the assertion of the last one that was.
                if (directions) lastDirections = default;
                else lastLevels = default;
                return;
            }
            int outBase = (int)(PinControl & 31), outCount = (int)((PinControl >> 20) & 63);
            WriteOutputs(data, outBase, Math.Min(32, outCount), directions);
        }

        static uint ReverseBits(uint value)
        {
            uint result = 0;
            for (int bit = 0; 32 > bit; ++bit) result |= ((value >> bit) & 1) << (31 - bit);
            return result;
        }

        /// <summary>Executes an instruction written to SMx_INSTR at once, as the hardware does whether or not the
        /// machine is enabled. A stalled instruction waits to run when the machine next runs.</summary>
        public void ExecuteNow(ushort instruction)
        {
            current = instruction;
            var outcome = Execute(instruction, out _);
            ApplySideSet(instruction);
            if (Outcome.Stall == outcome) pendingExec = instruction;
            stalled = Outcome.Stall == outcome;
        }

        public bool Stalled => stalled;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x000: return enabled;
            case 0x004:
            {
                uint value = 0;
                for (int sm = 0; StateMachines > sm; ++sm)
                {
                    var m = machines[sm];
                    if (m.RxFull) value |= 1u << sm;
                    if (m.RxEmpty) value |= 0x100u << sm;
                    if (m.TxFull) value |= 0x1_0000u << sm;
                    if (m.TxEmpty) value |= 0x100_0000u << sm;
                }
                return value;
            }
            case 0x008: return fifoDebug;
            case 0x00C:
            {
                uint value = 0;
                for (int sm = 0; StateMachines > sm; ++sm)
                    value |= ((uint)machines[sm].TxLevel | ((uint)machines[sm].RxLevel << 4)) << (8 * sm);
                return value;
            }
            case >= 0x010 and < 0x020: return 0;
            case >= 0x020 and < 0x030:
            {
                int sm = (int)((offset - 0x20) / 4);
                if (machines[sm].Pop(out uint value)) return value;
                fifoDebug |= 0x100u << sm;
                return 0;
            }
            case 0x030: return flags;
            case 0x038: return inputSyncBypass;
            // The RP2040's bits 30 and 31 are not connected: it has 30 GPIOs.
            case 0x03C: return pinValues & (rp2350 ? 0xFFFF_FFFF : 0x3FFF_FFFF);
            case 0x040: return pinDirections & (rp2350 ? 0xFFFF_FFFF : 0x3FFF_FFFF);
            case 0x044: return rp2350 ? 0x1020_0404u : 0x0020_0404u;
            case >= 0x048 and < 0x0C8: return 0;
            case >= 0x0C8 and < 0x128:
            {
                int sm = (int)((offset - 0xC8) / 0x18);
                var m = machines[sm];
                return ((offset - 0xC8) % 0x18) switch
                {
                    0x00 => m.ClockDivider,
                    0x04 => m.ExecControl | (m.Stalled ? 0x8000_0000u : 0),
                    0x08 => m.ShiftControl,
                    0x0C => m.Address,
                    0x10 => m.CurrentInstruction,
                    _ => m.PinControl,
                };
            }
        }
        uint interrupts = rp2350 ? 0x16Cu : 0x128u;
        if (rp2350 && 0x128 <= offset && 0x168 > offset)
        {
            int sm = (int)((offset - 0x128) / 0x10);
            return machines[sm].RxStorage((int)((offset - 0x128) % 0x10 / 4));
        }
        if (rp2350 && 0x168 == offset) return gpioBase;
        if (interrupts == offset) return RawInterrupts;
        for (int line = 0; 2 > line; ++line)
        {
            uint at = interrupts + 4 + 12 * (uint)line;
            if (at == offset) return interruptEnable[line];
            if (at + 4 == offset) return interruptForce[line];
            if (at + 8 == offset) return (RawInterrupts | interruptForce[line]) & interruptEnable[line];
        }
        return 0;
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x000:
                WriteControl(value);
                return;
            case 0x008:
                fifoDebug &= ~value;
                return;
            case >= 0x010 and < 0x020:
            {
                int sm = (int)((offset - 0x10) / 4);
                if (!machines[sm].Push(value)) fifoDebug |= 0x1_0000u << sm;
                return;
            }
            case 0x030:
                flags &= ~(value & 0xFF);
                return;
            case 0x034:
                flags |= value & 0xFF;
                return;
            case 0x038:
                inputSyncBypass = value;
                return;
            case >= 0x048 and < 0x0C8:
                memory[(offset - 0x48) / 4] = (ushort)value;
                return;
            case >= 0x0C8 and < 0x128:
            {
                int sm = (int)((offset - 0xC8) / 0x18);
                var m = machines[sm];
                switch ((offset - 0xC8) % 0x18)
                {
                    case 0x00: m.ClockDivider = value & 0xFFFF_FF00; break;
                    case 0x04: m.ExecControl = value & 0x7FFF_FFFF; break;
                    case 0x08:
                        uint joins = rp2350 ? 0xC000_C000u : 0xC000_0000u;
                        if (0 != ((m.ShiftControl ^ value) & joins)) m.ClearFifos();
                        m.ShiftControl = value & (rp2350 ? 0xFFFF_C01Fu : 0xFFFF_0000u);
                        break;
                    case 0x10:
                        now = pins.CycleCount;
                        m.ExecuteNow((ushort)value);
                        unrecordedPins = 0;
                        if (pinsChanged) ReportPins();
                        break;
                    case 0x14: m.PinControl = value; break;
                }
                return;
            }
        }
        if (rp2350 && 0x128 <= offset && 0x168 > offset)
        {
            int sm = (int)((offset - 0x128) / 0x10);
            machines[sm].SetRxStorage((int)((offset - 0x128) % 0x10 / 4), value);
            return;
        }
        if (rp2350 && 0x168 == offset)
        {
            gpioBase = value & 0x10;
            pins.Update();
            return;
        }
        uint interrupts = rp2350 ? 0x16Cu : 0x128u;
        for (int line = 0; 2 > line; ++line)
        {
            uint at = interrupts + 4 + 12 * (uint)line;
            if (at == offset) interruptEnable[line] = value & 0xFFFF;
            if (at + 4 == offset) interruptForce[line] = value & 0xFFFF;
        }
    }

    void WriteControl(uint value)
    {
        uint restart = (value >> 4) & 0xF, clockRestart = (value >> 8) & 0xF;
        for (int sm = 0; StateMachines > sm; ++sm)
        {
            if (0 != (restart & (1u << sm))) machines[sm].Restart();
            if (0 != (clockRestart & (1u << sm))) machines[sm].RestartClock();
        }
        enabled = value & 0xF;
        if (!rp2350) return;
        // NEXTPREV_SM_ENABLE, NEXTPREV_SM_DISABLE, and NEXTPREV_CLKDIV_RESTART apply the same masks to the neighbors.
        uint previousMask = (value >> 16) & 0xF, nextMask = (value >> 20) & 0xF;
        foreach (var (block, mask) in new[] { (Partner(Previous), previousMask), (Partner(Next), nextMask) })
        {
            if (null == block || 0 == mask) continue;
            if (0 != (value & (1u << 24))) block.enabled |= mask;
            if (0 != (value & (1u << 25))) block.enabled &= ~mask;
            if (0 != (value & (1u << 26)))
                for (int sm = 0; StateMachines > sm; ++sm)
                    if (0 != (mask & (1u << sm))) block.machines[sm].RestartClock();
        }
        if (0 != (value & (1u << 24))) enabled |= value & 0xF;
    }
}
