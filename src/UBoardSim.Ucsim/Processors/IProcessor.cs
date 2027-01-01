// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// One processor as uCSim's app, exercise checker, and command-line tool use it: assembling and listing a program,
/// running, stepping, and stepping back, the registers (described by name, width, role, and named flag bits), memory,
/// the stack, saved states, the instruction reference and step explanations, and the debug target. Each processor is
/// an adapter over a core and a chip from uBoardSim's processor cores (docs/reference/processor-cores.md); the 68HC11's is
/// <see cref="Hc11Processor"/>. A processor runs one program at a time and is not thread-safe.
/// </summary>
public interface IProcessor
{
    /// <summary>Which processor this is.</summary>
    ProcessorInfo Info { get; }

    /// <summary>About's paragraph on what is simulated (for the 68HC11: which part, the registers, the E clock).</summary>
    string AboutText { get; }

    // ------------------------------------------------------------------ choices

    /// <summary>What the processor's assembler writes before a hexadecimal number: "$" for the 68HC11, "0x" for the
    /// GNU assemblers. The app writes addresses and values the same way.</summary>
    string HexPrefix { get; }

    /// <summary>A short program to start with.</summary>
    string SampleProgram { get; }

    /// <summary>What Variable Watch says about where its rows come from.</summary>
    string VariablesNote { get; }

    /// <summary>What the app says when the program has ended (<see cref="RunOutcome.Stopped"/>).</summary>
    string EndedText { get; }

    /// <summary>The processor modes (memory maps), in the order Settings lists them.</summary>
    IReadOnlyList<ProcessorModeChoice> Modes { get; }

    /// <summary>The mode, an index into <see cref="Modes"/>.</summary>
    int ModeIndex { get; set; }

    /// <summary>The on or off choices Settings offers for this processor.</summary>
    IReadOnlyList<ProcessorOption> Options { get; }

    bool GetOption(string id);

    /// <summary>Sets an option; it takes effect at the next <see cref="Assemble"/> or <see cref="Load"/>.</summary>
    void SetOption(string id, bool on);

    // ------------------------------------------------------------------ assembler

    /// <summary>Assembles a source text with the current options.</summary>
    AssembledProgram Assemble(string source);

    /// <summary>The List View's rows, with tabs expanded to <paramref name="tabWidth"/>.</summary>
    IReadOnlyList<ListingRow> Listing(AssembledProgram program, string fileName, int tabWidth);

    /// <summary>The listing file's text (the 68HC11's .LST in Wookie's format).</summary>
    string ListingText(AssembledProgram program, string fileName);

    /// <summary>The object file's text (the 68HC11's S19), or null when the program did not assemble.</summary>
    string? ObjectText(AssembledProgram program);

    /// <summary>The object file's extension, such as ".s19".</summary>
    string ObjectExtension { get; }

    /// <summary>Assembly source for the program in an object file of any assembler (Intel HEX, or S-records for the 68HC11), which
    /// assembles to the file's bytes.</summary>
    /// <exception cref="ObjectFiles.ObjectFileException">The file is damaged, or its program does not fit this processor.</exception>
    ObjectFiles.ObjectSource SourceFromObject(string text, string fileName);

    /// <summary>The current mode's memory map.</summary>
    IReadOnlyList<MapRegion> MemoryRegions();

    /// <summary>The program's code, data, and reserved blocks in the current mode.</summary>
    IReadOnlyList<MapBlock> ProgramBlocks(AssembledProgram program);

    // ------------------------------------------------------------------ running

    /// <summary>The program loaded last, or null.</summary>
    AssembledProgram? Program { get; }

    /// <summary>
    /// Clears memory, loads the program, and resets the processor. <paramref name="isReset"/> is true for Reset and
    /// false for Assemble (they differ where the processor's reference simulator starts after Assemble).
    /// </summary>
    void Load(AssembledProgram program, bool isReset = false);

    /// <summary>The program's bytes that <see cref="Load"/> could not place, where the mode has no memory.</summary>
    IReadOnlyList<int> UnmappedProgramBytes { get; }

    /// <summary>The status line for <see cref="UnmappedProgramBytes"/>, or null when there are none.</summary>
    string? UnmappedProgramWarning { get; }

