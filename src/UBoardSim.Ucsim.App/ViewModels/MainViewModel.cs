// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UBoardSim.Avr;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim;
using UBoardSim.Ucsim.ObjectFiles;
using UBoardSim.Ucsim.Processors;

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

    private IProcessor processor;
    private readonly DispatcherTimer runTimer;
    private readonly Dictionary<int, ListingRowViewModel> rowOfAddress = new();
    private readonly byte?[] shownMemory = new byte?[MemoryRowCount * 16];
    private AssembledProgram? program;
    private ListingRowViewModel? currentRow;
    private bool halted;
    private bool sourceDirty;
    private const int FirstMemoryStart = 0xC000;
    private int memoryStart = FirstMemoryStart;

    public MainViewModel()
    {
        processor = ProcessorCatalog.Create(ProcessorCatalog.DefaultId)!;
        modeIndex = processor.ModeIndex;
        Help = new HelpViewModel(processor.Reference);
        ProcessorChoices = ProcessorCatalog.All.Select((p, k) => new ProcessorChoiceViewModel(p, ProcessorAvailability(k))).ToArray();
        selectedProcessorIndex = ProcessorIndex(processor.Info.Id);
        runTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        runTimer.Tick += (_, _) => RunTick();
        BuildMemoryMap();
        BuildRegisters();
        BuildPeripheralRegisters();
        for (int i = 0; i < MemoryRowCount; ++i) MemoryRows.Add(new MemoryRowViewModel());
        BuildPeripherals();
        for (int i = 0; i < 4; ++i)
        {
            var ch = new ScopeChannelViewModel();
            ch.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ScopeChannelViewModel.PinIndex)) RefreshScope(); };
            ScopeChannels.Add(ch);
        }
        SetScopePins();

        ExerciseCheck = new ExerciseCheckViewModel(() => SourceText) { ChosenProcessor = () => ProcessorId, ReadFile = () => processor.ReadFile };
        Batch = new BatchCheckViewModel(ExerciseCheck);
        BuildInterruptLines();
        SourceText = processor.SampleProgram;
        savedSourceText = SourceText;
        sourceDirty = false;
        RefreshAll();
        StatusText = "Ready. Press Assemble (F7).";
    }

    // ------------------------------------------------------------------ the processor

    /// <summary>A number in hexadecimal as the processor's assembler writes it ($C000, 0x0100).</summary>
    private string Hx(int value, int digits) => processor.HexPrefix + value.ToString("X" + digits, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>An address in hexadecimal, as <see cref="Hx(int, int)"/>.</summary>
    private string Hx(int? address) => Hx(address ?? 0, AddressDigits);

    /// <summary>The hex digits of an address: 4, or 8 for a 32-bit processor.</summary>
    private int AddressDigits => processor.MemorySpaces.Max(space => space.AddressDigits);

    /// <summary>The bytes of a word, as the processor's documents use the term: 2, or 4 for a 32-bit processor.</summary>
    private int WordBytes => processor.Registers.Max(register => register.Bytes);

    /// <summary>The widths of an address: in the Memory panel's rows, with its prefix in Variable Watch, and in a text
    /// box.</summary>
    public double MemoryAddressWidth => 4 < AddressDigits ? 72 : 40;

    public double WatchAddressWidth => 4 < AddressDigits ? 96 : 70;

    public double AddressBoxWidth => 4 < AddressDigits ? 104 : 72;

    public string WordTip => $"On: watch {WordBytes} bytes (a word). Off: 1 byte.";

    /// <summary>The chosen processor.</summary>
    public IProcessor Processor => processor;

    /// <summary>The chosen processor's id, as the settings keep it ("hc11").</summary>
    public string ProcessorId => processor.Info.Id;

    /// <summary>The chosen processor's name, such as "68HC11".</summary>
    public string ProcessorName => processor.Info.Name;

    /// <summary>The CPU panel's title, such as "M68HC11 CPU".</summary>
    public string CpuTitle => processor.Info.CpuTitle;

    /// <summary>The processors the toolbar's selector lists, available or not.</summary>
    public IReadOnlyList<ProcessorChoiceViewModel> ProcessorChoices { get; }

    /// <summary>The selector's choice, an index into <see cref="ProcessorChoices"/>. Choosing a processor that is not
    /// available yet goes back to the chosen one.</summary>
    [ObservableProperty] private int selectedProcessorIndex;

    partial void OnSelectedProcessorIndexChanged(int value)
    {
        if (0 > value || ProcessorChoices.Count <= value) return;
        var choice = ProcessorChoices[value].Info;
        if (!choice.Available)
        {
            SetStatus($"{choice.Name} is not available yet; uCSim runs the {ProcessorName}.", false);
            Dispatcher.UIThread.Post(() => SelectedProcessorIndex = ProcessorIndex(ProcessorId));
            return;
        }
        SelectProcessor(choice.Id);
    }

    private static int ProcessorIndex(string id) =>
        ProcessorCatalog.All.ToList().FindIndex(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The selector's note for an unavailable processor: the first one listed is next.</summary>
    private static string ProcessorAvailability(int index)
    {
        var info = ProcessorCatalog.All[index];
        if (info.Available) return "";
        int firstComing = ProcessorCatalog.All.ToList().FindIndex(p => !p.Available);
        return index == firstComing ? "coming next" : "planned";
    }

    /// <summary>The folder of the program's file, whose files it can include, or null when it is in none.</summary>
    public string? SourceFolder
    {
        get;
        set
        {
            field = value;
            processor.ReadFile = null == value ? null : IncludedFiles.In(value);
        }
    }

    /// <summary>
    /// Chooses the processor with this id when it is available and not already chosen: the program must be assembled
    /// again, and the registers, the modes, the Help tab, and the processor's own panels change to the new
    /// processor's. False when nothing changed.
    /// </summary>
    public bool SelectProcessor(string id)
    {
        if (id.Equals(ProcessorId, StringComparison.OrdinalIgnoreCase) || ProcessorCatalog.Create(id) is not { } chosen)
        {
            SelectedProcessorIndex = ProcessorIndex(ProcessorId);
            return false;
        }
        StopRunning();
        // The program that a new window starts with gives way to the new processor's.
        bool sample = processor.SampleProgram == SourceText;
        processor = chosen;
        SourceFolder = SourceFolder;
        program = null;
        sourceDirty = false;
        halted = false;
        Listing.Clear();
        rowOfAddress.Clear();
        Variables.Clear();
        BuildRegisters();
        BuildInterruptLines();
        BuildPeripheralRegisters();
        processor.SetOption(Hc11Processor.StrictSyntaxOption, StrictSyntax);
        processor.SetOption(Hc11Processor.StopEndsProgramOption, StopEndsProgram);
        processor.SetOption(ArmProcessor.ResetsOption, PeripheralsInReset);
        OnPropertyChanged(nameof(Modes));
        ModeIndex = processor.ModeIndex;
        Help.Reference = processor.Reference;
        BuildPeripherals();
        BuildMemoryMap();
        MemorySpaceIndex = 0;
        memoryStart = null != Hc11 ? FirstMemoryStart : processor.MemorySpaces[0].Start;
        MemoryAddressText = AddressText(memoryStart);
        OnConverterInputChanged(ConverterInput);
        ExerciseCheck.ProcessorChanged();
        if (sample) LoadSource(processor.SampleProgram, FileName);
        SelectedProcessorIndex = ProcessorIndex(ProcessorId);
        foreach (var name in new[] { nameof(Processor), nameof(ProcessorId), nameof(ProcessorName), nameof(CpuTitle),
                     nameof(WindowTitle), nameof(AboutText), nameof(HasProgram), nameof(HasKeypadAndDisplay),
                     nameof(ScopeNote), nameof(ShowsSerial), nameof(SerialPortNames), nameof(HasSerialChoice), nameof(ShowsCache), nameof(HasStrictSyntaxOption),
                     nameof(HasStopEndsProgramOption), nameof(HasResetsOption), nameof(PortsBAndCWork), nameof(ProcessorModeName), nameof(VariablesNote), nameof(ConverterHint), nameof(ConverterTip),
                     nameof(MemorySpaceNames), nameof(HasMemorySpaces), nameof(NumberTip), nameof(CyclesTip),
                     nameof(MemoryAddressWidth), nameof(WatchAddressWidth), nameof(AddressBoxWidth), nameof(WordTip) })
            OnPropertyChanged(name);
        SerialPortIndex = 0; // the list of new names has cleared it
        RefreshSimulationCommands();
        RefreshAll(markChanges: false);
        SetStatus($"Processor: {ProcessorName}. Press Assemble (F7).", false);
        return true;
    }

    /// <summary>The 68HC11, when it is the chosen processor, for its ports' LEDs, keypad, and display.</summary>
    private Hc11Processor? Hc11 => processor as Hc11Processor;

    /// <summary>Whether the I/O Registers panel has the 4-character display and the keypad: with the 68HC11.</summary>
    public bool HasKeypadAndDisplay => null != Hc11;

    public string ScopeNote => $"Measurements use the last complete period (rising edge to rising edge) and {processor.ClockText}.";

    public bool HasStrictSyntaxOption => processor.Options.Any(o => Hc11Processor.StrictSyntaxOption == o.Id);

    public bool HasStopEndsProgramOption => processor.Options.Any(o => Hc11Processor.StopEndsProgramOption == o.Id);

    public bool HasResetsOption => processor.Options.Any(o => ArmProcessor.ResetsOption == o.Id);

    /// <summary>The name of the flags register, shown before its bits ("CCR"); empty for a processor without flags.</summary>
    [ObservableProperty] private string flagsName = "";

    /// <summary>The registers a register breakpoint can watch, by short name, in the order of
    /// <see cref="BreakSources"/>.</summary>
    private readonly List<string> breakRegisters = new();

    /// <summary>Fills the CPU panel and the breakpoint's registers from the processor's registers.</summary>
    private void BuildRegisters()
    {
        Registers.Clear();
        Flags.Clear();
        FlagsName = "";
        breakRegisters.Clear();
        BreakSources.Clear();
        for (int k = 0; processor.Registers.Count > k; ++k)
        {
            int index = k;
            var register = processor.Registers[k];
            if (RegisterRole.Flags == register.Role)
            {
                FlagsName = register.Name;
                foreach (var bit in register.Bits)
                    Flags.Add(new FlagViewModel(bit.Name, 1L << bit.Position, () => processor.ReadRegister(index), v =>
                    {
                        processor.WriteRegister(index, v);
                        RefreshRegisters();
                        StepBackCommand.NotifyCanExecuteChanged();
                    }));
                continue;
            }
            bool isPc = RegisterRole.ProgramCounter == register.Role;
            Registers.Add(new RegisterViewModel(register.Name, register.Digits, () => (int)processor.ReadRegister(index),
                Edit(v => { processor.WriteRegister(index, (uint)v); if (isPc) halted = false; }), Report) { HexPrefix = processor.HexPrefix, Base = RegisterBase });
            if (!isPc)
            {
                breakRegisters.Add(register.ShortName);
                BreakSources.Add($"Register {register.ShortName}");
            }
        }
        BreakSourceIndex = Math.Min(2, BreakSources.Count - 1);
        ByteRegisters.Clear();
        OtherRegisters.Clear();
        bool many = ManyRegisters < Registers.Count;
        foreach (var register in Registers) (many && 2 == register.Digits ? ByteRegisters : OtherRegisters).Add(register);
    }

    /// <summary>Makes what the processor's pins need: the Pin Scope's list, and the 68HC11's keypad.</summary>
    private void BuildPeripherals()
    {
        SetScopePins();
        Keypad = Hc11 is { } hc11 ? new KeypadViewModel(hc11.Simulator, () => RefreshAll(scroll: false)) : null;
    }

    /// <summary>Lists the processor's pins in the Pin Scope, with the two that programs use first on it.</summary>
    private void SetScopePins()
    {
        ScopePinNames.Clear();
        ScopePinNames.Add("(off)");
        foreach (string pin in processor.ScopePins) ScopePinNames.Add(pin);
        string[] first = ProcessorId switch
        {
            Hc11Processor.Id => ["PC0", "PC1"],
            AvrProcessor.Id => ["PB0", "PB1"],
            RiscVProcessor.Id => ["GPIO10", "GPIO9"],
            _ => ["GPIO15", "GPIO0"],
        };
        for (int i = 0; ScopeChannels.Count > i; ++i) ScopeChannels[i].PinIndex = Math.Max(0, first.Length > i ? ScopePinNames.IndexOf(first[i]) : 0);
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

    /// <summary>What the List View's Cycles box does, with the length of a cycle.</summary>
    public string CyclesTip => $"Show each instruction's {(ProcessorCatalog.DefaultId == processor.Info.Id ? "E-clock " : "")}cycles after its bytes (4~), " +
        $"the fewest when they vary. At {processor.ClockHz / 1e6:0.###} MHz, one cycle is " +
        (1e7 >= processor.ClockHz ? $"{1e6 / processor.ClockHz:0.###} µs." : $"{1e9 / processor.ClockHz:0.##} ns.");

    /// <summary>Shows each instruction's cycles in the List View (Wookie's counts with Wookie behavior).</summary>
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

    public string WindowTitle => $"{FileName} - uCSim ({ProcessorName}) {AppVersion}";

    /// <summary>The build's date and time (YYYY-MM-DD HH:MM), set by Directory.Build.props.</summary>
    public static string AppVersion { get; } =
        typeof(MainViewModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "";

    public ObservableCollection<ListingRowViewModel> Listing { get; } = new();

    /// <summary>The instruction reference on the Help tab.</summary>
    public HelpViewModel Help { get; }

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
    public ObservableCollection<RegisterViewModel> Registers { get; } = new();
    public ObservableCollection<FlagViewModel> Flags { get; } = new();
    public ObservableCollection<VariableViewModel> Variables { get; } = new();
    public ObservableCollection<string> StackRows { get; } = new();
    public ObservableCollection<MemoryRowViewModel> MemoryRows { get; } = new();

    /// <summary>The 16-key keypad on port C.</summary>
    [ObservableProperty] private KeypadViewModel? keypad;

    /// <summary>The four characters of the display (port B = ASCII, port C low bits = position).</summary>
    public ObservableCollection<string> DisplayChars { get; } = new(["", "", "", ""]);

    /// <summary>The bytes of the four display positions, left to right, for the segment view.</summary>
    public ObservableCollection<int> DisplayCodes { get; } = new([0x20, 0x20, 0x20, 0x20]);

    /// <summary>True: draw the display as 14-segment characters, as Wookie does. False: plain ASCII characters.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DisplayAscii))] private bool displaySegments = true;

    public bool DisplayAscii => !DisplaySegments;

    /// <summary>True when the mode has the 4-character display and PIOC is not set up for it (Wookie shows "Incorrect PIOC Setup").</summary>
    [ObservableProperty] private bool displayPiocIncorrect;

    // ---- Pin Scope

    public ObservableCollection<string> ScopePinNames { get; } = new();
    public ObservableCollection<ScopeChannelViewModel> ScopeChannels { get; } = new();
    public string[] ScopeSpans { get; } = ["100 cycles", "1,000 cycles", "10,000 cycles", "100,000 cycles", "250,000 cycles", "1,000,000 cycles", "10,000,000 cycles"];
    private static readonly long[] ScopeSpanCycles = [100, 1_000, 10_000, 100_000, 250_000, 1_000_000, 10_000_000];
    [ObservableProperty] private int scopeSpanIndex = 1;
    [ObservableProperty] private bool scopeExpanded;
    [ObservableProperty] private string scopeSpanText = "";

    partial void OnScopeSpanIndexChanged(int value) => RefreshScope();
    partial void OnScopeExpandedChanged(bool value) => RefreshScope();

    /// <summary>True in Briefcase mode, the only mode where ports B and C (and so the display) work.</summary>
    public bool PortsBAndCWork => ProcessorMode.Briefcase == Hc11?.Simulator.Mode;

    public bool HasProgram => null != program;

    /// <summary>Text of the most recent listing, for saving as a .LST file.</summary>
    public string ListingText => null == program ? "" : processor.ListingText(program, FileName);

    /// <summary>S-record text for the most recent successful assembly.</summary>
    public string? S19Text => program is { Success: true } ? processor.ObjectText(program) : null;

    // ---- processor mode

    /// <summary>The processor's modes, in the processor's order.</summary>
    public string[] Modes => processor.Modes.Select(m => m.Name).ToArray();

    /// <summary>The processor mode, an index into <see cref="Modes"/>; the processor's default at first (Rug Warrior
    /// Expanded for the 68HC11).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ProcessorModeName))] private int modeIndex;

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
        var blocks = program is { } p ? processor.ProgramBlocks(p) : [];
        foreach (var region in processor.MemoryRegions())
        {
            var inRegion = blocks.Where(b => b.Start >= region.Start && b.Start <= region.End).Select(b =>
            {
                string what = b.IsCode ? "Your code" : b.Reserved ? "$" == processor.HexPrefix ? "Reserved (RMB)" : "Reserved" : "Your data";
                string range = 1 == b.Size ? $"{Hx(b.Start)}" : $"{Hx(b.Start)}-{Hx(b.End)}";
                string text = $"{what}: {range} ({b.Size} byte{(1 == b.Size ? "" : "s")}{(0 < b.FirstLine ? $", from line {b.FirstLine}" : "")})";
                if (!b.Mapped) text += ": no memory there in this mode. Move it with ORG.";
                return new MemoryMapBlockViewModel(text, !b.Mapped);
            }).ToList();
            string color = region.Kind switch
            {
                MapRegionKind.Ram => "#3C9D5D",
                MapRegionKind.Registers => "#3B78C4",
                MapRegionKind.Vectors => "#8E5BC2",
                _ => "#9A9A9A",
            };
            MemoryMapRows.Add(new MemoryMapRowViewModel($"{Hx(region.Start)}-{Hx(region.End)}", region.Name,
                $"{region.Size:N0} bytes. {region.Notes}", color, inRegion));
        }
        MemoryMapWarning = blocks.Any(b => !b.Mapped)
            ? $"Part of the program is where {ProcessorModeName} mode has no memory (marked below)."
            : "";
    }

    /// <summary>The number to convert, written as in the assembler ($7F, %0101, 'A, -5, 200).</summary>
    [ObservableProperty] private string converterInput = "";

    [ObservableProperty] private string converterError = "";

    public ObservableCollection<UBoardSim.Ucsim.NumberForm> ConverterForms { get; } = new();

    public string ConverterHint => "$" == processor.HexPrefix ? "$7F, %01111111, 'A, 127, or -1" : "0x7F, 0b01111111, 'A', 127, or -1";

    public string ConverterTip => "Type a number as the assembler writes it: " + ("$" == processor.HexPrefix
        ? "$ for hex, % for binary, @ for octal, ' for a character" : "0x for hex, 0b for binary, a 0 in front for octal, 'A' for a character");

    partial void OnConverterInputChanged(string value)
    {
        ConverterForms.Clear();
        var forms = UBoardSim.Ucsim.NumberConverter.Convert(value, out string? error, processor.HexPrefix, 8 * WordBytes);
        foreach (var f in forms) ConverterForms.Add(f);
        ConverterError = error ?? "";
    }

    partial void OnModeIndexChanged(int value)
    {
        StopRunning();
        processor.ModeIndex = Math.Clamp(value, 0, processor.Modes.Count - 1);
        BuildMemoryMap();
        OnPropertyChanged(nameof(PortsBAndCWork));
        if (program is { Success: true })
        {
            processor.Load(program);
            halted = false;
        }
        RefreshAll(markChanges: false);
        SetStatus(processor.Modes[processor.ModeIndex].Description, false);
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
    [ObservableProperty] private int behaviorIndex = 1;

    partial void OnBehaviorIndexChanged(int value)
    {
        StopRunning();
        processor.SetOption(Hc11Processor.WookieBehaviorOption, 0 == value);
        if (program is { Success: true })
        {
            processor.Load(program);
            halted = false;
        }
        RefreshAll(markChanges: false);
        SetStatus(processor.GetOption(Hc11Processor.WookieBehaviorOption)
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
        processor.SetOption(Hc11Processor.StrictSyntaxOption, value);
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

    partial void OnStopEndsProgramChanged(bool value) => ChangeRunOption(Hc11Processor.StopEndsProgramOption, value, value
        ? "STOP ends the program. The program starts again."
        : "STOP acts as on a 68HC11: reset sets S, and STOP does nothing until the program clears S. The program starts again.");

    /// <summary>Sets an option that a run depends on, so the program starts again with it.</summary>
    private void ChangeRunOption(string id, bool value, string status)
    {
        StopRunning();
        processor.SetOption(id, value);
        if (program is { Success: true })
        {
            processor.Load(program);
            halted = false;
        }
        RefreshAll(markChanges: false);
        SetStatus(status, false);
    }

    // ---- resets

    /// <summary>Off (default): the RP2040 starts as the pico-sdk's start-up code leaves it, with every peripheral out of reset. On: a
    /// program releases the peripherals that it uses itself.</summary>
    [ObservableProperty] private bool peripheralsInReset;

    partial void OnPeripheralsInResetChanged(bool value) => ChangeRunOption(ArmProcessor.ResetsOption, value, value
        ? "The peripherals start in reset: a program releases those it uses through RESETS_RESET. The program starts again."
        : "The peripherals start out of reset. The program starts again.");

    /// <summary>What to add to a status message about the run (a STOP that did nothing because S was set); empty
    /// otherwise.</summary>
    private string SkippedStopText => processor.RunNote;

    // ---- interrupts


    /// <summary>The processor's peripherals, for the I/O Registers panel.</summary>
    public ObservableCollection<PeripheralViewModel> Peripherals { get; } = new();

    /// <summary>The names of the peripherals that are open, by processor id; a processor that is not in it opens those its
    /// list says. The app saves it.</summary>
    public Dictionary<string, List<string>> OpenPeripherals
    {
        get => openPeripherals;
        init
        {
            openPeripherals = value;
            BuildPeripheralRegisters();
            RefreshAll();
        }
    }

    private readonly Dictionary<string, List<string>> openPeripherals = new();

    /// <summary>Called when a peripheral is opened or folded.</summary>
    public event Action? OpenPeripheralsChanged;

    private void BuildPeripheralRegisters()
    {
        Peripherals.Clear();
        var open = OpenPeripherals.GetValueOrDefault(ProcessorId);
        foreach (var peripheral in processor.Peripherals)
            Peripherals.Add(new PeripheralViewModel(peripheral.Name, open?.Contains(peripheral.Name) ?? peripheral.OpenAtFirst,
                peripheral.Registers.Select(RowOf).ToArray(), () =>
                {
                    OpenPeripherals[ProcessorId] = Peripherals.Where(shown => shown.IsOpen).Select(shown => shown.Name).ToList();
                    OpenPeripheralsChanged?.Invoke();
                }, peripheral.Note, PortOf(peripheral.Name), AnalogInputsOf(peripheral.Name)));
    }

    private AnalogInputViewModel[] AnalogInputsOf(string peripheral)
    {
        var source = processor;
        return source.AnalogInputs.Select((input, index) => (input, index)).Where(one => peripheral == one.input.Peripheral)
            .Select(one => new AnalogInputViewModel(one.input.Name, one.input.HighestVolts, () => source.AnalogVoltage(one.index), volts =>
            {
                source.SetAnalogVoltage(one.index, volts);
                RefreshAll(scroll: false);
            })).ToArray();
    }

    private PeripheralRegisterViewModel RowOf(PeripheralRegister register)
    {
        const int WideRegister = 32;
        int Read() => processor.ReadPeripheral(register);
        void Write(int value)
        {
            processor.WritePeripheral(register, value);
            RefreshAll(scroll: false, markChanges: false);
        }
        return WideRegister == register.Width ? new WidePeripheralRegisterViewModel(register, processor.HexPrefix, Read, Write, Report)
            : new PeripheralRegisterViewModel(register, processor.HexPrefix, Read, Write, Report);
    }

    /// <summary>The LEDs of the 68HC11's port with this name ("Port A"), or null.</summary>
    private PortViewModel? PortOf(string name) => Hc11 is { } hc11 && name.StartsWith("Port ", StringComparison.Ordinal)
        ? new PortViewModel(hc11.Simulator, Enum.Parse<PortId>(name[5..]), SetStatus, () => RefreshAll(scroll: false)) : null;

    /// <summary>The processor's interrupt lines, each a button that holds it active.</summary>
    public ObservableCollection<InterruptLineViewModel> InterruptLines { get; } = new();

    private void BuildInterruptLines()
    {
        InterruptLines.Clear();
        foreach (string name in processor.InterruptLines)
            InterruptLines.Add(new InterruptLineViewModel(name, active =>
            {
                processor.SetInterruptLine(name, active);
                StepBackCommand.NotifyCanExecuteChanged();
            }));
    }

    // ---- data breakpoint

    /// <summary>The register breakpoint's choices: the processor's registers ("Register A"), then the program's
    /// variables.</summary>
    public ObservableCollection<string> BreakSources { get; } = new();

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
        if (!BreakEnabled || 0 > BreakSourceIndex || BreakSources.Count <= BreakSourceIndex) { processor.DataBreakpoint = null; return; }
        if (!Hex.TryParse(BreakValueText, 2 * WordBytes, out int value))
        {
            processor.DataBreakpoint = null;
            SetStatus($"Breakpoint value \"{BreakValueText}\" is not a hex number; data breakpoint disabled.", true);
            return;
        }
        var condition = (BreakCondition)Math.Max(0, BreakConditionIndex);
        processor.DataBreakpoint = breakRegisters.Count > BreakSourceIndex
            ? new DataBreak(breakRegisters[BreakSourceIndex], false, condition, value)
            : new DataBreak(BreakSources[BreakSourceIndex], true, condition, value);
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

    /// <summary>Opens a file's text: assembly source as it is, and a program that an assembler made (.hex or .s19) as source made from
    /// it. False when the program cannot be opened; the status line says why.</summary>
    public bool OpenText(string text, string name)
    {
        if (!ObjectFile.IsNamed(name))
        {
            LoadSource(text, name);
            return true;
        }
        try
        {
            var made = processor.SourceFromObject(text, name);
            LoadSource(made.Source, ObjectFile.SourceName(name));
            string start = made.StartIsGuess ? $" The file does not say where it starts; uCSim starts it at {Hx(made.Start)}." : "";
            SetStatus($"Opened {name} as assembly source.{start} Press Assemble (F7).", false);
            return true;
        }
        catch (ObjectFileException exception)
        {
            SetStatus($"{name} was not opened. {exception.Message.TrimEnd('.')}.", true);
            return false;
        }
    }

    // ------------------------------------------------------------------ commands

    private bool CanAssemble() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanAssemble))]
    private void Assemble()
    {
        var result = processor.Assemble(SourceText);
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
            var first = result.Messages.FirstOrDefault(m => !m.IsWarning);
            string text = null == first ? "" : first.Text.EndsWith('?') ? first.Text : first.Text + ".";
            SetStatus($"DID NOT ASSEMBLE!!! {result.ErrorCount} error{(1 == result.ErrorCount ? "" : "s")} encountered. " +
                      (null != first ? $"Line {first.LineNumber}: {text} Double-click the error to show the line in Source." : ""), true);
        }
        else
        {
            processor.Load(result);
            ApplyDataBreakpoint();
            if (0 != MemorySpaceIndex) MemorySpaceIndex = 0;
            memoryStart = (result.Variables.FirstOrDefault()?.Address ?? (0 == processor.CodeSpace ? result.StartAddress : null) ?? processor.StackPointer) & ~0xF;
            memoryStart = Wrapped(memoryStart);
            MemoryAddressText = AddressText(memoryStart);
            string warnings = 0 < result.WarningCount
                ? $" {result.WarningCount} warning{(1 == result.WarningCount ? "" : "s")}; might not run correctly."
                : "";
            SetStatus($"Assembled {result.Image.Count} bytes. Program starts at {Hx(processor.ProgramCounter)}.{warnings}", 0 < result.WarningCount);
            WarnUnmappedProgram();
        }
        RefreshAll(markChanges: false);
        RefreshSimulationCommands();
    }

    private bool CanSimulate() => program is { Success: true } && !sourceDirty;

    [RelayCommand(CanExecute = nameof(CanStep))]
    private void Step()
    {
        if (halted) { SetStatus(processor.EndedText + " Press Reset to run it again.", false); return; }
        var reason = processor.Step();
        ReportStop(reason);
        RefreshAll();
    }

    private bool CanStep() => CanSimulate() && !IsRunning;

    /// <summary>Undoes the last instruction (up to 10,000 of them; a change made by hand starts the history again).</summary>
    [RelayCommand(CanExecute = nameof(CanStepBack))]
    private void StepBack()
    {
        if (!processor.StepBack()) return;
        halted = false;
        RefreshAll();
        LastInstructionText = "";
        SetStatus($"Stepped back: the instruction at {Hx(processor.ProgramCounter)} is next. " +
                  $"{processor.InstructionCount} instructions, {processor.Cycles} cycles.", false);
    }

    private bool CanStepBack() => CanSimulate() && !IsRunning && processor.CanStepBack;

    [RelayCommand(CanExecute = nameof(CanSimulate))]
    private void RunStop()
    {
        if (IsRunning)
        {
            StopRunning();
            SetStatus($"Stopped by user at {Hx(processor.ProgramCounter)}.", false);
            RefreshAll();
            return;
        }
        if (halted) { SetStatus(processor.EndedText + " Press Reset to run it again.", false); return; }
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
        processor.Load(program, isReset: true);
        halted = false;
        RefreshAll(markChanges: false);
        string fromVector = processor.ProgramCounter != program.StartAddress && Hc11 is { } hc11
                            && ProcessorMode.RugWarriorBootstrap != hc11.Simulator.Mode
            ? $" (from the reset vector at $FFFE; the first instruction is at {Hx(program.StartAddress ?? 0)})" : "";
        SetStatus($"Reset: program reloaded, PC = {Hx(processor.ProgramCounter)}{fromVector}.", false);
        WarnUnmappedProgram();
    }

    /// <summary>Sets every byte of memory to $00 (the Memory panel's Clear). Unlike Reset, it does not load the
    /// program's code and data again; Reset or Assemble does that.</summary>
    [RelayCommand]
    private void ClearMemory()
    {
        StopRunning();
        processor.ClearMemory();
        RefreshAll(scroll: false, markChanges: false);
        StepBackCommand.NotifyCanExecuteChanged();
        SetStatus($"Memory cleared: every byte is {Hx(0, 2)}. Reset or Assemble loads the program again.", false);
    }

    [RelayCommand]
    private void LargerFont() => CodeFontSize = Math.Min(40, CodeFontSize + 2);

    [RelayCommand]
    private void SmallerFont() => CodeFontSize = Math.Max(8, CodeFontSize - 2);

    [RelayCommand]
    private void GoToMemory()
    {
        if (!Hex.TryParse(MemoryAddressText, AddressDigits, out int a))
        {
            SetStatus("invalid address!", true);
            return;
        }
        ShowSpaceOf(a);
        memoryStart = a & ~0xF;
        MemoryAddressText = AddressText(a);
        RefreshMemory(markChanges: false);
    }

    [RelayCommand]
    private void MemoryPageUp()
    {
        memoryStart = Wrapped(memoryStart - MemoryRowCount * 16);
        MemoryAddressText = AddressText(memoryStart);
        RefreshMemory(markChanges: false);
    }

    [RelayCommand]
    private void MemoryPageDown()
    {
        memoryStart = Wrapped(memoryStart + MemoryRowCount * 16);
        MemoryAddressText = AddressText(memoryStart);
        RefreshMemory(markChanges: false);
    }

    /// <summary>Puts a byte of the Memory panel into the boxes that change one. False when no memory is mapped there.</summary>
    public bool ChooseMemoryCell(MemoryCellViewModel cell)
    {
        for (int r = 0; r < MemoryRows.Count; ++r)
        {
            int column = MemoryRows[r].Cells.IndexOf(cell);
            if (0 > column) continue;
            int address = Wrapped(memoryStart + r * 16 + column);
            if (!processor.IsMapped(address, ShownSpace))
            {
                SetStatus($"No memory is mapped at {Hx(address)} in this processor mode.", true);
                return false;
            }
            PokeAddressText = AddressText(address);
            PokeValueText = cell.Text;
            return true;
        }
        return false;
    }

    /// <summary>Writes one byte of memory.</summary>
    [RelayCommand]
    private void Poke()
    {
        if (!Hex.TryParse(PokeAddressText, AddressDigits, out int a)) { SetStatus("invalid address!", true); return; }
        ShowSpaceOf(a);
        if (!VariableViewModel.TryParse(PokeValueText, 1, MemoryDecimal ? NumberBase.Decimal : NumberBase.Hex, out int v))
        { SetStatus("invalid value!", true); return; }
        if (!processor.IsMapped(a, ShownSpace)) { SetStatus($"No memory is mapped at {Hx(a)} in this processor mode.", true); return; }
        processor.Poke(a, (byte)v, ShownSpace);
        RefreshAll();
        SetStatus($"Memory {Hx(a)} = {Hx(v, 2)}.", false);
    }

    /// <summary>
    /// The Yes/No question asked before a breakpoint is set or deleted on a List View row (Wookie asks too), or null
    /// when the row cannot hold a breakpoint.
    /// </summary>
    public string? BreakpointQuestion(ListingRowViewModel row)
    {
        if (row.Address is not int a || sourceDirty || program is not { Success: true }) return null;
        return processor.Breakpoints.Contains(a)
            ? $"Delete the breakpoint at {Hx(a)}?"
            : $"Set a breakpoint at {Hx(a)}? The simulator stops after executing this instruction.";
    }

    /// <summary>The text of Help, About: the build, the chosen processor and what of it is simulated, the authorship,
    /// and the license.</summary>
    public string AboutText =>
        $"uCSim {AppVersion}\n\n" +
        $"Processor: {ProcessorName}. {processor.AboutText}\n\n" +
        "Authorship: uCSim was written in collaboration with the generative AI model Claude Opus 5.6 (Anthropic).\n\n" +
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
        int addr = a;
        if (processor.Breakpoints.Remove(addr))
        {
            row.IsBreakpoint = false;
            SetStatus($"Breakpoint at {Hx(addr)} deleted.", false);
        }
        else
        {
            processor.Breakpoints.Add(addr);
            row.IsBreakpoint = true;
            SetStatus($"Breakpoint set at {Hx(addr)}. The simulator stops after executing this instruction.", false);
        }
    }

    // ------------------------------------------------------------------ running

    private void RunTick()
    {
        var reason = processor.Run(Speed.PerTick);
        if (reason is RunOutcome.Running or RunOutcome.Waiting)
        {
            if (RunOutcome.Waiting == reason) SetStatus("WAI: waiting for an interrupt (IRQ or XIRQ).", false);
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

    private void ReportStop(RunOutcome reason)
    {
        switch (reason)
        {
            case RunOutcome.Stopped:
                halted = true;
                SetStatus($"{processor.EndedText.TrimEnd('.')} at {Hx(processor.LastInstructionAddress)}. " +
                          $"{processor.InstructionCount} instructions, {processor.Cycles} cycles." + SkippedStopText, false);
                break;
            case RunOutcome.Breakpoint:
                SetStatus($"Breakpoint: stopped after the instruction at {Hx(processor.LastInstructionAddress)}.", false);
                break;
            case RunOutcome.DataBreakpoint:
                SetStatus($"Register/variable breakpoint: {BreakSources[BreakSourceIndex]} {BreakConditions[BreakConditionIndex]} {BreakValueText}.", false);
                break;
            case RunOutcome.Error:
                SetStatus((processor.LastError ?? "Simulation error.") + SkippedStopText, true);
                break;
            case RunOutcome.Waiting:
                SetStatus("WAI: waiting for an interrupt (IRQ or XIRQ)." + SkippedStopText, false);
                break;
            case RunOutcome.Halted:
                SetStatus($"Halted by the debugger before the instruction at {Hx(processor.ProgramCounter)}.", false);
                break;
            case RunOutcome.Running:
                SetStatus($"Next instruction at {Hx(processor.ProgramCounter)}." + SkippedStopText, false);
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
        foreach (var peripheral in Peripherals) peripheral.Refresh();
        if (Hc11 is { } hc11)
        {
            var sim = hc11.Simulator;
            for (int i = 0; i < 4; ++i)
            {
                byte c = sim.Ports.Display[i];
                string text = 0x20 <= c && 0x7F > c ? ((char)c).ToString() : "·";
                if (DisplayChars[i] != text) DisplayChars[i] = text;
                if (DisplayCodes[i] != c) DisplayCodes[i] = c;
            }
            DisplayPiocIncorrect = PortsBAndCWork && sim.Ports.DisplayPiocIncorrect;
            Keypad?.Refresh();
        }
        RefreshScope();
        RefreshSerial();
        RefreshCache();
        CountersText = $"Instructions: {processor.InstructionCount:N0}   Cycles: {processor.Cycles:N0}";

        if (program is { Success: true } && !sourceDirty)
        {
            // After STOP, highlight the STOP instruction; otherwise highlight the next instruction to execute.
            int addr = halted && processor.LastInstructionAddress is int last ? last : processor.ProgramCounter;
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
        if (processor.ExplainLastStep() is not { } explanation)
        {
            LastInstructionText = "";
            return;
        }
        var line = program?.LineHolding(explanation.Address);
        string where = null != line ? $"line {line.LineNumber}, {(line.Mnemonic + " " + line.OperandText).Trim()}" : $"{Hx(explanation.Address)}";
        LastInstructionText = $"Last ({where}): {explanation.Text}";
    }

    private void UpdateNextInstruction()
    {
        if (halted)
        {
            NextInstructionText = "The program has stopped. Press Reset to run it again.";
            nextMnemonic = halted && "$" == processor.HexPrefix ? "STOP" : null;
            return;
        }
        if (processor.Next() is not { } next)
        {
            NextInstructionText = $"Next: no instruction at {Hx(processor.ProgramCounter)}.";
            nextMnemonic = null;
            return;
        }
        nextMnemonic = next.Mnemonic;
        NextInstructionText = $"Next: {processor.Reference.Describe(next.Mnemonic)}";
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

    private void RefreshScope()
    {
        if (!ScopeExpanded) return;
        long span = ScopeSpanCycles[Math.Clamp(ScopeSpanIndex, 0, ScopeSpanCycles.Length - 1)];
        long end = Math.Max(processor.Cycles, span);
        long start = end - span;
        ScopeSpanText = $"cycles {start:N0} to {end:N0} ({span / processor.ClockHz * 1e6:N0} µs with {processor.ClockText})";
        foreach (var ch in ScopeChannels)
        {
            if (0 >= ch.PinIndex || ch.PinIndex >= ScopePinNames.Count)
            {
                ch.Trace = new Avalonia.Points();
                ch.MeasurementText = "";
                continue;
            }
            var edges = processor.PinEdges(ch.PinIndex - 1, start);
            ch.Trace = ScopeChannelViewModel.TraceOf(edges, start, span, processor.Cycles);
            var m = PinScope.Measure(edges, processor.ClockHz);
            ch.MeasurementText = null == m
                ? (0 < edges.Count && edges[^1].Level ? "high" : "low") + ", no complete period"
                : $"{FormatHz(m.FrequencyHz)}, {m.DutyPercent:F2}% duty, period {m.PeriodCycles:N0} cycles ({FormatSeconds(m.PeriodCycles / processor.ClockHz)})";
        }
    }

    // ---- Serial Port

    [ObservableProperty] private bool serialExpanded;
    [ObservableProperty] private string serialText = "";
    [ObservableProperty] private string serialSettings = "";
    [ObservableProperty] private bool serialHex;
    [ObservableProperty] private string serialInput = "";
    [ObservableProperty] private int serialLineEndIndex = 1;

    public string[] SerialLineEnds { get; } = ["Nothing after it", "Then LF (\\n)", "Then CR (\\r)", "Then CR LF"];

    public bool ShowsSerial => 0 < processor.SerialPorts.Count;

    /// <summary>The ports to choose from, by the first part of their names.</summary>
    public string[] SerialPortNames => processor.SerialPorts.Select(port => port.Name.Split(':')[0]).ToArray();

    public bool HasSerialChoice => 1 < processor.SerialPorts.Count;

    [ObservableProperty] private int serialPortIndex;
    [ObservableProperty] private string serialName = "";

    private ISerialPort? SerialShown => processor.SerialPorts.ElementAtOrDefault(Math.Max(0, SerialPortIndex)) ?? processor.Serial;

    partial void OnSerialPortIndexChanged(int value) => RefreshSerial();

    partial void OnSerialExpandedChanged(bool value) => RefreshSerial();
    partial void OnSerialHexChanged(bool value) => RefreshSerial();

    private void RefreshSerial()
    {
        if (!SerialExpanded || SerialShown is not { } serial) return;
        SerialName = serial.Name;
        SerialSettings = serial.Settings;
        SerialText = SerialHex ? string.Join(" ", serial.Sent.Select(value => value.ToString("X2"))) : TextOf(serial.Sent);
    }

    /// <summary>Bytes as a terminal shows them, and those that are not text as &lt;1B&gt;.</summary>
    private static string TextOf(IReadOnlyList<byte> bytes)
    {
        var text = new System.Text.StringBuilder(bytes.Count);
        for (int i = 0; bytes.Count > i; ++i)
        {
            byte value = bytes[i];
            if ('\r' == value)
            {
                if (bytes.Count <= i + 1 || '\n' != bytes[i + 1]) text.Append('\n');
            }
            else if (value is (byte)'\n' or (byte)'\t' or >= 0x20 and < 0x7F) text.Append((char)value);
            else text.Append($"<{value:X2}>");
        }
        return text.ToString();
    }

    /// <summary>Sends the text typed in the Serial Port panel to the program.</summary>
    [RelayCommand]
    private void SendSerial()
    {
        if (SerialShown is not { } serial) return;
        var bytes = System.Text.Encoding.UTF8.GetBytes(SerialInput + SerialLineEndIndex switch { 1 => "\n", 2 => "\r", 3 => "\r\n", _ => "" });
        if (0 == bytes.Length) return;
        if (serial.Send(bytes) is { } problem)
        {
            SetStatus(problem, true);
            return;
        }
        SerialInput = "";
        SetStatus($"Sending {bytes.Length} byte(s) to the program {(serial.HasBaudRate ? "at its baud rate" : "over USB")}" + (IsRunning ? "." : ": they arrive as it runs."), false);
    }

    // ---- Cache

    [ObservableProperty] private bool cacheExpanded;
    [ObservableProperty] private string cacheText = "";
    [ObservableProperty] private string cacheCounts = "";
    [ObservableProperty] private string cacheLast = "";
    [ObservableProperty] private IReadOnlyList<CacheSetRow> cacheRows = [];

    public bool ShowsCache => null != processor.Cache;

    partial void OnCacheExpandedChanged(bool value) => RefreshCache();

    private void RefreshCache()
    {
        if (!CacheExpanded || processor.Cache is not { } cache) return;
        CacheText = cache.Text + ".";
        long hits = cache.Reads - cache.Misses;
        CacheCounts = 0 == cache.Reads ? "Nothing read yet: the cache is empty."
            : $"{cache.Reads:N0} reads: {hits:N0} hits ({100.0 * hits / cache.Reads:F1} %) and {cache.Misses:N0} misses, each of which waits for flash.";
        CacheLast = string.Join("\n", cache.Last.Select(read => $"0x{read.Address:X8}: {(read.Hit ? "hit" : "miss")}, {cache.PlaceOf(read.Address)}"));
        var used = cache.Last.Select(read => read.Set).ToHashSet();
        var rows = new List<CacheSetRow>();
        for (int set = 0; cache.Sets > set; ++set)
        {
            var lines = Enumerable.Range(0, cache.Ways).Select(way => cache.LineAt(set, way)).OfType<(uint Address, string Note)>()
                .Select(line => line.Address.ToString("X8") + (0 < line.Note.Length ? $" ({line.Note})" : "")).ToArray();
            if (0 < lines.Length) rows.Add(new CacheSetRow(set, string.Join("  ", lines), used.Contains(set)));
        }
        if (!rows.SequenceEqual(CacheRows)) CacheRows = rows;
    }

    private static string FormatHz(double hz) =>
        1e6 <= hz ? $"{hz / 1e6:F3} MHz" : 1e3 <= hz ? $"{hz / 1e3:F3} kHz" : $"{hz:F3} Hz";

    private void RefreshStack()
    {
        StackRows.Clear();
        if (!processor.StackDefined)
        {
            StackHeader = "Undefined";
            return;
        }
        StackHeader = $"SP points here: {Hx(processor.StackPointer)}";
        // The values follow the registers' base (hex, decimal, or binary).
        foreach (var e in processor.StackContents())
            StackRows.Add($"{e.Index}: {Hx(e.Address)}: {VariableViewModel.Format(e.Value, e.Size, RegisterBase, processor.HexPrefix)}: {e.Tag}");
        if (0 == StackRows.Count) StackRows.Add("(empty)");
    }

    private void RefreshMemory(bool markChanges)
    {
        Span<char> ascii = stackalloc char[16];
        for (int r = 0; r < MemoryRowCount; ++r)
        {
            int rowAddr = Wrapped(memoryStart + r * 16);
            var row = MemoryRows[r];
            row.AddressText = AddressText(rowAddr);
            ascii.Fill('.');
            for (int c = 0; c < 16; ++c)
            {
                int a = Wrapped(rowAddr + c);
                var cell = row.Cells[c];
                int k = r * 16 + c;
                if (!processor.IsMapped(a, ShownSpace))
                {
                    cell.Text = "X";
                    cell.IsUnmapped = true;
                    cell.IsUninitialized = false;
                    cell.IsChanged = false;
                    if (!IsRunning) shownMemory[k] = null;
                    continue;
                }
                byte value = processor.Peek(a, out bool init, ShownSpace);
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

    /// <summary>The memory space the Memory panel shows, an index into the processor's.</summary>
    [ObservableProperty] private int memorySpaceIndex;

    public string[] MemorySpaceNames => processor.MemorySpaces.Select(space => space.Name).ToArray();

    /// <summary>Whether there is a choice of spaces (a processor such as the AVR keeps its program apart from its data).</summary>
    public bool HasMemorySpaces => 1 < processor.MemorySpaces.Count;

    private int ShownSpace => Math.Clamp(MemorySpaceIndex, 0, processor.MemorySpaces.Count - 1);

    partial void OnMemorySpaceIndexChanged(int value)
    {
        if (0 > value) return; // the list is being filled again
        memoryStart = processor.MemorySpaces[ShownSpace].Start;
        MemoryAddressText = AddressText(memoryStart);
        Array.Clear(shownMemory);
        RefreshMemory(markChanges: false);
    }

    /// <summary>An address of the shown space, wrapped at its end.</summary>
    private int Wrapped(int address)
    {
        var space = processor.MemorySpaces[ShownSpace];
        return ((address - space.Start) % space.Size + space.Size) % space.Size + space.Start;
    }

    /// <summary>An address as the Memory panel writes it, without a prefix.</summary>
    private string AddressText(int address) => address.ToString("X" + AddressDigits);

    /// <summary>Shows the space that an address is in, where the spaces are parts of one address space, as an ESP32-C3's.</summary>
    private void ShowSpaceOf(int address)
    {
        bool Has(MemorySpace space) => space.Start <= address && space.Start + space.Size > address;
        var spaces = processor.MemorySpaces;
        if (spaces.All(space => 0 == space.Start) || Has(spaces[ShownSpace])) return;
        for (int k = 0; spaces.Count > k; ++k)
        {
            if (!Has(spaces[k])) continue;
            MemorySpaceIndex = k;
            return;
        }
    }

    private void BuildListing(AssembledProgram result)
    {
        Listing.Clear();
        rowOfAddress.Clear();
        currentRow = null;
        foreach (var r in processor.Listing(result, FileName, TabWidth))
        {
            var row = new ListingRowViewModel(r.Text, r.LineNumber, r.Address, r.IsMessage, r.MessageLine)
            {
                Cycles = r.Cycles,
                CycleColumn = r.CycleColumn,
                ShowCycles = ShowCycles,
            };
            if (r.Address is int a)
            {
                rowOfAddress.TryAdd(a, row);
                row.IsBreakpoint = processor.Breakpoints.Contains(a);
            }
            Listing.Add(row);
        }
        // Drop breakpoints that no longer fall on an instruction.
        foreach (int b in processor.Breakpoints.Where(b => !rowOfAddress.ContainsKey(b)).ToList()) processor.Breakpoints.Remove(b);
    }

    private void BuildVariables(AssembledProgram result)
    {
        string? selected = 0 <= BreakSourceIndex && BreakSources.Count > BreakSourceIndex ? BreakSources[BreakSourceIndex] : null;
        Variables.Clear();
        while (breakRegisters.Count < BreakSources.Count) BreakSources.RemoveAt(BreakSources.Count - 1);
        foreach (var v in result.Variables)
        {
            var info = v;
            Variables.Add(NewWatchRow(info));
            if (0 < v.Name.Length && !BreakSources.Contains(v.Name)) BreakSources.Add(v.Name);
        }
        int idx = null == selected ? -1 : BreakSources.IndexOf(selected);
        BreakSourceIndex = 0 <= idx ? idx : Math.Min(2, BreakSources.Count - 1);
    }

    private VariableViewModel NewWatchRow(WatchVariable info) =>
        new(info.Name, info.Address, info.Size, () => processor.ReadVariable(info),
            value => { processor.WriteVariable(info, value); RefreshAll(); }, Report, row => Variables.Remove(row))
        { HexPrefix = processor.HexPrefix, Base = WatchBase };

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
    [NotifyPropertyChangedFor(nameof(RegisterBaseLabel), nameof(RegisterColumns), nameof(ByteRegisterColumns))]
    private NumberBase registerBase;

    public string RegisterBaseLabel => BaseLabel(RegisterBase);

    /// <summary>How to enter a number in another base than the one shown.</summary>
    public string NumberTip => "Type a value and press Tab or click elsewhere. " + ("$" == processor.HexPrefix
        ? "A leading $ means hex and % means binary." : "A leading 0x means hex and 0b means binary.");

    /// <summary>One column in binary, so a 16-bit register fits; two otherwise.</summary>
    public int RegisterColumns => NumberBase.Binary == RegisterBase ? 1 : 2;

    /// <summary>The columns of <see cref="ByteRegisters"/>.</summary>
    public int ByteRegisterColumns => 2 * RegisterColumns;

    /// <summary>The 8-bit registers of a processor with many of them, as the AVR's 32, which the CPU panel shows in twice
    /// the columns; empty for a processor with few.</summary>
    public ObservableCollection<RegisterViewModel> ByteRegisters { get; } = new();

    /// <summary>The registers <see cref="ByteRegisters"/> does not have.</summary>
    public ObservableCollection<RegisterViewModel> OtherRegisters { get; } = new();

    /// <summary>With more registers than this, the 8-bit ones are in <see cref="ByteRegisters"/>.</summary>
    private const int ManyRegisters = 16;

    public string VariablesNote => processor.VariablesNote;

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

    /// <summary>True to watch a word, false for one byte.</summary>
    [ObservableProperty] private bool newWatchIsWord;

    /// <summary>Wookie's Add: watches a byte or word at any address, until the program is assembled again.</summary>
    [RelayCommand]
    private void AddWatch()
    {
        if (!Hex.TryParse(NewWatchAddress, AddressDigits, out int address))
        {
            Report($"Add watch: \"{NewWatchAddress}\" is not a hex address ({Hx(0)}-{processor.HexPrefix}{new string('F', AddressDigits)})");
            return;
        }
        var info = new WatchVariable(NewWatchName.Trim(), address, NewWatchIsWord ? WordBytes : 1, "watch");
        var row = NewWatchRow(info);
        Variables.Add(row);
        row.Refresh();
        NewWatchName = "";
        NewWatchAddress = "";
    }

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
        if (processor.UnmappedProgramWarning is not { } warning) return false;
        SetStatus(warning, true);
        return true;
    }

    /// <summary>Shows a message in the status bar (used by the view for file operations).</summary>
    public void ShowMessage(string message, bool isError) => SetStatus(message, isError);

    /// <summary>Wraps a register edit so the other panels update afterward (e.g. editing ACCA changes ACCD).</summary>
    private Action<int> Edit(Action<int> apply) => v =>
    {
        processor.ClearHistory();      // Step Back cannot undo a change made by hand
        apply(v);
        RefreshAll(scroll: false);
    };

    // ------------------------------------------------------------------ sample

}

/// <summary>A set of the cache that holds something: its lines' first addresses, and whether the last instruction read from
/// it.</summary>
public sealed record CacheSetRow(int Set, string Lines, bool IsLast);
