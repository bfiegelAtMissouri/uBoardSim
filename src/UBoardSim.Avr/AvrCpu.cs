// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/cpu.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>An interrupt source: its vector, and the enable and flag bits that control it.</summary>
public sealed class AvrInterruptConfig
{
    /// <summary>The vector's program-memory word address (for the ATmega328P, twice the vector number).</summary>
    public required byte Address { get; init; }

    public required ushort EnableRegister { get; init; }

    public required byte EnableMask { get; init; }

    public required ushort FlagRegister { get; init; }

    public required byte FlagMask { get; init; }

    /// <summary>
    /// The interrupt stays pending after it is taken (the flag is not cleared by taking it). Settable because an
    /// external interrupt switches between level and edge modes when its sense control bits change.
    /// </summary>
    public bool Constant { get; set; }

    /// <summary>The flag bit is active when clear instead of when set.</summary>
    public bool InverseFlag { get; init; }
}

/// <summary>The register that holds the sleep enable bit and the sleep mode bits: its address, the sleep enable bit's
/// mask, and the mask of the sleep mode bits, lowest first (SM0, SM1, SM2), which need not be next to each other.</summary>
public readonly record struct SleepControlBits(int Address, byte EnableMask, byte ModeBits)
{
    /// <summary>The sleep mode that <paramref name="control"/> selects: its mode bits gathered, SM0 lowest.</summary>
    public int Mode(byte control)
    {
        int mode = 0, weight = 1;
        for (int bit = 0; 8 > bit; ++bit)
        {
            if (0 != (ModeBits & (1 << bit)))
            {
                if (0 != (control & (1 << bit)))
                {
                    mode |= weight;
                }
                weight <<= 1;
            }
        }
        return mode;
    }
}

/// <summary>
/// The AVR CPU state: program memory, data space (registers, I/O registers, and SRAM), the program counter, the
/// cycle counter, and pending interrupts. <see cref="AvrInstruction.Execute"/> runs one
/// instruction; <see cref="Tick"/> then runs any due clock event and takes a pending interrupt.
/// </summary>
public sealed class AvrCpu
{
    /// <summary>Enough interrupt vectors for the ATmega2560.</summary>
    private const int MaxInterrupts = 128;

    /// <summary>Data-space address of the low byte of the X register pair (R27:R26).</summary>
    public const int XAddress = 26;

    /// <summary>Data-space address of the low byte of the Y register pair (R29:R28).</summary>
    public const int YAddress = 28;

    /// <summary>Data-space address of the low byte of the Z register pair (R31:R30).</summary>
    public const int ZAddress = 30;

    /// <summary>Data-space address of RAMPZ (high byte of the flash address for ELPM).</summary>
    public const int RampzAddress = 0x5B;

    /// <summary>Data-space address of EIND (high byte of the flash address for EICALL and EIJMP).</summary>
    public const int EindAddress = 0x5C;

    /// <summary>Data-space address of SPL; SPH follows it.</summary>
    public const int StackPointerAddress = 0x5D;

    /// <summary>Data-space address of SREG.</summary>
    public const int StatusRegisterAddress = 0x5F;

    private readonly AvrInterruptConfig?[] pendingInterrupts = new AvrInterruptConfig?[MaxInterrupts];
    /// <summary>Program memory (flash), one 16-bit word per element.</summary>
    public ushort[] ProgramMemory { get; }

    /// <summary>
    /// What the core itself holds, by data address: R0 to R31 at 0x00 to 0x1F, RAMPZ and EIND where the chip has them, the
    /// stack pointer, and SREG. The other places are not used: they are the <see cref="Bus"/>'s.
    /// </summary>
    internal byte[] Registers { get; } = new byte[StatusRegisterAddress + 1];

    /// <summary>The data space around the core.</summary>
    public IAvrBus Bus { get; }

    /// <summary>What the chip's clock has yet to do.</summary>
    public AvrClockEvents Events { get; }

    /// <summary>The whole data space as a debugger sees it, for tools and tests; a peripheral uses its own registers.
    /// </summary>
    public AvrDataView Data { get; }

    /// <summary>Whether the core itself holds the byte at an address.</summary>
    private bool IsCore(int address) => 32 > (uint)address || StackPointerAddress <= address && StatusRegisterAddress >= address
        || hasExtendedPointers && (RampzAddress == address || EindAddress == address);