    /// <summary>Runs one instruction (or takes one interrupt).</summary>
    RunOutcome Step();

    /// <summary>Runs up to <paramref name="maxInstructions"/> instructions; a waiting processor that an interrupt
    /// can wake keeps running.</summary>
    RunOutcome Run(int maxInstructions);

    /// <summary>How many instructions <see cref="StepBack"/> can undo.</summary>
    int HistoryLimit { get; }

    bool CanStepBack { get; }

    /// <summary>Undoes the last instruction; false when there is nothing to undo.</summary>
    bool StepBack();

    /// <summary>Forgets the instructions that could be undone.</summary>
    void ClearHistory();

    /// <summary>The last run-time error, worded for the status line, or null.</summary>
    string? LastError { get; }

    /// <summary>The address of the instruction that ran last, or null.</summary>
    int? LastInstructionAddress { get; }

    long InstructionCount { get; }

    /// <summary>The processor's clock cycles since reset (the 68HC11's E clock).</summary>
    long Cycles { get; }

    /// <summary>What to add to a status message about the run (for the 68HC11, a STOP that did nothing because S was
    /// set); "" for nothing.</summary>
    string RunNote { get; }

    /// <summary>The instruction breakpoints, by address: a run stops after the instruction there, as in Wookie.</summary>
    ISet<int> Breakpoints { get; }

    /// <summary>The register or variable breakpoint, or null.</summary>
    DataBreak? DataBreakpoint { get; set; }

    /// <summary>The interrupt lines a button can hold active, such as "IRQ" and "XIRQ".</summary>
    IReadOnlyList<string> InterruptLines { get; }

    /// <summary>Holds an interrupt line active or lets it go.</summary>
    void SetInterruptLine(string name, bool active);

    /// <summary>Called for every data read and write with the address of the instruction making it, the data
    /// address, and whether it is a write; the exercise checker's subroutine rules use it. Null in normal use.</summary>
    Action<int, int, bool>? AccessObserver { get; set; }

    // ------------------------------------------------------------------ registers

    /// <summary>The registers, in the CPU panel's order; the flags register last. A register pair that is also two
    /// registers (the 68HC11's ACCD, the AVR's X, Y, and Z) is listed as a register of its own.</summary>
    IReadOnlyList<ProcessorRegister> Registers { get; }

    long ReadRegister(int index);

    /// <summary>Writes a register from the user interface (Step Back's history starts again).</summary>
    void WriteRegister(int index, long value);

    /// <summary>The program counter, as an address of <see cref="CodeSpace"/> (on the AVR a byte address, as the GNU
    /// tools give it).</summary>
    int ProgramCounter { get; }

    // ------------------------------------------------------------------ I/O registers

    /// <summary>The peripherals the I/O Registers panel shows.</summary>
    IReadOnlyList<Peripheral> Peripherals { get; }

    /// <summary>An I/O register's value now, without what reading it does in the chip.</summary>
    int ReadPeripheral(PeripheralRegister register);

    /// <summary>Writes an I/O register from the user interface as the program would (Step Back's history starts again). A
    /// register that reads the pins drives them from outside instead.</summary>
    void WritePeripheral(PeripheralRegister register, int value);

    // ------------------------------------------------------------------ pins and the serial port

    /// <summary>The pins that take a voltage, by the peripheral that reads them.</summary>
    IReadOnlyList<AnalogInput> AnalogInputs => [];

    /// <summary>The voltage applied to an input (an index into <see cref="AnalogInputs"/>).</summary>
    double AnalogVoltage(int input) => 0;

    /// <summary>Applies a voltage to an input from outside, which stays over a reset (Step Back's history starts again).</summary>
    void SetAnalogVoltage(int input, double volts) => throw new NotSupportedException();

    /// <summary>The frequency of the clock that <see cref="Cycles"/> counts, in hertz.</summary>
    double ClockHz { get; }

    /// <summary>The clock in words, such as "an E clock of 2 MHz".</summary>
    string ClockText { get; }

    /// <summary>The pins the Pin Scope can show, by the chip's names.</summary>
    IReadOnlyList<string> ScopePins { get; }

    /// <summary>The level changes of a pin (an index into <see cref="ScopePins"/>), oldest first: the level at
    /// <paramref name="sinceCycle"/> and each change after it, and before it enough to measure a period.</summary>
    IReadOnlyList<UBoardSim.Mc68hc11.Edge> PinEdges(int pin, long sinceCycle);

