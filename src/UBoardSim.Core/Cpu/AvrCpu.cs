// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/cpu.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals;

namespace UBoardSim.Core.Cpu;

/// <summary>
/// Called when an instruction writes a data-space address that has a hook. Return true to keep the CPU from storing
/// <paramref name="value"/> itself (the peripheral stores what it needs). <paramref name="mask"/> holds the bits the
/// instruction meant to change: 0xFF for a byte write, one bit for SBI and CBI.
/// </summary>
public delegate bool CpuMemoryHook(byte value, byte oldValue, ushort address, byte mask);

/// <summary>Called when an instruction reads a data-space address (32 or above) that has a read hook.</summary>
public delegate byte CpuMemoryReadHook(ushort address);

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

/// <summary>
/// The AVR CPU state: program memory, data space (registers, I/O registers, and SRAM), the program counter, the
/// cycle counter, pending interrupts, and scheduled clock events. <see cref="AvrInstruction.Execute"/> runs one
/// instruction; <see cref="Tick"/> then runs any due clock event and takes a pending interrupt.
/// </summary>
public sealed class AvrCpu
{
    /// <summary>Data-space bytes below SRAM: 32 registers, 64 I/O registers, and 160 extended I/O registers.</summary>
    public const int RegisterSpace = 0x100;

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
    private ClockEventEntry? nextClockEvent;

    /// <summary>Spent clock-event entries, reused to avoid allocating new ones.</summary>
    private readonly Stack<ClockEventEntry> clockEventPool = new();

    private sealed class ClockEventEntry(long cycles, Action callback)
    {
        public long Cycles = cycles;
        public Action Callback = callback;
        public ClockEventEntry? Next;
    }

    /// <summary>Program memory (flash), one 16-bit word per element.</summary>
    public ushort[] ProgramMemory { get; }

    /// <summary>Data space: registers at 0x00-0x1F, I/O registers at 0x20-0xFF, then SRAM.</summary>
    public byte[] Data { get; }

    /// <summary>Read hooks by data-space address (consulted for addresses 32 and above).</summary>
    public CpuMemoryReadHook?[] ReadHooks { get; }

    /// <summary>Write hooks by data-space address.</summary>
    public CpuMemoryHook?[] WriteHooks { get; }

    /// <summary>True when the program counter has 22 bits (flash larger than 128 KB); otherwise it has 16.</summary>
    public bool Pc22Bits { get; }

    /// <summary>The GPIO ports attached to this CPU, in the order they were created.</summary>
    public List<AvrIoPort> GpioPorts { get; } = [];

    /// <summary>The GPIO ports by the data-space address of their PORTx register.</summary>
    public Dictionary<int, AvrIoPort> GpioByPort { get; } = [];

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
    /// executes no instructions; a run loop advances <see cref="Cycles"/> to <see cref="NextClockEventCycles"/>.
    /// </summary>
    public bool Sleeping { get; set; }

    /// <summary>The cycle on which the next clock event is due, or null when none is scheduled.</summary>
    public long? NextClockEventCycles => nextClockEvent?.Cycles;

    /// <summary>
    /// Set by RETI and SEI: the next <see cref="Tick"/> takes no interrupt, so one more instruction runs before a
    /// pending interrupt is served (datasheet, "Reset and Interrupt Handling").
    /// </summary>
    private bool interruptDeferred;

    /// <summary>The interrupt response time while sleeping is longer by this many cycles (datasheet, "Interrupt Response Time").</summary>
    private const int SleepWakeUpCycles = 4;

    /// <param name="programMemory">Program memory, in 16-bit words.</param>
    /// <param name="sramBytes">Size of the internal SRAM in bytes (avr8js uses 8192 when none is given).</param>
    public AvrCpu(ushort[] programMemory, int sramBytes = 8192)
    {
        ProgramMemory = programMemory;
        Data = new byte[sramBytes + RegisterSpace];
        ReadHooks = new CpuMemoryReadHook?[Data.Length];
        WriteHooks = new CpuMemoryHook?[Data.Length];
        Pc22Bits = ProgramBytesLength > 0x20000;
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
        SP = Data.Length - 1;
        PC = 0;
        Array.Clear(pendingInterrupts);
        NextInterrupt = -1;
        nextClockEvent = null;
        interruptDeferred = false;
        Sleeping = false;
    }

    /// <summary>Reads a data-space byte the way an instruction does, through a read hook if one is set.</summary>
    public byte ReadData(int address)
    {
        if (32 <= address && address < ReadHooks.Length && ReadHooks[address] is { } hook)
        {
            return hook((ushort)address);
        }
        return Peek(address);
    }

    /// <summary>Writes a data-space byte the way an instruction does, through a write hook if one is set.</summary>
    public void WriteData(int address, byte value, byte mask = 0xFF)
    {
        if (0 <= address && address < WriteHooks.Length && WriteHooks[address] is { } hook)
        {
            if (hook(value, Data[address], (ushort)address, mask))
            {
                return;
            }
        }
        Poke(address, value);
    }

    /// <summary>
    /// Runs <paramref name="afterWrite"/> after each write to <paramref name="address"/>, once the write hook already
    /// set there (if any) has run and the value is stored. For a peripheral that depends on another peripheral's
    /// register, such as the analog comparator on ADCSRA.ADEN.
    /// </summary>
    public void AddWriteListener(int address, Action afterWrite)
    {
        var previous = WriteHooks[address];
        WriteHooks[address] = (value, oldValue, hookAddress, mask) =>
        {
            if (!(previous?.Invoke(value, oldValue, hookAddress, mask) ?? false))
            {
                Poke(hookAddress, value);
            }
            afterWrite();
            return true;
        };
    }