    /// <summary>True when the program counter has 22 bits (flash larger than 128 KB); otherwise it has 16.</summary>
    public bool Pc22Bits { get; }

    /// <summary>
    /// The instructions this chip has beyond the core set. An instruction of a group the chip lacks stops the CPU
    /// (<see cref="Unsupported"/>). The default, <see cref="AvrInstructionGroups.All"/>, is for a CPU with no chip.
    /// </summary>
    public AvrInstructionGroups Instructions
    {
        get => instructions;
        set
        {
            instructions = value;
            hasExtendedPointers = 0 != (value & AvrInstructionGroups.ExtendedProgramMemory);
        }
    }

    private AvrInstructionGroups instructions;

    /// <summary>Whether the core has RAMPZ and EIND; at their addresses other chips have registers of their peripherals.
    /// </summary>
    private bool hasExtendedPointers;

    /// <summary>What the chip does with reserved opcodes and the instructions of other cores (<see
    /// cref="AvrUndefinedOpcodes"/>).</summary>
    public AvrUndefinedOpcodes UndefinedOpcodes { get; set; }

    private readonly HashSet<int> reservedOpcodeAddresses = [];

    /// <summary>
    /// Raised the first time the CPU runs a reserved opcode (an opcode that is no instruction, such as 0xFFFF, erased
    /// flash) at an address: the program does not stop, and the opcode runs as the chip runs it.
    /// </summary>
    public event Action<AvrReservedOpcode>? ReservedOpcodeRun;

    /// <summary>Reports the reserved opcode at PC, which runs as <paramref name="ranAs"/>, the first time it runs
    /// there.</summary>
    public void ReportReservedOpcode(ushort opcode, ushort ranAs)
    {
        if (null != ReservedOpcodeRun && reservedOpcodeAddresses.Add(PC))
        {
            ReservedOpcodeRun(new AvrReservedOpcode(PC * 2, opcode, ranAs));
        }
    }

    /// <summary>Forgets which addresses' reserved opcodes were reported, so each is reported again.</summary>
    public void ResetReservedOpcodeReports() => reservedOpcodeAddresses.Clear();

    /// <summary>The stack pointer's bits: 0xFFFF, or 0xFF on the ATtiny2313A, which has SPL but no SPH.</summary>
    public int StackPointerMask { get; set; } = 0xFFFF;

    /// <summary>
    /// The instruction the chip does not have that stopped the CPU, or null while it runs. A stopped CPU runs no
    /// instructions and takes no interrupts; its clock events (the peripherals) go on, so the watchdog can still reset
    /// it. A reset clears it. The datasheets leave such an instruction's effect undefined.
    /// </summary>
    public AvrUnsupportedInstruction? Unsupported { get; private set; }

    /// <summary>Raised when an instruction the chip does not have stops the CPU.</summary>
    public event Action<AvrUnsupportedInstruction>? UnsupportedInstruction;

    /// <summary>Stops the CPU at the instruction at PC, which the chip does not have.</summary>
    public void StopAtUnsupportedInstruction(ushort opcode, string mnemonic)
    {
        Unsupported = new AvrUnsupportedInstruction(PC * 2, opcode, mnemonic);
        UnsupportedInstruction?.Invoke(Unsupported);
    }

    /// <summary>Called by the WDR instruction. The watchdog peripheral attaches here to see watchdog resets.</summary>
    public Action OnWatchdogReset { get; set; } = () => { };

    /// <summary>Program counter, as a word address in program memory.</summary>
    public int PC;

    /// <summary>Clock cycle counter.</summary>
    public long Cycles;

    /// <summary>The vector address of the highest-priority pending interrupt, or -1 when none is pending.</summary>
    public int NextInterrupt { get; private set; } = -1;

    /// <summary>The highest vector address queued so far.</summary>
    public int MaxInterrupt { get; private set; }

    /// <summary>
    /// True after a SLEEP instruction with SMCR.SE set, until an interrupt wakes the CPU. While it is true, the CPU
    /// executes no instructions; a run loop advances <see cref="Cycles"/> to <see cref="AvrClockEvents.NextCycles"/>.
    /// </summary>
    public bool Sleeping
    {
        get => sleeping;
        set
        {
            if (value != sleeping)
            {
                sleeping = value;
                wakeAt = null;
                SleepChanged?.Invoke(value);
            }
        }
    }

    private bool sleeping;

    /// <summary>The sleep mode (SMCR SM2:0) of the last SLEEP instruction.</summary>
    public int SleepMode { get; set; }