    /// <summary>Gives the bytes of a file that a program includes, by its name in the program; null when no file can be had.</summary>
    Func<string, byte[]?>? ReadFile
    {
        get => null;
        set { }
    }

    /// <summary>The serial port that the Serial Port panel shows, or null when none is simulated.</summary>
    ISerialPort? Serial { get; }

    /// <summary>All the serial ports that the panel can show, <see cref="Serial"/> first.</summary>
    IReadOnlyList<ISerialPort> SerialPorts => Serial is { } serial ? [serial] : [];

    /// <summary>The cache between the CPU and its flash, or null for a processor without one.</summary>
    ProcessorCache? Cache => null;

    /// <summary>Whether a program in its last loop goes on while the chip still does something on its pins, such as a timer
    /// driving an output. The exercise checker turns it off: there the last loop is the program's end.</summary>
    bool PeripheralsRunOn { get; set; }

    // ------------------------------------------------------------------ memory and the stack

    /// <summary>
    /// The processor's memory spaces. The first is the data space, which holds the variables and the stack; a
    /// processor with one address space (the 68HC11) has only it. A Harvard processor such as the AVR adds its
    /// program space (flash).
    /// </summary>
    IReadOnlyList<MemorySpace> MemorySpaces { get; }

    /// <summary>The index in <see cref="MemorySpaces"/> of the space that holds the instructions: the addresses of the
    /// program counter, the listing, <see cref="Breakpoints"/>, and <see cref="LastInstructionAddress"/> are in it.
    /// </summary>
    int CodeSpace { get; }

    /// <summary>True when the current mode has memory at the address of space <paramref name="space"/>.</summary>
    bool IsMapped(int address, int space = 0);

    /// <summary>The byte at an address for display, without side effects; <paramref name="initialized"/> is false
    /// for a byte the program never wrote. In a space whose addresses count words, the address counts bytes.</summary>
    byte Peek(int address, out bool initialized, int space = 0);

    /// <summary>Writes one byte from the user interface (Step Back's history starts again).</summary>
    void Poke(int address, byte value, int space = 0);

    /// <summary>Sets every byte of the data space to 0 without loading the program again.</summary>
    void ClearMemory();

    /// <summary>Whether a value of several bytes has its low byte first in memory.</summary>
    bool LittleEndian { get; }

    /// <summary>A variable's value, as Variable Watch shows it.</summary>
    int ReadVariable(WatchVariable variable);

    /// <summary>Writes a variable from the user interface (Step Back's history starts again).</summary>
    void WriteVariable(WatchVariable variable, int value);

    /// <summary>True once the program has set the stack pointer.</summary>
    bool StackDefined { get; }

    /// <summary>The stack pointer.</summary>
    int StackPointer { get; }

    /// <summary>The stack pointer's value when the stack was defined.</summary>
    int StackBase { get; }

    /// <summary>What is on the stack, a byte or a word at a time, labeled by its source.</summary>
    IReadOnlyList<StackSlot> StackContents();

    // ------------------------------------------------------------------ saved states

    /// <summary>Everything the processor holds now except its settings and breakpoints.</summary>
    ProcessorState SaveState();

    /// <summary>Puts back a state from <see cref="SaveState"/> of this processor.</summary>
    void RestoreState(ProcessorState state);

    // ------------------------------------------------------------------ explaining

    /// <summary>The instruction reference.</summary>
    IInstructionReference Reference { get; }

    /// <summary>The instruction at the program counter, or null when there is none.</summary>
    NextInstruction? Next();

    /// <summary>What the last instruction did and why, or null after an interrupt, a wait, or an error.</summary>
    StepExplanation? ExplainLastStep();

    // ------------------------------------------------------------------ debugging

    /// <summary>A debugger's breakpoints, watchpoints, steps, and halts, which halt before an instruction.</summary>
    CoreExecutionControl Execution { get; }

    /// <summary>The core family's debug target (<c>IHc11DebugTarget</c>, <c>IAvrDebugTarget</c>,
    /// <c>IRiscVDebugTarget</c>, or <c>IArmDebugTarget</c>).</summary>
    object DebugTarget { get; }
}