    /// <summary>Reads a data-space byte directly (no hooks). Addresses outside data space read as 0.</summary>
    public byte Peek(int address) => (uint)address < (uint)Data.Length ? Data[address] : (byte)0;

    /// <summary>Writes a data-space byte directly (no hooks). Writes outside data space are ignored.</summary>
    public void Poke(int address, int value)
    {
        if ((uint)address < (uint)Data.Length)
        {
            Data[address] = (byte)value;
        }
    }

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
        get => PeekWord(StackPointerAddress);
        set => PokeWord(StackPointerAddress, value);
    }

    /// <summary>Status register.</summary>
    public byte SREG => Data[StatusRegisterAddress];

    /// <summary>The I bit of SREG (global interrupt enable).</summary>
    public bool InterruptsEnabled => 0 != (SREG & 0x80);

    /// <summary>X register pair (R27:R26).</summary>
    public ushort X
    {
        get => PeekWord(XAddress);
        set => PokeWord(XAddress, value);
    }

    /// <summary>Y register pair (R29:R28).</summary>
    public ushort Y
    {
        get => PeekWord(YAddress);
        set => PokeWord(YAddress, value);
    }

    /// <summary>Z register pair (R31:R30).</summary>
    public ushort Z
    {
        get => PeekWord(ZAddress);
        set => PokeWord(ZAddress, value);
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
            wasSet = 0 == (Data[interrupt.FlagRegister] & interrupt.FlagMask);
            Data[interrupt.FlagRegister] &= (byte)~interrupt.FlagMask;
        }
        else
        {
            wasSet = 0 != (Data[interrupt.FlagRegister] & interrupt.FlagMask);
            Data[interrupt.FlagRegister] |= interrupt.FlagMask;
        }
        if (!wasSet)
        {
            InterruptFlagRaised?.Invoke(interrupt);
        }
        if (0 != (Data[interrupt.EnableRegister] & interrupt.EnableMask))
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
            bool bitSet = 0 != (Data[interrupt.FlagRegister] & interrupt.FlagMask);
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
            Data[interrupt.FlagRegister] &= (byte)~interrupt.FlagMask;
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
            Data[interrupt.FlagRegister] &= (byte)~interrupt.FlagMask;
            ClearInterrupt(interrupt);
        }
    }

    /// <summary>
    /// Schedules <paramref name="callback"/> to run from <see cref="Tick"/> once at least <paramref name="cycles"/>
    /// cycles (minimum 1) have passed. Returns the callback, which identifies the event for
    /// <see cref="UpdateClockEvent"/> and <see cref="ClearClockEvent"/>.
    /// </summary>
    public Action AddClockEvent(Action callback, long cycles)
    {
        cycles = Cycles + Math.Max(1, cycles);
        ClockEventEntry entry;
        if (clockEventPool.TryPop(out var pooled))
        {
            entry = pooled;
            entry.Cycles = cycles;
            entry.Callback = callback;
        }
        else
        {
            entry = new ClockEventEntry(cycles, callback);
        }
        var clockEvent = nextClockEvent;
        ClockEventEntry? lastItem = null;
        while (null != clockEvent && clockEvent.Cycles < cycles)
        {
            lastItem = clockEvent;
            clockEvent = clockEvent.Next;
        }
        if (null != lastItem)
        {
            lastItem.Next = entry;
            entry.Next = clockEvent;
        }
        else
        {
            nextClockEvent = entry;
            entry.Next = clockEvent;
        }
        return callback;
    }

    /// <summary>Reschedules a pending clock event. Returns false when the event is not scheduled.</summary>
    public bool UpdateClockEvent(Action callback, long cycles)
    {
        if (ClearClockEvent(callback))
        {
            AddClockEvent(callback, cycles);
            return true;
        }
        return false;
    }

    /// <summary>Removes a pending clock event. Returns false when the event is not scheduled.</summary>
    public bool ClearClockEvent(Action callback)
    {
        var clockEvent = nextClockEvent;
        if (null == clockEvent)
        {
            return false;
        }
        ClockEventEntry? lastItem = null;
        while (null != clockEvent)
        {
            if (clockEvent.Callback == callback)
            {
                if (null != lastItem)
                {
                    lastItem.Next = clockEvent.Next;
                }
                else
                {
                    nextClockEvent = clockEvent.Next;
                }
                if (10 > clockEventPool.Count)
                {
                    clockEventPool.Push(clockEvent);
                }
                return true;
            }
            lastItem = clockEvent;
            clockEvent = clockEvent.Next;
        }
        return false;
    }

    /// <summary>
    /// Runs the clock events that are due, then takes the highest-priority pending interrupt if interrupts are
    /// enabled, unless the last instruction was RETI or SEI. Call after each instruction.
    /// </summary>
    public void Tick()
    {
        // Run every event that is due, in order. Remove each event before running it, so a callback that resets the
        // CPU or schedules events changes the queue that remains.
        for (var clockEvent = nextClockEvent; null != clockEvent && clockEvent.Cycles <= Cycles; clockEvent = nextClockEvent)
        {
            var callback = clockEvent.Callback;
            nextClockEvent = clockEvent.Next;
            if (10 > clockEventPool.Count)
            {
                clockEventPool.Push(clockEvent);
            }
            callback();
        }

        int next = NextInterrupt;
        if (interruptDeferred)
        {
            interruptDeferred = false;
        }
        else if (InterruptsEnabled && 0 <= next)
        {
            var interrupt = pendingInterrupts[next]!;
            if (Sleeping)
            {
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
