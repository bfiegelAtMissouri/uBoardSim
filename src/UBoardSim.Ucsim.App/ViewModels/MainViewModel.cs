// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UBoardSim.Hc11;
using UBoardSim.Ucsim;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>The Run speeds: the timer interval and the instructions run at each tick. Full speed runs 20,000
    /// instructions every 30 ms; the slow speeds let the List View follow the program.</summary>
    private static readonly (string Name, int IntervalMs, int PerTick)[] Speeds =
    {
        ("Full speed", 30, 20_000),
        ("1,000 per second", 30, 30),
        ("100 per second", 30, 3),
        ("10 per second", 100, 1),
        ("2 per second", 500, 1),
    };

    public string[] RunSpeeds { get; } = Speeds.Select(x => x.Name).ToArray();

    /// <summary>The chosen Run speed (an index into <see cref="RunSpeeds"/>).</summary>
    [ObservableProperty] private int runSpeedIndex;

    private (string Name, int IntervalMs, int PerTick) Speed => Speeds[Math.Clamp(RunSpeedIndex, 0, Speeds.Length - 1)];

    /// <summary>At 100 instructions per second or slower, the List View follows the program while it runs.</summary>
    private bool FollowWhileRunning => 2 <= RunSpeedIndex;

    partial void OnRunSpeedIndexChanged(int value) => runTimer.Interval = TimeSpan.FromMilliseconds(Speed.IntervalMs);

    private const int MemoryRowCount = 16;

    private readonly Simulator sim = new() { Mode = ProcessorMode.RugWarriorExpanded };
    private readonly DispatcherTimer runTimer;
    private readonly Dictionary<int, ListingRowViewModel> rowOfAddress = new();
    private readonly byte?[] shownMemory = new byte?[MemoryRowCount * 16];
    private Hc11AssemblyResult? program;
    private ListingRowViewModel? currentRow;
    private bool halted;
    private bool sourceDirty;
    private int memoryStart = 0xC000;

    public MainViewModel()
    {
        runTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        runTimer.Tick += (_, _) => RunTick();
        BuildMemoryMap();

        Registers = new ObservableCollection<RegisterViewModel>
        {
            new("ACCA", 2, () => sim.Cpu.A, Edit(v => sim.Cpu.A = (byte)v), Report),
            new("ACCB", 2, () => sim.Cpu.B, Edit(v => sim.Cpu.B = (byte)v), Report),
            new("ACCD", 4, () => sim.Cpu.D, Edit(v => sim.Cpu.D = (ushort)v), Report),
            new("IX", 4, () => sim.Cpu.X, Edit(v => sim.Cpu.X = (ushort)v), Report),
            new("IY", 4, () => sim.Cpu.Y, Edit(v => sim.Cpu.Y = (ushort)v), Report),
            new("SP", 4, () => sim.Cpu.SP, Edit(v => sim.SetStackPointer((ushort)v)), Report),
            new("PC", 4, () => sim.Cpu.PC, Edit(v => { sim.Cpu.PC = (ushort)v; halted = false; }), Report),
            new("CCR", 2, () => sim.Cpu.CCR, Edit(v => sim.Cpu.CCR = (byte)v), Report),
        };
        string[] names = ["S", "X", "H", "I", "N", "Z", "V", "C"];
        Flags = new ObservableCollection<FlagViewModel>(names.Select((n, i) =>
            new FlagViewModel(n, 0x80 >> i, () => sim.Cpu.CCR, v => { sim.ClearHistory(); sim.Cpu.CCR = v; RefreshRegisters(); StepBackCommand.NotifyCanExecuteChanged(); })));
        for (int i = 0; i < MemoryRowCount; ++i) MemoryRows.Add(new MemoryRowViewModel());
        foreach (var port in Enum.GetValues<PortId>())
            Ports.Add(new PortViewModel(sim, port, SetStatus, () => RefreshAll(scroll: false)));
        Keypad = new KeypadViewModel(sim, () => RefreshAll(scroll: false));
        for (int i = 0; i < IoPorts.Count; ++i)
            ControlRegisters.Add(new ControlRegisterViewModel(i, (offset, value) =>
            {
                sim.Poke(IoPorts.Base + offset, value);
                RefreshAll();
            }, Report));
        ScopePinNames.Add("(off)");
        foreach (var port in Enum.GetValues<PortId>())
            for (int bit = 0; bit < (PortId.D == port ? 6 : 8); ++bit)
            {
                ScopePinNames.Add($"P{port}{bit}");
                scopePins.Add((port, bit));
            }
        for (int i = 0; i < 4; ++i)
        {
            var ch = new ScopeChannelViewModel();
            ch.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ScopeChannelViewModel.PinIndex)) RefreshScope(); };
            ScopeChannels.Add(ch);
        }
        // Default channels: port C bits 0 and 1.
        ScopeChannels[0].PinIndex = 1 + 16;
        ScopeChannels[1].PinIndex = 1 + 17;

        ExerciseCheck = new ExerciseCheckViewModel(() => SourceText);
        Batch = new BatchCheckViewModel(ExerciseCheck);
        SourceText = SampleProgram;
        savedSourceText = SampleProgram;
        sourceDirty = false;
        RefreshAll();
        StatusText = "Ready. Press Assemble (F7).";
    }

    /// <summary>Raised when the current List View row changes and should be scrolled into view.</summary>
    public event Action<ListingRowViewModel>? ScrollToRowRequested;

    // ------------------------------------------------------------------ bindable state

    [ObservableProperty] private string sourceText = "";

    /// <summary>The source as it was last opened or saved.</summary>
    private string savedSourceText = "";

    /// <summary>True when the editor holds changes that were not saved.</summary>
    public bool HasUnsavedChanges => SourceText != savedSourceText;

    /// <summary>Records that the editor's text was just saved.</summary>
    public void MarkSaved() => savedSourceText = SourceText;
    [ObservableProperty] private string fileName = "untitled.asm";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CodeFontSizeText))] private double codeFontSize = 14;

    /// <summary>The code text size for Settings, such as "Size 14" (Avalonia font size, in 1/96-inch units).</summary>
    public string CodeFontSizeText => $"Size {CodeFontSize:0}";

    /// <summary>Shows each instruction's E-clock cycles in the List View (Wookie's counts with Wookie behavior).</summary>
    [ObservableProperty] private bool showCycles;

    partial void OnShowCyclesChanged(bool value)
    {
        foreach (var row in Listing) row.ShowCycles = value;
    }

    /// <summary>Shows tabs (→) and spaces (·) in the Source editor, so a space where a tab belongs is visible.</summary>
    [ObservableProperty] private bool showWhitespace;

    /// <summary>The tab widths offered in Settings, in spaces.</summary>
    public int[] TabWidths { get; } = Enumerable.Range(2, 15).ToArray();     // 2 to 16

    /// <summary>How many spaces a tab takes up in the Source editor and the List View (a tab moves to the next
    /// multiple of this column). Wookie uses 8. The .LST file keeps the tabs as written.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TabWidthIndex))] private int tabWidth = DefaultTabWidth;

    public const int DefaultTabWidth = 8;

    /// <summary>The Settings choice for <see cref="TabWidth"/>.</summary>
    public int TabWidthIndex
    {
        get => Array.IndexOf(TabWidths, TabWidth);
        set { if (0 <= value && TabWidths.Length > value) TabWidth = TabWidths[value]; }
    }

    partial void OnTabWidthChanged(int value)
    {
        if (null == program) return;
        // Rebuild the List View's text with the new width, keeping the current line.
        int current = null == currentRow ? -1 : Listing.IndexOf(currentRow);
        BuildListing(program);
        if (0 <= current && Listing.Count > current) SetCurrentRow(Listing[current], scroll: false);
    }
    [ObservableProperty] private int selectedTab;
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private bool statusIsError;
    [ObservableProperty] private string countersText = "";
    [ObservableProperty] private string memoryAddressText = "C000";
    [ObservableProperty] private string pokeAddressText = "";
    [ObservableProperty] private string pokeValueText = "";
    [ObservableProperty] private string stackHeader = "Undefined";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunButtonText))]
    [NotifyCanExecuteChangedFor(nameof(StepCommand), nameof(AssembleCommand))]
    private bool isRunning;

    public string RunButtonText => IsRunning ? "Stop" : "Run";

    public string WindowTitle => $"{FileName} - uCSim {AppVersion}";

    /// <summary>The build's date and time (YYYY-MM-DD HH:MM), set by Directory.Build.props.</summary>
    public static string AppVersion { get; } =
        typeof(MainViewModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "";

    public ObservableCollection<ListingRowViewModel> Listing { get; } = new();

    /// <summary>The instruction reference on the Help tab.</summary>
    public HelpViewModel Help { get; } = new();

    /// <summary>The exercise checker on the Check Exercise tab.</summary>
    public ExerciseCheckViewModel ExerciseCheck { get; }

    /// <summary>"Check many programs" on the Check Exercise tab.</summary>
    public BatchCheckViewModel Batch { get; }

    /// <summary>What the next instruction does, shown under the List View.</summary>
    [ObservableProperty] private string nextInstructionText = "";

    /// <summary>What the last instruction did and why its flags (or its branch) came out as they did.</summary>
    [ObservableProperty] private string lastInstructionText = "";

    private string? nextMnemonic;

    /// <summary>Opens the Help tab at the next instruction.</summary>
    [RelayCommand]
    private void ExplainNext()
    {
        if (null != nextMnemonic) Help.Show(nextMnemonic);
        SelectedTab = 2;
    }
    public ObservableCollection<RegisterViewModel> Registers { get; }
    public ObservableCollection<FlagViewModel> Flags { get; }
    public ObservableCollection<VariableViewModel> Variables { get; } = new();
    public ObservableCollection<string> StackRows { get; } = new();
    public ObservableCollection<MemoryRowViewModel> MemoryRows { get; } = new();
    public ObservableCollection<PortViewModel> Ports { get; } = new();

    /// <summary>The 16-key keypad on port C.</summary>
    public KeypadViewModel Keypad { get; }
    public ObservableCollection<ControlRegisterViewModel> ControlRegisters { get; } = new();

    /// <summary>The four characters of the display (port B = ASCII, port C low bits = position).</summary>
    public ObservableCollection<string> DisplayChars { get; } = new(["", "", "", ""]);

    /// <summary>The bytes of the four display positions, left to right, for the segment view.</summary>
    public ObservableCollection<int> DisplayCodes { get; } = new([0x20, 0x20, 0x20, 0x20]);

    /// <summary>True: draw the display as 14-segment characters, as Wookie does. False: plain ASCII characters.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DisplayAscii))] private bool displaySegments = true;

    public bool DisplayAscii => !DisplaySegments;

    /// <summary>True when PIOC is not set up for the 4-character display (Wookie shows "Incorrect PIOC Setup").</summary>
    [ObservableProperty] private bool displayPiocIncorrect;

    // ---- Pin Scope

    private readonly List<(PortId Port, int Bit)> scopePins = new();
    public ObservableCollection<string> ScopePinNames { get; } = new();
    public ObservableCollection<ScopeChannelViewModel> ScopeChannels { get; } = new();
    public string[] ScopeSpans { get; } = ["100 cycles", "1,000 cycles", "10,000 cycles", "100,000 cycles", "250,000 cycles"];
    private static readonly long[] ScopeSpanCycles = [100, 1_000, 10_000, 100_000, 250_000];
    [ObservableProperty] private int scopeSpanIndex = 1;
    [ObservableProperty] private bool scopeExpanded;
    [ObservableProperty] private bool registersExpanded;
    [ObservableProperty] private string scopeSpanText = "";

    partial void OnScopeSpanIndexChanged(int value) => RefreshScope();
    partial void OnScopeExpandedChanged(bool value) => RefreshScope();
    partial void OnRegistersExpandedChanged(bool value) => RefreshControlRegisters();

    /// <summary>True in Briefcase mode, the only mode where ports B and C (and so the display) work.</summary>
    public bool PortsBAndCWork => ProcessorMode.Briefcase == sim.Mode;

    public bool HasProgram => null != program;

    /// <summary>Text of the most recent listing, for saving as a .LST file.</summary>
    public string ListingText => null == program ? "" : Hc11ListingWriter.Write(program, FileName);

    /// <summary>S-record text for the most recent successful assembly.</summary>
    public string? S19Text => program is { Success: true } ? Hc11S19Writer.Write(program) : null;

    // ---- processor mode

    /// <summary>The processor modes, in the order of <see cref="ProcessorMode"/>.</summary>
    public string[] Modes { get; } = ["Full Memory", "Briefcase", "Rug Warrior Bootstrap", "Rug Warrior Expanded"];

    /// <summary>The processor mode, an index into <see cref="Modes"/>. Rug Warrior Expanded by default.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ProcessorModeName))] private int modeIndex = (int)ProcessorMode.RugWarriorExpanded;

    /// <summary>The processor mode's name, shown in the CPU panel's title.</summary>
    public string ProcessorModeName => Modes[Math.Clamp(ModeIndex, 0, Modes.Length - 1)];

    // ------------------------------------------------------------------ memory map and number converter

    /// <summary>The regions of the current mode's memory map, with the program's blocks in each.</summary>
    public ObservableCollection<MemoryMapRowViewModel> MemoryMapRows { get; } = new();

    /// <summary>"Part of your program is where Briefcase mode has no memory ...", or "".</summary>
    [ObservableProperty] private string memoryMapWarning = "";

    private void BuildMemoryMap()
    {
        MemoryMapRows.Clear();
        var mode = sim.Mode;
        var blocks = program is { } p ? MemoryLayout.Blocks(p, mode) : [];
        foreach (var region in MemoryLayout.Regions(mode))
        {
            var inRegion = blocks.Where(b => b.Start >= region.Start && b.Start <= region.End).Select(b =>
            {
                string what = b.IsCode ? "Your code" : b.Reserved ? "Reserved (RMB)" : "Your data";
                string range = 1 == b.Size ? $"${b.Start:X4}" : $"${b.Start:X4}-${b.End:X4}";
                string text = $"{what}: {range} ({b.Size} byte{(1 == b.Size ? "" : "s")}{(0 < b.FirstLine ? $", from line {b.FirstLine}" : "")})";
                if (!b.Mapped) text += ": no memory there in this mode. Move it with ORG.";
                return new MemoryMapBlockViewModel(text, !b.Mapped);
            }).ToList();
            string color = region.Kind switch
            {
                RegionKind.Ram => "#3C9D5D",
                RegionKind.Registers => "#3B78C4",
                RegionKind.Vectors => "#8E5BC2",
                _ => "#9A9A9A",
            };
            MemoryMapRows.Add(new MemoryMapRowViewModel($"${region.Start:X4}-${region.End:X4}", region.Name,
                $"{region.Size:N0} bytes. {region.Notes}", color, inRegion));
        }
        MemoryMapWarning = blocks.Any(b => !b.Mapped)
            ? $"Part of the program is where {Modes[ModeIndex]} mode has no memory (marked below)."
            : "";
    }

    /// <summary>The number to convert, written as in the assembler ($7F, %0101, 'A, -5, 200).</summary>
    [ObservableProperty] private string converterInput = "";

    [ObservableProperty] private string converterError = "";

    public ObservableCollection<UBoardSim.Ucsim.NumberForm> ConverterForms { get; } = new();

    partial void OnConverterInputChanged(string value)
    {
        ConverterForms.Clear();
        var forms = UBoardSim.Ucsim.NumberConverter.Convert(value, out string? error);
        foreach (var f in forms) ConverterForms.Add(f);
        ConverterError = error ?? "";
    }

    partial void OnModeIndexChanged(int value)
    {
        StopRunning();
        sim.Mode = (ProcessorMode)Math.Clamp(value, 0, Modes.Length - 1);
        BuildMemoryMap();
        OnPropertyChanged(nameof(PortsBAndCWork));
        if (program is { Success: true })
        {
            sim.Load(program);
            halted = false;
        }
        RefreshAll(markChanges: false);
        SetStatus(sim.Mode switch
        {
            ProcessorMode.Briefcase => "Briefcase mode: no memory is mapped from $0200 to $BFFF. Put code and data at $C000-$FF00.",
            ProcessorMode.RugWarriorBootstrap => "Rug Warrior Bootstrap mode: memory at $0000-$01FF and $8000-$FFFF. The program starts at $0000.",
            ProcessorMode.RugWarriorExpanded => "Rug Warrior Expanded mode: memory at $0000-$01FF and $8000-$FFFF.",
            _ => "Full Memory mode.",
        }, false);
        WarnUnmappedProgram();
    }

    // ---- behavior: Wookie or the Motorola specification

    /// <summary>
    /// Whether the Settings page shows the Behavior choice. Hidden: uCSim always follows the Motorola manual, and a
    /// saved Behavior setting is ignored. Set to true to offer Wookie behavior again.
    /// </summary>
    public bool BehaviorChoiceVisible => false;

    /// <summary>The choices for <see cref="BehaviorIndex"/>, in the order of <see cref="Behavior"/>.</summary>
    public string[] Behaviors { get; } = ["Wookie behavior", "Motorola spec"];

    /// <summary>
    /// 0: give the same results as Wookie 2.3.6, including where Wookie disagrees with the Motorola manual.
    /// 1 (default): follow the Motorola reference manual. WookieQuirks.md lists the differences.
    /// </summary>
    [ObservableProperty] private int behaviorIndex = (int)Hc11Behavior.Specification;

    partial void OnBehaviorIndexChanged(int value)
    {
        StopRunning();
        sim.Behavior = (Hc11Behavior)Math.Clamp(value, 0, Behaviors.Length - 1);
        if (program is { Success: true })
        {
            sim.Load(program);
            halted = false;
        }
        RefreshAll(markChanges: false);
        SetStatus(Hc11Behavior.Wookie == sim.Behavior
            ? "Wookie behavior: results match Wookie 2.3.6, including where Wookie differs from the Motorola manual. Assemble again."
            : "Motorola spec: instructions behave as the Motorola reference manual describes, which differs from Wookie in a few places. Assemble again.", false);
        if (null != program) sourceDirty = true;
        RefreshSimulationCommands();
    }

    // ---- strict Motorola syntax

    /// <summary>
    /// Off (default): also accept the alternate mnemonics and spaces after commas in FCB/FDB lists. On: official Motorola mnemonics only
    /// (CMPD, LDA, STA, ... are errors) and no spaces inside an operand field (FCB 0, 1 is an error).
    /// </summary>
    [ObservableProperty] private bool strictSyntax;

    partial void OnStrictSyntaxChanged(bool value)
    {
        if (null == program) return;
        StopRunning();
        sourceDirty = true;
        RefreshSimulationCommands();
        SetStatus(value
            ? "Strict Motorola syntax on. Assemble again to check the program."
            : "Strict Motorola syntax off. Assemble again.", false);
    }

    // ---- STOP

    /// <summary>
    /// On (default): STOP ends the program, as in Wookie. Off: as on a 68HC11, reset sets the S bit and STOP does
    /// nothing while S is set, so a program clears S (TPA, ANDA #$7F, TAP) before its STOP.
    /// </summary>
    [ObservableProperty] private bool stopEndsProgram = true;

    partial void OnStopEndsProgramChanged(bool value)
    {
        StopRunning();
        sim.StopEndsProgram = value;
        if (program is { Success: true })
        {
            sim.Load(program);
            halted = false;
        }
        RefreshAll(markChanges: false);
        SetStatus(value
            ? "STOP ends the program. The program starts again."
            : "STOP acts as on a 68HC11: reset sets S, and STOP does nothing until the program clears S. The program starts again.", false);
    }

    /// <summary>What to add to a status message when a STOP did nothing because S was set; empty otherwise.</summary>
    private string SkippedStopText => sim.SkippedStopAddress is ushort address
        ? $" The STOP at ${address:X4} did nothing because the S bit is set (a 68HC11 sets S at reset). To stop there, clear S first: TPA, ANDA #$7F, TAP."
        : "";

    // ---- interrupts

    [ObservableProperty] private bool irqActive;
    [ObservableProperty] private bool xirqActive;

    partial void OnIrqActiveChanged(bool value) => sim.Cpu.IrqAsserted = value;
    partial void OnXirqActiveChanged(bool value) => sim.Cpu.XirqAsserted = value;

    // ---- data breakpoint

    public ObservableCollection<string> BreakSources { get; } =
        new(["Register A", "Register B", "Register D", "Register X", "Register Y", "Register SP"]);

    public string[] BreakConditions { get; } = ["==", "!=", ">", "<"];

    [ObservableProperty] private int breakSourceIndex = 2;
    [ObservableProperty] private int breakConditionIndex = 2;
    [ObservableProperty] private string breakValueText = "0000";
    [ObservableProperty] private bool breakEnabled;

    partial void OnBreakSourceIndexChanged(int value) => ApplyDataBreakpoint();
    partial void OnBreakConditionIndexChanged(int value) => ApplyDataBreakpoint();
    partial void OnBreakValueTextChanged(string value) => ApplyDataBreakpoint();
    partial void OnBreakEnabledChanged(bool value) => ApplyDataBreakpoint();

    private void ApplyDataBreakpoint()
    {
        if (!BreakEnabled || 0 > BreakSourceIndex) { sim.DataBreakpoint = null; return; }
        if (!Hex.TryParse(BreakValueText, 4, out int value))
        {
            sim.DataBreakpoint = null;
            SetStatus($"Breakpoint value \"{BreakValueText}\" is not a hex number; data breakpoint disabled.", true);
            return;
        }
        var condition = (DataBreakCondition)Math.Max(0, BreakConditionIndex);
        sim.DataBreakpoint = 6 > BreakSourceIndex
            ? new DataBreakpoint((DataBreakSource)BreakSourceIndex, condition, value)
            : new DataBreakpoint(DataBreakSource.Variable, condition, value, BreakSources[BreakSourceIndex]);
    }

    // ------------------------------------------------------------------ source

    partial void OnSourceTextChanged(string value)
    {
        if (null != program && !sourceDirty)
        {
            sourceDirty = true;
            StopRunning();
            SetStatus("Source code has changed. Please assemble before simulation!", false);
        }
        StepCommand.NotifyCanExecuteChanged();
        RunStopCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
    }

    partial void OnFileNameChanged(string value) => OnPropertyChanged(nameof(WindowTitle));

    /// <summary>Replaces the source with a file's contents.</summary>
    public void LoadSource(string text, string name)
    {
        StopRunning();
        program = null;
        sourceDirty = false;
        SourceText = text;
        savedSourceText = text;
        FileName = name;
        Listing.Clear();
        rowOfAddress.Clear();
        Variables.Clear();
        SelectedTab = 0;
        OnPropertyChanged(nameof(HasProgram));
        RefreshSimulationCommands();
        SetStatus($"Loaded {name}. Press Assemble (F7).", false);
    }

    // ------------------------------------------------------------------ commands

    /// <summary>An assembler with the current settings (strict syntax, Wookie or Motorola behavior).</summary>
    public Hc11Assembler NewAssembler() => new() { Strict = StrictSyntax, Behavior = sim.Behavior };

    private bool CanAssemble() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanAssemble))]
    private void Assemble()
    {
        var result = NewAssembler().Assemble(SourceText);
        program = result;
        sourceDirty = false;
        halted = false;
        OnPropertyChanged(nameof(HasProgram));

        BuildListing(result);
        BuildVariables(result);
        BuildMemoryMap();
        SelectedTab = 1;

        if (!result.Success)
        {
            var firstError = Listing.FirstOrDefault(r => r.IsMessage);
            SetCurrentRow(firstError);
            var first = result.Messages.FirstOrDefault(m => Hc11MessageKind.Error == m.Kind);
            string text = null == first ? "" : first.Text.EndsWith('?') ? first.Text : first.Text + ".";
            SetStatus($"DID NOT ASSEMBLE!!! {result.ErrorCount} error{(1 == result.ErrorCount ? "" : "s")} encountered. " +
                      (null != first ? $"Line {first.LineNumber}: {text} Double-click the error to show the line in Source." : ""), true);
        }
        else
        {
            sim.Load(result);
            ApplyDataBreakpoint();
            memoryStart = (result.Variables.FirstOrDefault()?.Address ?? result.StartAddress ?? 0xC000) & 0xFFF0;
            MemoryAddressText = memoryStart.ToString("X4");
            string warnings = 0 < result.WarningCount
                ? $" {result.WarningCount} warning{(1 == result.WarningCount ? "" : "s")}; might not run correctly."
                : "";
            SetStatus($"Assembled {result.Image.Count} bytes. Program starts at ${sim.Cpu.PC:X4}.{warnings}", 0 < result.WarningCount);
            WarnUnmappedProgram();
        }
        RefreshAll(markChanges: false);
        RefreshSimulationCommands();
    }

    private bool CanSimulate() => program is { Success: true } && !sourceDirty;

    [RelayCommand(CanExecute = nameof(CanStep))]
    private void Step()
    {
        if (halted) { SetStatus("The program executed STOP. Press Reset to run it again.", false); return; }
        var reason = sim.Step();
        ReportStop(reason);
        RefreshAll();
    }

    private bool CanStep() => CanSimulate() && !IsRunning;

    /// <summary>Undoes the last instruction (up to 10,000 of them; a change made by hand starts the history again).</summary>
    [RelayCommand(CanExecute = nameof(CanStepBack))]
    private void StepBack()
    {
        if (!sim.StepBack()) return;
        halted = false;
        RefreshAll();
        LastInstructionText = "";
        SetStatus($"Stepped back: the instruction at ${sim.Cpu.PC:X4} is next. " +
                  $"{sim.InstructionCount} instructions, {sim.Cpu.Cycles} cycles.", false);
    }

    private bool CanStepBack() => CanSimulate() && !IsRunning && sim.CanStepBack;

    [RelayCommand(CanExecute = nameof(CanSimulate))]
    private void RunStop()
    {
        if (IsRunning)
        {
            StopRunning();
            SetStatus($"Stopped by user at ${sim.Cpu.PC:X4}.", false);
            RefreshAll();
            return;
        }
        if (halted) { SetStatus("The program executed STOP. Press Reset to run it again.", false); return; }
        IsRunning = true;
        SetStatus(0 == RunSpeedIndex ? "Running... (press Stop to interrupt)" : $"Running at {Speed.Name}... (press Stop to interrupt)", false);
        runTimer.Interval = TimeSpan.FromMilliseconds(Speed.IntervalMs);
        runTimer.Start();
    }

    [RelayCommand(CanExecute = nameof(CanSimulate))]
    private void Reset()
    {
        StopRunning();
        if (program is not { Success: true }) return;
        sim.Load(program, isReset: true);
        halted = false;
        RefreshAll(markChanges: false);
        string fromVector = sim.Cpu.PC != program.StartAddress && ProcessorMode.RugWarriorBootstrap != sim.Mode
            ? $" (from the reset vector at $FFFE; the first instruction is at ${program.StartAddress ?? 0:X4})" : "";
        SetStatus($"Reset: program reloaded, PC = ${sim.Cpu.PC:X4}{fromVector}.", false);
        WarnUnmappedProgram();
    }

    /// <summary>Sets every byte of memory to $00 (the Memory panel's Clear). Unlike Reset, it does not load the
    /// program's code and data again; Reset or Assemble does that.</summary>
    [RelayCommand]
    private void ClearMemory()
    {
        StopRunning();
        sim.ClearMemory();
        RefreshAll(scroll: false, markChanges: false);
        StepBackCommand.NotifyCanExecuteChanged();
        SetStatus("Memory cleared: every byte is $00. Reset or Assemble loads the program again.", false);
    }

    [RelayCommand]
    private void LargerFont() => CodeFontSize = Math.Min(40, CodeFontSize + 2);

    [RelayCommand]
    private void SmallerFont() => CodeFontSize = Math.Max(8, CodeFontSize - 2);

    [RelayCommand]
    private void GoToMemory()
    {
        if (!Hex.TryParse(MemoryAddressText, 4, out int a))
        {
            SetStatus("invalid address!", true);
            return;
        }
        memoryStart = a & 0xFFF0;
        RefreshMemory(markChanges: false);
    }

    [RelayCommand]
    private void MemoryPageUp()
    {
        memoryStart = (memoryStart - MemoryRowCount * 16) & 0xFFFF;
        MemoryAddressText = memoryStart.ToString("X4");
        RefreshMemory(markChanges: false);
    }

    [RelayCommand]
    private void MemoryPageDown()
    {
        memoryStart = (memoryStart + MemoryRowCount * 16) & 0xFFFF;
        MemoryAddressText = memoryStart.ToString("X4");
        RefreshMemory(markChanges: false);
    }

    /// <summary>Writes one byte of memory, like double-clicking a cell in Wookie's Memory window.</summary>
    [RelayCommand]
    private void Poke()
    {
        if (!Hex.TryParse(PokeAddressText, 4, out int a)) { SetStatus("invalid address!", true); return; }
        if (!VariableViewModel.TryParse(PokeValueText, 1, MemoryDecimal ? NumberBase.Decimal : NumberBase.Hex, out int v))
        { SetStatus("invalid value!", true); return; }
        if (!sim.Memory.IsMapped(a)) { SetStatus($"No memory is mapped at ${a:X4} in this processor mode.", true); return; }
        sim.Poke(a, (byte)v);
        RefreshAll();
        SetStatus($"Memory ${a:X4} = ${v:X2}.", false);
    }

    /// <summary>
    /// The Yes/No question asked before a breakpoint is set or deleted on a List View row (Wookie asks too), or null
    /// when the row cannot hold a breakpoint.
    /// </summary>
    public string? BreakpointQuestion(ListingRowViewModel row)
    {
        if (row.Address is not int a || sourceDirty || program is not { Success: true }) return null;
        return sim.Breakpoints.Contains((ushort)a)
            ? $"Delete the breakpoint at ${a:X4}?"
            : $"Set a breakpoint at ${a:X4}? The simulator stops after executing this instruction.";
    }

    /// <summary>The text of Help, About.</summary>
    public static string AboutText =>
        $"uCSim {AppVersion}\n\n" +
        "A 68HC11 assembler and simulator compatible with Wookie 2.3.6. Where Wookie disagrees with the Motorola " +
        "M68HC11 Reference Manual, uCSim follows the manual.\n\n" +
        "Which 68HC11: no single part. The instruction set is the M68HC11 CPU's, the same on every 68HC11 part. The " +
        "control registers ($1000-$103F) follow the MC68HC11A8 layout in the M68HC11 Reference Manual (Rev. 6.1). The " +
        "memory map comes from the processor mode, as in Wookie, not from a part. The E clock is 2 MHz.\n\n" +
        "Authorship: uCSim was written in collaboration with the generative AI model Claude Opus 5.5 (Anthropic).\n\n" +
        "License: MIT. Copyright (c) 2026 Brian Fiegel. The Help tab's \"Licenses\" topic has the full text and the " +
        "licenses of the components uCSim includes.\n\n" +
        $"Build {CrashLog.Build}. " +
        $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, " +
        $"Avalonia {typeof(Avalonia.Application).Assembly.GetName().Version?.ToString(3)}, " +
        $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}";

    /// <summary>Toggles an instruction breakpoint on a List View row (double-tap or double-click).</summary>
    public void ToggleBreakpoint(ListingRowViewModel row)
    {
        if (row.Address is not int a || sourceDirty || program is not { Success: true }) return;
        ushort addr = (ushort)a;
        if (sim.Breakpoints.Remove(addr))
        {
            row.IsBreakpoint = false;
            SetStatus($"Breakpoint at ${addr:X4} deleted.", false);
        }
        else
        {
            sim.Breakpoints.Add(addr);
            row.IsBreakpoint = true;
            SetStatus($"Breakpoint set at ${addr:X4}. The simulator stops after executing this instruction.", false);
        }
    }

    // ------------------------------------------------------------------ running

    private void RunTick()
    {
        var reason = sim.Run(Speed.PerTick);
        if (reason is StopReason.None or StopReason.Waiting)
        {
            if (StopReason.Waiting == reason) SetStatus("WAI: waiting for an interrupt (IRQ or XIRQ).", false);
            RefreshAll(scroll: FollowWhileRunning);
            return;
        }
        StopRunning();
        ReportStop(reason);
        RefreshAll();
    }

    private void StopRunning()
    {
        runTimer.Stop();
        IsRunning = false;
        StepBackCommand.NotifyCanExecuteChanged();
    }

    private void ReportStop(StopReason reason)
    {
        switch (reason)
        {
            case StopReason.Stopped:
                halted = true;
                SetStatus($"STOP instruction reached at ${sim.LastInstructionAddress:X4}. " +
                          $"{sim.InstructionCount} instructions, {sim.Cpu.Cycles} cycles.", false);
                break;
            case StopReason.Breakpoint:
                SetStatus($"Breakpoint: stopped after the instruction at ${sim.LastInstructionAddress:X4}.", false);
                break;
            case StopReason.DataBreakpoint:
                SetStatus($"Register/variable breakpoint: {BreakSources[BreakSourceIndex]} {BreakConditions[BreakConditionIndex]} ${BreakValueText}.", false);
                break;
            case StopReason.Error:
                SetStatus((sim.LastError ?? "Simulation error.") + SkippedStopText, true);
                break;
            case StopReason.Waiting:
                SetStatus("WAI: waiting for an interrupt (IRQ or XIRQ)." + SkippedStopText, false);
                break;
            case StopReason.None:
                SetStatus($"Next instruction at ${sim.Cpu.PC:X4}." + SkippedStopText, false);
                break;
        }
    }

    // ------------------------------------------------------------------ refresh

    private void RefreshSimulationCommands()
    {
        StepCommand.NotifyCanExecuteChanged();
        StepBackCommand.NotifyCanExecuteChanged();
        RunStopCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasProgram));
    }

    private void RefreshAll(bool scroll = true, bool markChanges = true)
    {
        RefreshRegisters();
        foreach (var v in Variables) v.Refresh();
        RefreshStack();
        RefreshMemory(markChanges);
        {
            foreach (var p in Ports) p.Refresh();
            for (int i = 0; i < 4; ++i)
            {
                byte c = sim.Ports.Display[i];
                string text = 0x20 <= c && 0x7F > c ? ((char)c).ToString() : "·";
                if (DisplayChars[i] != text) DisplayChars[i] = text;
                if (DisplayCodes[i] != c) DisplayCodes[i] = c;
            }
            DisplayPiocIncorrect = sim.Ports.DisplayPiocIncorrect;
            Keypad.Refresh();
            RefreshControlRegisters();
            RefreshScope();
        }
        CountersText = $"Instructions: {sim.InstructionCount:N0}   Cycles: {sim.Cpu.Cycles:N0}";

        if (program is { Success: true } && !sourceDirty)
        {
            // After STOP, highlight the STOP instruction; otherwise highlight the next instruction to execute.
            int addr = halted && sim.LastInstructionAddress is ushort last ? last : sim.Cpu.PC;
            SetCurrentRow(rowOfAddress.GetValueOrDefault(addr), scroll);
            UpdateNextInstruction();
            if (!IsRunning || 3 <= RunSpeedIndex) UpdateLastInstruction();       // explained while running at 10 per second or slower
        }
        else
        {
            NextInstructionText = "";
            LastInstructionText = "";
            nextMnemonic = null;
        }
        StepBackCommand.NotifyCanExecuteChanged();
    }

    /// <summary>"Last: line 12, CMPA COUNT: ..." with what the instruction did and why its flags came out that way.</summary>
    private void UpdateLastInstruction()
    {
        if (sim.Last is not { } last)
        {
            LastInstructionText = "";
            return;
        }
        var c = sim.Cpu;
        var asm = true == program?.LineOfAddress.TryGetValue(last.Address, out int line)
            ? program.Lines.FirstOrDefault(l => l.LineNumber == line) : null;
        string? why = StepExplainer.Explain(last, new CpuState(c.A, c.B, c.X, c.Y, c.SP, c.PC, c.CCR), a => sim.Peek(a, out _),
                                            asm?.Mnemonic);
        if (null == why)
        {
            LastInstructionText = "";
            return;
        }
        string where = null != asm ? $"line {asm.LineNumber}, {(asm.Mnemonic + " " + asm.OperandText).Trim()}" : $"${last.Address:X4}";
        LastInstructionText = $"Last ({where}): {why}";
    }

    private void UpdateNextInstruction()
    {
        if (halted)
        {
            NextInstructionText = "The program has stopped. Press Reset to run it again.";
            nextMnemonic = "STOP";
            return;
        }
        ushort pc = sim.Cpu.PC;
        byte first = sim.Peek(pc, out bool init1);
        byte second = sim.Peek((pc + 1) & 0xFFFF, out bool init2);
        var info = !init1 ? null
            : Hc11OpcodeTable.IsPrebyte(first) ? (init2 ? Hc11OpcodeTable.Decode(first, second) : null)
            : Hc11OpcodeTable.Decode(0, first);
        if (null == info)
        {
            NextInstructionText = $"Next: no instruction at ${pc:X4}.";
            nextMnemonic = null;
            return;
        }
        nextMnemonic = info.Mnemonic;
        NextInstructionText = $"Next: {HelpViewModel.Describe(info)}";
    }

    private void RefreshRegisters()
    {
        foreach (var r in Registers) r.Refresh();
        foreach (var f in Flags) f.Refresh();
    }

    /// <summary>A period in s, ms, or µs with 4 significant digits.</summary>
    private static string FormatSeconds(double seconds) => seconds switch
    {
        >= 1 => $"{seconds:G4} s",
        >= 1e-3 => $"{seconds * 1e3:G4} ms",
        _ => $"{seconds * 1e6:G4} µs",
    };

    private void RefreshControlRegisters()
    {
        if (!RegistersExpanded) return;
        foreach (var r in ControlRegisters)
        {
            r.Show(sim.Ports.Peek(r.Offset));
        }
    }

    private void RefreshScope()
    {
        if (!ScopeExpanded) return;
        long span = ScopeSpanCycles[Math.Clamp(ScopeSpanIndex, 0, ScopeSpanCycles.Length - 1)];
        long end = Math.Max((long)sim.Cpu.Cycles, span);
        long start = end - span;
        ScopeSpanText = $"cycles {start:N0} to {end:N0} ({span / PinScope.EClockHz * 1e6:N0} µs at E = 2 MHz)";
        const double w = ScopeChannelViewModel.TraceWidth, h = ScopeChannelViewModel.TraceHeight;
        foreach (var ch in ScopeChannels)
        {
            var points = new Avalonia.Points();
            if (0 >= ch.PinIndex || ch.PinIndex > scopePins.Count)
            {
                ch.Trace = points;
                ch.MeasurementText = "";
                continue;
            }
            var (port, bit) = scopePins[ch.PinIndex - 1];
            var edges = PinScope.RecentEdges(sim.Ports.PinLog, port, bit, start);
            double X(long c) => Math.Clamp((c - start) / (double)span, 0, 1) * w;
            double Y(bool level) => level ? 2 : h - 2;
            bool levelAtStart = 0 < edges.Count && edges[0].Level;
            foreach (var e in edges) if (e.Cycle <= start) levelAtStart = e.Level;
            points.Add(new Avalonia.Point(0, Y(levelAtStart)));
            bool current = levelAtStart;
            foreach (var e in edges)
            {
                if (e.Cycle <= start || e.Level == current) continue;
                points.Add(new Avalonia.Point(X(e.Cycle), Y(current)));
                points.Add(new Avalonia.Point(X(e.Cycle), Y(e.Level)));
                current = e.Level;
            }
            points.Add(new Avalonia.Point(X((long)sim.Cpu.Cycles), Y(current)));
            ch.Trace = points;
            var m = PinScope.Measure(edges);
            ch.MeasurementText = null == m
                ? (current ? "high" : "low") + ", no complete period"
                : $"{FormatHz(m.FrequencyHz)}, {m.DutyPercent:F2}% duty, period {m.PeriodCycles:N0} cycles ({FormatSeconds(m.PeriodCycles / PinScope.EClockHz)})";
        }
    }

    private static string FormatHz(double hz) =>
        1e6 <= hz ? $"{hz / 1e6:F3} MHz" : 1e3 <= hz ? $"{hz / 1e3:F3} kHz" : $"{hz:F3} Hz";

    private void RefreshStack()
    {
        StackRows.Clear();
        if (!sim.StackDefined)
        {
            StackHeader = "Undefined";
            return;
        }
        StackHeader = $"SP points here: ${sim.Cpu.SP:X4}";
        // The values follow the registers' base (hex, decimal, or binary).
        foreach (var e in sim.StackContents())
            StackRows.Add($"{e.Index}: ${e.Address:X4}: {VariableViewModel.Format(e.Value, 1, RegisterBase)}: {e.Tag}");
        if (0 == StackRows.Count) StackRows.Add("(empty)");
    }

    private void RefreshMemory(bool markChanges)
    {
        Span<char> ascii = stackalloc char[16];
        for (int r = 0; r < MemoryRowCount; ++r)
        {
            int rowAddr = (memoryStart + r * 16) & 0xFFFF;
            var row = MemoryRows[r];
            row.AddressText = rowAddr.ToString("X4");
            ascii.Fill('.');
            for (int c = 0; c < 16; ++c)
            {
                int a = (rowAddr + c) & 0xFFFF;
                var cell = row.Cells[c];
                int k = r * 16 + c;
                if (!sim.Memory.IsMapped(a))
                {
                    cell.Text = "X";
                    cell.IsUnmapped = true;
                    cell.IsUninitialized = false;
                    cell.IsChanged = false;
                    if (!IsRunning) shownMemory[k] = null;
                    continue;
                }
                byte value = sim.Peek(a, out bool init);
                cell.Text = MemoryDecimal ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : value.ToString("X2");
                if (value is >= 0x20 and < 0x7F) ascii[c] = (char)value;
                cell.IsUnmapped = false;
                cell.IsUninitialized = !init;
                // Red = written by the last step or run: the value differs from what was shown before,
                // including a byte that was never written before.
                cell.IsChanged = markChanges && init && shownMemory[k] != value;
                // While running, keep the baseline from when the run started, so red marks everything the run changed.
                if (!IsRunning) shownMemory[k] = init ? value : null;
            }
            row.AsciiText = new string(ascii);
        }
    }

    /// <summary>Shows each memory row as characters too (Wookie's "Show ASCII").</summary>
    [ObservableProperty] private bool showMemoryAscii;

    private void BuildListing(Hc11AssemblyResult result)
    {
        Listing.Clear();
        rowOfAddress.Clear();
        currentRow = null;
        var instructionOfLine = result.Lines.Where(l => l.IsInstruction && null != l.Instruction)
                                            .GroupBy(l => l.LineNumber).ToDictionary(g => g.Key, g => g.First().Instruction!);
        foreach (var r in Hc11ListingWriter.BuildRows(result, expandTabs: true, fileName: FileName, tabWidth: TabWidth))
        {
            int? cycles = r.LineNumber is int n && null != r.Address && instructionOfLine.TryGetValue(n, out var info)
                ? sim.Cpu.CyclesOf(info) : null;
            var row = new ListingRowViewModel(r.Text, r.LineNumber, r.Address, r.IsMessage, r.MessageLine)
            {
                Cycles = cycles,
                ShowCycles = ShowCycles,
            };
            if (r.Address is int a)
            {
                rowOfAddress.TryAdd(a, row);
                row.IsBreakpoint = sim.Breakpoints.Contains((ushort)a);
            }
            Listing.Add(row);
        }
        // Drop breakpoints that no longer fall on an instruction.
        sim.Breakpoints.RemoveWhere(b => !rowOfAddress.ContainsKey(b));
    }

    private void BuildVariables(Hc11AssemblyResult result)
    {
        string? selected = 0 <= BreakSourceIndex && BreakSources.Count > BreakSourceIndex ? BreakSources[BreakSourceIndex] : null;
        Variables.Clear();
        while (6 < BreakSources.Count) BreakSources.RemoveAt(BreakSources.Count - 1);
        foreach (var v in result.Variables)
        {
            var info = v;
            Variables.Add(NewWatchRow(info));
            if (0 < v.Name.Length && !BreakSources.Contains(v.Name)) BreakSources.Add(v.Name);
        }
        int idx = null == selected ? -1 : BreakSources.IndexOf(selected);
        BreakSourceIndex = 0 <= idx ? idx : 2;
    }

    private VariableViewModel NewWatchRow(Hc11Variable info) =>
        new(info.Name, info.Address, info.Size, () => ReadVariableOrNull(info),
            value => { sim.WriteVariable(info, value); RefreshAll(); }, Report, row => Variables.Remove(row))
        { Base = WatchBase };

    /// <summary>The base of the Variable Watch values; Base cycles hex, decimal, binary, as in Wookie.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WatchValueHeader), nameof(WatchBaseLabel))] private NumberBase watchBase;

    public string WatchValueHeader => WatchBase switch
    {
        NumberBase.Decimal => "dec val",
        NumberBase.Binary => "binary value",
        _ => "hex val",
    };

    partial void OnWatchBaseChanged(NumberBase value)
    {
        foreach (var v in Variables) v.Base = value;
    }

    [RelayCommand]
    private void CycleWatchBase() => WatchBase = (NumberBase)(((int)WatchBase + 1) % 3);

    /// <summary>"Base: hex", "Base: dec", or "Base: bin", for a Base button.</summary>
    public static string BaseLabel(NumberBase b) => b switch { NumberBase.Decimal => "Base: dec", NumberBase.Binary => "Base: bin", _ => "Base: hex" };

    public string WatchBaseLabel => BaseLabel(WatchBase);

    /// <summary>The base of the CPU registers; Base cycles hex, decimal, binary.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RegisterBaseLabel), nameof(RegisterColumns))]
    private NumberBase registerBase;

    public string RegisterBaseLabel => BaseLabel(RegisterBase);

    /// <summary>One column in binary, so a 16-bit register fits; two otherwise.</summary>
    public int RegisterColumns => NumberBase.Binary == RegisterBase ? 1 : 2;

    partial void OnRegisterBaseChanged(NumberBase value)
    {
        foreach (var r in Registers) r.Base = value;
        RefreshStack();
    }

    /// <summary>Shows the Memory panel's bytes in decimal instead of hex (binary does not fit 16 bytes per row).</summary>
    [ObservableProperty] private bool memoryDecimal;

    partial void OnMemoryDecimalChanged(bool value) => RefreshMemory(markChanges: false);

    /// <summary>The column headings of the Memory panel: the offsets 00-0F (in hex, as the addresses are).</summary>
    public string[] MemoryOffsets { get; } = Enumerable.Range(0, 16).Select(k => k.ToString("X2")).ToArray();

    [RelayCommand]
    private void CycleRegisterBase() => RegisterBase = (NumberBase)(((int)RegisterBase + 1) % 3);

    /// <summary>Name for a watch added by hand (optional).</summary>
    [ObservableProperty] private string newWatchName = "";

    /// <summary>Hex address for a watch added by hand.</summary>
    [ObservableProperty] private string newWatchAddress = "";

    /// <summary>True for a 2-byte (word) watch, false for one byte.</summary>
    [ObservableProperty] private bool newWatchIsWord;

    /// <summary>Wookie's Add: watches a byte or word at any address, until the program is assembled again.</summary>
    [RelayCommand]
    private void AddWatch()
    {
        if (!Hex.TryParse(NewWatchAddress, 4, out int address))
        {
            Report($"Add watch: \"{NewWatchAddress}\" is not a hex address ($0000-$FFFF)");
            return;
        }
        var info = new Hc11Variable(NewWatchName.Trim(), address, NewWatchIsWord ? 2 : 1, "watch");
        var row = NewWatchRow(info);
        Variables.Add(row);
        row.Refresh();
        NewWatchName = "";
        NewWatchAddress = "";
    }

    /// <summary>As in Wookie, Variable Watch shows the value even when the program never wrote it.</summary>
    private int? ReadVariableOrNull(Hc11Variable v) =>
        2 == v.Size ? (sim.Memory[v.Address] << 8) | sim.Memory[(v.Address + 1) & 0xFFFF] : sim.Memory[v.Address];

    private void SetCurrentRow(ListingRowViewModel? row, bool scroll = true)
    {
        if (currentRow == row) { if (null != row && scroll) ScrollToRowRequested?.Invoke(row); return; }
        if (null != currentRow) currentRow.IsCurrent = false;
        currentRow = row;
        if (null == row) return;
        row.IsCurrent = true;
        if (scroll) ScrollToRowRequested?.Invoke(row);
    }

    private void SetStatus(string text, bool isError)
    {
        // The status line names each action's result, so it is the action list a crash report shows.
        if (text != StatusText) CrashLog.Note((isError ? "error: " : "") + text);
        StatusText = text;
        StatusIsError = isError;
    }

    private void Report(string message) => SetStatus(message, true);

    /// <summary>After loading, warns if part of the program falls where no memory is mapped (Briefcase mode).</summary>
    private bool WarnUnmappedProgram()
    {
        var missing = sim.UnmappedProgramBytes;
        if (0 == missing.Count) return false;
        SetStatus($"{missing.Count} program byte{(1 == missing.Count ? "" : "s")} not loaded: no memory is mapped at " +
                  $"${missing.Min():X4}-${missing.Max():X4} in Briefcase mode. Put code and data at $C000-$FF00.", true);
        return true;
    }

    /// <summary>Shows a message in the status bar (used by the view for file operations).</summary>
    public void ShowMessage(string message, bool isError) => SetStatus(message, isError);

    /// <summary>Wraps a register edit so the other panels update afterward (e.g. editing ACCA changes ACCD).</summary>
    private Action<int> Edit(Action<int> apply) => v =>
    {
        sim.ClearHistory();            // Step Back cannot undo a change made by hand
        apply(v);
        RefreshAll(scroll: false);
    };

    // ------------------------------------------------------------------ sample

    /// <summary>The program shown when uCSim starts: finds the largest byte in a table.</summary>
    private const string SampleProgram =
        "* Example: find the largest byte in a table\n" +
        "* Press Assemble (F7), then Run (F10), and look at BIGGEST.\n" +
        "\n" +
        "\tORG\t$B000\n" +
        "TABLE\tFCB\t23,7,91,42,64\tthe values\n" +
        "COUNT\tEQU\t5\t\tnumber of values\n" +
        "BIGGEST\tRMB\t1\t\tthe result\n" +
        "\n" +
        "\tORG\t$C000\n" +
        "\tLDX\t#TABLE\t\tX points at the first value\n" +
        "\tLDAB\t#COUNT\t\tB counts the values left\n" +
        "\tCLRA\t\t\tA holds the largest so far\n" +
        "NEXT\tCMPA\t0,X\t\tis this value larger?\n" +
        "\tBHS\tKEEP\n" +
        "\tLDAA\t0,X\t\tyes: keep it\n" +
        "KEEP\tINX\n" +
        "\tDECB\n" +
        "\tBNE\tNEXT\n" +
        "\tSTAA\tBIGGEST\n" +
        "\tSTOP\n" +
        "\tEND\n";
}
