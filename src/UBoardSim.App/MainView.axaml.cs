// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UBoardSim.App.Drawing;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Debugging;
using UBoardSim.Esp32.PythonDebug;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>
/// The main view: the parts list, the breadboard, the selected part's settings, and the Serial Monitor, messages,
/// and nets below. It opens and saves project files, loads the board's program, and runs the design.
/// </summary>
public partial class MainView : UserControl
{
    private static readonly int[] BaudRates = [300, 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
    private static readonly (string Name, string Text)[] LineEndings =
        [("No line ending", ""), ("Newline", "\n"), ("Carriage return", "\r"), ("Both NL and CR", "\r\n")];

    private readonly EditHistory history = new();

    /// <summary>The loaded programs as Intel HEX, by board part id.</summary>
    private readonly Dictionary<string, string> programs = [];

    private readonly StringBuilder serialPending = new();
    private IStorageFile? projectFile;
    private string projectName = "Untitled";
    private bool unsaved;
    private SimulationRunner? runner;

    /// <summary>The first GDB server's port; each further microcontroller's server takes the next.</summary>
    public const int GdbFirstPort = 3333;

    /// <summary>The first CircuitPython program's port for an editor's Python debugger; the next programs' follow it.</summary>
    public const int PythonFirstPort = 3433;

    /// <summary>A GDB server for each microcontroller while the design runs, on the desktop.</summary>
    private readonly List<(string Id, GdbServer Server)> gdbServers = [];

    private readonly List<(string Id, PythonDebugServer Server)> pythonServers = [];

    /// <summary>The window title: the project's name, marked when it has unsaved changes.</summary>
    public string WindowTitle => $"{(unsaved ? "*" : "")}{projectName} - uBoardSim";

    public event Action<string>? TitleChanged;

    public BreadboardCanvas Board => Canvas;

    /// <summary>The design while it runs, or null.</summary>
    public SimulationRunner? Runner => runner;

    private CircuitSimulation? probedSimulation;
    private UBoardSim.Components.Instruments.ILogicProbe? simulationProbe;

    /// <summary>The logic analyzer on the running design's pins (see <see cref="CircuitSimulation.CreateLogicProbe"/>).
    /// </summary>
    public LogicAnalyzerView Analyzer { get; }

    /// <summary>The multimeter on the running design.</summary>
    public MeterView Meter { get; }

    /// <summary>Shows the meter's tab.</summary>
    public void ShowMeter() => BottomTabs.SelectedIndex = BottomTabs.ItemCount - 1;

    /// <summary>Shows the logic analyzer's tab.</summary>
    public void ShowAnalyzer() => ViewTabs.SelectedIndex = ViewTabs.ItemCount - 1;

    public MainView()
    {
        InitializeComponent();
        EditProgramItem.IsVisible = !OperatingSystem.IsBrowser(); // which cannot start an editor
        DebugSetupItem.IsVisible = !OperatingSystem.IsBrowser(); // it writes in the sketch's folder
        DebugPythonItem.IsVisible = !OperatingSystem.IsBrowser(); // which has no TCP server for the editor to reach
        Analyzer = new LogicAnalyzerView(() =>
        {
            var simulation = runner?.Simulation;
            if (!ReferenceEquals(probedSimulation, simulation))
            {
                probedSimulation = simulation;
                simulationProbe = simulation?.CreateLogicProbe();
            }
            return simulationProbe;
        }, () => CircuitSimulation.ProbePoints(Canvas.Project, Canvas.Library).Select(pin => pin.ToString()).ToArray());
        finishedTab = new TabItem { Header = "Finished board", Content = FinishedBoard, IsVisible = false };
        ViewTabs.Items.Add(finishedTab);
        ViewTabs.Items.Add(new TabItem { Header = "Logic analyzer", Content = Analyzer });
        FinishedBoard.Status += text => StatusText.Text = text;
        FinishedBoard.Edited += () =>
        {
            OnEdited();
            ShowProperties();
        };
        Meter = new MeterView(() => runner?.Simulation);
        BottomTabs.Items.Add(new TabItem { Header = "Meter", Content = Meter });
        // A crash report saves the open design; the report shows in a panel that offers to send it, and its path in
        // Messages. A crash that ended the last run shows once the window is open.
        CrashLog.Recovery = () => (".ubsim", Canvas.Project.ToJson());
        CrashLog.Reported += (report, mayContinue) => Dispatcher.UIThread.Post(() =>
        {
            Message($"uBoardSim hit an error. The report was saved as {report.Path ?? "(not saved)"}, with a copy of " +
                "the design beside it; Help > Open log folder shows them.");
            BottomTabs.SelectedIndex = 1;
            CrashReportPanel.Show(this, report, previousRun: false, mayContinue);
        });
        AttachedToVisualTree += (_, _) =>
        {
            if (CrashLog.TakePreviousCrash() is { } previous)
                Dispatcher.UIThread.Post(() => CrashReportPanel.Show(this, previous, previousRun: true));
        };
        LoadMyParts();
        FillPalette("");
        foreach (string color in BreadboardCanvas.WireColorNames)
        {
            WireColorBox.Items.Add(color);
        }
        WireColorBox.SelectedItem = Canvas.WireColor;
        foreach (int baud in BaudRates)
        {
            BaudBox.Items.Add($"{baud} baud");
        }
        BaudBox.SelectedIndex = Array.IndexOf(BaudRates, 9600);
        foreach (var (name, _) in LineEndings)
        {
            LineEndingBox.Items.Add(name);
        }
        LineEndingBox.SelectedIndex = 1;
        Canvas.Edited += OnEdited;
        Canvas.SelectionChanged += ShowProperties;
        Canvas.PotentiometerTurned += (part, position) =>
        {
            SetPosition(part, position);
            if (part == Canvas.SelectedPart)
            {
                ShowProperties();
            }
        };
        Canvas.CableMoved += (part, pluggedIn) =>
        {
            SetControlParam(part, CircuitSimulation.PluggedInParam, pluggedIn ? 1 : 0);
            if (part == Canvas.SelectedPart) ShowProperties();
        };
        Canvas.ControlChanged += (part, index, value) =>
        {
            if (ModuleCatalog.Find(part.Type) is { } module && ControlKind.Momentary != module.Controls[index].Kind)
            {
                SetControlParam(part, module.Controls[index].Param, value);
                if (part == Canvas.SelectedPart)
                {
                    ShowProperties();
                }
            }
        };
        Canvas.Status += text => StatusText.Text = text;
        Canvas.SelectionChanged += () =>
        {
            Schematic.SelectedId = Canvas.SelectedPart?.Id;
            Schematic.InvalidateVisual();
        };
        Schematic.Status += text => StatusText.Text = text;
        Schematic.PartClicked += part => Canvas.Select(part);
        Schematic.Edited += OnEdited;
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        foreach (var (name, title) in Examples)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => OpenExample(name);
            ExamplesMenu.Items.Add(item);
        }
        NewProject();
        RestoreWork();
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Canvas.FitToView,
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The parts list's groups, in order.</summary>
    private static readonly string[] Categories =
        [PartLibrary.MicrocontrollerBoards, PartLibrary.MicrocontrollerChips, UBoardSim.Circuit.Packages.PartPackages.Category, "Breadboards", "Basic parts", "Diodes", "Transistors", "Power",
            "Displays and input", "Sensors", "Timing and memory", "Communication", "LEDs and sound", "Motors", "Relays", "Logic", "Linear ICs", "74LS TTL", "74HC CMOS",
            "CD4000 CMOS", "Parts"];

    /// <summary>Lists the parts whose title contains <paramref name="filter"/>, under their groups' headings.</summary>
    private void FillPalette(string filter)
    {
        Palette.Items.Clear();
        foreach (string category in Categories)
        {
            var parts = Canvas.Library.Definitions
                .Where(definition => category == definition.Category &&
                    definition.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(definition => NaturalKey(definition.Title), StringComparer.Ordinal).ToList();
            if (0 == parts.Count)
            {
                continue;
            }
            Palette.Items.Add(new ListBoxItem
            {
                Content = category, IsEnabled = false, FontWeight = FontWeight.SemiBold, FontSize = 12,
                Padding = new Thickness(8, 8, 8, 2),
            });
            foreach (var definition in parts)
            {
                Palette.Items.Add(new ListBoxItem
                {
                    Content = definition.Title, Tag = definition.Type, FontSize = 13, Padding = new Thickness(16, 4, 8, 4),
                    [ToolTip.TipProperty] = definition.Title,
                });
            }
        }
    }

    /// <summary>A sort key that puts 74LS2 before 74LS10: each run of digits padded to six places.</summary>
    private static string NaturalKey(string title) =>
        System.Text.RegularExpressions.Regex.Replace(title, @"\d+", match => match.Value.PadLeft(6, '0'));

    private void OnPaletteFilter(object? sender, TextChangedEventArgs e) => FillPalette(PaletteFilter.Text ?? "");

    // ---- Projects -------------------------------------------------------------------------------------------

    /// <summary>Starts a new project: an Uno beside an 830-point breadboard.</summary>
    public void NewProject()
    {
        Stop();
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "bb", Type = "breadboard-830", X = 0, Y = 0 });
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        Show(project, "Untitled", null);
    }

    /// <summary>Shows <paramref name="project"/> as a newly opened file.</summary>
    public void Show(Project project, string name, IStorageFile? file)
    {
        CrashLog.Note($"open design {name}, {project.Parts.Count} parts and {project.Wires.Count} wires");
        Stop();
        ++designsShown;
        projectFile = file;
        projectName = name;
        versionNotes = project.Notes ?? [];
        programs.Clear();
        uf2Programs.Clear();
        espPrograms.Clear();
        memories.Clear();
        soundFiles.Clear();
        pictureFiles.Clear();
        programNames.Clear();
        UBoardSim.Circuit.Packages.PartPackages.Register(Canvas.Library, project);
        PartArt.Remember(project);
        foreach (var (id, hex) in project.Firmware ?? [])
        {
            if (null != project.TryPart(id))
            {
                programs[id] = hex;
                programNames[id] = "Firmware in the file";
            }
        }
        FillPalette(PaletteFilter.Text ?? "");
        history.Reset(project);
        Canvas.Select(null);
        Canvas.SetProject(project);
        unsaved = false;
        UpdateTitle();
        UpdateMessages();
        UpdateProgramText();
        schematicFitted = ShowingSchematic;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Canvas.FitToView();
            Schematic.FitToView();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The example designs that ship with the app, by file name (without .ubsim) and menu title: the Tic-Tac-Toe
    /// build, and the digital electronics labs' builds on a bench supply.
    /// </summary>
    public static IReadOnlyList<(string Name, string Title)> Examples { get; } =
    [
        ("tic-tac-toe", "_Tic-Tac-Toe"),
        ("feather-i2c-sensors", "_Feather: six Adafruit I2C boards on STEMMA QT cables, in CircuitPython"),
        ("feather-sound", "Feather: _sound, a tune on a speaker, and a microphone's recording played back, in CircuitPython"),
        ("feather-camera", "Feather: a _camera's pictures on the screen, in CircuitPython"),
        ("rp2040-chip", "_RP2040 chip: the circuit it needs around it, for a Pico's program"),
        ("rp2350-chip", "RP23_50 chip: the circuit it needs around it, for a Pico 2's program"),
        ("esp32s3-chip", "_ESP32-S3 chip: the circuit it needs around it, for an Arduino program"),
        ("rp2040-feather-shaped-board", "_A board of your own: an RP2040 board made into a part"),
        ("lab1-555-clock", "Lab 1: 555 clock, too fast to see blink"),
        ("lab2-binary-counter", "Lab 2: Slow 555 clock counting in binary on four LEDs"),
        ("lab3-priority-encoder", "Lab 3: Priority encoder from gates, with a NAND-only A0"),
        ("lab4-latches-and-flip-flop", "Lab 4: Gated D latch, and a JK flip-flop dividing the clock by two"),
        ("lab5-decade-counter-display", "Lab 5: Decade counter shown on a 7-segment digit"),
        ("lab6-shift-register", "Lab 6: 8-bit shift register walking a bit across eight LEDs"),
        ("lab7-step-counter-mod7", "Lab 7: Step button counting 0 to 6 and starting over"),
        ("lab7-counter-0-to-99", "Lab 7: Two decade counters counting 0 to 99"),
        ("lab8-bus-register", "Lab 8: 4-bit bus loading a register"),
        ("lab8-h-bridge", "Lab 8: H-bridge turning a DC motor either way from two buttons"),
    ];

    /// <summary>Opens the Tic-Tac-Toe build's project, which ships with the app.</summary>
    public void OpenExample() => OpenExample("tic-tac-toe");

    /// <summary>Opens the example named <paramref name="name"/> (see <see cref="Examples"/>).</summary>
    public void OpenExample(string name)
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream($"UBoardSim.App.Examples.{name}.ubsim")
            ?? throw new ArgumentException($"There is no example \"{name}\".", nameof(name));
        using var reader = new StreamReader(stream);
        Show(Project.FromJson(reader.ReadToEnd()), $"{name}.ubsim", null);
        if (ExampleProgram(name) is { } program && Canvas.Project.Parts.Find(part => null != EspParts.FeatherLayout(part.Type)) is { } board
            && SetEspProgram(board, Path.GetFileName(program), program, false))
        {
            board.Program = program.Replace('\\', '/');
            string libraries = Directory.Exists(Path.Combine(Path.GetDirectoryName(program)!, "lib")) ? ", with its libraries in the lib folder beside it" : "";
            Message($"This example's program is {program}{libraries}. Edit it with any editor; when you " +
                "save it, the running board starts it anew. To go back to the program as it came, delete the file and open the example again.");
        }
    }