    /// <summary>Raised when the CPU goes to sleep (true) and when it is running again (false).</summary>
    public event Action<bool>? SleepChanged;

    /// <summary>
    /// The cycles the oscillator takes to start when an interrupt wakes the CPU from the current sleep mode, before
    /// the 4 wake-up cycles: the start-up time from power-down and power-save, 6 from standby, 0 from idle. Set by the
    /// power management when the CPU goes to sleep.
    /// </summary>
    public long SleepStartupCycles { get; set; }

    /// <summary>The cycle on which a CPU that an interrupt is waking runs again, or null.</summary>
    private long? wakeAt;

    /// <summary>True while an interrupt is waking the CPU and the oscillator is starting.</summary>
    public bool WakingUp => null != wakeAt;

    /// <summary>
    /// Set by RETI and SEI: the next <see cref="Tick"/> takes no interrupt, so one more instruction runs before a
    /// pending interrupt is served (datasheet, "Reset and Interrupt Handling").
    /// </summary>
    private bool interruptDeferred;

    /// <summary>The interrupt response time while sleeping is longer by this many cycles (datasheet, "Interrupt Response Time").</summary>
    private const int SleepWakeUpCycles = 4;

    /// <param name="programMemory">Program memory, in 16-bit words.</param>
    /// <param name="bus">The data space around the core.</param>
    public AvrCpu(ushort[] programMemory, IAvrBus bus)
    {
        ProgramMemory = programMemory;
        Bus = bus;
        Events = new AvrClockEvents(this);
        Data = new AvrDataView(this);
        Pc22Bits = ProgramBytesLength > 0x20000;
        Instructions = AvrInstructionGroups.All;
        Reset();
    }

    /// <summary>Size of program memory in bytes.</summary>
    public int ProgramBytesLength => ProgramMemory.Length * 2;

    /// <summary>
    /// Sets SP to the last byte of SRAM, PC to 0, and clears pending interrupts and clock events. Registers, SRAM,
    /// and the cycle counter keep their values.
    /// </summary>
    public void Reset()
    {
        SP = Bus.Size - 1;
        PC = 0;
        Array.Clear(pendingInterrupts);
        NextInterrupt = -1;
        Events.Clear();
        interruptDeferred = false;
        sleeping = false;
        wakeAt = null;
        InterruptVectorBase = 0;
        InterruptsBlockedUntil = long.MinValue;
        StalledUntil = long.MinValue;
        Unsupported = null;
    }

    /// <summary>The debugger's control of the chip, which hears of each data address an instruction reads or writes while it
    /// watches any (a push, a pop, and a return address do not count); null for none.</summary>
    public UBoardSim.Debug.CoreExecutionControl? Execution { get; set; }

    /// <summary>Called for each byte an instruction, a push or pop, a call or return, or an interrupt reads from or
    /// writes to data space, with its address and whether it is a write; null when no one looks.</summary>
    public Action<int, bool>? DataAccessed { get; set; }

    /// <summary>Reads a data-space byte the way an instruction does.</summary>
    public byte ReadData(int address)
    {
        if (null != Execution && Execution.HasWatches)
        {
            Execution.Accessed(0, IAvrDebugTarget.DataBase + (uint)address, 1, false);
        }
        address = Bus.Decode(address);
        DataAccessed?.Invoke(address, false);
        return IsCore(address) ? Registers[address] : Bus.Read8(address, ref Cycles);
    }

    /// <summary>Writes a data-space byte the way an instruction does. <paramref name="mask"/> has the bits it means to
    /// change: 0xFF, or one bit for SBI and CBI.</summary>
    public void WriteData(int address, byte value, byte mask = 0xFF)
    {
        if (null != Execution && Execution.HasWatches)
        {
            Execution.Accessed(0, IAvrDebugTarget.DataBase + (uint)address, 1, true);
        }
        address = Bus.Decode(address);
        DataAccessed?.Invoke(address, true);
        if (IsCore(address))
        {
            StoreCore(address, value);
            return;
        }
        Bus.Write8(address, value, mask, ref Cycles);
    }

    /// <summary>Stores a byte the core holds. A chip without SPH keeps it 0.</summary>
    private void StoreCore(int address, byte value) =>
        Registers[address] = StackPointerAddress + 1 == address ? (byte)(value & (StackPointerMask >> 8)) : value;

