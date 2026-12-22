// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/cpu.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>
/// Called when an instruction writes a data-space address that has a hook. Return true to keep the CPU from storing
/// <paramref name="value"/> itself (the peripheral stores what it needs). <paramref name="mask"/> holds the bits the
/// instruction meant to change: 0xFF for a byte write, one bit for SBI and CBI.
/// </summary>
public delegate bool CpuMemoryHook(byte value, byte oldValue, ushort address, byte mask);

/// <summary>
/// A clock that the sleep modes and the Power Reduction Register can stop. <see cref="System"/> never stops (the
/// watchdog oscillator, the EEPROM timing, and the world outside the chip); <see cref="Io"/> is the I/O clock as the
/// external interrupt edge detection and the analog comparator use it; the others are the clocks of single
/// peripherals.
/// </summary>
public enum ClockDomain { System, Io, Timer0, Timer1, Timer2, Spi, Usart, Twi, Adc, Timer3, Timer4, Timer5, Usart1, Usart2, Usart3, Usi }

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
/// cycle counter, pending interrupts, and scheduled clock events. <see cref="AvrInstruction.Execute"/> runs one
/// instruction; <see cref="Tick"/> then runs any due clock event and takes a pending interrupt.
/// </summary>
public sealed class AvrCpu
{
    /// <summary>
    /// Data-space bytes below SRAM: 32 registers, 64 I/O registers, and the extended I/O registers. 0x100 on the
    /// ATmega328P (160 extended I/O registers) and 0x200 on the ATmega2560 (416).
    /// </summary>
    public int RegisterSpace { get; }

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
        public ClockDomain Domain;
        public ClockEventEntry? Next;
    }

    /// <summary>The events of frozen clock domains, each with the cycles it had left when its domain froze.</summary>
    private readonly List<(ClockEventEntry Entry, long Remaining)> parkedEvents = [];

    /// <summary>One bit for each frozen <see cref="ClockDomain"/>.</summary>
    private int frozenDomains;

    /// <summary>The cycle on which each domain last froze.</summary>
    private readonly long[] frozenSince = new long[Enum.GetValues<ClockDomain>().Length];

    /// <summary>The clock domain of each data-space address that belongs to a peripheral, for the PRR access rule.</summary>
    private readonly ClockDomain[] addressDomains;

    /// <summary>Program memory (flash), one 16-bit word per element.</summary>
    public ushort[] ProgramMemory { get; }

    /// <summary>Data space: registers at 0x00-0x1F, I/O registers from 0x20 up to <see cref="RegisterSpace"/>, then SRAM.</summary>
    public byte[] Data { get; }

    /// <summary>Read hooks by data-space address (consulted for addresses 32 and above).</summary>
    public CpuMemoryReadHook?[] ReadHooks { get; }

    /// <summary>Write hooks by data-space address.</summary>
    public CpuMemoryHook?[] WriteHooks { get; }

    /// <summary>True when the program counter has 22 bits (flash larger than 128 KB); otherwise it has 16.</summary>
    public bool Pc22Bits { get; }

    /// <summary>
    /// The instructions this chip has beyond the core set. An instruction of a group the chip lacks stops the CPU
    /// (<see cref="Unsupported"/>). The default, <see cref="AvrInstructionGroups.All"/>, is for a CPU with no chip.
    /// </summary>
    public AvrInstructionGroups Instructions { get; set; } = AvrInstructionGroups.All;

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

    /// <summary>What the chip around the core keeps with it, for its peripherals to find one another; the core does not
    /// use it.</summary>
    public object? ChipState { get; set; }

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
    /// <param name="registerSpace">Data-space bytes below SRAM: 0x100 for the ATmega328P, 0x200 for the ATmega2560.</param>
    public AvrCpu(ushort[] programMemory, int sramBytes = 8192, int registerSpace = 0x100)
    {
        ProgramMemory = programMemory;
        RegisterSpace = registerSpace;
        Data = new byte[sramBytes + RegisterSpace];
        ReadHooks = new CpuMemoryReadHook?[Data.Length];
        WriteHooks = new CpuMemoryHook?[Data.Length];
        Pc22Bits = ProgramBytesLength > 0x20000;
        addressDomains = new ClockDomain[Data.Length];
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
        sleeping = false;
        wakeAt = null;
        InterruptVectorBase = 0;
        InterruptsBlockedUntil = long.MinValue;
        StalledUntil = long.MinValue;
        parkedEvents.Clear();
        frozenDomains = 0;
        RegisterBlockMask = 0;
        Unsupported = null;
    }

    /// <summary>True while the clock of <paramref name="domain"/> is stopped, by the sleep mode or by PRR.</summary>
    public bool IsFrozen(ClockDomain domain) => 0 != (frozenDomains & (1 << (int)domain));

    /// <summary>Raised when a domain's clock runs again, with the number of cycles it was stopped.</summary>
    public event Action<ClockDomain, long>? DomainResumed;

    /// <summary>
    /// Stops and starts clock domains: <paramref name="mask"/> has bit (1 &lt;&lt; domain) set for each domain to stop.
    /// The clock events of a stopping domain wait with the time they have left, and run that much later after it
    /// starts again. <see cref="ClockDomain.System"/> never stops.
    /// </summary>
    public void SetFrozenDomains(int mask)
    {
        mask &= ~(1 << (int)ClockDomain.System);
        int freezing = mask & ~frozenDomains;
        int thawing = frozenDomains & ~mask;
        frozenDomains = mask;
        if (0 != freezing)
        {
            ClockEventEntry? previous = null;
            for (var clockEvent = nextClockEvent; null != clockEvent;)
            {
                var following = clockEvent.Next;
                if (0 != (freezing & (1 << (int)clockEvent.Domain)))
                {
                    if (null == previous)
                    {
                        nextClockEvent = following;
                    }
                    else
                    {
                        previous.Next = following;
                    }
                    clockEvent.Next = null;
                    parkedEvents.Add((clockEvent, Math.Max(0, clockEvent.Cycles - Cycles)));
                }
                else
                {
                    previous = clockEvent;
                }
                clockEvent = following;
            }
            foreach (var domain in Enum.GetValues<ClockDomain>())
            {
                if (0 != (freezing & (1 << (int)domain)))
                {
                    frozenSince[(int)domain] = Cycles;
                }
            }
        }
        if (0 != thawing)
        {
            var resuming = parkedEvents.Where(parked => 0 != (thawing & (1 << (int)parked.Entry.Domain))).ToList();
            parkedEvents.RemoveAll(parked => 0 != (thawing & (1 << (int)parked.Entry.Domain)));
            foreach (var domain in Enum.GetValues<ClockDomain>())
            {
                if (0 != (thawing & (1 << (int)domain)))
                {
                    DomainResumed?.Invoke(domain, Cycles - frozenSince[(int)domain]);
                }
            }
            foreach (var (entry, remaining) in resuming)
            {
                AddClockEvent(entry.Callback, remaining, entry.Domain);
            }
        }
    }

    /// <summary>
    /// Marks <paramref name="addresses"/> as registers of the peripheral clocked by <paramref name="domain"/>: while
    /// PRR stops that clock, they read 0 and ignore writes (datasheet PRR description).
    /// </summary>
    public void SetRegisterDomain(ClockDomain domain, params int[] addresses)
    {
        foreach (int address in addresses)
        {
            if (0 < address && address < addressDomains.Length)
            {
                addressDomains[address] = domain;
            }
        }
    }

    /// <summary>
    /// One bit for each <see cref="ClockDomain"/> whose registers PRR makes inaccessible. Sleep stops clocks without
    /// this: the CPU does not run then, and a debugger can still read the registers.
    /// </summary>
    public int RegisterBlockMask { get; set; }

    /// <summary>True when <paramref name="address"/> belongs to a peripheral that PRR has shut down.</summary>
    private bool RegisterBlocked(int address) =>
        (uint)address < (uint)addressDomains.Length && ClockDomain.System != addressDomains[address]
        && 0 != (RegisterBlockMask & (1 << (int)addressDomains[address]));

    /// <summary>The data space above internal SRAM when an external memory interface maps it, or null.</summary>
    public IExternalDataSpace? ExternalData { get; set; }

    /// <summary>True when <paramref name="address"/> is above internal SRAM and the external memory interface maps it.</summary>
    private bool IsExternal(int address) =>
        (uint)address >= (uint)Data.Length && 0xFFFF >= address && true == ExternalData?.Enabled;

    /// <summary>Data addresses whose reads by an instruction set <see cref="WatchHit"/>, for a debugger's read
    /// watchpoints; null for none.</summary>
    public HashSet<int>? WatchedReads { get; set; }

    /// <summary>Data addresses whose writes by an instruction set <see cref="WatchHit"/>, for a debugger's write
    /// watchpoints; null for none.</summary>
    public HashSet<int>? WatchedWrites { get; set; }

    /// <summary>The last watched access: its data address and whether it was a write. A debugger clears it.</summary>
    public (int Address, bool Write)? WatchHit { get; set; }

    /// <summary>
    /// The period at which the data space repeats past its end, or 0 where accesses past the end read 0 and write
    /// nothing. With a period, an address past the end is taken modulo the period, and one past the end of SRAM within
    /// the period repeats SRAM from <see cref="SramStart"/> (the ATtiny2313A: 0x100 repeats 0x00, and 0xE0 repeats
    /// 0x60).
    /// </summary>
    public int DataSpaceRepeat { get; set; }

    /// <summary>The first data address of internal SRAM, for <see cref="DataSpaceRepeat"/>.</summary>
    public int SramStart { get; set; } = 0x100;

    /// <summary>The address <paramref name="address"/> reaches, with <see cref="DataSpaceRepeat"/>.</summary>
    private int Repeated(int address)
    {
        if (0 == DataSpaceRepeat || (uint)address < (uint)Data.Length || 0 > address)
        {
            return address;
        }
        int inPeriod = address % DataSpaceRepeat;
        return inPeriod < SramStart ? inPeriod : SramStart + (inPeriod - SramStart) % (Data.Length - SramStart);
    }

    /// <summary>Called for each byte an instruction, a push or pop, a call or return, or an interrupt reads from or
    /// writes to data space, with its address and whether it is a write; null when no one looks.</summary>
    public Action<int, bool>? DataAccessed { get; set; }

    /// <summary>
    /// Reads a data-space byte the way an instruction does: through a read hook if one is set, or from external memory
    /// (adding the access's extra cycles) above internal SRAM.
    /// </summary>
    public byte ReadData(int address)
    {
        if (null != WatchedReads && WatchedReads.Contains(address))
        {
            WatchHit = (address, false);
        }
        address = Repeated(address);
        DataAccessed?.Invoke(address, false);
        if (IsExternal(address))
        {
            Cycles += ExternalData!.ByteAccessCycles(address);
            return ExternalData.Read(address);
        }
        if (RegisterBlocked(address))
        {
            return 0;
        }
        if (32 <= address && address < ReadHooks.Length && ReadHooks[address] is { } hook)
        {
            return hook((ushort)address);
        }
        return Peek(address);
    }

    /// <summary>
    /// Writes a data-space byte the way an instruction does: through a write hook if one is set, or to external memory
    /// (adding the access's extra cycles) above internal SRAM.
    /// </summary>
    public void WriteData(int address, byte value, byte mask = 0xFF)
    {
        if (null != WatchedWrites && WatchedWrites.Contains(address))
        {
            WatchHit = (address, true);
        }
        address = Repeated(address);
        DataAccessed?.Invoke(address, true);
        if (IsExternal(address))
        {
            Cycles += ExternalData!.ByteAccessCycles(address);
            ExternalData.Write(address, value);
            return;
        }
        if (RegisterBlocked(address))
        {
            return;
        }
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

    /// <summary>
    /// Reads a stack byte for PUSH, POP, and the return addresses: without hooks (as <see cref="Peek"/>), or from
    /// external memory above internal SRAM. A one-byte access (<paramref name="oneByte"/>) adds the external access's
    /// extra cycles; a return address adds them once with <see cref="ChargeReturnAddress"/>.
    /// </summary>
    public byte ReadStack(int address, bool oneByte = false)
    {
        address &= StackPointerMask;
        DataAccessed?.Invoke(address, false);
        if (!IsExternal(address))
        {
            return Peek(address);
        }
        if (oneByte)
        {
            Cycles += ExternalData!.ByteAccessCycles(address);
        }
        return ExternalData!.Read(address);
    }

    /// <summary>Writes a stack byte; see <see cref="ReadStack"/>.</summary>
    public void WriteStack(int address, int value, bool oneByte = false)
    {
        address &= StackPointerMask;
        DataAccessed?.Invoke(address, true);
        if (!IsExternal(address))
        {
            Poke(address, value);
            return;
        }
        if (oneByte)
        {
            Cycles += ExternalData!.ByteAccessCycles(address);
        }
        ExternalData!.Write(address, (byte)value);
    }

    /// <summary>Adds the extra cycles of a three-byte return address pushed or popped at <paramref name="address"/>
    /// (its lowest byte), when that is external memory.</summary>
    public void ChargeReturnAddress(int address)
    {
        if (IsExternal(address))
        {
            Cycles += ExternalData!.ReturnAddressCycles(address);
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

    /// <summary>True while MCUCR.PUD disables the pull-ups of every port.</summary>
    public bool PullUpsDisabled { get; set; }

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
        get => PeekWord(StackPointerAddress) & StackPointerMask;
        set => PokeWord(StackPointerAddress, value & StackPointerMask);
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
    public Action AddClockEvent(Action callback, long cycles) => AddClockEvent(callback, cycles, ClockDomain.System);

    /// <summary>
    /// Schedules <paramref name="callback"/> in the clock domain <paramref name="domain"/>: while the domain's clock is
    /// stopped, the event waits, and the cycles it has left count only while the clock runs.
    /// </summary>
    public Action AddClockEvent(Action callback, long cycles, ClockDomain domain)
    {
        if (IsFrozen(domain))
        {
            parkedEvents.Add((new ClockEventEntry(0, callback) { Domain = domain }, Math.Max(1, cycles)));
            return callback;
        }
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
        entry.Domain = domain;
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
        if (RemoveClockEvent(callback, out var domain))
        {
            AddClockEvent(callback, cycles, domain);
            return true;
        }
        return false;
    }

    /// <summary>Removes a pending clock event. Returns false when the event is not scheduled.</summary>
    public bool ClearClockEvent(Action callback) => RemoveClockEvent(callback, out _);

    private bool RemoveClockEvent(Action callback, out ClockDomain domain)
    {
        int parked = parkedEvents.FindIndex(item => item.Entry.Callback == callback);
        if (0 <= parked)
        {
            domain = parkedEvents[parked].Entry.Domain;
            parkedEvents.RemoveAt(parked);
            return true;
        }
        domain = ClockDomain.System;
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
                domain = clockEvent.Domain;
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
                        AddClockEvent(() => { }, SleepStartupCycles); // so a run loop advances to the wake-up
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