    /// <summary>Where the examples' files go, for the user to edit; a folder in the user's documents.</summary>
    public static string ExamplesFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "uBoardSim examples");

    /// <summary>Puts an example's program and its libraries into a folder of its own, leaving files that are there already, and
    /// returns the program's path; null if the example has none, or no folder can be written.</summary>
    private string? ExampleProgram(string name)
    {
        string prefix = $"UBoardSim.App.ExampleFiles.{name}/";
        var assembly = Assembly.GetExecutingAssembly();
        var files = assembly.GetManifestResourceNames().Where(file => file.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (0 == files.Count || OperatingSystem.IsBrowser())
        {
            return null;
        }
        string folder = Path.Combine(ExamplesFolder, name);
        try
        {
            foreach (string file in files)
            {
                // The folders inside are named with the building computer's separators.
                string path = Path.Combine(folder, file[prefix.Length..].Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path))
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var from = assembly.GetManifestResourceStream(file)!;
                using var to = File.Create(path);
                from.CopyTo(to);
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Message($"The example's program could not be written to {folder}: {problem.Message}");
            return null;
        }
        return Path.Combine(folder, "code.py");
    }

    private void OnNew(object? sender, RoutedEventArgs e) => NewProject();


    private static readonly FilePickerFileType ProjectFiles = new("uBoardSim project") { Patterns = ["*.ubsim"] };

    private static readonly FilePickerFileType DesignFiles = new("uBoardSim project or part")
    {
        Patterns = ["*.ubsim", "*.ubpart"],
    };

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (null == storage)
        {
            return;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a project or a part", FileTypeFilter = [DesignFiles, PartFiles, FilePickerFileTypes.All],
        });
        if (0 == files.Count)
        {
            return;
        }
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream);
            var project = Project.FromJson(await reader.ReadToEndAsync());
            Show(project, files[0].Name, files[0]);
            LoadProgramFiles(files[0]);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or NotSupportedException
            or IOException)
        {
            Message($"Could not open {files[0].Name}: {exception.Message}");
        }
    }

    /// <summary>On the desktop, reads each board's program file, named relative to the project file.</summary>
    private void LoadProgramFiles(IStorageFile file)
    {
        string? directory = Path.GetDirectoryName(file.TryGetLocalPath() ?? "");
        foreach (var part in Canvas.Project.Parts.Where(part => null != part.Program))
        {
            string program = CircuitSimulation.PortablePath(part.Program!);
            string path = Path.IsPathRooted(program) || string.IsNullOrEmpty(directory)
                ? program
                : Path.Combine(directory, program);
            if (File.Exists(path) && PicoParts.IsPico(ProgramType(part)))
            {
                SetUf2Program(part, Path.GetFileName(path), File.ReadAllBytes(path), null);
            }
            else if (File.Exists(path) && EspParts.IsEsp(ProgramType(part)))
            {
                SetEspProgram(part, Path.GetFileName(path), path, false);
            }
            else if (File.Exists(path))
            {
                SetProgram(part, Path.GetFileName(path), File.ReadAllText(path), null);
            }
            else
            {
                Message($"{part.Id}: the program {part.Program} was not found; load it with Program > Load.");
            }
        }
        UpdateProgramText();
    }

    private async void OnSave(object? sender, RoutedEventArgs e) => await Save(false);

    private async void OnSaveAs(object? sender, RoutedEventArgs e) => await Save(true);

    private async Task Save(bool choose)
    {
        if (choose || null == projectFile)
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (null == storage)
            {
                return;
            }
            // A packaged part is saved as a .ubpart file.
            string extension = null == Canvas.Project.Package ? "ubsim" : "ubpart";
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = null == Canvas.Project.Package ? "Save the project" : "Save the part",
                DefaultExtension = extension,
                FileTypeChoices = [null == Canvas.Project.Package ? ProjectFiles : PartFiles],
                SuggestedFileName = $"{Path.GetFileNameWithoutExtension(projectName)}.{extension}",
            });
            if (null == file)
            {
                return;
            }
            projectFile = file;
            projectName = file.Name;
        }
        string? note = await AskVersionNote();
        if (null == note)
        {
            return;
        }
        try
        {
            string json = ProjectJson(note);
            await using var stream = await projectFile.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(json);
            unsaved = false;
            UpdateTitle();
            StatusText.Text = $"Saved {projectName}.";
        }
        catch (IOException exception)
        {
            Message($"Could not save {projectName}: {exception.Message}");
        }
    }

    // ---- Version notes ------------------------------------------------------------------------------------

    /// <summary>The notes saved with the file's earlier versions, kept apart from the undo history so that undoing an
    /// edit never removes one.</summary>
    private List<VersionNote> versionNotes = [];

    private TaskCompletionSource<string?>? pendingNote;

    /// <summary>The notes saved with the file so far, oldest first.</summary>
    public IReadOnlyList<VersionNote> VersionNotes => versionNotes;

    /// <summary>The project's JSON as it is saved, with <paramref name="note"/> (if not blank) added to the notes with
    /// the time now.</summary>
    public string ProjectJson(string note)
    {
        if (!string.IsNullOrWhiteSpace(note))
        {
            versionNotes.Add(new VersionNote { Saved = DateTimeOffset.Now, Text = note.Trim() });
        }
        var project = Canvas.Project;
        project.Notes = 0 < versionNotes.Count ? versionNotes : null;
        KeepPartsAndFirmware(project);
        return project.ToJson();
    }

    /// <summary>Shows the note bar and waits for Save or Enter (the note, possibly empty) or Cancel or Escape
    /// (null).</summary>
    public Task<string?> AskVersionNote()
    {
        pendingNote?.TrySetResult(null);
        pendingNote = new TaskCompletionSource<string?>();
        SaveNoteText.Text = "";
        SaveNoteText.PlaceholderText = 0 < versionNotes.Count
            ? $"What changed (last note, {Stamp(versionNotes[^1])}: {versionNotes[^1].Text})"
            : "What changed";
        SaveNoteBar.IsVisible = true;
        SaveNoteText.Focus();
        return pendingNote.Task;
    }

    private void FinishVersionNote(string? note)
    {
        SaveNoteBar.IsVisible = false;
        var pending = pendingNote;
        pendingNote = null;
        pending?.TrySetResult(note);
    }

    private void OnSaveNoteConfirm(object? sender, RoutedEventArgs e) => FinishVersionNote(SaveNoteText.Text ?? "");

    private void OnSaveNoteCancel(object? sender, RoutedEventArgs e) => FinishVersionNote(null);

    private void OnSaveNoteKey(object? sender, KeyEventArgs e)
    {
        if (Key.Enter == e.Key)
        {
            FinishVersionNote(SaveNoteText.Text ?? "");
            e.Handled = true;
        }
        else if (Key.Escape == e.Key)
        {
            FinishVersionNote(null);
            e.Handled = true;
        }
    }

    private static string Stamp(VersionNote note) => note.Saved.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Lists the version notes under Messages.</summary>
    public void ShowVersionNotes()
    {
        if (0 == versionNotes.Count)
        {
            Message($"{projectName} has no version notes yet. Save asks for one.");
        }
        foreach (var note in versionNotes)
        {
            Message($"{Stamp(note)}  {note.Text}");
        }
        BottomTabs.SelectedIndex = 1;
    }

    private void OnShowNotes(object? sender, RoutedEventArgs e) => ShowVersionNotes();

    // ---- Work kept between visits (the browser version) ----------------------------------------------------

    /// <summary>The design as last kept in the work store, with its name, to skip keeping it again unchanged.</summary>
    private string? keptWork;

    private DispatcherTimer? keepTimer;

    /// <summary>The host's work store when the view was made, or null (the desktop).</summary>
    private IWorkStore? workStore;

    /// <summary>What was said when the last visit's design opened; null when none did.</summary>
    private string? restoredMessage;

    /// <summary>The store refused the design; said once until it takes one again.</summary>
    private bool keepRefused;

    /// <summary>
    /// Opens the design kept from the last visit, when the host keeps work (the browser version), and keeps the design
    /// as it changes from then on. A kept design that no longer opens is left alone, and the new design stays.
    /// </summary>
    private void RestoreWork()
    {
        if (WorkKeeping.Store is not { } store) return;
        workStore = store;
        if (store.Load() is { } kept)
        {
            try
            {
                Show(Project.FromJson(kept.Text), kept.FileName, null);
                keptWork = kept.FileName + "\n" + kept.Text;
                restoredMessage = $"Your design from your last visit ({kept.FileName}) is open again; this browser keeps it as " +
                    "you work. Save keeps a copy on your computer, and New starts over.";
                Message(restoredMessage);
            }
            catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException
                                                  or InvalidOperationException or KeyNotFoundException)
            {
                Message($"The design kept from your last visit could not be opened ({exception.Message}).");
            }
        }
        keepTimer = new DispatcherTimer { Interval = WorkKeeping.Interval };
        keepTimer.Tick += (_, _) => KeepWork();
        keepTimer.Start();
    }

    /// <summary>Keeps the design in the work store when it has changed since it was last kept (every
    /// <see cref="WorkKeeping.Interval"/>).</summary>
    public void KeepWork()
    {
        if (workStore is not { } store) return;
        string json = ProjectJson("");
        string work = projectName + "\n" + json;
        if (work == keptWork) return;
        if (store.Save(json, projectName))
        {
            keptWork = work;
            keepRefused = false;
        }
        else if (!keepRefused)
        {
            keepRefused = true;
            Message("This browser would not keep the design (its storage is full or blocked); use Save to keep a copy.");
        }
    }

    /// <summary>Tells the view that the design it shows came from the page's address, not from the user: the work store keeps the
    /// last visit's design until this one is changed, and the message about that design goes.</summary>
    public void OpenedFromAddress()
    {
        keptWork = projectName + "\n" + ProjectJson("");
        if (restoredMessage is { } message && extraMessages.Remove(message))
        {
            if (message == StatusText.Text) StatusText.Text = "";
            UpdateMessages();
        }
    }

    private void OnEdited()
    {
        history.Record(Canvas.Project);
        unsaved = true;
        UpdateTitle();
        UpdateMessages();
    }

    private void UpdateTitle() => TitleChanged?.Invoke(WindowTitle);

    private void OnUndo(object? sender, RoutedEventArgs e) => Undo();

    private void OnRedo(object? sender, RoutedEventArgs e) => Redo();

    public void Undo()
    {
        if (null == runner && history.Undo() is { } project)
        {
            Canvas.SetProject(project);
            unsaved = true;
            UpdateTitle();
            UpdateMessages();
        }
    }

    public void Redo()
    {
        if (null == runner && history.Redo() is { } project)
        {
            Canvas.SetProject(project);
            unsaved = true;
            UpdateTitle();
            UpdateMessages();
        }
    }

    private void OnRotate(object? sender, RoutedEventArgs e)
    {
        if (ShowingFinishedBoard) FinishedBoard.Turn();
        else Canvas.RotateSelection();
    }

    private void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (ShowingFinishedBoard) FinishedBoard.Remove();
        else Canvas.DeleteSelection();
    }

    private void OnCut(object? sender, RoutedEventArgs e) => Canvas.CutSelection();

    private void OnCopy(object? sender, RoutedEventArgs e) => Canvas.CopySelection();

    private void OnPaste(object? sender, RoutedEventArgs e) => Canvas.Paste();

    private void OnFit(object? sender, RoutedEventArgs e) => FitVisibleView();

    /// <summary>Whether the schematic tab is showing rather than the breadboard.</summary>
    public bool ShowingSchematic
    {
        get => 1 == ViewTabs?.SelectedIndex;
        set => ViewTabs.SelectedIndex = value ? 1 : 0;
    }

    public SchematicCanvas SchematicView => Schematic;

    private void FitVisibleView()
    {
        if (ShowingSchematic)
        {
            Schematic.FitToView();
        }
        else
        {
            Canvas.FitToView();
        }
    }

    private readonly TabItem finishedTab;

    /// <summary>The board that the open design becomes as a part, where it is arranged.</summary>
    public FinishedBoardCanvas FinishedBoard { get; } = new();

    /// <summary>Whether the finished board's tab is showing.</summary>
    public bool ShowingFinishedBoard
    {
        get => null != ViewTabs && ReferenceEquals(ViewTabs.SelectedItem, finishedTab);
        set => ViewTabs.SelectedItem = value ? finishedTab : ViewTabs.Items[0];
    }

    /// <summary>The finished board's tab is there for a design that is a part.</summary>
    private void ShowFinishedBoard()
    {
        finishedTab.IsVisible = null != Canvas.Project.Package;
        if (!finishedTab.IsVisible && ShowingFinishedBoard) ShowingFinishedBoard = false;
        FinishedBoard.Editable = null == runner;
        FinishedBoard.Show(Canvas.Project);
    }

    private bool schematicFitted;

    private void OnViewTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, ViewTabs))
        {
            return;
        }
        if (ShowingFinishedBoard) Canvas.Select(null); // its settings show
        ShowProperties();
        if (ShowingSchematic && !schematicFitted)
        {
            schematicFitted = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(Schematic.FitToView, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void OnTurnView(object? sender, RoutedEventArgs e) => Canvas.TurnView();

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Canvas.ZoomAt(Canvas.Bounds.Center, 1.25);

    private void OnZoomOut(object? sender, RoutedEventArgs e) => Canvas.ZoomAt(Canvas.Bounds.Center, 0.8);

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        bool inText = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        switch (e.Key)
        {
            case Key.F1:
                OpenManual();
                break;
            case Key.F5 when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                Stop();
                break;
            case Key.F5:
                Run();
                break;
            case Key.Z when control && !inText:
                Undo();
                break;
            case Key.Y when control && !inText:
                Redo();
                break;
            case Key.X when control && !inText:
                Canvas.CutSelection();
                break;
            case Key.C when control && !inText:
                Canvas.CopySelection();
                break;
            case Key.V when control && !inText:
                Canvas.Paste();
                break;
            case Key.S when control:
                _ = Save(false);
                break;
            case Key.O when control:
                OnOpen(null, new RoutedEventArgs());
                break;
            case Key.N when control:
                NewProject();
                break;
            case Key.L when control:
                OnLoadProgram(null, new RoutedEventArgs());
                break;
            case Key.T when control:
                Canvas.TurnView();
                break;
            case Key.D0 when control:
                FitVisibleView();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---- Programs -------------------------------------------------------------------------------------------

    /// <summary>The microcontroller a program goes to: the selected one, else the first board, else the first
    /// chip.</summary>
    private PartInstance? BoardPart => Canvas.SelectedPart is { } selected && Programmable(ProgramType(selected))
        ? selected
        : Canvas.Project.Parts.Where(part => Programmable(ProgramType(part)))
            .OrderBy(part => PicoParts.IsPico(ProgramType(part)) || EspParts.IsEsp(ProgramType(part)) || BoardKinds.PowersDesign(part.Type) ? 0 : 1)
            .FirstOrDefault();

    /// <summary>Whether a part runs a program: an Arduino board, a microcontroller chip, a Raspberry Pi board, or an
    /// ESP32 board.</summary>
    private static bool Programmable(string type) =>
        BoardKinds.RunsHex(type) || PicoParts.IsPico(type) || EspParts.IsEsp(type);

    private static readonly FilePickerFileType ProgramFiles = new("Programs (HEX, assembly, UF2, ESP32 images, or CircuitPython code)")
    {
        Patterns = ["*.hex", "*.ihex", "*.S", "*.s", "*.asm", "*.uf2", "*.bin", "*.elf", "flasher_args.json", "*.py"],
    };

    /// <summary>The program files of the ESP32 boards on this computer, by part id: the simulation reads them, with
    /// the boot loader and partition table beside them.</summary>
    private readonly Dictionary<string, string> espPrograms = [];

    /// <summary>
    /// Sets an ESP32 board's program from a file compiled for it (Arduino's .ino.merged.bin, .ino.bin, or .ino.elf;
    /// ESP-IDF's application .bin or flasher_args.json). The project records the file's path as
    /// <see cref="SetProgram"/> does. Returns false when the file does not load.
    /// </summary>
    public bool SetEspProgram(PartInstance board, string name, string localPath, bool record = true)
    {
        try
        {
            if (null != EspParts.FeatherLayout(ProgramType(board)))
            {
                // A Feather runs CircuitPython code as it is, or a program compiled for the ESP32-S3.
                if (!CircuitSimulation.IsCircuitPythonCode(localPath))
                {
                    FlashLoader.FromFile(localPath, EspChip.Esp32S3, FeatherEsp32S3Tft.FlashSize);
                }
            }
            else if (EspParts.NanoEsp32 == ProgramType(board))
            {
                if (CircuitSimulation.IsCircuitPythonCode(localPath))
                {
                    throw new InvalidDataException("the Arduino Nano ESP32 runs compiled programs here, not CircuitPython code.");
                }
                FlashLoader.FromFile(localPath, EspChip.Esp32S3, ArduinoNanoEsp32.FlashSize);
            }
            else if (BareEspChip.Of(ProgramType(board)) is { } bare)
            {
                // Whether it fits in the design's flash chip is seen as the design runs.
                FlashLoader.FromFile(localPath, bare.Kind, LargestFlashBytes);
            }
            else
            {
                bool c6 = EspParts.XiaoEsp32C6 == ProgramType(board);
                FlashLoader.FromFile(localPath, c6 ? EspChip.Esp32C6 : EspChip.Esp32C3, c6 ? XiaoEsp32C6.FlashSize : XiaoEsp32C3.FlashSize);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException)
        {
            Message($"{name}: {exception.Message}");
            BottomTabs.SelectedIndex = 1;
            return false;
        }
        extraMessages.RemoveAll(message => message.StartsWith(name + ":", StringComparison.Ordinal));
        UpdateMessages();
        espPrograms[board.Id] = localPath;
        programNames[board.Id] = name;
        if (record)
        {
            RecordProgramPath(board, name, localPath);
        }
        UpdateProgramText();
        StatusText.Text = $"Loaded {name}.";
        if (null != runner)
        {
            Run();
        }
        return true;
    }

    /// <summary>The UF2 files of the Raspberry Pi boards, by part id.</summary>
    private readonly Dictionary<string, byte[]> uf2Programs = [];

    /// <summary>Where the Raspberry Pi boards' boot ROMs and the ESP32 chips' mask ROMs are kept, as the boards'
    /// windows keep them.</summary>
    public FirmwareStore Firmware { get; set; } = new();

    /// <summary>
    /// Sets a Raspberry Pi board's program from a UF2 file. The project records the file's path as
    /// <see cref="SetProgram"/> does. Returns false when the file is not a UF2 file.
    /// </summary>
    public bool SetUf2Program(PartInstance board, string name, byte[] file, string? localPath)
    {
        // A UF2 block starts with the magic numbers 0x0A324655 ("UF2\n") and 0x9E5D5157.
        if (512 > file.Length || 0x0A324655 != BitConverter.ToUInt32(file, 0) || 0x9E5D5157 != BitConverter.ToUInt32(file, 4))
        {
            Message($"{name} is not a UF2 file. Build the program for the {(PicoModel.Pico2 == PicoParts.Model(ProgramType(board)) ? "pico2" : "pico")} board and load its .uf2 file.");
            BottomTabs.SelectedIndex = 1;
            return false;
        }
        extraMessages.RemoveAll(message => message.StartsWith(name + ":", StringComparison.Ordinal));
        UpdateMessages();
        uf2Programs[board.Id] = file;
        programNames[board.Id] = name;
        RecordProgramPath(board, name, localPath);
        UpdateProgramText();
        StatusText.Text = $"Loaded {name}.";
        if (null != runner)
        {
            Run();
        }
        return true;
    }

    /// <summary>Records a board's program file in the project, relative to the project file when both are on this
    /// computer.</summary>
    private void RecordProgramPath(PartInstance board, string name, string? localPath)
    {
        string? projectDirectory = Path.GetDirectoryName(projectFile?.TryGetLocalPath() ?? "");
        // Recorded with forward slashes, which Windows, macOS, and Linux all read.
        string recorded = (null != localPath && !string.IsNullOrEmpty(projectDirectory)
            ? Path.GetRelativePath(projectDirectory, localPath)
            : localPath ?? name).Replace('\\', '/');
        if (board.Program != recorded)
        {
            board.Program = recorded;
            OnEdited();
        }
    }

    private async void OnLoadProgram(object? sender, RoutedEventArgs e)
    {
        var board = BoardPart;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (null == board)
        {
            Message("Place a board or a microcontroller chip first: the program runs on it.");
            return;
        }
        if (null == storage)
        {
            return;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Load a program for {board.Id}", FileTypeFilter = [ProgramFiles, FilePickerFileTypes.All],
        });
        if (0 == files.Count)
        {
            return;
        }
        if (EspParts.IsEsp(ProgramType(board)))
        {
            if (files[0].TryGetLocalPath() is not { } local)
            {
                Message($"{files[0].Name}: an ESP32 board's program must be a file on this computer.");
                return;
            }
            if (SetEspProgram(board, files[0].Name, local))
            {
                lastProgram = files[0];
            }
            return;
        }
        await using var stream = await files[0].OpenReadAsync();
        bool loaded;
        if (PicoParts.IsPico(ProgramType(board)))
        {
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            loaded = SetUf2Program(board, files[0].Name, bytes.ToArray(), files[0].TryGetLocalPath());
        }
        else
        {
            using var reader = new StreamReader(stream);
            loaded = SetProgram(board, files[0].Name, await reader.ReadToEndAsync(), files[0].TryGetLocalPath());
        }
        if (loaded)
        {
            lastProgram = files[0];
        }
    }

    private void OnSetUpDebugging(object? sender, RoutedEventArgs e) => SetUpDebugging();

    /// <summary>The file of a board's program, or null, which the Messages tell, when it is not on this computer.</summary>
    private string? ProgramFile(PartInstance board)
    {
        string path = espPrograms.TryGetValue(board.Id, out string? local) ? local
            : Path.Combine(Path.GetDirectoryName(projectFile?.TryGetLocalPath() ?? "") ?? "", CircuitSimulation.PortablePath(board.Program!));
        if (File.Exists(path))
        {
            return path;
        }
        Message($"{board.Id}: the program {board.Program} was not found on this computer; load it with Program > Load.");
        return null;
    }

    /// <summary>The name of a microcontroller's program, with a button to load one.</summary>
    private void ProgramField(PartInstance part)
    {
        Field("Program", new TextBlock
        {
            Text = programNames.TryGetValue(part.Id, out string? name) ? name : "No program", TextWrapping = TextWrapping.Wrap,
        });
        var load = new Button { Content = "Load program..." };
        load.Click += OnLoadProgram;
        PropertiesPanel.Children.Add(load);
    }

    /// <summary>The properties' button that opens a board's program, if it is text.</summary>
    private void EditButton(PartInstance part)
    {
        if (!ProgramEditor.IsText(part.Program) || OperatingSystem.IsBrowser())
        {
            return;
        }
        var edit = new Button { Content = "Edit program" };
        edit.Click += OnEditProgram;
        PropertiesPanel.Children.Add(edit);
    }

    private void OnEditProgram(object? sender, RoutedEventArgs e)
    {
        if (BoardPart is not { } board || !ProgramEditor.IsText(board.Program))
        {
            Message("The board has no program to edit here: only CircuitPython code and assembly are text.");
            BottomTabs.SelectedIndex = 1;
            return;
        }
        if (ProgramFile(board) is not { } path)
        {
            BottomTabs.SelectedIndex = 1;
            return;
        }
        try
        {
            ProgramEditor.Open(path);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException)
        {
            Message($"No editor could be started. The program is {path}; open it with any text editor.");
            BottomTabs.SelectedIndex = 1;
        }
    }

    /// <summary>Writes the editors' debugging files for the board's program (<see cref="DebugSetup"/>) and says what to do
    /// next in the Messages.</summary>
    public bool SetUpDebugging(string? arduinoFolder = null)
    {
        if (BoardPart is not { } board || null == board.Program)
        {
            Message("Load a program first: Program > Load HEX or assembly.");
            return false;
        }
        if (ProgramFile(board) is not { } path)
        {
            return false;
        }
        // The servers' ports follow the order of the boards' names (CircuitSimulation.DebugStubs).
        int place = Canvas.Project.Parts.Where(part => Programmable(part.Type)).Select(part => part.Id)
            .Order(StringComparer.Ordinal).ToList().IndexOf(board.Id);
        try
        {
            bool python = CircuitSimulation.IsCircuitPythonCode(path);
            var result = python ? DebugSetup.WritePython(board.Id, path, PythonPort(board.Id))
                : DebugSetup.Write(board.Id, ProgramType(board), path, GdbFirstPort + place, arduinoFolder);
            DebugPythonItem.IsChecked |= python && result.Succeeded;
            Message(result.Message);
            BottomTabs.SelectedIndex = 1;
            return result.Succeeded;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Message($"The debugging files could not be written: {exception.Message}");
            return false;
        }
    }

    // The ports follow the order of the names of the boards with a CircuitPython program.
    private int PythonPort(string id) => PythonFirstPort + Canvas.Project.Parts
        .Where(part => null != part.Program && EspParts.IsEsp(part.Type) && CircuitSimulation.IsCircuitPythonCode(part.Program))
        .Select(part => part.Id).Order(StringComparer.Ordinal).ToList().IndexOf(id);

    private IStorageFile? lastProgram;

    private async void OnReloadProgram(object? sender, RoutedEventArgs e)
    {
        if (null == lastProgram || BoardPart is not { } board)
        {
            Message("Load a program first.");
            return;
        }
        if (EspParts.IsEsp(ProgramType(board)))
        {
            if (lastProgram.TryGetLocalPath() is { } local)
            {
                SetEspProgram(board, lastProgram.Name, local);
            }
            return;
        }
        await using var stream = await lastProgram.OpenReadAsync();
        if (PicoParts.IsPico(ProgramType(board)))
        {
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            SetUf2Program(board, lastProgram.Name, bytes.ToArray(), lastProgram.TryGetLocalPath());
            return;
        }
        using var reader = new StreamReader(stream);
        SetProgram(board, lastProgram.Name, await reader.ReadToEndAsync(), lastProgram.TryGetLocalPath());
    }

    /// <summary>
    /// Sets a board's program from a HEX file's text, or from assembly, which is assembled first. The project
    /// records the file's path, relative to the project file when both are on this computer. Returns false when the
    /// text doesn't load; the messages say why.
    /// </summary>
    public bool SetProgram(PartInstance board, string name, string text, string? localPath)
    {
        string hex;
        bool assembly = !name.EndsWith(".hex", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".ihex", StringComparison.OrdinalIgnoreCase);
        if (assembly)
        {
            var result = BoardKinds.Assemble(ProgramType(board), text, null == Path.GetDirectoryName(localPath) ? null : UBoardSim.Avr.IncludedFiles.In(Path.GetDirectoryName(localPath)!));
            foreach (var warning in result.Warnings)
            {
                Message($"{name}: {warning}");
            }
            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                {
                    Message($"{name}: {error}");
                }
                BottomTabs.SelectedIndex = 1;
                StatusText.Text = $"{name} has {result.Errors.Count} error(s); see Messages.";
                return false;
            }
            hex = result.ToIntelHex();
        }
        else
        {
            try
            {
                IntelHex.Parse(text);
            }
            catch (FormatException exception)
            {
                Message($"{name} is not an Intel HEX file: {exception.Message}");
                BottomTabs.SelectedIndex = 1;
                return false;
            }
            hex = text;
        }
        extraMessages.RemoveAll(message => message.StartsWith(name + ":", StringComparison.Ordinal));
        UpdateMessages();
        programs[board.Id] = hex;
        programNames[board.Id] = name;
        RecordProgramPath(board, name, localPath);
        UpdateProgramText();
        StatusText.Text = assembly ? $"Assembled {name}." : $"Loaded {name}.";
        if (null != runner)
        {
            Run();
        }
        return true;
    }

    private readonly Dictionary<string, string> programNames = [];

    /// <summary>A clock frequency as the chip's Clock list shows it.</summary>
    private static string ClockChoice(string type, long hertz) => hertz switch
    {
        16_000_000 when !BoardKinds.IsAtmegaX8(type) => "16 MHz PLL",
        16_000_000 => "16 MHz crystal",
        8_000_000 => "8 MHz internal oscillator",
        1_000_000 => "1 MHz internal (as shipped: CKDIV8)",
        _ => BoardKinds.ClockText(hertz),
    };

    private void UpdateProgramText()
    {
        var board = BoardPart;
        ProgramText.Text = null != board && programNames.TryGetValue(board.Id, out string? name)
            ? name
            : "No program";
    }

    // ---- Running ---------------------------------------------------------------------------------------------

    private void OnRun(object? sender, RoutedEventArgs e) => Run();

    private void OnStop(object? sender, RoutedEventArgs e) => Stop();

    private void OnReset(object? sender, RoutedEventArgs e)
    {
        if (runner?.Simulation is not { } simulation)
        {
            return;
        }
        if (null != simulation.Board)
        {
            simulation.Board.PressReset();
        }
        else if (simulation.NanoEverys.Values.FirstOrDefault() is { } every)
        {
            every.PressReset();
        }
        else if (simulation.XtChips.Values.FirstOrDefault() is { } xt)
        {
            xt.Reset(UBoardSim.Core.Peripherals.Xt.XtResetCause.External);
        }
        else if (simulation.Picos.Values.FirstOrDefault() is { } pico)
        {
            pico.Reset();
        }
        else
        {
            simulation.ResetFirstEsp();
        }
    }

    /// <summary>The largest flash an ESP32's own flash pins address with 24-bit commands.</summary>
    private const int LargestFlashBytes = 16 << 20;

    /// <summary>What a bare ESP32 needs around it, in its properties.</summary>
    private void AddBareEspNotes(BareEspChip chip)
    {
        Note($"A virtual DIP: the {chip.Name} is made only in a QFN-{chip.Pins.Count}, {chip.Millimeters} by {chip.Millimeters} mm, which does not fit a breadboard. " +
            $"The number at each leg is the pin's number on the real package; {chip.Pins.Count + 1} is the ground pad under the chip. On a circuit board, use the package's " +
            "own drawing.");
        Note("Pins named for another use are GPIOs too: " +
            string.Join(", ", chip.NamedGpios.OrderBy(pin => pin.Value).Select(pin => $"{pin.Key} is GPIO{pin.Value}")) + ".");
        Note($"The chip runs only with what its board gives it elsewhere: 3.3 V on {string.Join(", ", chip.Supplies)}; GND; {chip.Enable} pulled up to 3.3 V through 10 kΩ, " +
            "with 1 µF to GND; a 40 MHz crystal between XTAL_N and XTAL_P; and a W25Q flash, which keeps the program, with /CS on SPICS0, CLK on SPICLK, DI on " +
            "SPID, DO on SPIQ, /WP on SPIWP, and /HOLD on SPIHD. VDD_SPI is an output that supplies the flash. The Messages tab says what is missing.");
        Note($"With a USB connector's D- on {chip.UsbMinus} and D+ on {chip.UsbPlus}, the Serial Monitor is the chip's USB port; without one, it is UART0, as a USB " +
            $"serial adapter on U0TXD and U0RXD would show it. A button from {chip.Enable} to GND is reset; one from {chip.Boot} to GND is BOOT.");
        Note($"A real one also needs a 100 nF capacitor beside each supply pin, 10 µF where the 3.3 V comes in, capacitors at the crystal, and on {chip.Pins[0]} an antenna with its " +
            "matching parts. The simulator runs without them.");
    }

    /// <summary>The firmware the design's boards need that is not on this computer yet: their chips' boot ROMs, and CircuitPython
    /// for a board whose program is CircuitPython code.</summary>
    public IReadOnlyList<FirmwareFile> MissingFirmware()
    {
        var missing = new List<FirmwareFile>();
        foreach (var part in Microcontrollers(Canvas.Project))
        {
            if (PicoParts.IsPico(part.Type))
            {
                var model = PicoParts.Model(part.Type);
                if (!missing.Contains(PicoBoard.RomFile(model)) && null == PicoView.LoadStoredRom(Firmware, model)) missing.Add(PicoBoard.RomFile(model));
                continue;
            }
            if (!EspParts.IsEsp(part.Type))
            {
                continue;
            }
            var needed = new List<FirmwareFile> { EspParts.Rom(part.Type) };
            if (EspParts.FeatherLayout(part.Type) is { } layout && null != part.Program && CircuitSimulation.IsCircuitPythonCode(part.Program))
            {
                needed.Add(CircuitSimulation.CircuitPythonFor(layout));
            }
            missing.AddRange(needed.Where(file => !missing.Contains(file) && null == Firmware.TryLoad(file)));
        }
        return missing;
    }

    /// <summary>A design's parts and those inside its packaged parts, which run as its own.</summary>
    /// <param name="placed">The placed part that <paramref name="project"/> is the inside of; null for the open design.</param>
    private static IEnumerable<PartInstance> Microcontrollers(Project project, PartInstance? placed = null)
    {
        foreach (var part in project.Parts)
        {
            string? program = null == placed ? part.Program : part.Id == project.Package?.Programmable ? placed.Program : null;
            var runs = new PartInstance { Id = part.Id, Type = part.Type, Program = program };
            if (project.Packages?.FirstOrDefault(design => part.Type == design.Package?.Type) is { } inside)
            {
                foreach (var inner in Microcontrollers(inside, runs)) yield return inner;
                continue;
            }
            yield return runs;
        }
    }

    private bool downloadingFirmware;

    /// <summary>The number of designs opened, and the one that Run was last pressed for while its firmware was missing.</summary>
    private int designsShown, designToRun;

    /// <summary>Downloads the firmware files the design's boards need, then runs the design, unless another was opened meanwhile.</summary>
    private async void DownloadFirmware(IReadOnlyList<FirmwareFile> missing)
    {
        designToRun = designsShown;
        if (downloadingFirmware)
        {
            return;
        }
        downloadingFirmware = true;
        try
        {
            using var client = new System.Net.Http.HttpClient();
            foreach (var file in missing)
            {
                StatusText.Text = $"Downloading {file.Description}...";
                await Firmware.GetAsync(file, client);
            }
            StatusText.Text = "Downloaded the firmware.";
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or InvalidDataException
            or IOException or TaskCanceledException)
        {
            Message($"The boards' firmware could not be downloaded: {exception.Message}");
            BottomTabs.SelectedIndex = 1;
            return;
        }
        finally
        {
            downloadingFirmware = false;
        }
        if (designToRun == designsShown && null == runner)
        {
            Run();
        }
    }

    /// <summary>Builds the design's circuit from its nets, powers the board on, and runs it at real time.</summary>
    public void Run()
    {
        CrashLog.Note($"run, {Canvas.Project.Parts.Count} parts and {Canvas.Project.Wires.Count} wires");
        Stop();
        if (MissingFirmware() is { Count: > 0 } missing)
        {
            DownloadFirmware(missing);
            return;
        }
        CircuitSimulation simulation;
        try
        {
            var project = Project.FromJson(Canvas.Project.ToJson());
            foreach (var (id, path) in espPrograms)
            {
                if (project.TryPart(id) is { } part)
                {
                    part.Program = path;
                }
            }
            simulation = new CircuitSimulation(project, Canvas.Library,
                serialBaud: BaudRates[Math.Max(0, BaudBox.SelectedIndex)], programs: programs,
                picoRom: model => PicoView.LoadStoredRom(Firmware, model), binaryPrograms: uf2Programs,
                espFirmware: Firmware.TryLoad, bluetoothRadio: OpenRadio(),
                debugPython: DebugPythonItem.IsChecked, memories: memories);
        }
        catch (Exception exception) when (exception is FormatException or NotSupportedException or ArgumentException)
        {
            Message($"The design can't run: {exception.Message}");
            BottomTabs.SelectedIndex = 1;
            return;
        }
        extraMessages.RemoveAll(message => message.StartsWith("Bluetooth: ", StringComparison.Ordinal)); // the last run's
        UpdateMessages(simulation.Warnings);
        simulation.PowerOn();
        var run = new RunState(simulation);
        // With more than one Serial Monitor connection, each line starts with its part's name.
        bool named = 1 < simulation.Terminals.Count;
        foreach (var (id, terminal) in simulation.Terminals)
        {
            bool lineStart = true;
            var decoder = Encoding.UTF8.GetDecoder();
            var filter = new TerminalFilter();
            var characters = new char[2];
            terminal.ByteReceived += value =>
            {
                foreach (char character in characters.AsSpan(0, decoder.GetChars([value], characters, false)))
                {
                    if (!filter.Shows(character))
                    {
                        continue;
                    }
                    if (named && lineStart)
                    {
                        serialPending.Append('[').Append(id).Append("] ");
                    }
                    serialPending.Append(character);
                    lineStart = '\n' == character;
                }
            };
        }
        foreach (var (id, avr) in simulation.Boards)
        {
            ReportStops(id, BoardKinds.Chip(simulation.Project.Part(id).Type).Name, avr.Cpu,
                UBoardSim.Avr.AvrUndefinedOpcodes.Unmeasured != avr.Chip.UndefinedOpcodes);
        }
        foreach (var (id, chip) in simulation.XtChips)
        {
            ReportStops(id, Atmega4809.Name, chip.Cpu, false);
        }
        runner = new SimulationRunner(simulation);
        runner.Failed += exception =>
        {
            Message($"The simulation stopped on an error: {exception.GetType().Name}: {exception.Message}");
            Stop();
        };
        StartGdbServers(simulation);
        StartWifi(simulation);
        StartBluetooth(simulation);
        StartMicrophones(simulation);
        StartCameras(simulation);
        runner.PollDebuggers = () =>
        {
            bool active = false;
            foreach (var (_, server) in gdbServers)
            {
                active |= server.Poll();
            }
            foreach (var (_, server) in pythonServers)
            {
                active |= server.Poll();
            }
            return active;
        };
        // An LED held reverse-biased by more than 1 V is almost always in backwards: say so once per LED per run.
        var leds = Canvas.Project.Parts.Where(part => "led" == part.Type)
            .Select(part => (part.Id, State: run.Led(part.Id))).Where(led => null != led.State).ToList();
        var reversedReported = new HashSet<string>();
        int solverReported = 0;
        var saved = programWatch = OperatingSystem.IsBrowser() ? null : new ProgramWatch(simulation, espPrograms, text => Dispatcher.UIThread.Post(() => Message(text)));
        runner.Ticked += () =>
        {
            saved?.Look();
            PlaySound(simulation);
            Look(simulation);
            for (; solverReported < simulation.SolverWarnings.Count; ++solverReported)
            {
                Message(simulation.SolverWarnings[solverReported]);
                BottomTabs.SelectedIndex = 1;
            }
            foreach (var (id, state) in leds)
            {
                var diode = state!.Diode;
                if (ReverseWarningVolts < diode.Cathode.Volts - diode.Anode.Volts && reversedReported.Add(id))
                {
                    Message($"{id} is reverse-biased: its cathode (K) is {diode.Cathode.Volts - diode.Anode.Volts:0.0} V " +
                        "above its anode (A), so it cannot light. Is it in backwards? The anode is the leg on the " +
                        "rounded side, marked +; the cathode is on the flat side.");
                    BottomTabs.SelectedIndex = 1;
                }
            }
            run.Refresh();
            Canvas.InvalidateVisual();
            if (ShowingSchematic)
            {
                Schematic.InvalidateVisual();
            }
            FlushSerial();
            RunText.Text = $"{(simulation.Halted ? "Halted by the debugger" : "Running")}   {runner.TimeText}{GdbText()}{MicrophoneText}{CameraText}";
        };
        Canvas.SetRun(run);
        Schematic.Run = run;
        Analyzer.Poll(); // a recording armed before the run starts here, before the first step
        runner.Start();
        RunButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        ResetButton.IsEnabled = true;
        Palette.IsEnabled = false;
        ShowProperties();
    }

    /// <summary>Tells in the Messages of an instruction that stops an AVR, and of the reserved opcodes it runs.</summary>
    /// <param name="measured">Whether what the chip does with reserved opcodes was measured.</param>
    private void ReportStops(string id, string chipName, UBoardSim.Avr.AvrCpu cpu, bool measured)
    {
        cpu.UnsupportedInstruction += stop =>
        {
            Message($"{id} stopped: the {chipName} does not have the {stop.Mnemonic} instruction " +
                $"(at address 0x{stop.ByteAddress:X4}). Reset starts the program again.");
            BottomTabs.SelectedIndex = 1;
        };
        int reservedReports = 0;
        cpu.ReservedOpcodeRun += reserved =>
        {
            if (ReservedOpcodeReportsPerRun < ++reservedReports)
            {
                return;
            }
            Message(ReservedOpcodeText(id, chipName, measured, reserved, cpu));
            if (ReservedOpcodeReportsPerRun == reservedReports)
            {
                Message($"{id}: further reserved opcodes this run are not listed.");
            }
            BottomTabs.SelectedIndex = 1;
        };
    }

    private ProgramWatch? programWatch;

    /// <summary>Stops the design and goes back to editing.</summary>
    public void Stop()
    {
        if (null != runner) CrashLog.Note("stop");
        if (null == runner)
        {
            return;
        }
        runner.Stop();
        programWatch?.BringBack();
        programWatch = null;
        lastPerformance = runner.Performance;
        CrashLog.Note($"speed: {lastPerformance}");
        StopGdbServers();
        StopWifi();
        bluetooth?.Dispose();
        bluetooth = null;
        StopSound();
        StopCameras();
        radioBoard?.Dispose();
        radioBoard = null;
        KeepSerialProgramming(runner.Simulation);
        foreach (var (id, memory) in runner.Simulation.Memories()) memories[id] = memory;
        FlushSerial();
        runner = null;
        Analyzer.Poll(); // the stopped run's probe goes now, so Record arms for the next run
        Canvas.SetRun(null);
        Schematic.Run = null;
        Schematic.InvalidateVisual();
        RunText.Text = "Stopped";
        RunButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        ResetButton.IsEnabled = false;
        Palette.IsEnabled = true;
        ShowProperties();
    }

    /// <summary>What each board remembers with its power off, by part id. A new design has new boards; it is not saved.</summary>
    private readonly Dictionary<string, BoardMemory> memories = [];

    private void OnEraseMemories(object? sender, RoutedEventArgs e) => EraseMemories();

    /// <summary>Makes the next run start with new boards: erased EEPROMs, and flash that holds only the programs.</summary>
    public void EraseMemories()
    {
        if (null != runner)
        {
            StatusText.Text = "Stop the design first: its boards are using their memories.";
            return;
        }
        memories.Clear();
        Message("The boards' EEPROM, settings, and files from earlier runs are erased. Their programs stay.");
    }

    /// <summary>
    /// Keeps what a programmer wrote over serial programming (ISP) when the design stops: the flash becomes the
    /// microcontroller's program, and the fuses and lock bits become its properties, so the next run starts with them.
    /// </summary>
    private void KeepSerialProgramming(CircuitSimulation simulation)
    {
        foreach (var (id, board) in simulation.Boards)
        {
            if (board.SerialProgramming is not { } isp || Canvas.Project.TryPart(id) is not { } part)
            {
                continue;
            }
            if (isp.FlashWritten)
            {
                programs[id] = UBoardSim.Avr.IntelHex.WriteFlash(board.Cpu.ProgramMemory);
                programNames[id] = "Programmed over ISP";
                Message($"{id}: the flash a programmer wrote is now its program.");
            }
            if (isp.FusesChanged && BoardKinds.HasClockFuses(part.Type))
            {
                SetParam(part, BoardKinds.LowFuseParam, Project.Value(isp.Fuses.Low));
                SetParam(part, BoardKinds.HighFuseParam, Project.Value(isp.Fuses.High));
                SetParam(part, BoardKinds.ExtendedFuseParam, Project.Value(isp.Fuses.Extended));
                SetParam(part, BoardKinds.LockBitsParam, Project.Value(isp.Fuses.Lock));
                Message($"{id}: the fuses and lock bits a programmer wrote are now its properties " +
                    $"(low 0x{isp.Fuses.Low:X2}, high 0x{isp.Fuses.High:X2}, extended 0x{isp.Fuses.Extended:X2}, " +
                    $"lock 0x{isp.Fuses.Lock:X2}).");
            }
        }
    }

    /// <summary>
    /// Starts a GDB server for each microcontroller, from port <see cref="GdbFirstPort"/>, so GDB, VS Code, or the
    /// Arduino IDE can connect with "target remote localhost:3333". Not in the browser, which has no TCP server.
    /// </summary>
    private void StartGdbServers(CircuitSimulation simulation)
    {
        if (OperatingSystem.IsBrowser())
        {
            return;
        }
        int port = GdbFirstPort;
        foreach (var (id, stub) in simulation.DebugStubs())
        {
            try
            {
                gdbServers.Add((id, new GdbServer(stub, port)));
            }
            catch (System.Net.Sockets.SocketException)
            {
                Message($"{id}: the GDB server could not use port {port}, which another program has.");
            }
            ++port;
        }
        foreach (var (id, program) in simulation.PythonPrograms)
        {
            port = PythonPort(id);
            try
            {
                pythonServers.Add((id, new PythonDebugServer(program, port)));
            }
            catch (System.Net.Sockets.SocketException)
            {
                Message($"{id}: the Python debugger could not use port {port}, which another program has.");
            }
        }
    }

    private readonly List<IDisposable> wifi = [];

    private static readonly ushort[] UsualPorts = [80];

    private IReadOnlyList<ushort> BoardPorts => Canvas.Project.Wifi?.Ports is { } ports ? ports : UsualPorts;

    /// <summary>Whether other devices on this computer's network may reach the boards' ports. It is not saved, so that
    /// opening a design never opens the computer to its network.</summary>
    private bool otherDevicesConnect;

    /// <summary>This computer's Bluetooth, which the desktop program provides where it can; null where there is none.</summary>
    public static Func<UBoardSim.Esp32.Bluetooth.IComputerBluetooth>? ComputerBluetooth { get; set; }

    /// <summary>The computer's serial ports, and opening one, which the desktop program provides; null where there are none.
    /// </summary>
    public static (Func<IReadOnlyList<string>> List, Func<string, Stream> Open)? SerialPorts { get; set; }

    /// <summary>How phones nearby reach a board's Bluetooth: not at all, through this computer's Bluetooth, or through an
    /// ESP32 board on a serial port that is the board's radio.</summary>
    private abstract record PhoneAccess
    {
        public sealed record None : PhoneAccess
        {
            public override string ToString() => "No phones";
        }

        public sealed record Computer : PhoneAccess
        {
            public override string ToString() => "This computer's Bluetooth";
        }

        public sealed record Radio(string Port) : PhoneAccess
        {
            public override string ToString() => $"Radio board on {Port}";
        }
    }

    /// <summary>The user's choice. Not saved, as <see cref="otherDevicesConnect"/> is not.</summary>
    private PhoneAccess phones = new PhoneAccess.None();

    private UBoardSim.Esp32.Bluetooth.RadioBoard? radioBoard;

    private UBoardSim.Esp32.Bluetooth.RadioBoard? OpenRadio()
    {
        if (phones is not PhoneAccess.Radio(var port) || SerialPorts is not { } ports)
        {
            return null;
        }
        try
        {
            return radioBoard = new UBoardSim.Esp32.Bluetooth.RadioBoard(ports.Open(port));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            radioProblem = problem.Message;
            return null;
        }
    }

    private string? radioProblem;

    // Says what became of the radio the user chose, once the design has started.
    private async void StartRadio(CircuitSimulation simulation)
    {
        if (phones is not PhoneAccess.Radio(var port))
        {
            return;
        }
        void Tell(string text) => Dispatcher.UIThread.Post(() =>
        {
            if (simulation == runner?.Simulation)
            {
                Message($"Bluetooth: {text}");
            }
        });
        if (radioBoard is not { } radio)
        {
            Tell($"the radio board's port {port} could not be opened: {radioProblem}");
            return;
        }
        if (simulation.BluetoothRadioBoard is not { } id)
        {
            Tell("no board's program in this design has Bluetooth, so the radio board is not used.");
            return;
        }
        radio.Lost += () => Tell($"the radio board on {port} is gone. Plug it in, and run the design again.");
        try
        {
            string description = await radio.Description.ConfigureAwait(false);
            Tell($"{id}'s radio is the board on {port} ({description}). Phones nearby see what {id}'s program sends.");
        }
        catch (IOException problem)
        {
            Tell($"{port}: {problem.Message} Load tools/bluetooth_radio on it with the Arduino IDE (the reference, docs/reference/breadboard.md, \"Radio board\").");
        }
    }

    private UBoardSim.Esp32.Bluetooth.BluetoothGateway? bluetooth;

    private void StartBluetooth(CircuitSimulation simulation)
    {
        StartRadio(simulation);
        if (phones is not PhoneAccess.Computer || ComputerBluetooth is not { } computer || simulation.EspRadios.Values.All(radio => null == radio.Bluetooth))
        {
            return;
        }
        try
        {
            bluetooth = simulation.OfferBluetooth(computer());
        }
        catch (Exception problem) when (problem is not OutOfMemoryException)
        {
            Message($"This computer's Bluetooth cannot be used: {problem.Message}");
            return;
        }
        bluetooth.Said += text => Dispatcher.UIThread.Post(() =>
        {
            if (simulation == runner?.Simulation)
            {
                Message($"Bluetooth: {text}");
            }
        });
    }

    /// <summary>
    /// Shows in the Messages what the ESP32 boards' Wi-Fi does, and forwards <see cref="BoardPorts"/> of each to this
    /// computer, so a browser reaches a web server a program runs, and a phone does when the user lets it (not in the
    /// browser version, which has no TCP server).
    /// </summary>
    private void StartWifi(CircuitSimulation simulation)
    {
        foreach (var (id, radio) in simulation.EspRadios.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (radio.Wifi is not { } bridge)
            {
                continue;
            }
            string address = "";
            if (!OperatingSystem.IsBrowser())
            {
                var forwarder = new UBoardSim.Esp32.Network.PortForwarder(radio.ConnectToBoard, BoardPorts, otherDevicesConnect);
                wifi.Add(forwarder);
                address = WhereForwarded(forwarder, otherDevicesConnect);
            }
            void Show(string text) => Dispatcher.UIThread.Post(() =>
            {
                if (simulation == runner?.Simulation)
                {
                    Message($"{id}: {text}{address}");
                }
            });
            bridge.Log += Show;
        }
        if (0 < simulation.EspRadios.Count && simulation.WifiNetwork.Router is { } router)
        {
            wifi.Add(router);
        }
    }

    private const ushort WebServerPort = 80;

    /// <summary>Where a board's ports are, for a message: a web server's address, and the others' ports.</summary>
    internal static string WhereForwarded(UBoardSim.Esp32.Network.PortForwarder forwarder, bool otherDevices)
    {
        if (0 == forwarder.LocalPorts.Count)
        {
            return "";
        }
        string Places(string host) => string.Join(", ", forwarder.LocalPorts.OrderBy(pair => pair.Key).Select(pair =>
            WebServerPort == pair.Key ? $"http://{host}{(WebServerPort == pair.Value ? "" : $":{pair.Value}")}/ (port 80)"
                : $"{host}:{pair.Value} (port {pair.Key})"));
        string text = $" Servers on the board are at {Places("localhost")}";
        if (!otherDevices)
        {
            return text + ".";
        }
        return UBoardSim.Esp32.Network.PortForwarder.ComputerAddress() is { } computer
            ? $"{text}, and for other devices on this computer's network at {Places(computer.ToString())}."
            : text + ". This computer is on no network where other devices could reach it.";
    }

    private void StopWifi()
    {
        foreach (var connection in wifi)
        {
            connection.Dispose();
        }
        wifi.Clear();
    }

    private void StopGdbServers()
    {
        foreach (var (_, server) in gdbServers)
        {
            server.Dispose();
        }
        gdbServers.Clear();
        foreach (var (_, server) in pythonServers)
        {
            server.Dispose();
        }
        pythonServers.Clear();
    }

    /// <summary>The number of reserved opcodes each microcontroller reports in Messages in a run.</summary>
    private const int ReservedOpcodeReportsPerRun = 5;

    /// <summary>
    /// "U1 ran 0xFFFF at address 0x1F40, which is no instruction (erased flash); the ATmega2560 runs it as SBRS r31, 7."
    /// For a chip whose reserved opcodes have not been measured, the simulator runs them as NOP and says so.
    /// </summary>
    public static string ReservedOpcodeText(string id, string chipName, bool measured,
        UBoardSim.Avr.AvrReservedOpcode reserved, UBoardSim.Avr.AvrCpu cpu)
    {
        string erased = 0xFFFF == reserved.Opcode ? " (erased flash)" : "";
        var ran = UBoardSim.Avr.AvrDisassembler.Disassemble([reserved.Opcode, 0], reserved.ByteAddress);
        string start = ".word" == ran.Mnemonic
            ? $"{id} ran 0x{reserved.Opcode:X4} at address 0x{reserved.ByteAddress:X4}, which is no instruction{erased}; "
            : $"{id} ran 0x{reserved.Opcode:X4} at address 0x{reserved.ByteAddress:X4}, " +
              $"{ran.Mnemonic.ToUpperInvariant()}, which the {chipName} does not have; ";
        if (!measured)
        {
            return start + $"the simulator runs it as NOP, since what the {chipName} does with it has not been measured.";
        }
        if (0 == reserved.RanAs)
        {
            return start + $"the {chipName} runs it as NOP.";
        }
        int word = reserved.ByteAddress / 2;
        ushort next = word + 1 < cpu.ProgramMemory.Length ? cpu.ProgramMemory[word + 1] : (ushort)0;
        var instruction = UBoardSim.Avr.AvrDisassembler.Disassemble([reserved.RanAs, next], reserved.ByteAddress);
        string text = 0 == instruction.Operands.Length
            ? instruction.Mnemonic.ToUpperInvariant()
            : $"{instruction.Mnemonic.ToUpperInvariant()} {instruction.Operands}";
        return start + $"the {chipName} runs it as {text}.";
    }

    /// <summary>"   GDB: U1 on 3333 (connected)": where each GDB server listens, for the status line.</summary>
    private string GdbText() => (0 == gdbServers.Count
        ? ""
        : "   GDB: " + string.Join(", ", gdbServers.Select(entry =>
            $"{entry.Id} on {entry.Server.Port}{(entry.Server.Connected ? " (connected)" : "")}"))) + (0 == pythonServers.Count
        ? ""
        : "   Python: " + string.Join(", ", pythonServers.Select(entry =>
            $"{entry.Id} on {entry.Server.Port}{(entry.Server.Connected ? " (connected)" : "")}")));

    private const int SerialKeepCharacters = 50_000;

    private void FlushSerial()
    {
        if (0 == serialPending.Length)
        {
            return;
        }
        string text = (SerialOutput.Text ?? "") + serialPending.ToString().Replace("\r\n", "\n").Replace('\r', '\n');
        serialPending.Clear();
        if (SerialKeepCharacters < text.Length)
        {
            text = text[^SerialKeepCharacters..];
        }
        SerialOutput.Text = text;
        SerialOutput.CaretIndex = text.Length;
    }

    /// <summary>The Serial Monitor's received text.</summary>
    public string SerialText => SerialOutput.Text ?? "";

    private void OnSend(object? sender, RoutedEventArgs e) => SendSerial();

    private void OnSendKey(object? sender, KeyEventArgs e)
    {
        if (Key.Enter == e.Key)
        {
            SendSerial();
            e.Handled = true;
        }
    }

    public void SendSerial()
    {
        var terminal = runner?.Simulation.Terminal;
        if (null == terminal)
        {
            StatusText.Text = "Run the design to send to the board.";
            return;
        }
        terminal.Send((SendBox.Text ?? "") + LineEndings[Math.Max(0, LineEndingBox.SelectedIndex)].Text);
        SendBox.Text = "";
    }

    private void OnClearSerial(object? sender, RoutedEventArgs e) => SerialOutput.Text = "";

    // ---- Messages and nets ------------------------------------------------------------------------------------

    private readonly List<string> extraMessages = [];

    private void Message(string text)
    {
        extraMessages.Add(text);
        MessageList.Items.Add(text);
        StatusText.Text = text;
    }

    /// <summary>Lists the design's problems (a wire to a missing pin, legs in no hole) and the nets.</summary>
    private void UpdateMessages(IEnumerable<string>? warnings = null)
    {
        MessageList.Items.Clear();
        var nets = Canvas.Nets;
        if (null == nets)
        {
            MessageList.Items.Add("A wire ends at a pin that doesn't exist.");
        }
        else
        {
            foreach (var leg in nets.UnconnectedLegs)
            {
                MessageList.Items.Add($"{leg} is not in a hole and has no wire.");
            }
        }
        foreach (string warning in warnings ?? [])
        {
            MessageList.Items.Add(warning);
        }
        foreach (string text in extraMessages.TakeLast(20))
        {
            MessageList.Items.Add(text);
        }
        NetText.Text = null == nets ? "" : NetListing(nets);
        Schematic.Show(Canvas.Project, Canvas.Library, nets);
        ShowFinishedBoard();
    }

    /// <summary>Each net with two or more part pins, breadboard holes left out.</summary>
    private string NetListing(Netlist nets)
    {
        var text = new StringBuilder();
        foreach (var net in nets.Nets)
        {
            var pins = net.Pins.Where(pin => Canvas.Project.TryPart(pin.Part) is { } part &&
                !part.Type.StartsWith("breadboard", StringComparison.Ordinal)).ToList();
            if (2 <= pins.Count)
            {
                text.AppendLine(string.Join("  ", pins));
            }
        }
        return text.ToString();
    }

    // ---- Parts list and properties ----------------------------------------------------------------------------

    private void OnPaletteSelection(object? sender, SelectionChangedEventArgs e)
    {
        if (Palette.SelectedItem is ListBoxItem { Tag: string type })
        {
            Canvas.BeginPlacing(type);
            StatusText.Text = "Click to place the part; Esc cancels.";
            Palette.SelectedItem = null;
        }
    }

    private void OnWireColorChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (WireColorBox.SelectedItem is string color)
        {
            Canvas.WireColor = color;
        }
    }

    private void ShowProperties()
    {
        UpdateProgramText(); // the toolbar names the program of the microcontroller a load goes to
        PropertiesPanel.Children.Clear();
        bool editing = null == runner;
        if (Canvas.SelectedPart is { } part)
        {
            var definition = Canvas.Library.Definition(part.Type);
            Heading(definition.Title);
            var id = new TextBox { Text = part.Id, IsEnabled = editing };
            id.LostFocus += (_, _) => RenamePart(part, id.Text ?? "");
            id.KeyDown += (_, e) =>
            {
                if (Key.Enter == e.Key)
                {
                    RenamePart(part, id.Text ?? "");
                }
            };
            Field("Name", id);
            if (!definition.FlexibleLeads)
            {
                Field("Turned", new TextBlock { Text = $"{part.Rotation}°" });
            }
            if (EspParts.IsEsp(part.Type))
            {
                EditButton(part);
                if (null != EspParts.FeatherLayout(part.Type)) UsbCableField(part);
                WifiFields(editing);
            }
            switch (part.Type)
            {
                case "resistor":
                    var ohms = new TextBox { Text = FormatOhms(PartArt.Parameter(part, "ohms", 1000)), IsEnabled = editing };
                    void ApplyOhms()
                    {
                        if (ParseOhms(ohms.Text ?? "") is { } value)
                        {
                            SetParam(part, "ohms", Project.Value(value));
                            ohms.Text = FormatOhms(value);
                        }
                        else
                        {
                            StatusText.Text = "Resistance: a number of ohms, such as 330, 4.7k, or 1M.";
                        }
                    }
                    ohms.LostFocus += (_, _) => ApplyOhms();
                    ohms.KeyDown += (_, e) =>
                    {
                        if (Key.Enter == e.Key)
                        {
                            ApplyOhms();
                        }
                    };
                    Field("Resistance", ohms);
                    break;
                case "led":
                    var colors = new ComboBox { ItemsSource = new[] { "red", "yellow", "green", "blue", "white" },
                        SelectedItem = PartArt.Text(part, "color", "red"), IsEnabled = editing, MinWidth = 120 };
                    colors.SelectionChanged += (_, _) =>
                    {
                        if (colors.SelectedItem is string color)
                        {
                            SetParam(part, "color", Project.Value(color));
                        }
                    };
                    Field("Color", colors);
                    Note("Forward voltage: 1.8 V red, 2.0 V yellow and green, 3.0 V blue and white.");
                    break;
                case CircuitSimulation.Inductor:
                    NumberField(part, editing, "Inductance", CircuitSimulation.HenriesParam, CircuitSimulation.DefaultHenries, PartArt.FormatHenries, ParseHenries,
                        "An inductance such as 3.3u, 100uH, or 1mH.");
                    NumberField(part, editing, "Winding resistance", CircuitSimulation.WindingOhmsParam, CircuitSimulation.DefaultWindingOhms, ohms => $"{ohms:0.###} Ω",
                        ParseOhms, "A resistance above 0 Ω, such as 0.1.");
                    break;
                case "capacitor" or "capacitor-electrolytic":
                    NumberField(part, editing, "Capacitance", "farads", "capacitor" == part.Type ? 1e-7 : 1e-5,
                        PartArt.FormatFarads, ParseFarads, "A capacitance such as 100n, 0.1u, or 10uF.");
                    if ("capacitor-electrolytic" == part.Type)
                    {
                        Note("Polarized: + to the higher voltage.");
                    }
                    break;
                case "dc-motor":
                    Note("A Mabuchi RF-300FA (1.5 to 6 V): 7.7 Ω winding, 3500 RPM at 22 mA with no load at 3 V. " +
                        "Current from + to − turns it clockwise seen from the shaft end. Hover over a lead for its " +
                        "speed and current; the meter reads its current.");
                    break;
                case "dc-supply":
                    NumberField(part, editing, "Voltage", "volts", 12, volts => $"{volts:0.##} V", ParseVolts,
                        "A voltage from 0 to 30 V.");
                    Note("Connect − to GND (or + to GND for a negative supply).");
                    break;
                case var type when BareEspChip.Of(type) is { } espChip:
                    ProgramField(part);
                    AddBareEspNotes(espChip);
                    break;
                case var type when PicoParts.IsBareChip(type):
                    ProgramField(part);
                    string bareName = PicoParts.ChipName(PicoParts.Model(type));
                    int packagePins = VirtualDips.PackagePins(type);
                    Note($"A virtual DIP: the {bareName} is made only in a QFN-{packagePins}, 7 by 7 mm, which does not fit a breadboard. The number at each leg is the " +
                        $"pin's number on the real package; {packagePins + 1} is the ground pad under the chip. On a circuit board, use the package's own drawing.");
                    Note("The chip runs only with what its board gives it elsewhere: 3.3 V on every IOVDD pin and on " + (PicoParts.Rp2040 == type
                            ? "VREG_VIN, USB_VDD, and ADC_AVDD; VREG_VOUT, the chip's own 1.1 V, to both DVDD pins; GND and TESTEN to GND; "
                            : "VREG_VIN, VREG_AVDD, USB_OTP_VDD, QSPI_IOVDD, and ADC_AVDD; VREG_LX, the output of its switching regulator, through a 3.3 µH inductor " +
                                "to VREG_FB and all three DVDD pins, which are then at 1.1 V; GND and VREG_PGND to GND; ") +
                        "a 12 MHz crystal between XIN and XOUT; and a W25Q " +
                        "flash on the QSPI pins, which keeps the program. For the Serial Monitor over USB, add a USB connector. A button from QSPI_SS " +
                        "to GND through 1 kΩ is BOOTSEL; one from RUN to GND is reset. The Messages tab says what is missing.");
                    Note("A real one also needs a 100 nF capacitor beside each supply pin and " + (PicoParts.Rp2040 == type ? "1 µF at VREG_VIN and VREG_VOUT."
                        : "4.7 µF at VREG_VIN, VREG_AVDD, and the inductor's 1.1 V side.") + " The simulator runs without them.");
                    break;
                case XtParts.Atmega4809:
                    XtFuseFields(part, editing);
                    SerialFields(part, editing);
                    ProgramField(part);
                    EditButton(part);
                    break;
                case var type when BoardKinds.IsBoard(type):
                    if (BoardKinds.HasClockFuses(part.Type))
                    {
                        FuseFields(part, editing);
                    }
                    else if (0 < BoardKinds.Clocks(part.Type).Count)
                    {
                        var choices = BoardKinds.Clocks(part.Type);
                        long clock = BoardKinds.ClockHz(part);
                        var clocks = new ComboBox
                        {
                            ItemsSource = choices.Select(hertz => ClockChoice(part.Type, hertz)).ToArray(),
                            SelectedItem = ClockChoice(part.Type, clock), IsEnabled = editing, MinWidth = 200,
                        };
                        clocks.SelectionChanged += (_, _) =>
                        {
                            int index = clocks.SelectedIndex;
                            if (0 <= index)
                            {
                                SetParam(part, BoardKinds.ClockParam, Project.Value(choices[index]));
                            }
                        };
                        Field("Clock", clocks);
                        Note(TinyWiringNote(part.Type));
                    }
                    if (!BoardKinds.SuppliesPower(part.Type))
                    {
                        SerialFields(part, editing);
                    }
                    ProgramField(part);
                    EditButton(part);
                    break;
                case "keypad-4x4":
                    BounceField(part);
                    Note("While running, click a key to press it; it stays pressed while the mouse button is down. Shift and click keeps it pressed until the next click.");
                    break;
                case "potentiometer":
                    NumberField(part, editing, "Resistance", "ohms", 10_000, FormatOhms, ParseOhms,
                        "Resistance: a number of ohms, such as 10k or 1M.");
                    var position = new Slider
                    {
                        Minimum = 0, Maximum = 1, Value = PartArt.Parameter(part, "position", 0.5), MinWidth = 160,
                    };
                    var positionText = new TextBlock { Text = $"{100 * position.Value:0} %" };
                    position.PropertyChanged += (_, e) =>
                    {
                        if (Avalonia.Controls.Primitives.RangeBase.ValueProperty != e.Property)
                        {
                            return;
                        }
                        positionText.Text = $"{100 * position.Value:0} %";
                        Canvas.Run?.Potentiometer(part.Id)?.Position = position.Value;
                        SetPosition(part, position.Value);
                    };
                    Field("Wiper position (from pin 1 to pin 3)", position);
                    PropertiesPanel.Children.Add(positionText);
                    Note("While running, the slider or the mouse wheel over the part turns it.");
                    break;
                case var _ when ModuleCatalog.Find(part.Type) is { } module:
                    ModuleProperties(part, module, editing);
                    break;
                case var _ when UBoardSim.Circuit.Packages.PartPackages.IsPackage(definition):
                    PlacedPartProperties(part, editing);
                    break;
                case "pushbutton":
                    BounceField(part);
                    Note("Legs 1 and 2 are joined inside, as are 3 and 4; pressing joins the pairs. While running, click it to press it; it stays pressed while the mouse button is down. Shift and click keeps it pressed until the next click, so two can be pressed at once.");
                    break;
            }
            if (definition.FlexibleLeads)
            {
                Note("Drag a leg's end to move that leg; drag the body to move the part.");
            }
        }
        else if (Canvas.SelectedWire is { } wire)
        {
            bool cable = Canvas.IsCable(wire);
            bool battery = cable && CableSocket.IsBattery(PinRef.Parse(wire.From).Pin);
            Heading(battery ? "Battery cable (JST)" : cable ? "STEMMA QT cable" : "Wire");
            Field("From", new TextBlock { Text = wire.From });
            Field("To", new TextBlock { Text = wire.To });
            var colors = new ComboBox { ItemsSource = BreadboardCanvas.WireColorNames, SelectedItem = wire.Color,
                IsEnabled = editing, MinWidth = 120 };
            colors.SelectionChanged += (_, _) =>
            {
                if (colors.SelectedItem is string color && color != wire.Color)
                {
                    wire.Color = color;
                    Canvas.InvalidateVisual();
                    OnEdited();
                }
            };
            if (cable)
            {
                Note(battery ? "It joins the battery's + and - to the board." : "It joins the two boards' GND, power, SDA, and SCL.");
            }
            else
            {
                Field("Color", colors);
            }
            Note("Drag the wire to add a bend there; drag a bend to move it; double-click a bend to remove it.");
            Note("Shift and drag the wire, or press the arrow keys, to move the whole wire; each end goes to the hole under it.");
        }
        else if (null != Canvas.Project.Package)
        {
            if (ShowingFinishedBoard) BoardEditor(editing);
            else PartEditor(editing);
        }
        else
        {
            Heading("Breadboard");
            Note("Drag a part to move it; R turns the selected part; Delete removes it.");
            Note("Drag from a hole or a pin to another to add a wire. Drag a wire to bend it; Shift and drag moves the whole wire. The arrow keys move the selected wire or part one hole.");
            Note("Drag empty space (or with the right button) to pan; the wheel zooms.");
            Note("The status bar names the pin under the mouse and what it connects to; while running, its voltage.");
        }
    }

    /// <summary>A text box for a part's numeric setting, shown and read in its own units.</summary>
    private void NumberField(PartInstance part, bool editing, string label, string name, double fallback,
        Func<double, string> format, Func<string, double?> parse, string hint, Action? applied = null)
    {
        var box = new TextBox { Text = format(PartArt.Parameter(part, name, fallback)), IsEnabled = editing };
        void Apply()
        {
            if (parse(box.Text ?? "") is { } value)
            {
                double old = PartArt.Parameter(part, name, fallback);
                SetParam(part, name, Project.Value(value));
                box.Text = format(value);
                if (old != value)
                {
                    applied?.Invoke();
                }
            }
            else
            {
                StatusText.Text = hint;
            }
        }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) =>
        {
            if (Key.Enter == e.Key)
            {
                Apply();
            }
        };
        Field(label, box);
    }

    /// <summary>Henries from text such as 3.3u, 100uH, 4.7 µH, or 1m; null if it isn't one.</summary>
    public static double? ParseHenries(string text) => ParseFarads(text.Replace("H", "").Replace("h", ""));

    /// <summary>Farads from text such as 100n, 0.1u, 10uF, 4.7 µF, or 1e-6; null if it isn't one.</summary>
    public static double? ParseFarads(string text)
    {
        text = text.Replace(" ", "").Replace("F", "").Replace("f", "").Trim();
        double multiplier = 1;
        if (0 < text.Length && "pnuµm".Contains(text[^1]))
        {
            multiplier = text[^1] switch { 'p' => 1e-12, 'n' => 1e-9, 'm' => 1e-3, _ => 1e-6 };
            text = text[..^1];
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && 0 < value
            ? value * multiplier
            : null;
    }

    /// <summary>Volts from text such as 12, 9V, or 3.3 V, from 0 to 30; null otherwise.</summary>
    public static double? ParseVolts(string text) =>
        double.TryParse(text.Replace("V", "").Replace("v", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture,
            out double value) && 0 <= value && 30 >= value
            ? value
            : null;

    private void Heading(string text) => PropertiesPanel.Children.Add(new TextBlock
    {
        Text = text, FontWeight = FontWeight.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap,
    });

    private void Note(string text) => PropertiesPanel.Children.Add(new TextBlock
    {
        Text = text, Foreground = Brushes.DimGray, FontSize = 12, TextWrapping = TextWrapping.Wrap,
    });

    private void Field(string label, Control control) => PropertiesPanel.Children.Add(new StackPanel
    {
        Spacing = 2,
        Children = { new TextBlock { Text = label, FontSize = 12, Foreground = Brushes.DimGray }, control },
        HorizontalAlignment = HorizontalAlignment.Stretch,
    });

    /// <summary>Keeps a potentiometer's position in the project: an edit while editing, and without an undo step for
    /// each turn while the design runs.</summary>
    private void SetPosition(PartInstance part, double position) => SetControlParam(part, "position", position);

    /// <summary>Keeps a control's setting (a position, a switch, a reading) in the project: an edit while editing, and
    /// without an undo step for each change while the design runs.</summary>
    private void SetControlParam(PartInstance part, string name, double value)
    {
        if (null == runner)
        {
            SetParam(part, name, Project.Value(value));
            return;
        }
        part.Params ??= [];
        part.Params[name] = Project.Value(value);
        unsaved = true;
        Canvas.InvalidateVisual();
    }

    /// <summary>The checkbox for a board's USB cable, which can be pulled out at any time: the board then runs from its battery.</summary>
    private void UsbCableField(PartInstance part)
    {
        UsbCable? cable = null;
        runner?.Simulation.BoardCables.TryGetValue(part.Id, out cable);
        var check = new CheckBox
        {
            Name = "UsbCable", Content = "USB cable plugged in", IsChecked = cable?.PluggedIn ?? 0.5 <= PartArt.Parameter(part, CircuitSimulation.PluggedInParam, 1),
        };
        check.IsCheckedChanged += (_, _) =>
        {
            double value = true == check.IsChecked ? 1 : 0;
            cable?.Set(0, value);
            SetControlParam(part, CircuitSimulation.PluggedInParam, value);
        };
        PropertiesPanel.Children.Add(check);
        Note("Without the cable, the board runs from a battery on its JST socket or its BAT pin. Drag from a battery's JST plug to the socket.");
    }

    /// <summary>The checkbox for contacts that bounce, which can be changed at any time.</summary>
    private void BounceField(PartInstance part)
    {
        var check = new CheckBox
        {
            Content = ModuleCatalog.BounceLabel, IsChecked = 0.5 <= PartArt.Parameter(part, SwitchContact.BounceParam, 0),
        };
        check.IsCheckedChanged += (_, _) =>
        {
            bool bounces = true == check.IsChecked;
            Canvas.Run?.Bouncing(part.Id)?.Bounces = bounces;
            SetControlParam(part, SwitchContact.BounceParam, bounces ? 1 : 0);
        };
        PropertiesPanel.Children.Add(check);
    }

    /// <summary>A module's settings (fixed while running) and controls (changed at any time), and its note.</summary>
    private void ModuleProperties(PartInstance part, ModuleSpec module, bool editing)
    {
        if ("microsd" == part.Type) CardProperties(part, editing);
        foreach (var (name, fallback) in module.Settings)
        {
            switch (name)
            {
                case CameraModule.SourceParam when "ov5640" == part.Type:
                    CameraSourceField(part);
                    break;
                case Microphone.SourceParam:
                    SourceField(part);
                    break;
                case "ohms":
                    NumberField(part, editing, "Resistance", name, (double)fallback, FormatOhms, ParseOhms,
                        "Resistance: a number of ohms, such as 10k or 1M.");
                    break;
                case "threshold":
                    NumberField(part, editing, "Comparator threshold (fraction of VCC)", name, (double)fallback,
                        value => value.ToString("0.00", CultureInfo.InvariantCulture),
                        text => ParseNumber(text) is { } value && 0 < value && 1 > value ? value : null,
                        "A fraction of VCC between 0 and 1, such as 0.5.");
                    break;
                case "delay":
                    NumberField(part, editing, "Delay after the last motion", name, (double)fallback,
                        value => $"{value:0.###} s", text => ParseNumber(text.Replace("s", "")) is { } value &&
                            0 < value ? value : null, "A time in seconds, such as 5.");
                    break;
                case CircuitSimulation.CrystalHertzParam:
                    NumberField(part, editing, "Frequency", name, (double)fallback, PartArt.FormatHertz,
                        text => ParseNumber(text.Replace("MHz", "", StringComparison.OrdinalIgnoreCase)) is >= 1 and <= 50 and { } megahertz ? megahertz * 1e6 : null,
                        "A frequency in MHz from 1 to 50, such as 12.");
                    break;
                case CircuitSimulation.FlashMegabytesParam:
                    NumberField(part, editing, "Size", name, (double)fallback, value => $"{value:0} MB",
                        text => ParseNumber(text.Replace("MB", "", StringComparison.OrdinalIgnoreCase)) is 1 or 2 or 4 or 8 or 16
                            ? ParseNumber(text.Replace("MB", "", StringComparison.OrdinalIgnoreCase)) : null,
                        "1, 2, 4, 8, or 16 MB (W25Q80, 16, 32, 64, and 128).");
                    break;
                case "frequency":
                    NumberField(part, editing, "Frequency", name, (double)fallback, PartArt.FormatHertz, ParseHertz,
                        "A frequency such as 1, 50 Hz, or 2k (up to 1 MHz).");
                    break;
                case "address":
                    NumberField(part, editing, "I2C address", name, (double)fallback,
                        value => $"0x{(int)value:X2}",
                        text => int.TryParse(text.Trim().Replace("0x", "").Replace("0X", ""), NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out int address) && 0x08 <= address && 0x77 >= address
                            ? address
                            : null,
                        "A 7-bit address in hexadecimal, 0x08 to 0x77, such as 0x27.");
                    break;
                case "pixels" or "rows" or "columns":
                {
                    int most = "pixels" == name ? 256 : 32;
                    NumberField(part, editing, name switch
                        {
                            "pixels" => "LEDs in the ring",
                            "rows" => "Rows of LEDs",
                            _ => "Columns of LEDs",
                        }, name, (double)fallback,
                        value => value.ToString("0", CultureInfo.InvariantCulture),
                        text => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out int count) && 1 <= count && most >= count ? count : null,
                        $"A whole number from 1 to {most}.");
                    break;
                }
                case "chain":
                    NumberField(part, editing, "Matrices in the chain", name, (double)fallback,
                        value => value.ToString("0", CultureInfo.InvariantCulture),
                        text => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out int count) && 1 <= count && 8 >= count ? count : null,
                        "A whole number from 1 to 8.");
                    break;
                case "uid":
                {
                    var uid = new TextBox { Text = PartArt.Text(part, name, (string)fallback), IsEnabled = editing };
                    uid.LostFocus += (_, _) =>
                    {
                        if (uid.Text != PartArt.Text(part, name, (string)fallback))
                        {
                            SetParam(part, name, Project.Value((uid.Text ?? "").Trim().ToUpperInvariant()));
                        }
                    };
                    Field("Card UID (4 or 7 bytes in hexadecimal)", uid);
                    break;
                }
                case "size":
                    NumberField(part, editing, "Text size (holes)", name, (double)fallback,
                        value => value.ToString("0.##", CultureInfo.InvariantCulture),
                        text => ParseNumber(text) is { } value && 0.3 <= value && 10 >= value ? value : null,
                        "A height from 0.3 to 10 holes.");
                    break;
                case "text":
                    var text = new TextBox { Text = PartArt.Text(part, name, (string)fallback), IsEnabled = editing,
                        AcceptsReturn = true };
                    text.LostFocus += (_, _) =>
                    {
                        if (text.Text != PartArt.Text(part, name, (string)fallback))
                        {
                            SetParam(part, name, Project.Value(text.Text ?? ""));
                        }
                    };
                    Field("Text", text);
                    break;
                default:
                    var (label, choices) = name switch
                    {
                        CameraModule.ClockParam => ("Clock (the XCLK jumper)", new[] { "ext", "int" }),
                        "color" => ("Color", new[] { "red", "yellow", "green", "blue", "white" }),
                        "common" => ("Common pin", ["cathode", "anode"]),
                        _ => ("Relay on when IN is", new[] { "high", "low" }),
                    };
                    var box = new ComboBox { ItemsSource = choices, SelectedItem = PartArt.Text(part, name, (string)fallback),
                        IsEnabled = editing, MinWidth = 120 };
                    box.SelectionChanged += (_, _) =>
                    {
                        if (box.SelectedItem is string choice)
                        {
                            SetParam(part, name, Project.Value(choice));
                        }
                    };
                    Field(label, box);
                    break;
            }
        }
        for (int i = 0; module.Controls.Count > i; ++i)
        {
            int index = i;
            var control = module.Controls[i];
            double current = PartArt.ControlValue(part, module, index, Canvas.Run);
            switch (control.Kind)
            {
                case ControlKind.Toggle:
                    var check = new CheckBox { Content = control.Label, IsChecked = 0.5 <= current };
                    check.IsCheckedChanged += (_, _) =>
                    {
                        double value = true == check.IsChecked ? 1 : 0;
                        Canvas.Run?.Controls(part.Id)?.Set(index, value);
                        SetControlParam(part, control.Param, value);
                    };
                    PropertiesPanel.Children.Add(check);
                    if (ISoundingPart.AudibleParam == control.Param && null != ComputerSound) PropertiesPanel.Children.Add(DeviceBox(DeviceKind.Speakers));
                    break;
                case ControlKind.Slider:
                    // A logarithmic control's slider runs over the logarithm of its value.
                    double ToSlider(double value) => control.Logarithmic ? Math.Log10(value) : value;
                    double FromSlider(double position) => control.Logarithmic ? Math.Pow(10, position) : position;
                    var slider = new Slider
                    {
                        Minimum = ToSlider(control.Minimum), Maximum = ToSlider(control.Maximum),
                        Value = ToSlider(Math.Clamp(current, control.Minimum, control.Maximum)), MinWidth = 160,
                    };
                    var valueText = new TextBlock { Text = PartArt.ReadingText(module with { Controls = [control] }, current) };
                    slider.PropertyChanged += (_, e) =>
                    {
                        if (Avalonia.Controls.Primitives.RangeBase.ValueProperty != e.Property)
                        {
                            return;
                        }
                        double value = FromSlider(slider.Value);
                        valueText.Text = PartArt.ReadingText(module with { Controls = [control] }, value);
                        Canvas.Run?.Controls(part.Id)?.Set(index, value);
                        SetControlParam(part, control.Param, value);
                    };
                    Field(control.Label, slider);
                    PropertiesPanel.Children.Add(valueText);
                    break;
                default:
                    // Held while the mouse button is down on it; it acts only while running.
                    var button = new Button { Content = control.Label, IsEnabled = !editing };
                    button.AddHandler(PointerPressedEvent, (_, _) =>
                    {
                        Canvas.Run?.Controls(part.Id)?.Set(index, 1);
                        Canvas.InvalidateVisual();
                    }, RoutingStrategies.Tunnel, handledEventsToo: true);
                    button.AddHandler(PointerReleasedEvent, (_, _) =>
                    {
                        Canvas.Run?.Controls(part.Id)?.Set(index, 0);
                        Canvas.InvalidateVisual();
                    }, RoutingStrategies.Tunnel, handledEventsToo: true);
                    PropertiesPanel.Children.Add(button);
                    break;
            }
        }
        Note(module.Note);
    }

    /// <summary>A plain number in invariant form; null if the text is not one.</summary>
    private static double? ParseNumber(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;

    /// <summary>Hertz from text such as 50, 50 Hz, 2k, or 1M, above 0 and up to 1 MHz; null otherwise.</summary>
    public static double? ParseHertz(string text)
    {
        text = text.Replace(" ", "").Replace("Hz", "").Replace("hz", "");
        double multiplier = 1;
        if (0 < text.Length && "kKM".Contains(text[^1]))
        {
            multiplier = 'M' == text[^1] ? 1e6 : 1e3;
            text = text[..^1];
        }
        return ParseNumber(text) is { } value && 0 < value * multiplier && 1e6 >= value * multiplier
            ? value * multiplier
            : null;
    }

    /// <summary>A bare chip's Serial Monitor: the chip's TX and RX pins (or none) and the baud rate.</summary>
    /// <summary>How to wire an ATtiny chip, and its program's pin numbers.</summary>
    private static string TinyWiringNote(string type) => BoardKinds.IsAttinyX313(type)
        ? "Wire VCC (pin 20) to 1.8 to 5.5 V and GND (pin 10) to GND. RESET (pin 1) has the " +
            "chip's internal pull-up; held low, it holds the chip in reset. The program's pins " +
            "0 to 16 follow the DIP's pins 2 to 19, skipping GND: PD0, PD1, PA1, PA0, PD2 to PD6, " +
            "and PB0 to PB7. RXD is PD0 and TXD is PD1. The USI's SDA (DI) is PB5, DO is PB6, and " +
            "SCL (USCK) is PB7. There is no ADC."
        : BoardKinds.IsAttinyX4(type)
        ? "Wire VCC (pin 1) to 1.8 to 5.5 V and GND (pin 14) to GND. RESET (pin 4) has the " +
            "chip's internal pull-up; held low, it holds the chip in reset. The program's pins " +
            "0 to 7 are PA0 to PA7 and 8, 9, and 10 are PB2, PB1, and PB0 (the clockwise pin " +
            "mapping); A0 to A7 are PA0 to PA7. The USI's SDA (DI) is PA6, DO is PA5, and SCL " +
            "(USCK) is PA4."
        : "Wire VCC (pin 8) to 1.8 to 5.5 V and GND (pin 4) to GND. RESET (pin 1) has the " +
            "chip's internal pull-up; held low, it holds the chip in reset, and the ADC reads it " +
            "as A0. The program's pins 0 to 4 are PB0 to PB4. The USI's SDA (DI) is PB0, DO is " +
            "PB1, and SCL (USCK) is PB2.";

    private const string FuseHint = "A fuse byte from 0x00 to 0xFF.";

    private static double? ParseFuse(string text)
    {
        text = text.Trim();
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int value) && value is >= 0 and <= 255 ? value : null;
    }

    private static string FormatFuse(double value) => $"0x{(int)value:X2}";

    /// <summary>The fuses of a bare ATmega4809, with what they select.</summary>
    private void XtFuseFields(PartInstance part, bool editing)
    {
        var fuses = XtParts.Fuses(part);
        void Fuse(string label, string param, byte value) => NumberField(part, editing, label, param, value, FormatFuse, ParseFuse, FuseHint, ShowProperties);
        Fuse("WDTCFG", XtParts.WatchdogFuseParam, fuses.Wdtcfg);
        Fuse("BODCFG", XtParts.BrownOutFuseParam, fuses.Bodcfg);
        Fuse("OSCCFG", XtParts.OscillatorFuseParam, fuses.Osccfg);
        Fuse("SYSCFG0", XtParts.SystemFuse0Param, fuses.Syscfg0);
        Fuse("SYSCFG1", XtParts.SystemFuse1Param, fuses.Syscfg1);
        double megahertz = fuses.OscillatorHertz / 1e6;
        Note($"Clock: internal {megahertz:0} MHz oscillator, divided by 6 at reset ({megahertz / 6:0.##} MHz) until the program changes the prescaler (CLKCTRL_MCLKCTRLB). " +
            "OSCCFG 0x01 is 16 MHz and 0x02 20 MHz. " + (fuses.ResetPinEnabled ? "PF6 (pin 29) is RESET, with a pull-up; held low, it holds the chip in reset."
                : "PF6 (pin 29) is a port pin: the factory's SYSCFG0 has no RESET pin. 0xEC makes it one."));
        Note("Wire VDD (pin 5 or 31) and AVDD (pin 17) to 1.8 to 5.5 V and GND to GND. PB0 to PB5, PC6, and PC7 of the larger packages have no pins on this one. " +
            "UPDI (pin 30) is for a programmer and does nothing here. SDA is PA2 and SCL is PA3: an I2C bus needs pull-up resistors.");
    }

    /// <summary>
    /// The fuse bytes of an ATmega328P-family or ATtiny chip, the frequency of its crystal or external clock,
    /// and what they select: the clock source and frequency, RESET as a pin, and the watchdog.
    /// </summary>
    private void FuseFields(PartInstance part, bool editing)
    {
        bool tiny = !BoardKinds.IsAtmegaX8(part.Type);
        // XTAL1, XTAL2, CLKO, and RESET, with the program's pin numbers.
        var (xtal1, xtal2, clko, reset) = BoardKinds.IsAttinyX5(part.Type)
            ? ("PB3 (D3)", "PB4 (D4)", "PB4 (D4)", "pin 1 is PB5 (D5)")
            : BoardKinds.IsAttinyX4(part.Type) ? ("PB0 (D10)", "PB1 (D9)", "PB2 (D8)", "pin 4 is PB3 (D11)")
            : BoardKinds.IsAttinyX313(part.Type) ? ("PA0 (D3)", "PA1 (D2)", "PD2 (D4)", "pin 1 is PA2 (D17)")
            : ("PB6 (D20)", "PB7 (D21)", "PB0 (D8)", "pin 1 is PC6");
        var chip = BoardKinds.Chip(part.Type);
        var fuses = BoardKinds.Fuses(part, chip);
        // The note below shows what the fuses select: show the properties again after a change.
        NumberField(part, editing, "Low fuse", BoardKinds.LowFuseParam, fuses.Low, FormatFuse, ParseFuse, FuseHint,
            ShowProperties);
        NumberField(part, editing, "High fuse", BoardKinds.HighFuseParam, fuses.High, FormatFuse, ParseFuse, FuseHint,
            ShowProperties);
        NumberField(part, editing, "Extended fuse", BoardKinds.ExtendedFuseParam, fuses.Extended, FormatFuse, ParseFuse,
            FuseHint, ShowProperties);
        NumberField(part, editing, "Lock bits", BoardKinds.LockBitsParam, fuses.Lock, FormatFuse, ParseFuse,
            "The lock byte from 0x00 to 0xFF (0xFF: no lock).", ShowProperties);
        NumberField(part, editing, "Crystal or external clock", BoardKinds.ClockParam, BoardKinds.ClockHz(part),
            hertz => BoardKinds.ClockText((long)hertz),
            text => double.TryParse(text.Replace("MHz", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture,
                out double megahertz) && 0 < megahertz ? Math.Round(megahertz * 1e6) : null,
            "A frequency in MHz, such as 16 or 0.032768.", ShowProperties);
        var source = chip.ClockSources!(fuses);
        double sourceHz = source.OscillatorHz ?? BoardKinds.ClockHz(part);
        double cpuHz = source.DivideBy8 ? sourceHz / 8 : sourceHz;
        string kind = source.Kind switch
        {
            AvrClockSourceKind.ExternalClock => tiny ? "external clock on CLKI" : "external clock on XTAL1",
            AvrClockSourceKind.CalibratedRc => $"internal {source.OscillatorHz / 1e6:0} MHz RC oscillator",
            AvrClockSourceKind.Rc128kHz => "internal 128 kHz oscillator",
            AvrClockSourceKind.LowFrequencyCrystal => "low-frequency crystal on XTAL1 and XTAL2",
            AvrClockSourceKind.Crystal => "crystal on XTAL1 and XTAL2",
            AvrClockSourceKind.PllClock => "PLL clock (64 MHz from the RC oscillator, divided by 4)",
            AvrClockSourceKind.Attiny15Compatibility =>
                "ATtiny15 compatibility mode (6.4 MHz RC oscillator divided by 4; Timer/Counter1 at 25.6 MHz)",
            _ => "a reserved setting: the chip does not start",
        };
        string clock = AvrClockSourceKind.Reserved == source.Kind
            ? $"Clock: {kind}."
            : $"Clock: {kind}, {cpuHz / 1e6:0.######} MHz{(source.DivideBy8 ? " (CKDIV8)" : "")}.";
        string pins = (source.UsesXtal1, source.UsesXtal2) switch
        {
            (false, false) => $" {xtal1} and {xtal2} are port pins.",
            (true, false) => $" {xtal2} is a port pin.",
            _ => "",
        };
        string clockOutput = $" CKOUT: {clko} outputs the clock" + (tiny ? ", except during reset" : "");
        Note(clock + pins +
            (fuses.ResetDisabled
                ? $" RSTDISBL: {reset}, a port pin, and external reset does not work."
                : "") +
            (fuses.WatchdogAlwaysOn ? " WDTON: the watchdog is always on." : "") +
            (source.ClockOutput ? clockOutput + "; a logic analyzer draws its edges, and the net carries its average voltage." : "") +
            (0 == (fuses.Low & 0x40) && !source.ClockOutput && AvrClockSourceKind.Reserved != source.Kind
                ? $" CKOUT has no effect with a crystal, which uses {clko}." : ""));
        if (tiny)
        {
            Note(TinyWiringNote(part.Type) + " The crystal itself is not simulated, only its frequency.");
            return;
        }
        Note("Wire VCC (pin 7) and AVCC to 1.8 to 5.5 V and both GND pins to GND. RESET (pin 1) has the chip's internal " +
            "pull-up; held low, it holds the chip in reset. The crystal itself is not simulated, only its frequency. SDA " +
            "is PC4 and SCL is PC5: an I2C bus needs pull-up resistors.");
    }

    private void SerialFields(PartInstance part, bool editing)
    {
        var chipPins = Canvas.Library.Definition(part.Type).Pins.Select(pin => pin.Name)
            .Where(name => name.StartsWith('P') && 3 == name.Length).ToArray();
        ComboBox PinBox(string param)
        {
            var choices = new[] { "None" }.Concat(chipPins).ToArray();
            var box = new ComboBox
            {
                ItemsSource = choices, SelectedItem = BoardKinds.TextParam(part, param) ?? "None", IsEnabled = editing,
                MinWidth = 120,
            };
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is string choice)
                {
                    SetParam(part, param, Project.Value("None" == choice ? "" : choice));
                }
            };
            return box;
        }
        Field("Serial Monitor TX", PinBox(BoardKinds.SerialTxParam));
        Field("Serial Monitor RX", PinBox(BoardKinds.SerialRxParam));
        NumberField(part, editing, "Baud", BoardKinds.SerialBaudParam, 9600, baud => $"{baud:0}",
            text => int.TryParse(text, out int baud) && 0 < baud ? baud : null, "A baud rate, such as 9600.");
        Note("The Serial Monitor reads the chip's TX pin (the program's software or hardware serial output) and sends " +
            "to its RX pin, as a USB serial adapter would.");
    }

    /// <summary>The design's Wi-Fi network, shown with each board that has Wi-Fi.</summary>
    private void WifiFields(bool editing)
    {
        var wifi = Canvas.Project.Wifi;
        var name = new TextBox { Name = "WifiName", Text = wifi?.Name ?? "", PlaceholderText = "any", IsEnabled = editing };
        var password = new TextBox { Name = "WifiPassword", Text = wifi?.Password ?? "", PlaceholderText = "any", IsEnabled = editing };
        var ports = new TextBox { Name = "WifiPorts", Text = string.Join(", ", BoardPorts), IsEnabled = editing };
        void Apply()
        {
            string newName = (name.Text ?? "").Trim(), newPassword = password.Text ?? "";
            var newPorts = new List<ushort>();
            foreach (string text in (ports.Text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (!ushort.TryParse(text, out ushort port) || 0 == port)
                {
                    StatusText.Text = $"\"{text}\" is not a port: give numbers from 1 to 65535, separated by commas.";
                    return;
                }
                if (!newPorts.Contains(port))
                {
                    newPorts.Add(port);
                }
            }
            if (newName == (Canvas.Project.Wifi?.Name ?? "") && newPassword == (Canvas.Project.Wifi?.Password ?? "")
                && newPorts.SequenceEqual(BoardPorts))
            {
                return;
            }
            bool usual = newPorts.SequenceEqual(UsualPorts);
            Canvas.Project.Wifi = 0 == newName.Length && 0 == newPassword.Length && usual ? null
                : new WifiSettings { Name = newName, Password = newPassword, Ports = usual ? null : newPorts };
            OnEdited();
        }
        foreach (var box in new[] { name, password, ports })
        {
            box.LostFocus += (_, _) => Apply();
            box.KeyDown += (_, e) =>
            {
                if (Key.Enter == e.Key)
                {
                    Apply();
                }
            };
        }
        Field("Wi-Fi network", name);
        Field("Wi-Fi password", password);
        Note("For every board in the design. Without a name, a board joins whatever name and password it asks for; with " +
            "one, a wrong name is not found and a wrong password is refused, as on a real network.");
        if (OperatingSystem.IsBrowser())
        {
            return;
        }
        Field("Board ports", ports);
        var share = new CheckBox { Name = "WifiOtherDevices", Content = "Let other devices connect", IsChecked = otherDevicesConnect,
            IsEnabled = editing };
        share.IsCheckedChanged += (_, _) => otherDevicesConnect = true == share.IsChecked;
        Field("Phones, tablets", share);
        Note("Servers the boards run on these TCP ports are offered at localhost on this computer. With the box checked, " +
            "anyone on this computer's network can reach them too, so a phone app can; the Messages give the address when " +
            "the design runs, and the computer may ask whether to allow incoming connections. The box is not saved.");
        PhoneAccess[] choices = [new PhoneAccess.None(), .. null == ComputerBluetooth ? Array.Empty<PhoneAccess>() : [new PhoneAccess.Computer()],
            .. SerialPorts?.List().Select(port => new PhoneAccess.Radio(port)) ?? []];
        if (1 == choices.Length)
        {
            return;
        }
        if (!choices.Contains(phones))
        {
            phones = choices[0]; // the radio board's port is gone
        }
        var access = new ComboBox { Name = "BluetoothPhones", ItemsSource = choices, SelectedItem = phones, IsEnabled = editing };
        access.SelectionChanged += (_, _) => phones = access.SelectedItem as PhoneAccess ?? choices[0];
        Field("Bluetooth phones", access);
        Note("How phones nearby reach a board's Bluetooth. Through this computer's Bluetooth, the first board that advertises is offered, " +
            "and an app should look for the board's service, not its name: Windows shows phones the computer's name, and a Mac may leave " +
            "out a long one. An ESP32-S3 or ESP32-C3 board on USB that runs uBoardSim's radio program is the first Bluetooth board's own radio, " +
            "and phones see just what the program sends. Anyone nearby can connect. The choice is not saved.");
    }

    private void SetParam(PartInstance part, string name, JsonElement value)
    {
        part.Params ??= [];
        part.Params[name] = value;
        Canvas.InvalidateVisual();
        OnEdited();
    }

    private void RenamePart(PartInstance part, string name)
    {
        name = name.Trim();
        if (name == part.Id)
        {
            return;
        }
        if (0 == name.Length || name.Contains('.') || name.Contains(' ') || null != Canvas.Project.TryPart(name))
        {
            StatusText.Text = "A part's name must be unique, without spaces or dots.";
            ShowProperties();
            return;
        }
        string old = part.Id;
        foreach (var wire in Canvas.Project.Wires)
        {
            if (wire.From.StartsWith(old + ".", StringComparison.Ordinal))
            {
                wire.From = name + wire.From[old.Length..];
            }
            if (wire.To.StartsWith(old + ".", StringComparison.Ordinal))
            {
                wire.To = name + wire.To[old.Length..];
            }
        }
        part.Id = name;
        if (Canvas.Project.Package is { } info) UBoardSim.Circuit.Packages.PartPackages.Rename(info, old, name);
        if (programs.Remove(old, out string? hex))
        {
            programs[name] = hex;
        }
        if (memories.Remove(old, out var memory))
        {
            memories[name] = memory;
        }
        foreach (string inside in memories.Keys.Where(id => id.StartsWith(old + "/", StringComparison.Ordinal)).ToList())
        {
            memories.Remove(inside, out var inner);
            memories[name + inside[old.Length..]] = inner!;
        }
        if (uf2Programs.Remove(old, out byte[]? uf2))
        {
            uf2Programs[name] = uf2;
        }
        if (espPrograms.Remove(old, out string? espPath))
        {
            espPrograms[name] = espPath;
        }
        if (programNames.Remove(old, out string? programName))
        {
            programNames[name] = programName;
        }
        Canvas.SetProject(Canvas.Project);
        OnEdited();
    }

    public static string FormatOhms(double ohms) => ohms switch
    {
        >= 1e6 => $"{(ohms / 1e6).ToString("0.###", CultureInfo.InvariantCulture)}M",
        >= 1e3 => $"{(ohms / 1e3).ToString("0.###", CultureInfo.InvariantCulture)}k",
        _ => ohms.ToString("0.###", CultureInfo.InvariantCulture),
    };

    /// <summary>Ohms from text such as 330, 4.7k, 4k7, 1M, or 10 kΩ; null if it isn't one.</summary>
    public static double? ParseOhms(string text)
    {
        text = text.Replace("Ω", "").Replace("ohms", "", StringComparison.OrdinalIgnoreCase).Replace(" ", "").Trim();
        if (0 == text.Length)
        {
            return null;
        }
        double multiplier = 1;
        int letter = text.IndexOfAny(['k', 'K', 'M', 'R', 'r']);
        if (0 <= letter)
        {
            multiplier = text[letter] switch { 'k' or 'K' => 1e3, 'M' => 1e6, _ => 1 };
            text = letter == text.Length - 1 ? text[..letter] : text[..letter] + "." + text[(letter + 1)..];
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && 0 < value
            ? value * multiplier
            : null;
    }

    private void OnOpenFeather(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new FeatherWindow().Show(owner);
            return;
        }
        // In a browser there is one view: the Feather takes the page.
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new FeatherView();
    }

    private void OnOpenReverseFeather(object? sender, RoutedEventArgs e) =>
        OpenFeather(FeatherMode.CircuitPython, FeatherLayout.ReverseTft);

    private void OnOpenCompiledReverseFeather(object? sender, RoutedEventArgs e) =>
        OpenFeather(FeatherMode.Compiled, FeatherLayout.ReverseTft);

    /// <summary>Opens a Feather's window, or in a browser, gives it the page.</summary>
    private void OpenFeather(FeatherMode mode, FeatherLayout layout)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new FeatherWindow(mode: mode, layout: layout).Show(owner);
            return;
        }
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new FeatherView(mode: mode, layout: layout);
    }

    private void OnOpenCompiledFeather(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new FeatherWindow(mode: FeatherMode.Compiled).Show(owner);
            return;
        }
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new FeatherView(mode: FeatherMode.Compiled);
    }

    private void OnOpenDlc32(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new Dlc32Window().Show(owner);
            return;
        }
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new Dlc32View();
    }

    private void OnOpenPico(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new PicoWindow().Show(owner);
            return;
        }
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new PicoView();
    }

    private void OnOpenXiao(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new XiaoWindow().Show(owner);
            return;
        }
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new XiaoView();
    }

    /// <summary>The reverse voltage across an LED that draws a warning while running.</summary>
    private const double ReverseWarningVolts = 1.0;

    /// <summary>The manual on the project's website, which tools/make_pages.sh renders from docs/manual.</summary>
    public const string ManualAddress = "https://bfiegelatmissouri.github.io/uBoardSim/manual/";

    private void OnOpenManual(object? sender, RoutedEventArgs e) => OpenManual();

    private async void OpenManual()
    {
        if (TopLevel.GetTopLevel(this) is { } topLevel && !await topLevel.Launcher.LaunchUriAsync(new Uri(ManualAddress)))
        {
            Message($"The manual is at {ManualAddress}");
            BottomTabs.SelectedIndex = 1;
        }
    }

    private async void OnReportProblem(object? sender, RoutedEventArgs e) => await CrashReportPanel.ReportProblemAsync(this);

    private void OnOpenLogFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            CrashLog.OpenFolder();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException
                                              or PlatformNotSupportedException)
        {
            Message($"The log folder is {CrashLog.Folder}.");
            BottomTabs.SelectedIndex = 1;
        }
    }

    private void OnOpenNanoEsp32(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            new NanoEsp32Window().Show(owner);
            return;
        }
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new NanoEsp32View();
    }

    private void OnAbout(object? sender, RoutedEventArgs e) => AboutPanel.Show(this, OpenManual, runner?.Performance ?? lastPerformance);

    /// <summary>Where the last run's time went; null before the first.</summary>
    private string? lastPerformance;
}