    /// <summary>Reads a data-space byte without what an instruction's read does. Addresses outside data space read as 0.
    /// </summary>
    public byte Peek(int address) => IsCore(address) ? Registers[address] : Bus.Peek(address);

    /// <summary>Writes a data-space byte without what an instruction's write does. Writes outside data space are ignored.
    /// </summary>
    public void Poke(int address, int value)
    {
        if (IsCore(address))
        {
            Registers[address] = (byte)value;
            return;
        }
        Bus.Poke(address, (byte)value);
    }

    /// <summary>
    /// Reads a stack byte for PUSH, POP, and the return addresses, which does not do what an I/O register's read does. A
    /// one-byte access (<paramref name="oneByte"/>) to external memory adds its extra cycles; a return address adds them
    /// once with <see cref="ChargeReturnAddress"/>.
    /// </summary>
    public byte ReadStack(int address, bool oneByte = false)
    {
        address &= StackPointerMask;
        DataAccessed?.Invoke(address, false);
        return IsCore(address) ? Registers[address] : Bus.ReadStack8(address, oneByte, ref Cycles);
    }

    /// <summary>Writes a stack byte; see <see cref="ReadStack"/>.</summary>
    public void WriteStack(int address, int value, bool oneByte = false)
    {
        address &= StackPointerMask;
        DataAccessed?.Invoke(address, true);
        if (IsCore(address))
        {
            Registers[address] = (byte)value;
            return;
        }
        Bus.WriteStack8(address, (byte)value, oneByte, ref Cycles);
    }

    /// <summary>Adds the extra cycles of a three-byte return address pushed or popped at <paramref name="address"/>
    /// (its lowest byte), when that is external memory.</summary>
    public void ChargeReturnAddress(int address) => Cycles += Bus.ReturnAddressCycles(address);

    /// <summary>A register pair or another 16-bit value the core holds, at its low byte's address.</summary>
    internal ushort Pair(int address) => (ushort)(Registers[address] | (Registers[address + 1] << 8));

    internal void SetPair(int address, int value)
    {
        Registers[address] = (byte)value;
        Registers[address + 1] = (byte)(value >> 8);
    }

    /// <summary>RAMPZ, the flash address's bits above Z's; 0 on a chip without it.</summary>
    public byte RampZ => Registers[RampzAddress];

    /// <summary>Reads a little-endian 16-bit value from data space (no hooks), such as a register pair.</summary>
    public ushort PeekWord(int address) => (ushort)(Peek(address) | (Peek(address + 1) << 8));

    /// <summary>Writes a little-endian 16-bit value to data space (no hooks); keeps the low 16 bits of the value.</summary>
    public void PokeWord(int address, int value)
    {
        Poke(address, value & 0xFF);
        Poke(address + 1, (value >> 8) & 0xFF);
    }

    /// <summary>Reads a program-memory word. Addresses outside program memory read as 0 (NOP).</summary>
    public ushort ProgramWord(int wordAddress) =>
        (uint)wordAddress < (uint)ProgramMemory.Length ? ProgramMemory[wordAddress] : (ushort)0;

    /// <summary>Reads a program-memory byte (low byte of each word first). Addresses outside flash read as 0.</summary>
    /// <summary>
    /// Read by LPM and ELPM in place of flash when it returns a value: the self-programming unit uses it to give the
    /// fuse, lock, and signature bytes after BLBSET or SIGRD.
    /// </summary>
    public Func<int, byte?>? LpmHook { get; set; }

    /// <summary>The byte that LPM reads at <paramref name="byteAddress"/>: <see cref="LpmHook"/>'s, or else flash.</summary>
    public byte LpmByte(int byteAddress) => LpmHook?.Invoke(byteAddress) ?? ReadProgramByte(byteAddress);

    /// <summary>Called by the SPM instruction with its own word address; without it, SPM does nothing.</summary>
    public Action<int>? SpmHook { get; set; }

    /// <summary>
    /// Where the SLEEP instruction finds the sleep enable bit and the sleep mode: SMCR's SE (bit 0) and SM2:0 (bits 3:1)
    /// on the ATmega328P and ATmega2560; MCUCR's SE and SM1:0 on the ATtiny chips.
    /// </summary>
    public SleepControlBits SleepControl { get; set; } = new(0x53, 0x01, 0x0E);

    /// <summary>The word address of the interrupt vector table: 0, or the boot loader section's start with IVSEL set.</summary>
    public int InterruptVectorBase { get; set; }

    /// <summary>
    /// True for a part whose interrupt vectors are one word each (an RJMP) while its interrupt configurations give the
    /// word addresses of two-word vectors (the ATmega48PA and ATmega88PA, whose peripherals are the ATmega328P's): an
    /// interrupt then jumps to half the configured address.
    /// </summary>
    public bool HalveVectorAddresses { get; set; }

    /// <summary>Until this cycle, no interrupt is taken (the IVCE timed sequence), whatever SREG's I bit is.</summary>
    public long InterruptsBlockedUntil { get; set; } = long.MinValue;

    /// <summary>
    /// Returns false while the program may not take interrupts although they are enabled: the boot lock bits disable
    /// interrupts while the CPU executes from one section with the vectors in the other. Null for no restriction.
    /// </summary>
    public Func<bool>? InterruptGate { get; set; }

    /// <summary>True unless <see cref="InterruptGate"/> disables interrupts now.</summary>
    public bool InterruptsAllowed => InterruptGate?.Invoke() ?? true;

    /// <summary>Until this cycle, the CPU is halted (a flash page erase or write in the NRWW section).</summary>
    public long StalledUntil { get; set; } = long.MinValue;

    public byte ReadProgramByte(int byteAddress)
    {
        if ((uint)byteAddress >= (uint)ProgramBytesLength)
        {
            return 0;
        }
        return (byte)(ProgramMemory[byteAddress >> 1] >> ((byteAddress & 1) * 8));
    }

    /// <summary>Writes a program-memory byte (low byte of each word first). Writes outside flash are ignored.</summary>
    public void WriteProgramByte(int byteAddress, byte value)
    {
        if ((uint)byteAddress >= (uint)ProgramBytesLength)
        {
            return;
        }
        int word = byteAddress >> 1;
        ProgramMemory[word] = 0 == (byteAddress & 1)
            ? (ushort)((ProgramMemory[word] & 0xFF00) | value)
            : (ushort)((ProgramMemory[word] & 0x00FF) | (value << 8));
    }

    /// <summary>Copies bytes into program memory starting at <paramref name="byteAddress"/>.</summary>
    public void LoadProgramBytes(ReadOnlySpan<byte> bytes, int byteAddress = 0)
    {
        for (int i = 0; i < bytes.Length; ++i)
        {
            WriteProgramByte(byteAddress + i, bytes[i]);
        }
    }

    /// <summary>Stack pointer (SPH:SPL).</summary>
    public int SP
    {
        get => Pair(StackPointerAddress) & StackPointerMask;
        set => SetPair(StackPointerAddress, value & StackPointerMask);
    }

    /// <summary>Status register.</summary>
    public byte SREG => Registers[StatusRegisterAddress];

    /// <summary>The I bit of SREG (global interrupt enable).</summary>
    public bool InterruptsEnabled => 0 != (SREG & 0x80);

    /// <summary>X register pair (R27:R26).</summary>
    public ushort X
    {
        get => Pair(XAddress);
        set => SetPair(XAddress, value);
    }

    /// <summary>Y register pair (R29:R28).</summary>
    public ushort Y
    {
        get => Pair(YAddress);
        set => SetPair(YAddress, value);
    }

    /// <summary>Z register pair (R31:R30).</summary>
    public ushort Z
    {
        get => Pair(ZAddress);
        set => SetPair(ZAddress, value);
    }

    /// <summary>
    /// Raised when <see cref="SetInterruptFlag"/> sets a flag that was clear: a positive edge of the flag, which is
    /// what starts an auto-triggered ADC conversion.
    /// </summary>
    public event Action<AvrInterruptConfig>? InterruptFlagRaised;

    /// <summary>Sets an interrupt's flag bit and queues the interrupt if its enable bit is set.</summary>
    public void SetInterruptFlag(AvrInterruptConfig interrupt)
    {
        bool wasSet;
        if (interrupt.InverseFlag)
        {
            wasSet = 0 == (Bus.Peek(interrupt.FlagRegister) & interrupt.FlagMask);
            Bus.Poke(interrupt.FlagRegister, (byte)(Bus.Peek(interrupt.FlagRegister) & ~interrupt.FlagMask));
        }
        else
        {
            wasSet = 0 != (Bus.Peek(interrupt.FlagRegister) & interrupt.FlagMask);
            Bus.Poke(interrupt.FlagRegister, (byte)(Bus.Peek(interrupt.FlagRegister) | interrupt.FlagMask));
        }
        if (!wasSet)
        {
            InterruptFlagRaised?.Invoke(interrupt);
        }
        if (0 != (Bus.Peek(interrupt.EnableRegister) & interrupt.EnableMask))
        {
            QueueInterrupt(interrupt);
        }
    }

    /// <summary>
    /// Updates an interrupt after its enable register is written with <paramref name="registerValue"/>: queues it if it
    /// is now enabled and its flag is active, or removes it from the queue if it is now disabled.
    /// </summary>
    public void UpdateInterruptEnable(AvrInterruptConfig interrupt, byte registerValue)
    {
        if (0 != (registerValue & interrupt.EnableMask))
        {
            bool bitSet = 0 != (Bus.Peek(interrupt.FlagRegister) & interrupt.FlagMask);
            if (interrupt.InverseFlag ? !bitSet : bitSet)
            {
                QueueInterrupt(interrupt);
            }
        }
        else
        {
            ClearInterrupt(interrupt, false);
        }
    }

    /// <summary>Makes the next <see cref="Tick"/> take no interrupt; RETI and SEI call this.</summary>
    public void DeferInterruptsOneInstruction() => interruptDeferred = true;

    /// <summary>Marks an interrupt pending.</summary>
    public void QueueInterrupt(AvrInterruptConfig interrupt)
    {
        int address = interrupt.Address;
        pendingInterrupts[address] = interrupt;
        if (-1 == NextInterrupt || NextInterrupt > address)
        {
            NextInterrupt = address;
        }
        if (address > MaxInterrupt)
        {
            MaxInterrupt = address;
        }
    }

    /// <summary>Removes an interrupt from the queue and, when <paramref name="clearFlag"/> is true, clears its flag.</summary>
    public void ClearInterrupt(AvrInterruptConfig interrupt, bool clearFlag = true)
    {
        int address = interrupt.Address;
        if (clearFlag)
        {
            Bus.Poke(interrupt.FlagRegister, (byte)(Bus.Peek(interrupt.FlagRegister) & ~interrupt.FlagMask));
        }
        if (null == pendingInterrupts[address])
        {
            return;
        }
        pendingInterrupts[address] = null;
        if (NextInterrupt == address)
        {
            NextInterrupt = -1;
            for (int i = address + 1; i <= MaxInterrupt; ++i)
            {
                if (null != pendingInterrupts[i])
                {
                    NextInterrupt = i;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Handles a write to a flag register: on AVR, writing 1 to a flag bit clears the flag. Clears the interrupt when
    /// <paramref name="registerValue"/> has its flag bit set.
    /// </summary>
    public void ClearInterruptByFlag(AvrInterruptConfig interrupt, int registerValue)
    {
        if (0 != (registerValue & interrupt.FlagMask))
        {
            Bus.Poke(interrupt.FlagRegister, (byte)(Bus.Peek(interrupt.FlagRegister) & ~interrupt.FlagMask));
            ClearInterrupt(interrupt);
        }
    }

    /// <summary>
    /// Runs the clock events that are due, then takes the highest-priority pending interrupt if interrupts are
    /// enabled, unless the last instruction was RETI or SEI. Call after each instruction.
    /// </summary>
    public void Tick()
    {
        Events.RunDue();

        if (null != wakeAt && Cycles >= wakeAt)
        {
            // The oscillator has started: the CPU runs again, and takes the interrupt if it is still pending (a low
            // level that ended during the start-up time wakes the CPU without one).
            Sleeping = false;
            Cycles += SleepWakeUpCycles;
        }

        int next = NextInterrupt;
        if (interruptDeferred)
        {
            interruptDeferred = false;
        }
        else if (InterruptsEnabled && 0 <= next && Cycles >= InterruptsBlockedUntil && Cycles >= StalledUntil
            && InterruptsAllowed && null == Unsupported)
        {
            var interrupt = pendingInterrupts[next]!;
            if (Sleeping)
            {
                if (0 < SleepStartupCycles)
                {
                    if (null == wakeAt)
                    {
                        wakeAt = Cycles + SleepStartupCycles;
                        Events.Add(() => { }, SleepStartupCycles); // so a run loop advances to the wake-up
                    }
                    return;
                }
                Sleeping = false;
                Cycles += SleepWakeUpCycles;
            }
            AvrInterrupt.Raise(this, interrupt.Address);
            if (!interrupt.Constant)
            {
                ClearInterrupt(interrupt);
            }
        }
    }
}
